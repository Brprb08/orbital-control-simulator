using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

internal sealed partial class GroundTrackMap
{
    // All stations participate regardless of the scope or station selected on the map.
    internal StationContact Contact(NBody craft) => ctx.Uplinks.Contact(craft);

    internal static string FormatContactTransition(ContactStrip strip, double now, bool linked)
    {
        if (strip == null) return "Computing";
        int first = Math.Max(1, (int)Math.Floor((now - strip.Epoch) / ContactStrip.Step) + 1);
        for (int i = first; i < strip.Valid; i++)
            if (strip.Samples[i] != linked)
                return (linked ? "LOS  " : "AOS  ") + FleetClock(strip.Epoch + i * ContactStrip.Step - now);
        return strip.Valid <= first ? "Unavailable" : linked ? "In view" : "No pass";
    }

    private static string FleetClock(double seconds)
    {
        if (!double.IsFinite(seconds) || seconds < 0 || seconds > 1e10) return "-";
        var span = TimeSpan.FromSeconds(Math.Ceiling(seconds));
        return $"{(int)span.TotalHours:00}:{span.Minutes:00}:{span.Seconds:00}";
    }
}

internal sealed class FleetForecast
{
    private readonly BodyService bodies;
    private readonly GroundStations stations;
    private readonly Dictionary<string, ContactStrip> strips = new();
    private Task<Dictionary<string, ContactStrip>> job;
    private CancellationTokenSource cancel;
    private float retry;
    internal FleetForecast(BodyService bodies, GroundStations stations)
    {
        this.bodies = bodies;
        this.stations = stations;
    }
    internal ContactStrip Get(NBody body) => strips.TryGetValue(body.ScenarioId, out var strip) ? strip : null;

    internal void Stop()
    {
        cancel?.Cancel();
        cancel?.Dispose();
        cancel = null;
        job = null;
        strips.Clear();
        retry = 0;
    }

    internal void Update(IEnumerable<NBody> visible, double now, string findFirst = null)
    {
        if (stations.Count == 0) return;
        if (job != null)
        {
            if (!job.IsCompleted) return;
            if (job.IsFaulted)
            {
                Debug.LogException(job.Exception);
                retry = Time.unscaledTime + 5;
            }
            else if (!job.IsCanceled)
            {
                strips.Clear();
                foreach (var pair in job.Result) strips.Add(pair.Key, pair.Value);
            }
            cancel.Dispose();
            cancel = null;
            job = null;
        }
        if (Time.unscaledTime < retry) return;
        var central = bodies.CentralBody;
        var local = Quaternion.Inverse(central.transform.rotation);
        var paths = new Dictionary<string, CoastPath>();
        bool dirty = false;
        foreach (var b in visible)
        {
            if (!b || paths.ContainsKey(b.ScenarioId)) continue;
            var old = Get(b);
            dirty |= old == null || now - old.Epoch >= ContactStrip.Step || now < old.Epoch ||
                (findFirst == b.ScenarioId && (!old.FirstAt.HasValue || old.FirstAt <= now));
            paths.Add(b.ScenarioId, new CoastPath(
                (local * (b.state.position - central.state.position).ToVector3()).ToDouble3(),
                (local * (b.state.velocity - central.state.velocity).ToVector3()).ToDouble3(), b));
        }
        if (!dirty) return;
        var sites = stations.SampleAt(now, central.radius);
        double mu = PhysicsConstants.GDouble * central.TotalMassKilograms;
        cancel = new CancellationTokenSource();
        var token = cancel.Token;
        job = Task.Run(() =>
        {
            var result = new Dictionary<string, ContactStrip>();
            foreach (var pair in paths)
                result.Add(pair.Key, ContactStrip.Predict(pair.Value, mu, now, sites, token, pair.Key == findFirst));
            return result;
        }, token);
    }
}
