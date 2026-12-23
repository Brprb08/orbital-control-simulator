using System;
using Unity.Mathematics;

// Reconstruct just the pass under the pointer from the immutable forecast epoch.
internal sealed class StationPass
{
    internal readonly struct Point
    {
        internal readonly double3 Position;
        internal readonly double Elevation, Altitude;
        internal readonly float Limit;
        internal readonly bool Linked;

        internal Point(CoverageAnalysis.Report report, double3 position)
        {
            Position = position;
            double distance = math.length(position);
            Altitude = (distance - report.Radius) * SimulationUnits.KilometersPerUnit;
            Limit = report.Mask.Limit((float)distance, report.Radius);
            Linked = math.dot(position, report.Station) > Limit;
            var line = position - report.Station * report.Radius;
            Elevation = math.degrees(math.asin(math.clamp(math.dot(line, report.Station) / math.length(line), -1, 1)));
        }
    }

    internal readonly int Member;
    internal readonly double Start, End, Peak;
    internal readonly bool AlreadyUp, StillUp;
    internal readonly Point[] Samples = new Point[129];
    internal readonly double Low, High;
    private readonly CoverageAnalysis.Report report;

    internal Point At(double seconds)
    {
        var path = report.Paths[Member];
        if (!KeplerPropagator.TryPropagateUniversal(path.Position, path.Velocity, report.Mu, seconds, out var r, out _))
            return default;
        double angle = math.radians(BodyPhysicsStepper.EarthRotationRate * seconds);
        double c = Math.Cos(angle), s = Math.Sin(angle);
        return new Point(report, new double3(c * r.x + s * r.z, r.y, -s * r.x + c * r.z));
    }

    internal StationPass(CoverageAnalysis.Report result, int index)
    {
        report = result;
        Member = result.Serving[index] - 1;
        const int step = CoverageAnalysis.StationStep;
        int first = index, last = index;
        // A handoff need not be a loss of visibility for the previous satellite.
        bool Visible(int i) => result.Serving[i] == Member + 1 ||
            (result.Serving[i] != 0 && At(i * step).Linked);
        while (first > 0 && Visible(first - 1)) first--;
        while (last + 1 < result.Serving.Length && Visible(last + 1)) last++;
        AlreadyUp = first == 0;
        StillUp = last + 1 == result.Serving.Length && At((last + 1) * step).Linked;
        Start = AlreadyUp ? 0 : Crossing(first * step, (first - 1) * step);
        End = StillUp ? (last + 1) * step : Crossing(last * step, (last + 1) * step);
        double spacing = (End - Start) / (Samples.Length - 1);
        int peak = 0;
        Low = double.PositiveInfinity;
        High = double.NegativeInfinity;
        for (int i = 0; i < Samples.Length; i++)
        {
            var point = Samples[i] = At(Start + i * spacing);
            if (point.Elevation > Samples[peak].Elevation) peak = i;
            Low = Math.Min(Low, point.Altitude);
            High = Math.Max(High, point.Altitude);
        }
        double left = Math.Max(Start, Start + (peak - 1) * spacing);
        double right = Math.Min(End, Start + (peak + 1) * spacing);
        while (right - left > .1)
        {
            double third = (right - left) / 3;
            if (At(left + third).Elevation < At(right - third).Elevation) left += third;
            else right -= third;
        }
        Peak = Math.Max(Samples[peak].Elevation, At((left + right) * .5).Elevation);
    }

    private double Crossing(double inside, double outside)
    {
        while (Math.Abs(outside - inside) > .05)
        {
            double mid = (inside + outside) * .5;
            if (At(mid).Linked) inside = mid;
            else outside = mid;
        }
        return inside;
    }
}
