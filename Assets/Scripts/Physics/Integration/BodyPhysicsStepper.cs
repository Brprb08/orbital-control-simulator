using System;
using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;

/// <summary>Owns batched integration, native buffers, and physics-to-render synchronization.</summary>
internal sealed class BodyPhysicsStepper : IDisposable
{
    private readonly BodyService bodyService;
    private readonly SimContext ctx;
    private readonly List<NBody> satellites = new();
    private readonly List<AttitudeController> satelliteAttitudes = new();
    private double3[] positionBuffer;
    private double3[] velocityBuffer;
    private double3[] stepStartPositionBuffer;
    private double3[] stepStartVelocityBuffer;
    private readonly List<SweptBounds> sweptBounds = new();
    private readonly List<(int A, int B, double Fraction, double3 Position)> contacts = new();
    private double integrationTime;
    // Geometric tolerance in simulation units (0.1 mm) for curve subdivision.
    private const double ContactTolerance = 1e-8;

    private readonly struct SweptBounds
    {
        public readonly int Index;
        public readonly double3 Min, Max;
        public readonly double Reach;
        public SweptBounds(int index, double3 min, double3 max, double reach = 0)
        {
            Index = index;
            Min = min;
            Max = max;
            Reach = reach;
        }
    }
    private double[] massBuffer;
    private double[] dryMassBuffer;
    private double[] fuelMassBuffer;
    private double[] specificImpulseBuffer;
    private byte[] finiteFuelBuffer;
    private Vector3[] thrustBuffer;
    private Vector3[] baseThrustBuffer;
    private float[] dragCoefficientBuffer;
    private float[] dragAreaBuffer;
    private double[] deltaVBuffer;

    private NBody CentralBody => bodyService.CentralBody;
    private double gravitationalParameter; // cached μ (= G*M) in Unity units

    private byte[] isThrustingBuffer;
    private sbyte[] normalSignBuffer;
    private sbyte[] baseNormalSignBuffer;
    private Vector3 nodeBurnVelocityCache = Vector3.right;
    private Vector3 nodeBurnAngularMomentumCache = Vector3.up;
    private sbyte[] latchedParityBuffer; // −1/0/+1

    internal const float EarthRotationRate = 360f / 86164f; // deg/sec, sidereal
    private const float AtmosphericDragCutoffUnits = PhysicsConstants.AtmosphericDragCutoffAltitudeKm / SimulationUnits.KilometersPerUnit;


    public BodyPhysicsStepper(BodyService bodyService, SimContext ctx)
    {
        this.bodyService = bodyService;
        this.ctx = ctx;
        bodyService.MembershipChanged += RebuildSatelliteCache;
        RebuildSatelliteCache();
    }

    public void Dispose() => bodyService.MembershipChanged -= RebuildSatelliteCache;

    public void Step(float stepDt)
    {
        var bodies = bodyService.Bodies;
        for (int i = 0; i < bodies.Count; i++)
        {
            NBody body = bodies[i];
            if (body == null)
                continue;
            ReportNaNPosition(body);
            if (body.isCentralBody)
                RotateCentralBodyVisual(body, stepDt);
        }

        // A large warp tick can cross more than one queued burn. End the current batch at
        // each burn end so lifecycle completion selects the next command before continuing.
        double remaining = stepDt;
        while (remaining > 0f)
        {
            ScheduledBurn burn = ctx?.ThrustController != null
                ? ctx.ThrustController.PrepareSimulationStep(satellites, satelliteAttitudes, (float)remaining)
                : default;
            float chunk = (float)remaining;
            if (burn.IsValid)
            {
                double untilEnd = burn.EndTime - ctx.BodyRuntimeCoordinator.SimulationTimeSeconds;
                if (untilEnd > 0)
                    chunk = (float)Math.Min(chunk, untilEnd);
            }
            StepAllBodiesBatch(chunk, burn);
            remaining -= chunk;
            if (satellites.Count == 0)
                break;
        }
    }

    private static void ReportNaNPosition(NBody body)
    {
        Vector3 pos = body.transform.position;
        if (!float.IsNaN(pos.x) && !float.IsNaN(pos.y) && !float.IsNaN(pos.z))
            return;

        Debug.LogError(
            $"[NBODY]: {body.name} has NaN transform.position! " +
            $"velocity={body.velocity}, force={body.state.force}"
        );
    }

    private static void RotateCentralBodyVisual(NBody body, float stepDt)
    {
        float deltaAngle = -EarthRotationRate * stepDt;
        body.transform.Rotate(Vector3.up, deltaAngle);
    }

    private void EnsureBufferCapacity(int n)
    {
        void ResizeBuffer<T>(ref T[] buffer, int length)
        {
            if (buffer == null || buffer.Length != length)
                buffer = length > 0 ? new T[length] : Array.Empty<T>();
        }

        ResizeBuffer(ref positionBuffer, n);
        ResizeBuffer(ref velocityBuffer, n);
        ResizeBuffer(ref stepStartPositionBuffer, n);
        ResizeBuffer(ref stepStartVelocityBuffer, n);
        ResizeBuffer(ref massBuffer, n);
        ResizeBuffer(ref dryMassBuffer, n);
        ResizeBuffer(ref fuelMassBuffer, n);
        ResizeBuffer(ref specificImpulseBuffer, n);
        ResizeBuffer(ref finiteFuelBuffer, n);
        ResizeBuffer(ref thrustBuffer, n);
        ResizeBuffer(ref baseThrustBuffer, n);
        ResizeBuffer(ref dragCoefficientBuffer, n);
        ResizeBuffer(ref dragAreaBuffer, n);
        ResizeBuffer(ref deltaVBuffer, n);

        ResizeBuffer(ref isThrustingBuffer, n);
        ResizeBuffer(ref latchedParityBuffer, n);
        ResizeBuffer(ref normalSignBuffer, n);
        ResizeBuffer(ref baseNormalSignBuffer, n);
    }

    private void StepAllBodiesBatch(float stepDt, ScheduledBurn burn)
    {
        if (satellites.Count == 0)
            return;
        int n = satellites.Count;
        if (stepDt <= 0f)
            return;

        EnsureBufferCapacity(n);
        UpdateGravitationalParameter();
        BodyRuntimeCoordinator runtime = ctx?.BodyRuntimeCoordinator;
        double simulationTime = runtime != null ? runtime.SimulationTimeSeconds : 0;

        Vector3 center = CentralBody != null
            ? CentralBody.state.position.ToVector3()
            : Vector3.zero;
        int nodeTargetIndex = PrepareBodyBuffers(n, burn);

        integrationTime = simulationTime;

        IntegrateStepChunks(
            n,
            burn,
            nodeTargetIndex,
            center,
            simulationTime,
            stepDt
        );

        ApplyIntegratedBodyStates(n, runtime);

        ctx?.BodyRuntimeCoordinator?.AdvanceSimulation(stepDt);
        ctx?.BodyRuntimeCoordinator?.FlushPendingRemovals();
        // Impact objects remain registered as camera anchors, but leave the integrator.
        if (runtime != null && runtime.HasHeldImpacts && satellites.Exists(runtime.IsImpactHeld))
            RebuildSatelliteCache();
    }

    // Populate one aligned buffer entry per satellite before native integration.
    private int PrepareBodyBuffers(int n, ScheduledBurn burn)
    {
        double3 centerD = CentralBody != null ? CentralBody.state.position : double3.zero;
        double dragCutoffRadius = (CentralBody != null ? CentralBody.radius : (float)PhysicsConstants.EarthRadiusUnits) + AtmosphericDragCutoffUnits;
        double dragCutoffRadiusSq = dragCutoffRadius * dragCutoffRadius;
        int nodeTargetIndex = -1;

        for (int i = 0; i < n; i++)
        {
            var b = satellites[i];
            if (b == null)
            {
                positionBuffer[i] = default;
                velocityBuffer[i] = default;
                massBuffer[i] = 0.0;
                finiteFuelBuffer[i] = 0;
                baseThrustBuffer[i] = Vector3.zero;
                dragCoefficientBuffer[i] = 0f;
                dragAreaBuffer[i] = 0f;
                baseNormalSignBuffer[i] = 0;
                // Native integration clears parity when this entry is not thrusting.
                continue;
            }

            positionBuffer[i] = b.state.position;
            velocityBuffer[i] = b.state.velocity;
            massBuffer[i] = b.state.mass;
            dryMassBuffer[i] = b.DryMassKilograms;
            fuelMassBuffer[i] = b.FuelMassKilograms;
            specificImpulseBuffer[i] = b.SpecificImpulseSeconds;
            finiteFuelBuffer[i] = (byte)(b.UnlimitedPropellant ? 0 : 1);

            // Raw commanded thrust from AttitudeController / ThrustController
            baseThrustBuffer[i] = b.state.force;

            var att = i < satelliteAttitudes.Count ? satelliteAttitudes[i] : null;

            if (burn.TargetBody == b)
                nodeTargetIndex = i;

            if (att != null && att.mode == AttitudeController.PointingMode.Normal)
            {
                baseNormalSignBuffer[i] = +1;   // Normal
            }
            else if (att != null && att.mode == AttitudeController.PointingMode.AntiNormal)
            {
                baseNormalSignBuffer[i] = -1;   // AntiNormal
            }
            else
            {
                baseNormalSignBuffer[i] = 0;    // Free thrust: native uses thrust vector as-is
            }

            if (baseThrustBuffer[i].sqrMagnitude > 1e-12f)
                ctx?.ConstellationRegistry?.MarkDepartedIdeal(b);

            latchedParityBuffer[i] = 0;

            // Drag inputs
            double3 relativeToCentral = b.state.position - centerD;
            dragCoefficientBuffer[i] = math.lengthsq(relativeToCentral) > dragCutoffRadiusSq
                ? 0f
                : (float)b.dragCoefficient;

            dragAreaBuffer[i] = (float)b.DragAreaSquareUnits;
        }

        return nodeTargetIndex;
    }

    // Keep physics state authoritative; NBody handles render interpolation and force reset.
    private void ApplyIntegratedBodyStates(int n, BodyRuntimeCoordinator runtime)
    {
        for (int i = 0; i < n; i++)
        {
            var b = satellites[i];
            if (b == null || runtime != null && runtime.IsImpactHeld(b))
                continue;
            double3 previousPosition = b.state.position;
            b.state.position = positionBuffer[i];
            b.state.velocity = velocityBuffer[i];

            b.SyncAfterBatch(previousPosition);
            runtime?.CheckPostStepRemoval(b);
        }


    }

    private void CheckSatelliteCollisions(BodyRuntimeCoordinator runtime, double stepDt)
    {
        if (runtime == null || satellites.Count < 2)
            return;
        sweptBounds.Clear();
        contacts.Clear();
        for (int i = 0; i < satellites.Count; i++)
        {
            NBody body = satellites[i];
            if (body == null || !body.isActiveAndEnabled || body.isReferenceOrbit ||
                runtime.IsPendingRemoval(body) || !(body.radius > 0) ||
                !math.all(math.isfinite(stepStartPositionBuffer[i])) || !math.all(math.isfinite(positionBuffer[i])) ||
                !math.all(math.isfinite(stepStartVelocityBuffer[i])) || !math.all(math.isfinite(velocityBuffer[i]))) continue;
            double3 p0 = stepStartPositionBuffer[i];
            double3 p1 = positionBuffer[i];
            double3 c1 = p0 + stepStartVelocityBuffer[i] * (stepDt / 3);
            double3 c2 = p1 - velocityBuffer[i] * (stepDt / 3);
            double3 radius = new double3(body.radius);
            sweptBounds.Add(new SweptBounds(i, math.min(math.min(p0, p1), math.min(c1, c2)) - radius,
                math.max(math.max(p0, p1), math.max(c1, c2)) + radius));
        }
        // Cubic Hermite motion lies inside these Bezier control-point bounds.
        // Sorting one axis avoids checking distant satellite pairs at each physics step.
        sweptBounds.Sort((a, b) => a.Min.x.CompareTo(b.Min.x));
        for (int i = 0; i < sweptBounds.Count; i++)
        {
            SweptBounds a = sweptBounds[i];
            NBody bodyA = satellites[a.Index];
            for (int j = i + 1; j < sweptBounds.Count && sweptBounds[j].Min.x <= a.Max.x; j++)
            {
                SweptBounds b = sweptBounds[j];
                NBody bodyB = satellites[b.Index];
                if (runtime.IsPendingRemoval(bodyB) ||
                    b.Min.y > a.Max.y || b.Max.y < a.Min.y ||
                    b.Min.z > a.Max.z || b.Max.z < a.Min.z) continue;
                double radius = bodyA.radius + bodyB.radius;
                if (TrySweptContact(a.Index, b.Index, stepDt, radius, out double fraction, out double3 position))
                    contacts.Add((a.Index, b.Index, fraction, position));
            }
        }
        // A body can participate in several candidate pairs. Resolve its earliest
        // contact before deciding which later pairs still exist.
        contacts.Sort((x, y) => {
            int time = x.Fraction.CompareTo(y.Fraction);
            if (time != 0)
                return time;
            int a = x.A.CompareTo(y.A);
            return a != 0 ? a : x.B.CompareTo(y.B);
        });
        foreach (var contact in contacts)
            runtime.HandleSatelliteCollision(satellites[contact.A], satellites[contact.B], contact.Position);
    }

    private bool TrySweptContact(int a, int b, double duration, double radius,
        out double fraction, out double3 position)
    {
        // Relative Hermite motion expressed as cubic Bezier controls for recursive contact checks.
        double3 r0 = stepStartPositionBuffer[a] - stepStartPositionBuffer[b];
        double3 r3 = positionBuffer[a] - positionBuffer[b];
        double3 r1 = r0 + (stepStartVelocityBuffer[a] - stepStartVelocityBuffer[b]) * (duration / 3);
        double3 r2 = r3 - (velocityBuffer[a] - velocityBuffer[b]) * (duration / 3);
        bool hit = ContactOnCurve(r0, r1, r2, r3, radius, 0, 1, out fraction);
        position = hit ? Hermite(stepStartPositionBuffer[a], stepStartVelocityBuffer[a], positionBuffer[a], velocityBuffer[a], duration, fraction) : default;
        return hit;
    }

    private static bool ContactOnCurve(double3 p0, double3 p1, double3 p2, double3 p3,
        double radius, double begin, double end, out double fraction)
    {
        fraction = 0;
        double3 min = math.min(math.min(p0, p1), math.min(p2, p3));
        double3 max = math.max(math.max(p0, p1), math.max(p2, p3));
        if (math.any(min > radius) || math.any(max < -radius))
            return false;
        double chordDeviation = Math.Max(math.distance(p1, math.lerp(p0, p3, 1.0 / 3)),
            math.distance(p2, math.lerp(p0, p3, 2.0 / 3)));
        if (chordDeviation > ContactTolerance && end - begin > 1e-12)
        {
            // De Casteljau subdivision retains the cubic while narrowing its time interval.
            double3 a = (p0 + p1) / 2;
            double3 b = (p1 + p2) / 2;
            double3 c = (p2 + p3) / 2;
            double3 d = (a + b) / 2;
            double3 e = (b + c) / 2;
            double3 middle = (d + e) / 2;
            double time = (begin + end) / 2;
            return ContactOnCurve(p0, a, d, middle, radius, begin, time, out fraction) ||
                ContactOnCurve(middle, e, c, p3, radius, time, end, out fraction);
        }
        // Entry root, not the time of closest approach. The padding bounds the
        // curve-to-chord chordDeviation and is at most 0.1 mm per native step.
        double3 travel = p3 - p0;
        double initialDistanceErrorSquared = math.lengthsq(p0) - (radius + chordDeviation) * (radius + chordDeviation);
        if (initialDistanceErrorSquared <= 0)
        {
            fraction = begin;
            return true;
        }
        double travelLengthSquared = math.lengthsq(travel);
        double initialTravelDot = math.dot(p0, travel);
        double discriminant = initialTravelDot * initialTravelDot - travelLengthSquared * initialDistanceErrorSquared;
        if (!(travelLengthSquared > 0) || initialTravelDot >= 0 || discriminant < 0)
            return false;
        // Rationalized entry root avoids subtracting nearly equal values at contact.
        double entryFraction = initialDistanceErrorSquared / (-initialTravelDot + Math.Sqrt(discriminant));
        if (entryFraction < 0 || entryFraction > 1)
            return false;
        fraction = begin + (end - begin) * entryFraction;
        return true;
    }

    // Each center stays within 1/2 a t² of its unaccelerated path. Use the
    // native drag cap (0.1 km/s²), even at the densest part of re-entry.
    private bool MayContact(double duration, int burnTarget)
    {
        var runtime = ctx?.BodyRuntimeCoordinator;
        if (runtime == null || satellites.Count < 2)
            return false;
        sweptBounds.Clear();
        double earthRadius = CentralBody != null ? CentralBody.radius : PhysicsConstants.EarthRadiusUnits;
        double gravity = gravitationalParameter / (earthRadius * earthRadius);
        const double maxDrag = 0.1 / SimulationUnits.KilometersPerUnit;
        double halfTimeSquared = 0.5 * duration * duration;
        double3 min = new double3(double.PositiveInfinity), max = new double3(double.NegativeInfinity);
        double3 frameVelocity = default;
        for (int i = 0; i < satellites.Count; i++)
        {
            var body = satellites[i];
            if (body == null || !body.isActiveAndEnabled || body.isReferenceOrbit ||
                runtime.IsPendingRemoval(body) || !(body.radius > 0) ||
                !math.all(math.isfinite(positionBuffer[i])) || !math.all(math.isfinite(velocityBuffer[i])))
                continue;
            double thrust = baseThrustBuffer[i].magnitude;
            if (i == burnTarget) thrust += body.EffectiveThrustNewtons / SimulationUnits.MetersPerUnit;
            double accel = gravity + thrust / Math.Max(1e-9, dryMassBuffer[i]);
            if (dragCoefficientBuffer[i] > 0 && dragAreaBuffer[i] > 0) accel += maxDrag;
            double reach = body.radius + ContactTolerance + halfTimeSquared * accel;
            // A common translation preserves every pair's separation and keeps convoy
            // bounds tight even when the group travels much farther than its spacing.
            if (sweptBounds.Count == 0) frameVelocity = velocityBuffer[i];
            double3 end = positionBuffer[i] + (velocityBuffer[i] - frameVelocity) * duration;
            min = math.min(min, positionBuffer[i]);
            max = math.max(max, positionBuffer[i]);
            sweptBounds.Add(new SweptBounds(i, math.min(positionBuffer[i], end) - reach,
                math.max(positionBuffer[i], end) + reach, reach));
        }
        // Sweep along the widest axis so a tightly spaced column doesn't degenerate
        // into comparing every pair when its x coordinates nearly coincide.
        double3 span = max - min;
        int axis = span.x >= span.y && span.x >= span.z ? 0 : span.y >= span.z ? 1 : 2;
        if (axis == 0) sweptBounds.Sort((a, b) => a.Min.x.CompareTo(b.Min.x));
        else if (axis == 1) sweptBounds.Sort((a, b) => a.Min.y.CompareTo(b.Min.y));
        else sweptBounds.Sort((a, b) => a.Min.z.CompareTo(b.Min.z));
        for (int i = 0; i < sweptBounds.Count; i++)
        {
            var a = sweptBounds[i];
            for (int j = i + 1; j < sweptBounds.Count && sweptBounds[j].Min[axis] <= a.Max[axis]; j++)
            {
                var b = sweptBounds[j];
                if (math.any(b.Min > a.Max) || math.any(b.Max < a.Min))
                    continue;
                // Swept boxes can overlap at different times, especially in a convoy.
                double3 r = positionBuffer[a.Index] - positionBuffer[b.Index];
                double3 v = velocityBuffer[a.Index] - velocityBuffer[b.Index];
                double speedSq = math.lengthsq(v);
                double t = speedSq > 0 ? math.clamp(-math.dot(r, v) / speedSq, 0, duration) : 0;
                double reach = a.Reach + b.Reach;
                if (math.lengthsq(r + t * v) <= reach * reach) return true;
            }
        }
        return false;
    }

    private static double3 Hermite(double3 p0, double3 v0, double3 p1, double3 v1,
        double duration, double t)
    {
        // Cubic Hermite interpolation matches positions and velocities at both endpoints.
        double t2 = t * t;
        double t3 = t2 * t;
        return (2 * t3 - 3 * t2 + 1) * p0 + (t3 - 2 * t2 + t) * duration * v0 +
            (-2 * t3 + 3 * t2) * p1 + (t3 - t2) * duration * v1;
    }

    private void IntegrateStepChunks(
        int n,
        ScheduledBurn burn,
        int nodeTargetIndex,
        Vector3 center,
        double stepStartTime,
        float stepDt)
    {
        double cursor = stepStartTime;
        double stepEnd = stepStartTime + stepDt;

        if (!burn.IsValid || nodeTargetIndex < 0 || nodeTargetIndex >= n)
        {
            IntegrateChunk(n, stepDt, default, -1, center);
            return;
        }

        double burnStart = Math.Clamp(burn.StartTime, stepStartTime, stepEnd);
        double burnEnd = Math.Clamp(burn.EndTime, stepStartTime, stepEnd);

        if (cursor < burnStart)
        {
            IntegrateChunk(n, (float)(burnStart - cursor), default, -1, center);
            cursor = burnStart;
        }

        if (burnEnd > cursor)
        {
            IntegrateChunk(n, (float)(burnEnd - cursor), burn, nodeTargetIndex, center);
            cursor = burnEnd;
        }

        if (stepEnd > cursor)
            IntegrateChunk(n, (float)(stepEnd - cursor), default, -1, center);
    }

    private void IntegrateChunk(int n, float chunkDt, ScheduledBurn burn, int nodeTargetIndex, Vector3 center)
    {
        double remaining = chunkDt;
        var manager = ctx?.ManeuverNodeManager;
        // The acceleration envelope includes full thrust in any direction. If the entire
        // burn window is clear, its direction updates don't need separate collision sweeps.
        const float burnStep = BodyRuntimeCoordinator.BaseSimulationStep;
        bool powered = burn.IsValid;
        bool checkContacts = !powered || chunkDt <= burnStep || MayContact(chunkDt, nodeTargetIndex);
        while (remaining > (powered ? 1e-6f : 0))
        {
            manager?.ValidateRendezvousFlight(integrationTime, satellites, positionBuffer, velocityBuffer);
            double slice = powered ? Math.Min(remaining, burnStep) : remaining;
            if (manager != null && manager.HasRendezvousPlan)
            {
                slice = Math.Min(slice, 1.0);
                double toArrival = manager.RendezvousArrivalTime - integrationTime;
                if (toArrival > 0)
                    slice = Math.Min(slice, toArrival);
            }
            // Test the exact float duration that native integration will receive.
            float dt = (float)slice;
            bool contact = checkContacts && MayContact(dt, nodeTargetIndex);
            while (contact && dt > BodyRuntimeCoordinator.BaseSimulationStep)
            {
                dt = Math.Max(BodyRuntimeCoordinator.BaseSimulationStep, dt * .5f);
                contact = MayContact(dt, nodeTargetIndex);
            }
            if (!(dt > 0))
                break;
            if (contact)
            {
                Array.Copy(positionBuffer, stepStartPositionBuffer, n);
                Array.Copy(velocityBuffer, stepStartVelocityBuffer, n);
            }
            // Cancellation during this batch must invalidate its cached command.
            var command = burn.IsValid && manager != null && manager.CurrentNode == burn.SourceNode ? burn : default;
            IntegrateSlice(n, dt, command, nodeTargetIndex, center);
            if (contact) CheckSatelliteCollisions(ctx?.BodyRuntimeCoordinator, dt);
            integrationTime += dt;
            remaining -= dt;
            manager?.ValidateRendezvousFlight(integrationTime, satellites, positionBuffer, velocityBuffer);
        }
    }

    private void IntegrateSlice(
        int n,
        float chunkDt,
        ScheduledBurn burn,
        int nodeTargetIndex,
        Vector3 center)
    {
        if (chunkDt <= 0f)
            return;

        Array.Copy(baseThrustBuffer, thrustBuffer, n);
        Array.Copy(baseNormalSignBuffer, normalSignBuffer, n);

        if (burn.IsValid && nodeTargetIndex >= 0 && satellites[nodeTargetIndex].HasUsableThrust &&
            !ctx.BodyRuntimeCoordinator.IsPendingRemoval(satellites[nodeTargetIndex]))
        {
            Vector3 burnPos = positionBuffer[nodeTargetIndex].ToVector3();
            Vector3 burnVel = velocityBuffer[nodeTargetIndex].ToVector3();

            if (burn.TryBuildCommand(
                    burnPos,
                    burnVel,
                    center,
                    ref nodeBurnVelocityCache,
                    ref nodeBurnAngularMomentumCache,
                    out Vector3 nodeBurnForce,
                    out sbyte nodeBurnNormalSign))
            {
                thrustBuffer[nodeTargetIndex] += nodeBurnForce;
                normalSignBuffer[nodeTargetIndex] = nodeBurnNormalSign;
                ctx?.ConstellationRegistry?.MarkDepartedIdeal(satellites[nodeTargetIndex]);
            }
        }

        var runtime = ctx?.BodyRuntimeCoordinator;
        bool held = runtime != null && runtime.HasHeldImpacts;
        for (int i = 0; i < n; i++)
        {
            if (held && runtime.IsImpactHeld(satellites[i]))
            {
                thrustBuffer[i] = Vector3.zero;
                normalSignBuffer[i] = 0;
            }
            isThrustingBuffer[i] = thrustBuffer[i].sqrMagnitude > 1e-12f ? (byte)1 : (byte)0;
        }

        const float dtMax = BodyRuntimeCoordinator.BaseSimulationStep;
        int substeps = Mathf.Max(1, Mathf.CeilToInt(chunkDt / dtMax));

        NativePhysics.BatchTwoBodyIntegrateMuExWithFuel(
            positionBuffer, velocityBuffer, massBuffer, thrustBuffer,
            dragCoefficientBuffer, dragAreaBuffer, normalSignBuffer,
            isThrustingBuffer, latchedParityBuffer,
            n, gravitationalParameter, chunkDt, substeps, deltaVBuffer,
            dryMassBuffer, fuelMassBuffer, specificImpulseBuffer, finiteFuelBuffer
        );

        // Native telemetry integrates only applied thrust acceleration (world units/s).
        // Keep the existing UI contract of km/s, with double precision across long runs.
        for (int i = 0; i < n; i++)
        {
            if (deltaVBuffer[i] == 0 && finiteFuelBuffer[i] == 0)
                continue;
            NBody body = satellites[i];
            if (held && runtime.IsImpactHeld(body))
                continue;
            if (body != null)
            {
                body.CommitFuelFromPhysics(fuelMassBuffer[i]);
                massBuffer[i] = body.TotalMassKilograms;
                if (!body.UnlimitedPropellant && body.FuelMassKilograms <= 0.0)
                    ctx?.ThrustController?.StopThrustForBody(body);
            }
            double deltaV = deltaVBuffer[i];
            if (body != null && deltaV > 0.0 && double.IsFinite(deltaV))
            {
                body.cumulativeDeltaVUsed += deltaV * (double)SimulationUnits.KilometersPerUnit;
                body.RecordThrustChange();
            }
        }
    }

    private void RebuildSatelliteCache()
    {
        satellites.Clear();
        satelliteAttitudes.Clear();

        for (int i = 0; i < bodyService.Bodies.Count; i++)
        {
            var b = bodyService.Bodies[i];
            if (b && !b.isCentralBody && !(ctx?.BodyRuntimeCoordinator != null && ctx.BodyRuntimeCoordinator.IsImpactHeld(b)))
            {
                satellites.Add(b);
                satelliteAttitudes.Add(b.GetComponent<AttitudeController>());
            }
        }

        EnsureBufferCapacity(satellites.Count);
    }

    private void UpdateGravitationalParameter()
    {
        double centralMass = CentralBody != null ? CentralBody.TotalMassKilograms : 5.972e24; // fallback Earth
        gravitationalParameter = PhysicsConstants.GDouble * centralMass;
    }
}
