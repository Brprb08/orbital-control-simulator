using System;
using Burn = TrajectoryMatchedPredictor.EncounterBurn;
using Sample = TrajectoryMatchedPredictor.EncounterSample;
using Timeline = TrajectoryMatchedPredictor.EncounterTimeline;

// Display sampling only. A time bin can span minutes on a multi-orbit
// transfer. Insert the exact ignition, cutoff and pass times between bins.
internal sealed class RelativeTrace
{
    internal enum Mark { Coast, Burn, TargetBurn, Pass }
    internal enum Window { Auto, Full, Orbit, TenMinutes, Minute }

    internal struct Point
    {
        internal double Time;
        internal RelativeMotion Motion;
        internal Mark Event;
    }

    private const int MaxIntervals = 720;
    private readonly double[] times = new double[MaxIntervals + 2 + ManeuverNodeManager.MaxManualNodes * 4];
    internal readonly Point[] Points = new Point[MaxIntervals + 2 + ManeuverNodeManager.MaxManualNodes * 4];
    internal int Count { get; private set; }
    internal double Span => Count > 1 ? Points[Count - 1].Time - Points[0].Time : 0;

    internal void Fill(Sample live, Timeline path, double eventTime, double period, bool arrival, Window window)
    {
        Count = 1;
        var now = new RelativeMotion(live);
        Points[0] = new Point { Motion = now, Time = live.Time };
        if (path?.IsValid != true || live.Time < 0 || live.Time >= path.Horizon) return;
        double length = (arrival ? Math.Min(eventTime, path.Horizon) : path.Horizon) - live.Time;
        double horizon = window switch
        {
            Window.Full => length,
            Window.Orbit => period,
            Window.TenMinutes => 600,
            Window.Minute => 60,
            // Keep the advertised pass in view, with time on its far side
            // when available. Explicit window selections still take precedence.
            _ => arrival ? length : Math.Max(now.Range < 10000 ? 600 : period,
                (eventTime - live.Time) * 1.1)
        };
        double span = Math.Min(length, horizon);
        if (span <= 1e-5) return;
        double end = Math.Min(live.Time + span, path.Horizon);
        int intervals = Math.Clamp((int)Math.Ceiling(72 * span / period), 180, MaxIntervals);
        for (int i = 0; i < intervals; i++) times[i] = live.Time + span * i / intervals;
        times[intervals] = end;
        int total = intervals + 1;
        void Add(double time)
        {
            if (time <= live.Time || time >= end || total == times.Length) return;
            int i = Array.BinarySearch(times, 0, total, time);
            if (i >= 0) return;
            i = ~i;
            Array.Copy(times, i, times, i + 1, total - i);
            total++;
            times[i] = time;
        }
        void Include(Burn[] burns)
        {
            if (burns == null) return;
            foreach (var burn in burns) { Add(burn.Start); Add(burn.End); }
        }
        Include(path.ControlledBurns);
        Include(path.TargetBurns);
        Add(eventTime);
        for (int i = 1; i < total; i++)
        {
            double t = times[i];
            if (!path.TrySample(t, out var sample)) break;
            var mark = Math.Abs(eventTime - t) < 1e-6 ? Mark.Pass :
                IgnitionAt(path.ControlledBurns, t) ? Mark.Burn :
                IgnitionAt(path.TargetBurns, t) ? Mark.TargetBurn : Mark.Coast;
            Points[Count++] = new Point { Motion = new RelativeMotion(sample), Time = t, Event = mark };
        }
    }

    private static bool IgnitionAt(Burn[] burns, double t)
    {
        if (burns != null)
            foreach (var burn in burns)
                if (burn.Start == t) return true;
        return false;
    }
}
