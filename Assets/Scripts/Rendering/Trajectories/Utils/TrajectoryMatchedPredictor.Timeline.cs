using System;
using System.Collections.Generic;
using System.Threading;
using Unity.Mathematics;
using UnityEngine;

public static partial class TrajectoryMatchedPredictor
{
    internal enum EncounterEnd { Horizon, Contact, ControlledImpact, TargetImpact }

    // Display forecasts stop at contact. Search iterations deliberately need
    // to propagate through a trial intercept to measure their endpoint error.
    internal readonly struct EncounterRadii
    {
        private readonly double a, b, earth;
        private readonly double3 scaleA, scaleB;

        internal EncounterRadii(double a, double b, double earth)
        {
            this.a = a;
            this.b = b;
            this.earth = earth;
            scaleA = new double3(1, Wgs84.ContactScaleY(earth, a), 1);
            scaleB = new double3(1, Wgs84.ContactScaleY(earth, b), 1);
        }

        internal EncounterEnd FirstContact(EncounterSample from, EncounterSample to, out double fraction)
        {
            fraction = 1;
            if (earth <= 0) return EncounterEnd.Horizon;
            double dt = to.Time - from.Time;
            var end = EncounterEnd.Horizon;
            if (BodyPhysicsStepper.RelativeContact(from.A - from.B, from.VA - from.VB,
                    to.A - to.B, to.VA - to.VB, dt, a + b, out double pair))
            {
                fraction = pair;
                end = EncounterEnd.Contact;
            }
            if (BodyPhysicsStepper.RelativeContact(from.A * scaleA, from.VA * scaleA,
                    to.A * scaleA, to.VA * scaleA, dt, earth + a, out double first) && first <= fraction)
            {
                fraction = first;
                end = EncounterEnd.ControlledImpact;
            }
            if (BodyPhysicsStepper.RelativeContact(from.B * scaleB, from.VB * scaleB,
                    to.B * scaleB, to.VB * scaleB, dt, earth + b, out double second) && second <= fraction)
            {
                fraction = second;
                end = EncounterEnd.TargetImpact;
            }
            return end;
        }
    }

    internal static EncounterTimeline PredictFlight(TrajectoryMatchedPredictionWorkItem a,
        TrajectoryMatchedPredictionWorkItem b, double horizon, CancellationToken cancel,
        EncounterBurn[] controlled, EncounterBurn[] target, EncounterRadii radii) =>
        BuildTimeline(a, b, horizon, cancel, default, true, controlled, MaxNativeStepDt, target, radii);

    private static EncounterTimeline BuildTimeline(TrajectoryMatchedPredictionWorkItem a,
        TrajectoryMatchedPredictionWorkItem b, double horizonSeconds, CancellationToken cancellation,
        EncounterBurn burn, bool extendForBurnOrbit, EncounterBurn[] sequence, float coastStep,
        EncounterBurn[] target = null, EncounterRadii radii = default)
    {
        if (!double.IsFinite(horizonSeconds) || horizonSeconds < 60 || horizonSeconds > MaxEncounterHorizonSeconds ||
            !ValidEncounterBody(a) || !ValidEncounterBody(b) || a.Mu != b.Mu || a.J2Scale != b.J2Scale)
            return new EncounterTimeline("Invalid prediction state or window.");

        // Both engines share one timeline but have independent reservoirs,
        // command boundaries, attitude controllers and steering caches.
        var orders = new[] {
            sequence is { Length: > 0 } ? (EncounterBurn[])sequence.Clone() :
                burn.Enabled ? new[] { burn } : Array.Empty<EncounterBurn>(),
            target is { Length: > 0 } ? (EncounterBurn[])target.Clone() : Array.Empty<EncounterBurn>()
        };
        var next = new int[2];
        var steering = new[] { new EncounterSteering(a.Pointing), new EncounterSteering(b.Pointing) };
        var dry = new[] { a.Mass, b.Mass };
        var fuel = new double[2];
        var isp = new double[] { 1, 1 };
        var finite = new byte[2];
        for (int i = 0; i < orders.Length; i++)
        {
            if (orders[i].Length == 0) continue;
            if (!ValidSequence(orders[i]))
                return new EncounterTimeline("Invalid or overlapping maneuver sequence.");
            var engine = orders[i][0];
            if (!float.IsFinite(engine.Thrust) || engine.Thrust < 0 ||
                !double.IsFinite(engine.DryMass) || engine.DryMass <= 0 ||
                !double.IsFinite(engine.FuelMass) || engine.FuelMass < 0 ||
                !double.IsFinite(engine.Isp) || engine.Isp <= 0)
                return new EncounterTimeline("Invalid maneuver or propulsion configuration.");
            dry[i] = engine.DryMass;
            fuel[i] = engine.FuelMass;
            isp[i] = engine.Isp;
            finite[i] = (byte)(engine.FiniteFuel ? 1 : 0);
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
        var deltaV = new double[2];
        var samples = new List<EncounterSample>();
        var minima = new List<Encounter>();

        EncounterTimeline Result(string notice = null, EncounterEnd end = EncounterEnd.Horizon) =>
            new(samples, minima, notice, orders[0], orders[1], end);

        void Advance(double seconds)
        {
            cancellation.ThrowIfCancellationRequested();
            if (seconds <= 0) return;
            if (burning[0] == 0 && burning[1] == 0)
            {
                NativePhysics.BatchTwoBodyIntegrateMuExWithFuel(p, v, masses, thrust, cd, areas,
                    signs, burning, parity, 2, a.Mu, (float)seconds,
                    Math.Max(1, (int)Math.Ceiling(seconds / coastStep)), null, null, null, null, null, a.J2Scale);
                return;
            }

            while (seconds > 1e-10)
            {
                cancellation.ThrowIfCancellationRequested();
                double limit = Math.Min(MaxNativeStepDt, seconds);
                for (int i = 0; i < 2; i++)
                    if (burning[i] != 0)
                        limit = Math.Min(limit, steering[i].StepLimit(orders[i][next[i]], p[i], v[i], a.Mu, masses[i]));
                float dt = (float)limit;
                for (int i = 0; i < 2; i++)
                    if (burning[i] != 0)
                        steering[i].Command(orders[i][next[i]], p[i], v[i], dt, out thrust[i], out signs[i]);
                NativePhysics.BatchTwoBodyIntegrateMuExWithFuel(p, v, masses, thrust, cd, areas,
                    signs, burning, parity, 2, a.Mu, dt, 1, deltaV, dry, fuel, isp, finite, a.J2Scale);
                for (int i = 0; i < 2; i++) masses[i] = dry[i] + fuel[i];
                seconds -= dt;
            }
        }

        // Every bisection must begin from the same state, including during
        // simultaneous finite burns. Never advance either program on a trial.
        (double3 position, double3 velocity, double mass, double gas, sbyte parity, EncounterSteering axis)
            Save(int i) => (p[i], v[i], masses[i], fuel[i], parity[i], steering[i]);
        void Restore(int i, (double3, double3, double, double, sbyte, EncounterSteering) state) =>
            (p[i], v[i], masses[i], fuel[i], parity[i], steering[i]) = state;

        EncounterSample Sample(double time) => new(time, p[0], p[1], v[0], v[1]);
        double RangeDerivative() => math.dot(p[1] - p[0], v[1] - v[0]);

        if (Wgs84.Inside(p[0]) || Wgs84.Inside(p[1]))
            return new EncounterTimeline("Prediction starts at/below the surface or is invalid.");
        samples.Add(Sample(0));
        for (double time = 0; time < horizonSeconds;)
        {
            double step = Math.Min(5, horizonSeconds - time);
            for (int i = 0; i < 2; i++)
            {
                thrust[i] = Vector3.zero;
                signs[i] = 0;
                burning[i] = 0;
                if (next[i] >= orders[i].Length) continue;
                var order = orders[i][next[i]];
                if (time < order.Start) step = Math.Min(step, order.Start - time);
                else if (time < order.End)
                {
                    step = Math.Min(step, Math.Min(.25, order.End - time));
                    if (order.Thrust > 0) burning[i] = 1;
                }
            }
            var startA = Save(0);
            var startB = Save(1);
            double before = RangeDerivative();
            Advance(step);
            var endpoint = Sample(time + step);
            var stop = radii.FirstContact(samples[samples.Count - 1], endpoint, out double fraction);
            if (stop != EncounterEnd.Horizon)
            {
                double at = time + fraction * step;
                if (at > time)
                    samples.Add(EncounterTimeline.Between(samples[samples.Count - 1], endpoint, at));
                return Result(end: stop);
            }
            for (int i = 0; i < 2; i++)
                if (!math.all(math.isfinite(p[i])) || !math.all(math.isfinite(v[i])) || Wgs84.Inside(p[i]))
                    return samples.Count > 1 ? Result("Coverage ends before surface contact or invalid propagation.")
                        : new EncounterTimeline("Prediction reaches the surface or becomes invalid.");

            samples.Add(endpoint);
            if (before < 0 && RangeDerivative() >= 0)
            {
                var endA = Save(0);
                var endB = Save(1);
                double left = 0, right = step;
                for (int iteration = 0; iteration < 18; iteration++)
                {
                    double middle = (left + right) * .5;
                    Restore(0, startA);
                    Restore(1, startB);
                    Advance(middle);
                    if (RangeDerivative() < 0) left = middle;
                    else right = middle;
                }
                double offset = (left + right) * .5;
                Restore(0, startA);
                Restore(1, startB);
                Advance(offset);
                minima.Add(Sample(time + offset).AsEncounter);
                Restore(0, endA);
                Restore(1, endB);
            }
            time += step;
            for (int i = 0; i < 2; i++)
            {
                if (next[i] >= orders[i].Length) continue;
                var order = orders[i][next[i]];
                if (time < order.End - 1e-9) continue;
                steering[i].Finish(order, p[i], v[i]);
                next[i]++;
                if (!extendForBurnOrbit) continue;
                double inverseAxis = 2 / math.length(p[i]) - math.lengthsq(v[i]) / a.Mu;
                if (inverseAxis > 0)
                {
                    double period = 2 * Math.PI / Math.Sqrt(a.Mu * inverseAxis * inverseAxis * inverseAxis);
                    if (double.IsFinite(period))
                        horizonSeconds = Math.Min(MaxEncounterHorizonSeconds, Math.Max(horizonSeconds, time + 2 * period));
                }
            }
        }
        return Result();
    }
}
