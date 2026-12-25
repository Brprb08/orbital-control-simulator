using System;
using System.Threading;
using Unity.Mathematics;

// All inputs are copied in the rotating globe's orientation at the snapshot epoch.
// Velocities are inertial vectors in that same basis, not surface-relative speeds.
internal static class CoverageAnalysis
{
    internal struct Area
    {
        internal double One, Two, Four, Mean;
    }

    // Uniform sin(latitude) and longitude give every cell equal surface area.
    // Add whole longitude intervals per satellite, then scan each row once.
    internal sealed class Grid
    {
        private readonly int rows, columns;
        private readonly int[] edges;
        private readonly bool[] missed;
        internal Grid(int rows)
        {
            this.rows = rows;
            columns = 2 * rows;
            edges = new int[rows * (columns + 1)];
            missed = new bool[rows * columns];
        }

        internal void Clear() => Array.Clear(edges, 0, edges.Length);

        internal void Add(double3 p, double limit)
        {
            double horizontal = Math.Sqrt(p.x * p.x + p.z * p.z);
            double center = (Math.Atan2(p.z, p.x) / (2 * Math.PI) + .5) * columns - .5;
            for (int row = 0; row < rows; row++)
            {
                double y = (2.0 * row + 1) / rows - 1;
                double threshold = limit - p.y * y;
                double scale = horizontal * Math.Sqrt(1 - y * y);
                if (threshold >= scale) continue;
                int offset = row * (columns + 1);
                if (threshold < -scale || scale == 0)
                {
                    edges[offset]++;
                    continue;
                }
                double half = Math.Acos(threshold / scale) * columns / (2 * Math.PI);
                int first = (int)Math.Floor(center - half) + 1;
                int end = (int)Math.Ceiling(center + half);
                if (first >= end) continue;
                if (first < 0) { edges[offset + first + columns]++; first = 0; }
                if (end > columns) { edges[offset]++; edges[offset + end - columns]--; end = columns; }
                edges[offset + first]++;
                edges[offset + end]--;
            }
        }

        internal Area Measure()
        {
            int one = 0, two = 0, four = 0, sum = 0;
            for (int row = 0; row < rows; row++)
            {
                int count = 0;
                for (int x = 0; x < columns; x++)
                {
                    count += edges[row * (columns + 1) + x];
                    sum += count;
                    if (count == 0) missed[row * columns + x] = true;
                    else one++;
                    if (count >= 2) two++;
                    if (count >= 4) four++;
                }
            }
            double cells = rows * columns;
            return new Area { One = one / cells, Two = two / cells, Four = four / cells, Mean = sum / cells };
        }

        internal double Continuous()
        {
            int total = 0;
            foreach (bool gap in missed) if (!gap) total++;
            return (double)total / missed.Length;
        }
    }

    internal sealed class Report
    {
        internal double Average, Minimum = 1, Continuous;
        internal int NetworkSeconds, OutageSeconds, LongestGap, Gaps;
        // Zero is offline. Otherwise store the highest-elevation member index plus one.
        internal int[] Serving;
        internal CoastPath[] Paths;
        internal double3 Station;
        internal double Mu;
        internal float Radius;
        internal CoverageMask Mask;
        internal StationRule? Rule;
        internal string Error;
    }

    internal const int StationStep = 30;
    internal static int AreaStep(int hours) => hours == 1 ? 60 : hours == 6 ? 180 : 300;

    internal static Report Forecast(CoastPath[] orbits, double3[] sites, int focus, CoverageMask mask,
        float radius, double mu, int hours, CancellationToken token, StationRule[] rules=null)
    {
        var report = new Report();
        var surfaces = new double3[sites.Length];
        for (int i = 0; i < sites.Length; i++) surfaces[i] = Wgs84.Surface(sites[i], radius);
        var grid = new Grid(90);
        int areaStep = AreaStep(hours);
        int step = sites.Length == 0 ? areaStep : StationStep;
        int duration = hours * 3600;
        if (focus >= 0)
        {
            report.Serving = new int[duration / StationStep];
            report.Paths = (CoastPath[])orbits.Clone();
            report.Station = sites[focus];
            report.Mu = mu;
            report.Radius = radius;
            report.Rule=rules?[focus];
            report.Mask=report.Rule?.Mask ?? mask;
        }
        int gap = 0;
        for (int t = 0; t < duration; t += step)
        {
            token.ThrowIfCancellationRequested();
            bool area = t % areaStep == 0;
            if (area) grid.Clear();
            bool contact = false, network = false;
            double yaw = math.radians(BodyPhysicsStepper.EarthRotationRate * (double)t);
            double cos = Math.Cos(yaw), sin = Math.Sin(yaw);
            double best = -1;
            for (int i = 0; i < orbits.Length; i++)
            {
                ref var body = ref orbits[i];
                if (!body.At(mu, t, out var r) ||
                    !math.all(math.isfinite(r)) || Wgs84.Inside(r, radius))
                {
                    report.Error = "Forecast stopped. A path intersects Earth or could not be projected.";
                    return report;
                }
                var p = new double3(cos * r.x + sin * r.z, r.y, -sin * r.x + cos * r.z);
                if (area)
                {
                    var cap = Wgs84.CoverageVector(p, radius);
                    grid.Add(cap, mask.Limit((float)math.length(cap), radius));
                }
                if (focus >= 0 && (report.Rule?.Online(t) ?? true) && report.Mask.Linked(p, report.Station, surfaces[focus]))
                {
                    contact = network = true;
                    var line = p - surfaces[focus];
                    double elevationSin = math.dot(line, report.Station) / math.length(line);
                    if (elevationSin > best)
                    {
                        best = elevationSin;
                        report.Serving[t / StationStep] = i + 1;
                    }
                }
                if (!network)
                    for (int j = 0; j < sites.Length; j++)
                        if (j != focus && (rules==null ? mask.Linked(p,sites[j],surfaces[j]) : rules[j].Linked(p,sites[j],surfaces[j],t))) { network = true; break; }
            }
            if (area)
            {
                double fraction = grid.Measure().One;
                report.Average += fraction * areaStep / duration;
                report.Minimum = Math.Min(report.Minimum, fraction);
            }
            if (network) report.NetworkSeconds += step;
            if (focus < 0) continue;
            if (contact)
            {
                gap = 0;
            }
            else
            {
                if (gap == 0) report.Gaps++;
                gap += step;
                report.OutageSeconds += step;
                report.LongestGap = Math.Max(gap, report.LongestGap);
            }
        }
        report.Continuous = grid.Continuous();
        return report;
    }
}
