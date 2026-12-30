using System;
using System.Collections.Generic;
using System.Threading;
using Coast = SatelliteContactForecast.Coast;

internal static partial class ConjunctionSweep
{
    // One flight forecast owns these arcs. Retain them only for a long warp
    // with staggered commands, never as a substitute for integrating the fleet.
    // At 1,000 spacecraft and 90 minutes the upper bound is 180,000 segments.
    internal sealed class CoastWindow
    {
        private readonly int count;
        private readonly double horizon;
        private readonly Segment[][] arcs;
        private double lastUpdate;

        internal CoastWindow(int count, double horizon)
        {
            this.count = count;
            this.horizon = horizon;
            arcs = new Segment[(int)Math.Ceiling(horizon / Interval)][];
        }

        internal Segment[] Row(double start) => arcs[(int)(start / Interval)] ??= new Segment[count];

        // Callers give a single worker exclusive ownership. A cancelled window
        // is discarded, so a partial update can never become a future forecast.
        internal List<Pass> Revise(List<Pass> previous, int[] indices, Coast[] current,
            double mu, double earthRadius, double elapsed, CancellationToken token)
        {
            if (elapsed < lastUpdate || elapsed >= horizon || current.Length != count)
                throw new ArgumentOutOfRangeException(nameof(elapsed));

            var dirty = new bool[count];
            foreach (int i in indices) dirty[i] = true;
            var result = new List<Pass>(previous.Count);
            foreach (var pass in previous)
                if (pass.Seconds > elapsed && !dirty[pass.A] && !dirty[pass.B]) result.Add(pass);

            var changed = new Coast[indices.Length];
            for (int i = 0; i < indices.Length; i++) changed[i] = current[indices[i]];
            var replacement = new Segment[indices.Length];
            double closest = double.PositiveInfinity;
            for (int k = (int)(elapsed / Interval); k < arcs.Length; k++)
            {
                token.ThrowIfCancellationRequested();
                var row = arcs[k];
                double end = Math.Min(horizon, (k + 1) * Interval);
                double start = Math.Max(k * Interval, elapsed);
                // A full 30 s cubic can be centimetres off near its midpoint.
                // Rebuild one shortened interval from simultaneous live states,
                // then reuse complete arcs for every unchanged spacecraft.
                if (start > k * Interval)
                {
                    Project(current, row, 0, count, mu, earthRadius, 0, end - elapsed);
                    for (int i = 0; i < indices.Length; i++) changed[i] = current[indices[i]];
                }
                else
                {
                    Project(changed, replacement, 0, changed.Length, mu, earthRadius, start - elapsed, end - elapsed);
                    for (int i = 0; i < indices.Length; i++) row[indices[i]] = replacement[i];
                }
                foreach (int i in indices)
                {
                    ref var a = ref row[i];
                    if (a.Radius <= 0) continue;
                    for (int j = 0; j < row.Length; j++)
                    {
                        if (j <= i && dirty[j]) continue;
                        ref var b = ref row[j];
                        if (b.Radius <= 0 || !Overlap(a, b)) continue;
                        Compare(i, j, a, b, start, end - start, result, false, ref closest);
                    }
                }
            }
            lastUpdate = elapsed;
            return result;
        }

    }
}
