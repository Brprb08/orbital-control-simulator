using System;
using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;

/// <summary>Owns batched integration, native buffers, and physics-to-render synchronization.</summary>
internal sealed class BodyPhysicsStepper : IDisposable
{
    private static readonly Unity.Profiling.ProfilerMarker BatchMarker = new("Orbit.FlightBatch");
    private static readonly Unity.Profiling.ProfilerMarker CoastMarker = new("Orbit.Integration");
    private static readonly Unity.Profiling.ProfilerMarker SyncMarker = new("Orbit.PublishState");
    private static readonly Unity.Profiling.ProfilerMarker MaintenanceMarker = new("Orbit.Maintenance");
    private readonly BodyService bodyService;
    private readonly SimContext ctx;
    private readonly List<NBody> satellites = new();
    private readonly List<AttitudeController> satelliteAttitudes = new();
    private double3[] positionBuffer;
    private double3[] velocityBuffer;
    private double3[] stepStartPositionBuffer;
    private double3[] stepStartVelocityBuffer;
    private readonly List<SweptBounds> sweptBounds = new();
    private double[] sweepKeys;
    private int[] sweepOrder;
    private readonly List<(int A, int B, double Fraction, double3 Position)> contacts = new();
    private double integrationTime;
    private bool refreshSpacing;
    private readonly List<int> onboardIndices = new();
    private readonly List<int> poweredIndices = new();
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
    private sbyte[] latchedParityBuffer; // −1/0/+1

    // Future ground tracks and station passes use the same rate as the UTC globe.
    internal const float EarthRotationRate = (float)(SimulationSky.GreenwichDegreesPerDay / 86400);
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
        if (!float.IsFinite(stepDt) || stepDt <= 0f) return;
        var bodies = bodyService.Bodies;
        for (int i = 0; i < bodies.Count; i++)
        {
            NBody body = bodies[i];
            if (body == null)
                continue;
            ReportNaNPosition(body);

        }

        // Radio boundaries can add batches. All spacecraft share the same burn
        // boundaries inside each batch, regardless of the current camera target.
        var center = CentralBody ? CentralBody.transform.position : Vector3.zero;
        for (int i = 0; i < satellites.Count; i++)
        {
            var attitude = satelliteAttitudes[i];
            if (attitude) attitude.Advance(stepDt, center);
        }

        bool clearCoast = false;
        int membership = bodyService.MembershipVersion;
        double remaining = stepDt;
        while (remaining > 0f)
        {
            if (satellites.Count == 0)
            {
                // Keep UTC moving in an empty sandbox, including after the final removal.
                if (ctx?.Sky != null) ctx.BodyRuntimeCoordinator.AdvanceSimulation((float)remaining);
                break;
            }
            bool transmit=ctx?.GroundControl==true && ctx.Uplinks.Active;
            float chunk=transmit ? ctx.Uplinks.Begin((float)remaining) : (float)remaining;
            if (membership != bodyService.MembershipVersion) clearCoast = false;
            StepAllBodiesBatch(chunk, remaining, remaining == stepDt, ref clearCoast);
            if (ctx?.Sky==null && CentralBody) RotateCentralBodyVisual(CentralBody,chunk);
            if (transmit)
            {
                ctx.Sky?.Refresh();
                ctx.Uplinks.Finish(chunk, moreSlices: chunk < remaining);
            }
            remaining -= chunk;
        }
        ctx?.Sky?.Refresh();
        if (refreshSpacing)
        {
            refreshSpacing=false;
            ctx.ConstellationRegistry?.Monitor?.Refresh();
        }
        // Planning is independent of radio availability and the transmission
        // substeps inside a physics tick.
        using (MaintenanceMarker.Auto()) ctx?.Maintenance.Tick(stepDt);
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
            if (buffer == null || buffer.Length < length)
                buffer = length > 0 ? new T[Mathf.NextPowerOfTwo(length)] : Array.Empty<T>();
        }

        ResizeBuffer(ref sweepKeys, n);
        ResizeBuffer(ref sweepOrder, n);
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
    }

    private void StepAllBodiesBatch(float stepDt, double remaining, bool firstBatch, ref bool clearCoast)
    {
        using var sample = BatchMarker.Auto();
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
        bool coasting = PrepareBodyBuffers(n);
        // Test the entire coast before suppressing distant drag. The same swept
        // bounds cover every radio slice until a command, force or new member
        // invalidates them. A possible approach still takes the full narrow path.
        if (!coasting) clearCoast = false;
        else if (firstBatch && stepDt < remaining)
            clearCoast = !MayReachEarth(remaining) && !MayContact(remaining);
        FilterDistantDrag(n, stepDt);
        integrationTime = simulationTime;
        using (CoastMarker.Auto())
        {
            if (clearCoast && ctx?.ManeuverNodeManager?.HasRendezvousPlan != true)
            {
                poweredIndices.Clear();
                IntegrateSlice(n, stepDt, center);
                integrationTime += stepDt;
            }
            else IntegrateChunk(n, stepDt, center);
        }

        foreach (int index in onboardIndices)
            FinishOnboard(index,simulationTime+stepDt);
        using (SyncMarker.Auto()) ApplyIntegratedBodyStates(n, runtime, stepDt >= remaining, firstBatch);

        ctx?.BodyRuntimeCoordinator?.AdvanceSimulation(stepDt);
        ctx?.BodyRuntimeCoordinator?.FlushPendingRemovals();
        // Impact objects remain registered as camera anchors, but leave the integrator.
        if (runtime != null && runtime.HasHeldImpacts && satellites.Exists(runtime.IsImpactHeld))
            RebuildSatelliteCache();
    }

    // Only skip native stage checks when the entire coast stays outside the
    // atmosphere. Before first entry gravity bounds the unpowered acceleration.
    private void FilterDistantDrag(int n, double duration)
    {
        var center = CentralBody != null ? CentralBody.state.position : double3.zero;
        const double cutoff = PhysicsConstants.EarthRadiusUnits + AtmosphericDragCutoffUnits;
        double gravityTravel = .5 * SurfaceGravity(cutoff) * duration * duration;
        for (int i = 0; i < n; i++)
        {
            if (dragCoefficientBuffer[i] <= 0 || satellites[i].Onboard.Count>0 ||
                baseThrustBuffer[i].sqrMagnitude > 0) continue;
            var offset = positionBuffer[i] - center;
            double r2 = math.lengthsq(offset);
            if (r2 <= cutoff * cutoff) continue;
            double reach = cutoff + gravityTravel + duration * math.length(velocityBuffer[i]);
            if (r2 > reach * reach) dragCoefficientBuffer[i] = 0;
        }
    }

    // Populate one aligned buffer entry per satellite before native integration.
    private bool PrepareBodyBuffers(int n)
    {
        bool coasting = true;
        onboardIndices.Clear();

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

            // Manual input is held across radio slices until the end of the tick.
            baseThrustBuffer[i] = b.state.force;

            if (b.NextCommand != null) onboardIndices.Add(i);

            if (baseThrustBuffer[i].sqrMagnitude > 1e-12f)
            {
                coasting = false;
                ctx?.ConstellationRegistry?.MarkDepartedIdeal(b);
            }

            latchedParityBuffer[i] = 0;

            // Drag inputs
            dragCoefficientBuffer[i] = b.EffectiveDrag;

            dragAreaBuffer[i] = (float)b.DragAreaSquareUnits;
        }
        return coasting && onboardIndices.Count == 0;
    }

    private void ApplyIntegratedBodyStates(int n, BodyRuntimeCoordinator runtime, bool endOfTick, bool firstBatch)
    {
        var earth = CentralBody;
        bool checkRemoval = runtime && earth;
        bool held = checkRemoval && runtime.HasHeldImpacts;
        for (int i = 0; i < n; i++)
        {
            var b = satellites[i];
            if (b == null || held && runtime.IsImpactHeld(b))
                continue;
            double3 previousPosition = b.state.position;
            b.state.position = positionBuffer[i];
            b.state.velocity = velocityBuffer[i];

            b.SyncAfterBatch(previousPosition, endOfTick, firstBatch);
            if (checkRemoval) runtime.CheckSatellitePosition(b, earth);
        }


    }

    private void CheckSweptContacts(BodyRuntimeCoordinator runtime, double stepDt, bool checkPairs, bool checkEarth)
    {
        if (runtime == null) return;
        var earth = CentralBody;
        sweptBounds.Clear();
        contacts.Clear();
        for (int i = 0; i < satellites.Count; i++)
        {
            NBody body = satellites[i];
            if (body == null || !body.isActiveAndEnabled || body.isReferenceOrbit ||
                runtime.IsPendingRemoval(body) ||
                !math.all(math.isfinite(stepStartPositionBuffer[i])) || !math.all(math.isfinite(positionBuffer[i])) ||
                !math.all(math.isfinite(stepStartVelocityBuffer[i])) || !math.all(math.isfinite(velocityBuffer[i]))) continue;
            double3 p0 = stepStartPositionBuffer[i];
            double3 p1 = positionBuffer[i];
            double3 c1 = p0 + stepStartVelocityBuffer[i] * (stepDt / 3);
            double3 c2 = p1 - velocityBuffer[i] * (stepDt / 3);
            if (checkEarth)
            {
                double3 center = earth.state.position;
                double padding = Math.Max(0, body.radius);
                double surface = earth.radius + padding;
                // Transform all Bezier controls into the same spherical contact space.
                var stretch = new double3(1, Wgs84.ContactScaleY(earth.radius, padding), 1);
                if (ContactOnCurve((p0 - center) * stretch, (c1 - center) * stretch,
                    (c2 - center) * stretch, (p1 - center) * stretch,
                    surface, 0, 1, out double entry))
                    contacts.Add((i, -1, entry, default));
            }
            if (!checkPairs || !(body.radius > 0)) continue;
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
        {
            var body = satellites[contact.A];
            if (contact.B >= 0)
                runtime.HandleSatelliteCollision(body, satellites[contact.B], contact.Position);
            else if (!runtime.IsPendingRemoval(body))
                runtime.HandleCollision(body, earth);
        }
    }

    private bool TrySweptContact(int a, int b, double duration, double radius,
        out double fraction, out double3 position)
    {
        bool hit = RelativeContact(stepStartPositionBuffer[a] - stepStartPositionBuffer[b],
            stepStartVelocityBuffer[a] - stepStartVelocityBuffer[b],
            positionBuffer[a] - positionBuffer[b], velocityBuffer[a] - velocityBuffer[b],
            duration, radius, out fraction);
        position = hit ? Hermite(stepStartPositionBuffer[a], stepStartVelocityBuffer[a], positionBuffer[a], velocityBuffer[a], duration, fraction) : default;
        return hit;
    }

    // Flight and the unpowered orbit preview use the same first-entry test.
    internal static bool RelativeContact(double3 r0, double3 v0, double3 r3, double3 v3,
        double duration, double radius, out double fraction)
    {
        double3 r1 = r0 + v0 * (duration / 3);
        double3 r2 = r3 - v3 * (duration / 3);
        return ContactOnCurve(r0, r1, r2, r3, radius, 0, 1, out fraction);
    }

    private static bool ContactOnCurve(double3 p0, double3 p1, double3 p2, double3 p3,
        double radius, double begin, double end, out double fraction)
    {
        fraction = 0;
        double3 min = math.min(math.min(p0, p1), math.min(p2, p3));
        double3 max = math.max(math.max(p0, p1), math.max(p2, p3));
        // The closest point of the control box can reject an entire arc,
        // including diagonal passes outside a large sphere.
        if (math.lengthsq(math.clamp(double3.zero, min, max)) > radius * radius)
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

    private double SurfaceGravity(double radius)
    {
        double r2 = radius * radius * Wgs84.AxisRatio * Wgs84.AxisRatio;
        return gravitationalParameter / r2 * (1 + 2 * (ctx?.J2Scale ?? 0) / r2);
    }

    private double AccelerationBound(int i, double gravity)
    {
        double thrust = baseThrustBuffer[i].magnitude;
        if (satellites[i].Onboard.Count>0)
            thrust += satellites[i].EffectiveThrustNewtons / SimulationUnits.MetersPerUnit;
        double accel = gravity + thrust / Math.Max(1e-9, dryMassBuffer[i]);
        if (dragCoefficientBuffer[i] > 0 && dragAreaBuffer[i] > 0)
            accel += 0.1 / SimulationUnits.KilometersPerUnit; // native drag cap
        return accel;
    }

    private bool MayReachEarth(double duration)
    {
        var earth = CentralBody;
        var runtime = ctx?.BodyRuntimeCoordinator;
        if (!earth || !(earth.radius > 0) || runtime == null) return false;
        double gravity = SurfaceGravity(earth.radius);
        double halfTimeSquared = .5 * duration * duration;
        for (int i = 0; i < satellites.Count; i++)
        {
            var body = satellites[i];
            if (!body || body.isReferenceOrbit || runtime.IsPendingRemoval(body)) continue;
            double3 r = positionBuffer[i] - earth.state.position;
            double distance = math.length(r);
            double surface = earth.radius + Math.Max(0, body.radius);
            if (distance <= surface) return true;
            // Project onto the starting radial axis. Tangential motion cannot
            // reduce that projection, even when both endpoints are above ground.
            double inward = Math.Max(0, -math.dot(r, velocityBuffer[i])) / distance;
            if (distance - surface <= inward * duration +
                halfTimeSquared * AccelerationBound(i, gravity) + ContactTolerance)
                return true;
        }
        return false;
    }

    // Each center stays within 1/2 a t² of its unaccelerated path.
    private bool MayContact(double duration)
    {
        var runtime = ctx?.BodyRuntimeCoordinator;
        if (runtime == null || satellites.Count < 2)
            return false;
        sweptBounds.Clear();
        double earthRadius = CentralBody != null ? CentralBody.radius : PhysicsConstants.EarthRadiusUnits;
        double gravity = SurfaceGravity(earthRadius);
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
            double accel = AccelerationBound(i, gravity);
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
        // Sort compact axis keys instead of repeatedly copying both 3D bounds.
        for (int i = 0; i < sweptBounds.Count; i++)
        {
            sweepKeys[i] = sweptBounds[i].Min[axis];
            sweepOrder[i] = i;
        }
        Array.Sort(sweepKeys, sweepOrder, 0, sweptBounds.Count);
        for (int i = 0; i < sweptBounds.Count; i++)
        {
            var a = sweptBounds[sweepOrder[i]];
            double end = a.Max[axis];
            for (int j = i + 1; j < sweptBounds.Count && sweepKeys[j] <= end; j++)
            {
                var b = sweptBounds[sweepOrder[j]];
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

    internal static double3 Hermite(double3 p0, double3 v0, double3 p1, double3 v1,
        double duration, double t)
    {
        // Cubic Hermite interpolation matches positions and velocities at both endpoints.
        double t2 = t * t;
        double t3 = t2 * t;
        return (2 * t3 - 3 * t2 + 1) * p0 + (t3 - 2 * t2 + t) * duration * v0 +
            (-2 * t3 + 3 * t2) * p1 + (t3 - t2) * duration * v1;
    }

    // Rounding a coast up to the next float can consume the start of a short burn.
    // Leave the remainder for the next slice, including back-to-back orders.
    private static float BoundedStep(double seconds)
    {
        float dt = (float)seconds;
        return dt > seconds && dt > float.Epsilon ? math.asfloat(math.asint(dt) - 1) : dt;
    }

    private void FinishOnboard(int index,double time)
    {
        var body=satellites[index];
        var node=body.NextCommand;
        if (node==null || time<node.burnTime) return;
        // A dry engine cannot resume while there are onboard orders. Retire only
        // the due command, leaving later commands at their original ignition times.
        if (!body.HasUsableThrust)
            node.earlyCutoff = Math.Min(time, node.earlyCutoff ?? node.burnTime);
        else if (time<ManeuverBurnMath.GetBurnEndTime(node)) return;
        refreshSpacing |= TransferProgress.RecordArrival(ctx,node,time,index,satellites,positionBuffer,velocityBuffer);
        body.CompleteCommand(node);
    }

    // One shared slice ends at the next event on any spacecraft. No individual
    // satellite advances the simulation clock or bypasses the swept collision check.
    private double LimitForCommands(double slice)
    {
        poweredIndices.Clear();
        foreach (int index in onboardIndices)
        {
            var body=satellites[index];
            FinishOnboard(index,integrationTime);
            var node=body.NextCommand;
            if (node==null || ctx.BodyRuntimeCoordinator.IsPendingRemoval(body)) continue;
            var attitude=satelliteAttitudes[index];
            ScheduledBurn.UpdateAttitude(attitude,node,integrationTime);
            double lead=node.burnTime-integrationTime;
            if (lead>0)
            {
                slice=Math.Min(slice,lead);
                continue;
            }
            slice=Math.Min(slice,ManeuverBurnMath.GetBurnEndTime(node)-integrationTime);
            body.isThrusting=body.HasUsableThrust;
            if (body.isThrusting) poweredIndices.Add(index);
        }
        return slice;
    }

    private void IntegrateChunk(int n, double chunkDt, Vector3 center)
    {
        double remaining = chunkDt;
        var manager = ctx?.ManeuverNodeManager;
        const float burnStep = BodyRuntimeCoordinator.BaseSimulationStep;
        bool canSeparate = n > 1 && onboardIndices.Count > 0 && manager?.HasRendezvousPlan != true &&
            ctx?.BodyRuntimeCoordinator?.HasHeldImpacts == false;
        // Tiny burn tails still deliver impulse. Discarding them makes the
        // result depend on how warp splits a command across ticks.
        while (remaining > 0)
        {
            manager?.ValidateRendezvousFlight(integrationTime, satellites, positionBuffer, velocityBuffer);
            double slice = LimitForCommands(remaining);
            if (poweredIndices.Count > 0 && slice > burnStep)
            {
                if (canSeparate && slice >= 2 * burnStep)
                {
                    canSeparate = CanSeparateBurns(n, slice);
                    if (canSeparate)
                    {
                        IntegrateFleetWindow(n, slice, center);
                        integrationTime += slice;
                        remaining -= slice;
                        continue;
                    }
                }
                slice = burnStep;
            }
            if (manager != null && manager.HasRendezvousPlan)
            {
                slice = Math.Min(slice, 1.0);
                double toArrival = manager.RendezvousArrivalTime - integrationTime;
                if (toArrival > 0)
                    slice = Math.Min(slice, toArrival);
            }
            // Test the exact float duration that native integration will receive.
            float dt = BoundedStep(slice);
            bool contact = MayContact(dt);
            while (contact && dt > BodyRuntimeCoordinator.BaseSimulationStep)
            {
                dt = Math.Max(BodyRuntimeCoordinator.BaseSimulationStep, dt * .5f);
                contact = MayContact(dt);
            }
            // Limit interpolation near the surface without forcing every orbit
            // to run at the close-contact cadence. Always sweep the last slice.
            bool earthContact = MayReachEarth(dt);
            while (earthContact && dt > .25f)
            {
                dt *= .5f;
                earthContact = MayReachEarth(dt);
            }
            if (!(dt > 0))
                break;
            if (contact || earthContact)
            {
                Array.Copy(positionBuffer, stepStartPositionBuffer, n);
                Array.Copy(velocityBuffer, stepStartVelocityBuffer, n);
            }
            IntegrateSlice(n, dt, center);
            if (contact || earthContact)
                CheckSweptContacts(ctx?.BodyRuntimeCoordinator, dt, contact, earthContact);
            integrationTime += dt;
            remaining -= dt;
            manager?.ValidateRendezvousFlight(integrationTime, satellites, positionBuffer, velocityBuffer);
        }
    }

    private bool CanSeparateBurns(int n, double duration)
    {
        for (int i = 0; i < n; i++)
            if (baseThrustBuffer[i].sqrMagnitude > 0 || ctx.BodyRuntimeCoordinator.IsPendingRemoval(satellites[i]))
                return false;
        return !MayReachEarth(duration) && !MayContact(duration);
    }

    // Dense, reusable native inputs for just the firing spacecraft. The full fleet
    // remains in registration order for collision detection and command ownership.
    private sealed class BurnBatch
    {
        internal readonly ScheduledBurn[] commands;
        internal readonly double3[] position, velocity;
        internal readonly double[] mass, fuel, dry, isp, deltaV, delivered;
        internal readonly float[] drag, area;
        internal readonly byte[] finite, firing;
        internal readonly sbyte[] sign, parity;
        internal readonly Vector3[] force;

        internal BurnBatch(int size)
        {
            commands = new ScheduledBurn[size];
            position = new double3[size];
            velocity = new double3[size];
            mass = new double[size];
            fuel = new double[size];
            dry = new double[size];
            isp = new double[size];
            deltaV = new double[size];
            delivered = new double[size];
            drag = new float[size];
            area = new float[size];
            finite = new byte[size];
            firing = new byte[size];
            sign = new sbyte[size];
            parity = new sbyte[size];
            force = new Vector3[size];
        }
    }

    private BurnBatch firingBatch;

    private void IntegrateFleetWindow(int n, double duration, Vector3 center)
    {
        int count = poweredIndices.Count;
        if (firingBatch == null || firingBatch.position.Length < count)
            firingBatch = new BurnBatch(Mathf.NextPowerOfTwo(count));
        var batch = firingBatch;
        double j2 = ctx.J2Scale;
        // poweredIndices is in registration order. Non-firing bodies use the same
        // adaptive gravity and drag solver over the uninterrupted coast.
        for (int i = 0, k = 0; i < n; i++)
        {
            if (k == count || poweredIndices[k] != i)
            {
                NativePhysics.CoastEarth(ref positionBuffer[i], ref velocityBuffer[i], gravitationalParameter,
                    duration, massBuffer[i], dragCoefficientBuffer[i], dragAreaBuffer[i], j2);
                continue;
            }
            var body = satellites[i];
            batch.commands[k] = new ScheduledBurn(body.NextCommand, body.EffectiveThrustNewtons);
            batch.position[k] = positionBuffer[i];
            batch.velocity[k] = velocityBuffer[i];
            batch.mass[k] = massBuffer[i];
            batch.dry[k] = dryMassBuffer[i];
            batch.fuel[k] = fuelMassBuffer[i];
            batch.isp[k] = specificImpulseBuffer[i];
            batch.finite[k] = finiteFuelBuffer[i];
            batch.drag[k] = dragCoefficientBuffer[i];
            batch.area[k] = dragAreaBuffer[i];
            batch.parity[k] = latchedParityBuffer[i];
            batch.delivered[k] = 0;
            k++;
        }

        // The current native solver follows the orbital axes at every RK stage.
        // Amortize managed calls only in a cleared window, retaining exact event
        // boundaries and the original cadence for older steering implementations.
        const float baseStep = BodyRuntimeCoordinator.BaseSimulationStep;
        float commandStep = NativePhysics.SupportsOrbitalSteering ? .25f : baseStep;
        double gravity = SurfaceGravity(CentralBody ? CentralBody.radius : PhysicsConstants.EarthRadiusUnits);
        double remaining = duration;
        while (remaining > 0)
        {
            float dt = BoundedStep(Math.Min(remaining, commandStep));
            for (int k = 0; k < count; k++)
            {
                int i = poweredIndices[k];
                var body = satellites[i];
                batch.commands[k].TryBuildCommand(batch.position[k].ToVector3(), batch.velocity[k].ToVector3(),
                    center, ref body.CommandVelocity, ref body.CommandNormal,
                    out batch.force[k], out batch.sign[k]);
                batch.firing[k] = batch.force[k].sqrMagnitude > 1e-12f ? (byte)1 : (byte)0;

                // A normal command uses the supplied vector to choose the side
                // of the plane. Refresh rapidly if thrust could turn that plane
                // appreciably, or the transverse velocity is nearly zero.
                if (dt > baseStep && Math.Abs((int)batch.sign[k]) == 1)
                {
                    var r = batch.position[k];
                    double speedMargin = 8 * dt * AccelerationBound(i, gravity);
                    if (math.lengthsq(math.cross(r, batch.velocity[k])) <= math.lengthsq(r) * speedMargin * speedMargin)
                        dt = baseStep;
                }
            }
            NativePhysics.BatchTwoBodyIntegrateMuExWithFuel(
                batch.position, batch.velocity, batch.mass, batch.force, batch.drag, batch.area,
                batch.sign, batch.firing, batch.parity, count, gravitationalParameter, dt, 1,
                batch.deltaV, batch.dry, batch.fuel, batch.isp, batch.finite, j2);
            for (int k = 0; k < count; k++)
            {
                batch.delivered[k] += batch.deltaV[k];
                batch.mass[k] = batch.dry[k] + batch.fuel[k];
            }
            remaining -= dt;
        }

        for (int k = 0; k < count; k++)
        {
            int i = poweredIndices[k];
            stepStartPositionBuffer[i] = positionBuffer[i];
            stepStartVelocityBuffer[i] = velocityBuffer[i];
            positionBuffer[i] = batch.position[k];
            velocityBuffer[i] = batch.velocity[k];
            latchedParityBuffer[i] = batch.parity[k];
            fuelMassBuffer[i] = batch.fuel[k];
            var body = satellites[i];
            if (batch.delivered[k] > 0) ctx.ConstellationRegistry?.MarkDepartedIdeal(body);
            CommitImpulse(i, body, batch.commands[k].SourceNode, batch.delivered[k], duration);
            batch.commands[k] = default;
        }
        // A waiting satellite may have entered its pointing lead during another burn.
        foreach (int i in onboardIndices)
        {
            var node = satellites[i].NextCommand;
            if (node != null && node.burnTime > integrationTime)
                ScheduledBurn.UpdateAttitude(satelliteAttitudes[i], node, integrationTime + duration);
        }
    }

    private void IntegrateSlice(int n, float chunkDt, Vector3 center)
    {
        if (chunkDt <= 0f)
            return;

        Array.Copy(baseThrustBuffer, thrustBuffer, n);
        // Manual force already follows the nozzle, even mid-slew. Only a scheduled
        // command below may ask the solver to steer along an orbital axis.
        Array.Clear(normalSignBuffer, 0, n);

        foreach (int index in poweredIndices)
        {
            var body=satellites[index];
            var command=new ScheduledBurn(body.NextCommand,body.EffectiveThrustNewtons);
            if (command.TryBuildCommand(positionBuffer[index].ToVector3(),velocityBuffer[index].ToVector3(),
                center,ref body.CommandVelocity,ref body.CommandNormal,out var force,out var sign))
            {
                thrustBuffer[index]=force;
                normalSignBuffer[index]=sign;
                ctx.ConstellationRegistry?.MarkDepartedIdeal(body);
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
            if (isThrustingBuffer[i] != 0)
            {
                stepStartPositionBuffer[i] = positionBuffer[i];
                stepStartVelocityBuffer[i] = velocityBuffer[i];
            }
        }

        // The adaptive solver respects this slice's endpoints. Older plugins
        // still need the original fixed subdivision count.
        const float dtMax = BodyRuntimeCoordinator.BaseSimulationStep;
        int substeps = Mathf.Max(1, Mathf.CeilToInt(chunkDt / dtMax));

        NativePhysics.BatchTwoBodyIntegrateMuExWithFuel(
            positionBuffer, velocityBuffer, massBuffer, thrustBuffer,
            dragCoefficientBuffer, dragAreaBuffer, normalSignBuffer,
            isThrustingBuffer, latchedParityBuffer,
            n, gravitationalParameter, chunkDt, substeps, deltaVBuffer,
            dryMassBuffer, fuelMassBuffer, specificImpulseBuffer, finiteFuelBuffer, ctx?.J2Scale ?? 0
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
                CommitImpulse(i, body, body.NextCommand, deltaVBuffer[i], chunkDt);
        }
    }

    private void CommitImpulse(int i, NBody body, ManeuverNode source, double deltaV, double duration)
    {
        // The native solver can consume the last fuel and coast through the rest
        // of this window. Recover the cutoff from the pre-step fuel and flow.
        if (source != null && integrationTime >= source.burnTime && !body.UnlimitedPropellant &&
            fuelMassBuffer[i] == 0 && body.HasUsableThrust)
        {
            double poweredSeconds = body.FuelMassKilograms / body.FuelFlowKilogramsPerSecond;
            source.earlyCutoff = integrationTime + Math.Min(duration, poweredSeconds);
        }
        body.CommitFuelFromPhysics(fuelMassBuffer[i]);
        massBuffer[i] = body.TotalMassKilograms;
        if (body.isThrusting && !body.UnlimitedPropellant && body.FuelMassKilograms <= 0.0)
            body.StopThrust();
        if (!(deltaV > 0.0) || !double.IsFinite(deltaV)) return;
        body.RecordImpulse(deltaV * SimulationUnits.MetersPerUnit, stepStartPositionBuffer[i], stepStartVelocityBuffer[i]);
        if (source != null)
        {
            if (source.batch != null && source.deliveredMps == 0)
                ctx.Uplinks.Journal.Start(source.batch, body.ScenarioId);
            source.deliveredMps += deltaV * SimulationUnits.MetersPerUnit;
        }
        body.cumulativeDeltaVUsed += deltaV * SimulationUnits.KilometersPerUnit;
        body.RecordThrustChange();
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
