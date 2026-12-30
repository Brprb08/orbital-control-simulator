using System;
using System.Collections.Generic;
using System.Threading;
using Unity.Mathematics;
using UnityEngine;

public readonly struct TrajectoryMatchedPredictionWorkItem
{
    public double3 StartPosition { get; }
    public double3 StartVelocity { get; }
    public double Mass { get; }
    public float DragCoefficient { get; }
    public float CrossSectionArea { get; }
    public double Mu { get; }
    public double J2Scale { get; }
    public int Steps { get; }
    public float DeltaTime { get; }
    public int MaxOutputPoints { get; }
    internal readonly BurnAxis Pointing;

    internal TrajectoryMatchedPredictionWorkItem(TrajectoryMatchedPredictionWorkItem source, BurnAxis pointing)
    {
        this = source;
        Pointing = pointing;
    }

    public TrajectoryMatchedPredictionWorkItem(
        double3 startPosition,
        double3 startVelocity,
        double mass,
        float dragCoefficient,
        float crossSectionArea,
        double mu,
        int steps,
        float deltaTime,
        int maxOutputPoints, double j2Scale = 0)
    {
        Pointing = default;
        StartPosition = startPosition;
        StartVelocity = startVelocity;
        Mass = mass;
        DragCoefficient = dragCoefficient;
        CrossSectionArea = crossSectionArea;
        Mu = mu;
        J2Scale = j2Scale;
        Steps = Mathf.Max(1, steps);
        DeltaTime = Mathf.Max(1e-5f, deltaTime);
        MaxOutputPoints = Mathf.Max(2, maxOutputPoints);
    }
}

public readonly struct TrajectoryMatchedPredictionResult
{
    public Vector3[] Points { get; }
    // Optional nonuniform geometry. Never index these samples by the timed stride.
    public Vector3[] DisplayPoints { get; }
    public float SampleDeltaTime { get; }

    public TrajectoryMatchedPredictionResult(Vector3[] points, float sampleDeltaTime, Vector3[] displayPoints = null)
    {
        Points = points ?? Array.Empty<Vector3>();
        DisplayPoints = displayPoints;
        SampleDeltaTime = Mathf.Max(0f, sampleDeltaTime);
    }
}

public static partial class TrajectoryMatchedPredictor
{
    public const double MaxEncounterHorizonSeconds = 172800;

    // Immutable main-thread snapshot; the worker never reads a ManeuverNode or NBody.
    public readonly struct EncounterBurn
    {
        public readonly bool Enabled, FiniteFuel;
        public readonly double Start, Duration, DryMass, FuelMass, Isp;
        public readonly float Thrust;
        public readonly BurnType Type;
        public readonly bool UsesVectorDirection;
        public readonly double3 VectorDirectionWorld;
        public double End => Start + Duration;
        public EncounterBurn(double start, double duration, BurnType type, float thrust,
            double dryMass, double fuelMass, double isp, bool finiteFuel)
        {
            Enabled = true; Start = start; Duration = duration; Type = type; Thrust = thrust;
            DryMass = dryMass; FuelMass = fuelMass; Isp = isp; FiniteFuel = finiteFuel;
            UsesVectorDirection = false; VectorDirectionWorld = double3.zero;
        }
        public EncounterBurn(double start, double duration, double3 vectorDirectionWorld, float thrust,
            double dryMass, double fuelMass, double isp, bool finiteFuel)
        {
            Enabled = true; Start = start; Duration = duration; Type = BurnType.Prograde; Thrust = thrust;
            DryMass = dryMass; FuelMass = fuelMass; Isp = isp; FiniteFuel = finiteFuel;
            UsesVectorDirection = true; VectorDirectionWorld = math.normalizesafe(vectorDirectionWorld, new double3(1, 0, 0));
        }
    }

    // Owned by a single propagation. Copy the entire steering state when
    // bisecting closest approach inside a turn, just like mass and fuel.
    private struct EncounterSteering
    {
        private BurnAxis axis;
        private double lastCutoff;
        private bool active;
        private Vector3 vCache, hCache;

        internal EncounterSteering(BurnAxis pointing)
        {
            this = default;
            axis = pointing;
            vCache = Vector3.right;
            hCache = Vector3.up;
        }

        private static double3 Target(EncounterBurn burn, double3 r, double3 v) =>
            BurnAxis.Target(burn.Type, burn.UsesVectorDirection, burn.VectorDirectionWorld, r, v);

        internal double StepLimit(EncounterBurn burn, double3 r, double3 v, double mu, double mass)
        {
            if (!active)
            {
                if (axis.Turning) axis.Prepare(Target(burn, r, v), burn.Start - lastCutoff);
                active = true;
            }
            axis.CheckTracking(burn.Type, burn.UsesVectorDirection, r, v, mu, burn.Thrust, mass);
            return axis.StepLimit;
        }

        internal void Command(EncounterBurn burn, double3 r, double3 v, float dt, out Vector3 thrust, out sbyte sign) =>
            axis.TryCommand(burn.Type, burn.UsesVectorDirection, burn.VectorDirectionWorld.ToVector3(),
                r, v, default, burn.Thrust, dt, ref vCache, ref hCache, out thrust, out sign);

        internal void Finish(EncounterBurn burn, double3 r, double3 v)
        {
            if (active) axis.StartFrom(axis.Direction(Target(burn, r, v)));
            lastCutoff = burn.End;
            active = false;
        }
    }

    public readonly struct EncounterSample
    {
        public readonly double Time;
        public readonly double3 A, B, VA, VB;
        public EncounterSample(double time, double3 a, double3 b, double3 va, double3 vb)
        { Time = time; A = a; B = b; VA = va; VB = vb; }
        public Encounter AsEncounter => new Encounter(Time, A, B, VA, VB);
    }

    public readonly struct PropagatedPairState
    {
        public readonly double Time;
        public readonly double3 A, B, VA, VB;

        public PropagatedPairState(
            double time,
            double3 a,
            double3 b,
            double3 va,
            double3 vb)
        {
            Time = time;
            A = a;
            B = b;
            VA = va;
            VB = vb;
        }
    }

    public static bool TryPropagatePairToTime(
    TrajectoryMatchedPredictionWorkItem a,
    TrajectoryMatchedPredictionWorkItem b,
    double targetSeconds,
    CancellationToken cancellation,
    out PropagatedPairState state,
    EncounterBurn[] sequence = null,
    float maxCoastStepDt = MaxNativeStepDt)
    {
        state = default;

        if (!double.IsFinite(targetSeconds) ||
            targetSeconds <= 0 ||
            targetSeconds > MaxEncounterHorizonSeconds ||
            !ValidEncounterBody(a) ||
            !ValidEncounterBody(b) ||
            a.Mu != b.Mu || a.J2Scale != b.J2Scale)
            return false;

        // Older plugins need a bounded fixed step for search and validation.
        float coastStepDt = math.clamp(
            maxCoastStepDt,
            MaxNativeStepDt,
            2.0f);

        EncounterBurn burn = default;
        int burnIndex = 0;

        if (sequence != null && sequence.Length > 0)
        {
            burn = sequence[0];

            if (!ValidSequence(sequence)) return false;
        }

        double3[] p = { a.StartPosition, b.StartPosition };
        double3[] v = { a.StartVelocity, b.StartVelocity };
        double[] masses = { a.Mass, b.Mass };
        float[] cd = { a.DragCoefficient, b.DragCoefficient };
        float[] areas = { a.CrossSectionArea, b.CrossSectionArea };
        var thrust = new Vector3[2];
        var signs = new sbyte[2];
        var burning = new byte[2];
        var parity = new sbyte[2];

        double[] dry = { burn.Enabled ? burn.DryMass : a.Mass, b.Mass };
        double[] fuel = { burn.Enabled ? burn.FuelMass : 0, 0 };
        double[] isp = { burn.Enabled ? burn.Isp : 1, 1 };
        byte[] finite = { (byte)(burn.Enabled && burn.FiniteFuel ? 1 : 0), 0 };

        var deltaV = new double[2];

        var steering = new EncounterSteering(a.Pointing);

        bool ValidState()
        {
            for (int i = 0; i < 2; i++)
            {
                if (!math.all(math.isfinite(p[i])) ||
                    !math.all(math.isfinite(v[i])) ||
                    Wgs84.Inside(p[i]))
                    return false;
            }

            return true;
        }

        if (!ValidState())
            return false;

        double time = 0;

        while (time < targetSeconds)
        {
            cancellation.ThrowIfCancellationRequested();

            // Jump directly to the next burn boundary or final time.
            double step = Math.Min(30, targetSeconds - time);

            if (burn.Enabled)
            {
                if (time < burn.Start)
                    step = Math.Min(step, burn.Start - time);
                else if (time < burn.End)
                    step = Math.Min(step, burn.End - time);
            }

            if (step <= 1e-10)
            {
                if (sequence != null &&
                    burnIndex + 1 < sequence.Length &&
                    time >= burn.End - 1e-9)
                {
                    steering.Finish(burn, p[0], v[0]);
                    burn = sequence[++burnIndex];
                    continue;
                }

                step = Math.Min(
                    1e-4,
                    targetSeconds - time);

                if (step <= 0)
                    break;
            }

            bool insideBurn =
                burn.Enabled &&
                time >= burn.Start - 1e-9 &&
                time < burn.End - 1e-9;

            if (insideBurn)
            {
                // A vector burn has a fixed world-space command. Batch its
                // native substeps instead of marshaling the same command 50
                // times per simulated second. Orbital directions still refresh
                // every 0.02 s. Adaptive steps cannot cross command boundaries.
                double remaining = step;

                while (remaining > 1e-10)
                {
                    cancellation.ThrowIfCancellationRequested();

                    double limit = Math.Min(burn.UsesVectorDirection ? .5f : MaxNativeStepDt, remaining);
                    float dt = (float)Math.Min(limit, steering.StepLimit(burn, p[0], v[0], a.Mu, masses[0]));
                    steering.Command(burn, p[0], v[0], dt, out thrust[0], out signs[0]);

                    burning[0] =
                        thrust[0].sqrMagnitude > 0
                            ? (byte)1
                            : (byte)0;

                    NativePhysics.BatchTwoBodyIntegrateMuExWithFuel(
                        p,
                        v,
                        masses,
                        thrust,
                        cd,
                        areas,
                        signs,
                        burning,
                        parity,
                        2,
                        a.Mu,
                        dt,
                        Math.Max(1, (int)Math.Ceiling(dt / MaxNativeStepDt)),
                        deltaV,
                        dry,
                        fuel,
                        isp,
                        finite, a.J2Scale);

                    masses[0] =
                        dry[0] + fuel[0];

                    remaining -= dt;
                }
            }
            else
            {
                // Legacy plugins use the requested subdivision count. The adaptive
                // solver chooses its own steps inside the same encounter interval.
                thrust[0] = Vector3.zero;
                signs[0] = 0;
                burning[0] = 0;

                int substeps = Math.Max(
                    1,
                    (int)Math.Ceiling(
                        step / coastStepDt));

                NativePhysics.BatchTwoBodyIntegrateMuExWithFuel(
                    p,
                    v,
                    masses,
                    thrust,
                    cd,
                    areas,
                    signs,
                    burning,
                    parity,
                    2,
                    a.Mu,
                    (float)step,
                    substeps, null, null, null, null, null, a.J2Scale);
            }

            time += step;

            if (!ValidState())
                return false;

            if (sequence != null &&
                burnIndex + 1 < sequence.Length &&
                time >= burn.End - 1e-9)
            {
                steering.Finish(burn, p[0], v[0]);
                burn = sequence[++burnIndex];
            }
        }

        state = new PropagatedPairState(
            targetSeconds,
            p[0],
            p[1],
            v[0],
            v[1]);

        return true;
    }

    internal enum ApproachKind { Closest, Next, Boundary }

    /// <summary>A fixed-epoch timeline. Querying remaining passes needs no propagation.</summary>
    public sealed class EncounterTimeline
    {
        private readonly EncounterSample[] samples;
        private readonly Encounter[] minima;
        public string Error { get; }
        public string Notice { get; }
        internal EncounterEnd End { get; }
        internal readonly EncounterBurn[] ControlledBurns, TargetBurns;
        public double Horizon => samples == null || samples.Length == 0 ? 0 : samples[samples.Length - 1].Time;
        public bool IsValid => Error == null && samples != null && samples.Length > 1;

        public EncounterTimeline(string error) { Error = error; }
        internal EncounterTimeline(List<EncounterSample> samples, List<Encounter> minima, string notice,
            EncounterBurn[] controlled = null, EncounterBurn[] target = null, EncounterEnd end = EncounterEnd.Horizon)
        {
            this.samples = samples.ToArray();
            this.minima = minima.ToArray();
            Notice = notice;
            ControlledBurns = controlled;
            TargetBurns = target;
            End = end;
        }

        public bool TrySample(double seconds, out EncounterSample sample)
        {
            sample = default;
            if (!IsValid || !double.IsFinite(seconds) || seconds < 0 || seconds > Horizon) return false;
            int lo = 0, hi = samples.Length - 1;
            while (hi - lo > 1)
            {
                int mid = (lo + hi) / 2;
                if (samples[mid].Time <= seconds) lo = mid; else hi = mid;
            }
            var a = samples[lo]; var b = samples[hi];
            sample = Between(a, b, seconds);
            return true;
        }

        internal static EncounterSample Between(EncounterSample a, EncounterSample b, double seconds)
        {
            double dt = b.Time - a.Time, t = (seconds - a.Time) / dt;
            Interpolate(a.A, a.VA, b.A, b.VA, dt, t, out var pA, out var vA);
            Interpolate(a.B, a.VB, b.B, b.VB, dt, t, out var pB, out var vB);
            return new EncounterSample(seconds, pA, pB, vA, vB);
        }

        private static void Interpolate(double3 p0, double3 v0, double3 p1, double3 v1,
            double dt, double t, out double3 p, out double3 v)
        {
            double t2 = t * t, t3 = t2 * t;
            p = (2 * t3 - 3 * t2 + 1) * p0 + (t3 - 2 * t2 + t) * dt * v0 + (-2 * t3 + 3 * t2) * p1 + (t3 - t2) * dt * v1;
            v = ((6 * t2 - 6 * t) * p0 + (3 * t2 - 4 * t + 1) * dt * v0 + (-6 * t2 + 6 * t) * p1 + (3 * t2 - 2 * t) * dt * v1) / dt;
        }

        public bool TryGetClosest(double seconds, out Encounter best, double tieToleranceMeters = 0.1)
        {
            best = default;
            if (!TrySample(seconds, out var current)) return false;
            best = current.AsEncounter;
            // Prefer the earlier pass for effectively equal distances, avoiding numerical hopping.
            foreach (var candidate in minima)
                if (candidate.Seconds >= seconds && candidate.DistanceMeters < best.DistanceMeters - tieToleranceMeters)
                    best = candidate;
            var end = samples[samples.Length - 1].AsEncounter;
            if (end.DistanceMeters < best.DistanceMeters - tieToleranceMeters) best = end;
            return true;
        }

        // The shortest range can be the current separation, the burn cutoff
        // or the last sample of a still-closing pair. None is a proven pass.
        // Keep the endpoint for callers that need a forecast when no turn exists.
        internal bool TryGetApproach(double after, out Encounter result, out ApproachKind kind)
        {
            kind = ApproachKind.Closest;
            if (!TryGetClosest(after, out result)) return false;
            const double margin = .01;
            if (result.Seconds > after + margin && result.Seconds < Horizon - margin) return true;
            foreach (var pass in minima)
            {
                if (pass.Seconds <= after + margin || pass.Seconds >= Horizon - margin) continue;
                result = pass;
                kind = ApproachKind.Next;
                return true;
            }
            kind = ApproachKind.Boundary;
            return true;
        }

        // Check every interpolated segment, including segments whose endpoint
        // range rates do not bracket a minimum. Ambiguous grazing paths fail closed.
        public bool MaintainsClearance(double meters)
        {
            if (!IsValid || !(meters >= 0)) return false;
            double radius = meters / SimulationUnits.MetersPerUnit;
            for (int i = 1; i < samples.Length; i++)
            {
                var a = samples[i - 1]; var b = samples[i];
                double dt = b.Time - a.Time;
                double3 p0 = a.A - a.B, p3 = b.A - b.B;
                if (!ClearSegment(p0, p0 + (a.VA - a.VB) * (dt / 3),
                    p3 - (b.VA - b.VB) * (dt / 3), p3, radius, 0)) return false;
            }
            return true;
        }

        internal static bool ClearSegment(double3 p0, double3 p1, double3 p2, double3 p3,
            double radius, int depth)
        {
            double3 min = math.min(math.min(p0, p1), math.min(p2, p3));
            double3 max = math.max(math.max(p0, p1), math.max(p2, p3));
            if (!math.all(math.isfinite(min)) || !math.all(math.isfinite(max))) return false;
            if (math.lengthsq(math.max(min, math.min(max, double3.zero))) > radius * radius) return true;
            if (math.lengthsq(p0) < radius * radius || math.lengthsq(p3) < radius * radius) return false;
            double error = Math.Max(math.distance(p1, math.lerp(p0, p3, 1.0 / 3)),
                math.distance(p2, math.lerp(p0, p3, 2.0 / 3)));
            double3 travel = p3 - p0;
            double travelSq = math.lengthsq(travel);
            double t = travelSq > 0 ? math.clamp(-math.dot(p0, travel) / travelSq, 0, 1) : 0;
            if (math.length(p0 + t * travel) > radius + error) return true;
            if (error <= 1e-8 || depth >= 32) return false;
            double3 a = (p0 + p1) / 2, b = (p1 + p2) / 2, c = (p2 + p3) / 2;
            double3 d = (a + b) / 2, e = (b + c) / 2, middle = (d + e) / 2;
            return ClearSegment(p0, a, d, middle, radius, depth + 1) &&
                ClearSegment(middle, e, c, p3, radius, depth + 1);
        }
    }

    public readonly struct Encounter
    {
        public readonly double Seconds, DistanceMeters, RelativeSpeedMetersPerSecond;
        public readonly double3 ControlledPosition, TargetPosition;

        public Encounter(double seconds, double3 a, double3 b, double3 va, double3 vb)
        {
            Seconds = seconds;
            ControlledPosition = a;
            TargetPosition = b;
            DistanceMeters = math.distance(a, b) * SimulationUnits.MetersPerUnit;
            RelativeSpeedMetersPerSecond = math.distance(va, vb) * SimulationUnits.MetersPerUnit;
        }
    }

    /// <summary>
    /// Paired coast prediction from one epoch. Operates only on copied values, never live bodies.
    /// Scans a bounded window and refines approaching-to-separating transitions using the
    /// same native integrator. Endpoint minima are retained rather than inventing an encounter.
    /// </summary>
    public static EncounterTimeline PredictEncounterTimeline(TrajectoryMatchedPredictionWorkItem a,
        TrajectoryMatchedPredictionWorkItem b, double horizonSeconds, CancellationToken cancellation,
        EncounterBurn burn = default, bool extendForBurnOrbit = false, EncounterBurn[] sequence = null)
        => BuildTimeline(a, b, horizonSeconds, cancellation, burn, extendForBurnOrbit, sequence, MaxNativeStepDt);

    // Search-only rejection pass. Never return a coarse trajectory to the UI or flight controller.
    internal static bool CrossesClearance(TrajectoryMatchedPredictionWorkItem a, TrajectoryMatchedPredictionWorkItem b,
        double horizon, CancellationToken cancel, EncounterBurn[] burns, double clearance)
    {
        var path = BuildTimeline(a, b, horizon, cancel, default, false, burns, .5f);
        return path.TryGetClosest(0, out var closest, 0) && closest.DistanceMeters + .5 < clearance;
    }

    private static bool ValidSequence(EncounterBurn[] sequence)
    {
        var engine = sequence[0];
        for (int i = 0; i < sequence.Length; i++)
        {
            var burn = sequence[i];
            if (!burn.Enabled || !double.IsFinite(burn.Start) || !double.IsFinite(burn.Duration) ||
                burn.Duration <= 0 || burn.Thrust != engine.Thrust || burn.Isp != engine.Isp ||
                burn.DryMass != engine.DryMass || burn.FiniteFuel != engine.FiniteFuel ||
                (i > 0 && burn.Start < sequence[i - 1].End))
                return false;
        }
        return true;
    }

    private static bool ValidEncounterBody(TrajectoryMatchedPredictionWorkItem body)
        => math.all(math.isfinite(body.StartPosition)) && math.all(math.isfinite(body.StartVelocity)) &&
            double.IsFinite(body.Mass) && body.Mass > 0 && double.IsFinite(body.Mu) && body.Mu > 0 &&
            float.IsFinite(body.DragCoefficient) && body.DragCoefficient >= 0 &&
            float.IsFinite(body.CrossSectionArea) && body.CrossSectionArea >= 0;

    private const float MaxNativeStepDt = 0.02f;
    private const double GUnity = PhysicsConstants.GDouble;

    public static bool TryBuildWorkItem(
        NBody body,
        BodyService bodyService,
        TrajectoryPredictionRequest request,
        out TrajectoryMatchedPredictionWorkItem workItem)
    {
        workItem = default;

        if (body == null || bodyService == null || bodyService.CentralBody == null)
            return false;

        double muUnity = GUnity * bodyService.CentralBody.TotalMassKilograms;
        workItem = new TrajectoryMatchedPredictionWorkItem(
            body.state.position,
            body.state.velocity,
            body.state.mass,
            body.EffectiveDrag,
            (float)body.DragAreaSquareUnits,
            muUnity,
            request.Steps,
            request.DeltaTime,
            request.MaxOutputPoints, body.J2Scale
        );
        workItem = new TrajectoryMatchedPredictionWorkItem(workItem,
            BurnAxis.Capture(body.GetComponent<AttitudeController>(), body.state.velocity));
        return true;
    }

    // The worker integrates one coast with the flight solver. Timed samples stay
    // uniform for consumers, while the line gets extra vertices on tight turns.
    private static TrajectoryMatchedPredictionResult PredictLongCoast(
        TrajectoryMatchedPredictionWorkItem work, int count, float interval, CancellationToken cancellation)
    {
        var timed = new Vector3[count];
        var display = new List<Vector3>(count + 64) { work.StartPosition.ToVector3() };
        double3 p = work.StartPosition, v = work.StartVelocity;
        const double radius = PhysicsConstants.EarthRadiusUnits;
        // Limit only the extra geometry. Long, multi-revolution requests still
        // need a complete, evenly spaced time series after the first visible lap.
        const int maxExtraVertices = 8192;
        int extraVertices = 0;
        for (int i = 0; i < count; i++)
        {
            double remaining = interval;
            while (remaining > 0)
            {
                cancellation.ThrowIfCancellationRequested();
                // Bound angular travel near periapsis, even if the output stride
                // spans hundreds of seconds. Refine further near the surface so
                // the clipper never has to infer a low pass from a long chord.
                double r = math.length(p);
                double speed = Math.Max(math.length(v), Math.Sqrt(work.Mu / Math.Max(1, r)));
                double dt = Math.Min(remaining, Math.Max(.1, .015 * r / Math.Max(1e-6, speed)));
                if (r < radius + 2)
                {
                    double clearance = Wgs84.Height(p);
                    dt = Math.Min(dt, Math.Max(.1, Math.Sqrt(Math.Max(0, clearance) * 1000)));
                }
                if (extraVertices >= maxExtraVertices)
                    dt = remaining;
                NativePhysics.CoastEarth(ref p, ref v, work.Mu, dt, work.Mass,
                    work.DragCoefficient, work.CrossSectionArea, work.J2Scale);
                remaining -= dt;
                if (remaining > 0) extraVertices++;
                bool finite = math.all(math.isfinite(p)) && math.all(math.isfinite(v));
                if (finite) display.Add(p.ToVector3());
                if (!finite || Wgs84.Inside(p))
                {
                    // Preserve the segment crossing the surface for clipping, but
                    // never advertise a fractional impact step as a timed sample.
                    Array.Resize(ref timed, i);
                    return new TrajectoryMatchedPredictionResult(timed, interval, display.ToArray());
                }
            }
            timed[i] = p.ToVector3();
        }
        return new TrajectoryMatchedPredictionResult(timed, interval, display.ToArray());
    }

    public static TrajectoryMatchedPredictionResult Predict(TrajectoryMatchedPredictionWorkItem workItem,
        CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        if (workItem.Steps <= 0 || workItem.MaxOutputPoints <= 1)
            return new TrajectoryMatchedPredictionResult(Array.Empty<Vector3>(), 0f);

        // Equal intervals keep the last timestamp accurate for non-divisible horizons.
        int outputCount = Mathf.Min(workItem.Steps, workItem.MaxOutputPoints);
        float chunkDt = (float)((double)workItem.Steps * workItem.DeltaTime / outputCount);
        if (chunkDt > 20 || workItem.Steps * (double)workItem.DeltaTime > 20000 ||
            (workItem.J2Scale != 0 && workItem.DragCoefficient == 0))
            return PredictLongCoast(workItem, outputCount, chunkDt, cancellation);
        int fineSteps = Mathf.Max(1, Mathf.CeilToInt(chunkDt / MaxNativeStepDt));
        bool adaptive = workItem.DragCoefficient > 0 && workItem.CrossSectionArea > 0 && chunkDt <= 60f;
        double nextStep = 10;

        double3[] positions = { workItem.StartPosition };
        double3[] velocities = { workItem.StartVelocity };
        double[] masses = { workItem.Mass };
        Vector3[] thrusts = { Vector3.zero };
        float[] dragCoeffs = { workItem.DragCoefficient };
        float[] areas = { workItem.CrossSectionArea };
        sbyte[] normalSigns = { 0 };
        byte[] isThrusting = { 0 };
        sbyte[] latchedParity = { 0 };

        Vector3[] result = new Vector3[outputCount];
        for (int i = 0; i < outputCount; i++)
        {
            cancellation.ThrowIfCancellationRequested();
            if (adaptive)
            {
                try
                {
                    nextStep = NativePhysics.PreviewDragCoast(ref positions[0], ref velocities[0],
                        workItem.Mu, chunkDt, workItem.Mass, workItem.DragCoefficient,
                        workItem.CrossSectionArea, workItem.J2Scale, nextStep);
                }
                catch (EntryPointNotFoundException)
                {
                    // An open Unity editor can retain the previous plugin until restart.
                    adaptive = false;
                }
            }
            if (!adaptive || nextStep <= 0)
            {
                NativePhysics.BatchTwoBodyIntegrateMuEx(positions, velocities, masses, thrusts,
                    dragCoeffs, areas, normalSigns, isThrusting, latchedParity, 1, workItem.Mu,
                    chunkDt, fineSteps, workItem.J2Scale);
                nextStep = 1;
            }
            cancellation.ThrowIfCancellationRequested();

            result[i] = new Vector3(
                (float)positions[0].x,
                (float)positions[0].y,
                (float)positions[0].z
            );

        }

        return new TrajectoryMatchedPredictionResult(result, chunkDt);
    }

}
