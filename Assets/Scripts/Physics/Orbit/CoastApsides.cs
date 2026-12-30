using System;
using Unity.Mathematics;

// A near-circular J2 coast can have several radial maxima and minima in one
// revolution. Use the same pair for time stops, burn centering and orbit markers.
internal struct CoastApsides
{
    // Below 100 m of variation an apsidal direction isn't useful on the display.
    internal const float MinimumSpan = .1f / SimulationUnits.KilometersPerUnit;
    internal double3 Low, High;
    internal double LowTime, HighTime, MinRadius, MaxRadius;
    internal bool Resolved => LowTime >= 0 && HighTime >= 0 &&
        math.length(High) - math.length(Low) >= MinimumSpan;

    internal static bool NeedsScan(double axis, double eccentricity, double j2Scale) =>
        j2Scale > 0 && axis > 0 && eccentricity <= 2.5 * j2Scale / (axis * axis);

    internal static bool TryFind(CoastPath path, double mu, double radius, double period, out CoastApsides turns)
    {
        turns = new CoastApsides { LowTime = -1, HighTime = -1 };
        if (!(period > 0) || !double.IsFinite(period) || !path.At(mu, 0, out var r, out var v)) return false;
        double radial = math.dot(r, v);
        turns.MinRadius = turns.MaxRadius = math.length(r);
        const int samples = 128;
        double step = period / samples;
        for (int i = 1; i <= samples; i++)
        {
            var start = path;
            if (!path.At(mu, i * step, out var point, out var speed) || Wgs84.Inside(point, radius))
                return false;
            double distance = math.length(point);
            turns.MinRadius = Math.Min(turns.MinRadius, distance);
            turns.MaxRadius = Math.Max(turns.MaxRadius, distance);
            double next = math.dot(point, speed);
            bool rising = next > 0;
            if ((radial <= 0 && rising) || (radial >= 0 && next < 0))
            {
                double left = (i - 1) * step, right = i * step;
                // Refine a copy so the forward sampling path stays untouched.
                for (int j = 0; j < 32 && right - left > 1e-5; j++)
                {
                    double mid = (left + right) * .5;
                    var probe = start;
                    if (!probe.At(mu, mid, out var p, out var velocity)) return false;
                    if ((math.dot(p, velocity) > 0) == rising) right = mid;
                    else left = mid;
                }
                double time = (left + right) * .5;
                if (!start.At(mu, time, out var turn)) return false;
                if (rising && (turns.LowTime < 0 || math.lengthsq(turn) < math.lengthsq(turns.Low)))
                {
                    turns.Low = turn;
                    turns.LowTime = time;
                }
                if (!rising && (turns.HighTime < 0 || math.lengthsq(turn) > math.lengthsq(turns.High)))
                {
                    turns.High = turn;
                    turns.HighTime = time;
                }
            }
            radial = next;
        }
        return true;
    }
}
