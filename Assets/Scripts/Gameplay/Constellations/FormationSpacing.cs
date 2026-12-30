using System;
using Unity.Mathematics;

// One plane, one epoch. The caller carries the previous reading with the
// spacecraft, so neither iteration order nor a vacant slot changes identity.
internal sealed class FormationSpacing
{
    internal const double EnterDegrees = .5;
    internal const double HoldSeconds = 300;
    private double[] phases = Array.Empty<double>();

    internal enum Status { Unavailable, Busy, Ambiguous, Nominal, Observing, Drifting, Excluded }
    internal static double Threshold(ConstellationDefinition layout) =>
        Math.Min(EnterDegrees, 90.0 / layout.SatellitesPerPlane);

    internal readonly struct PlaneReading
    {
        internal readonly double SampledAt;
        internal readonly int Eligible, Drifting, Observing;
        internal readonly bool NeedsReview;
        private readonly double spread;

        // Width of the smallest arc containing the slot offsets. This remains
        // measurable even when no majority can identify which member moved.
        internal double SpreadDegrees => Eligible < 2 ? double.NaN : spread;

        internal PlaneReading(double now, int eligible, int drifting, bool needsReview, double spread, int observing = 0)
        {
            SampledAt = now;
            Eligible = eligible;
            Drifting = drifting;
            Observing = observing;
            NeedsReview = needsReview;
            this.spread = spread;
        }
    }

    internal readonly struct Reading
    {
        internal readonly Status State;
        internal readonly double Since;
        private readonly double error;

        // Positive is ahead in the direction of flight.
        internal double ErrorDegrees => State is Status.Nominal or Status.Observing or Status.Drifting
            ? error : double.NaN;

        internal Reading(Status state, double error = 0, double since = 0)
        {
            State = state;
            this.error = error;
            Since = since;
        }

        internal Reading Update(double degrees, double now, double threshold)
        {
            bool continuing = State is (Status.Observing or Status.Drifting) &&
                Since <= now && degrees * error > 0;
            if (continuing && State == Status.Drifting && Math.Abs(degrees) > threshold * .5)
                return new Reading(Status.Drifting, degrees, Since);
            if (Math.Abs(degrees) < threshold)
                return new Reading(Status.Nominal, degrees);
            double since = continuing ? Since : now;
            return new Reading(now - since >= HoldSeconds ? Status.Drifting : Status.Observing, degrees, since);
        }
    }

    internal struct Sample
    {
        internal int Slot, Plane;
        internal double3 Position, Velocity;
        internal bool Busy, Excluded;
        internal Reading Reading;
        internal double Phase;
    }

    internal static double Wrap(double degrees) => degrees - 360 * Math.Floor((degrees + 180) / 360);

    // Mean minus true anomaly in radians. Add this to the in-plane angle to
    // measure progress in orbital time, even when an orbit raise left an ellipse.
    // The half-angle identity avoids choosing a periapsis on a circular orbit.
    internal static double MeanPhaseOffset(double3 r, double3 v, double mu)
    {
        double radius = math.length(r);
        double inverseA = 2 / radius - math.lengthsq(v) / mu;
        if (!(inverseA > 0)) return double.NaN;
        double eSinE = math.dot(r, v) * Math.Sqrt(inverseA / mu);
        double eCosE = 1 - radius * inverseA;
        double oneMinusESquared = 1 - eSinE * eSinE - eCosE * eCosE;
        if (!(oneMinusESquared > 0)) return double.NaN;
        return -eSinE - 2 * Math.Atan2(eSinE, Math.Sqrt(oneMinusESquared) + radius * inverseA);
    }

    // The same phase shift seeds a balanced plane and predicts a slot for a
    // station-keeping burn. Different latitudes on a J2 orbit have different
    // osculating energy. Keep the reference's perturbed path, remove the extra
    // nodal precession and apply no extra drag for a purely spatial offset.
    internal static bool TryPhaseOffset(double3 r, double3 u, double mu, double phase,
        double j2Scale, double mass, out double3 p, out double3 v)
    {
        p = v = default;
        double period = OrbitalCalculations.OsculatingPeriod(r, u, mu);
        if (!double.IsFinite(period)) return false;
        double shift = phase * period;
        if (j2Scale == 0)
            return KeplerPropagator.TryPropagateUniversal(r, u, mu, shift, out p, out v);

        var normal = math.normalize(math.cross(r, u));
        double angle = 2 * Math.PI * phase + MeanPhaseOffset(r, u, mu);
        if (!double.IsFinite(angle)) return false;
        var direction = math.normalize(r * Math.Cos(angle) + math.cross(normal, r) * Math.Sin(angle));
        var path = new CoastPath(r, u, mass, j2Scale, 0, 0);
        for (int i = 0; i < 4; i++)
        {
            if (!path.At(mu, shift, out var point, out var speed)) return false;
            var h = math.cross(point, speed);
            double turn = math.lengthsq(normal.xz) < 1e-12 ? 0 :
                Math.Atan2(normal.z, normal.x) - Math.Atan2(h.z, h.x);
            p = RotateNode(point, turn);
            v = RotateNode(speed, turn);
            double error = Math.Atan2(math.dot(math.cross(direction, p), normal), math.dot(direction, p))
                + MeanPhaseOffset(p, v, mu);
            if (!double.IsFinite(error)) return false;
            if (Math.Abs(error) < 1e-9) return true;
            shift -= error * period / (2 * Math.PI);
        }
        return false;
    }

    internal static double3 RotateNode(double3 p, double angle) => new(
        p.x * Math.Cos(angle) - p.z * Math.Sin(angle), p.y, p.x * Math.Sin(angle) + p.z * Math.Cos(angle));

    internal PlaneReading Measure(Sample[] samples, int count, ConstellationDefinition layout, double mu, double now)
    {
        bool supported = layout.SatellitesPerPlane > 1 && layout.Planes > 0 &&
                         mu > 0 && double.IsFinite(mu) && double.IsFinite(now);
        double3 sum = default;
        for (int i = 0; i < count; i++)
        {
            ref var s = ref samples[i];
            s.Phase = double.NaN;
            if (s.Excluded)
            {
                s.Reading = new Reading(Status.Excluded);
                continue;
            }
            if (supported && !s.Busy && s.Slot >= 0 && s.Slot < layout.SatellitesPerPlane)
            {
                double3 h = math.cross(s.Position, s.Velocity);
                double offset = MeanPhaseOffset(s.Position, s.Velocity, mu);
                if (math.lengthsq(h) > 0 && double.IsFinite(offset))
                {
                    sum += math.normalize(h);
                    s.Phase = math.degrees(offset) - 360 * layout.SlotTurns(s.Slot, s.Plane);
                    continue;
                }
            }
            s.Reading = new Reading(s.Busy ? Status.Busy : Status.Unavailable);
        }

        // Use the same basis for the whole plane, including equatorial and
        // retrograde orbits. The choice of zero longitude cancels out.
        double3 normal = math.normalizesafe(sum);
        double3 axis = Math.Abs(normal.y) < .9 ? new double3(0, 1, 0) : new double3(1, 0, 0);
        double3 x = math.normalizesafe(math.cross(axis, normal));
        double3 y = math.cross(normal, x);
        if (phases.Length < count) phases = new double[count];
        int valid = 0;
        for (int i = 0; i < count; i++)
        {
            ref var s = ref samples[i];
            if (double.IsNaN(s.Phase)) continue;
            double a = math.dot(s.Position, x), b = math.dot(s.Position, y);
            if (!(a * a + b * b > 0))
            {
                s.Phase = double.NaN;
                s.Reading = default;
                continue;
            }
            // A common rotation of the whole plane cancels in the comparison.
            s.Phase = Wrap(math.degrees(Math.Atan2(b, a)) + s.Phase);
            phases[valid++] = s.Phase;
        }

        // Dense planes should flag an error before an entire slot is lost.
        double threshold = Threshold(layout);
        double center = Consensus(valid, threshold, out double spread);
        int drifting = 0, observing = 0;
        for (int i = 0; i < count; i++)
        {
            ref var s = ref samples[i];
            if (double.IsNaN(s.Phase)) continue;
            s.Reading = double.IsNaN(center)
                ? new Reading(valid < 2 ? Status.Unavailable : Status.Ambiguous)
                : s.Reading.Update(Wrap(s.Phase - center), now, threshold);
            if (s.Reading.State == Status.Drifting) drifting++;
            if (s.Reading.State == Status.Observing) observing++;
        }
        return new PlaneReading(now, valid, drifting, valid >= 2 && double.IsNaN(center), spread, observing);
    }

    private double Consensus(int count, double threshold, out double spread)
    {
        spread = double.NaN;
        if (count < 2) return double.NaN;
        // Find the tightest strict majority on the circle, including clusters
        // across the wrap. Never pick a leader from two disagreeing halves.
        Array.Sort(phases, 0, count);
        double width = double.PositiveInfinity, origin = 0;
        double largestGap = phases[0] + 360 - phases[count - 1];
        for (int i = 0; i < count; i++)
        {
            if (i > 0) largestGap = Math.Max(largestGap, phases[i] - phases[i - 1]);
            int last = i + count / 2;
            double span = phases[last % count] + (last >= count ? 360 : 0) - phases[i];
            if (span >= width) continue;
            width = span;
            origin = phases[i];
        }
        spread = 360 - largestGap;
        if (width > threshold) return double.NaN;

        // Start the sorted sequence opposite the majority. Read the two
        // middle values in that order without copying or sorting again.
        double cut = Wrap(origin - 180);
        int first = 0;
        while (first < count && phases[first] < cut) first++;
        double left = phases[(first + (count - 1) / 2) % count];
        double right = phases[(first + count / 2) % count];
        return origin + .5 * (Wrap(left - origin) + Wrap(right - origin));
    }
}
