using System;
using System.Collections.Generic;
using UnityEngine;

internal sealed class FleetForecast
{
    internal static string FormatContactTransition(ContactStrip strip, double now, bool linked)
    {
        if (strip == null) return "Computing";
        int first = Math.Max(1, (int)Math.Floor((now - strip.Epoch) / ContactStrip.Step) + 1);
        for (int i = first; i < strip.Valid; i++)
            if (strip.Samples[i] != linked)
                return (linked ? "LOS  " : "AOS  ") + TimeFormatUtils.FleetClock(strip.Epoch + i * ContactStrip.Step - now);
        return strip.Valid <= first ? "Unavailable" : linked ? "In view" : "No pass";
    }

    private readonly BodyService bodies;
    private readonly GroundStations stations;
    private readonly Dictionary<string, ContactStrip> strips = new();
    private readonly ForecastJob<Dictionary<string, ContactStrip>> job = new();
    private readonly List<NBody> candidates = new();
    private float retry;
    internal FleetForecast(BodyService bodies, GroundStations stations)
    {
        this.bodies = bodies;
        this.stations = stations;
    }
    internal ContactStrip Get(NBody body) => strips.TryGetValue(body.ScenarioId, out var strip) ? strip : null;

    internal void Stop()
    {
        job.Cancel();
        candidates.Clear();
        strips.Clear();
        retry = 0;
    }

    internal void Update(IEnumerable<NBody> visible, double now, string findFirst = null)
    {
        if (stations.Count == 0) return;
        if (job.Pending)
        {
            if (!job.TryTake(out var result, out var error)) return;
            if (error != null)
            {
                Debug.LogException(error);
                retry = Time.unscaledTime + 5;
            }
            else
            {
                strips.Clear();
                foreach (var pair in result) strips.Add(pair.Key, pair.Value);
            }
        }
        if (Time.unscaledTime < retry) return;

        // Visible rows can be a one-shot iterator. Reuse the selection and
        // capture the expensive orbital inputs only when a strip has expired.
        candidates.Clear();
        bool dirty = false;
        foreach (var b in visible)
        {
            if (!b) continue;
            candidates.Add(b);
            if (dirty) continue;
            var old = Get(b);
            dirty = old == null || now - old.Epoch >= ContactStrip.Step || now < old.Epoch ||
                (findFirst == b.ScenarioId && (!old.FirstAt.HasValue || old.FirstAt <= now));
        }
        if (!dirty) return;

        var central = bodies.CentralBody;
        var local = Quaternion.Inverse(central.transform.rotation);
        var paths = new Dictionary<string, CoastPath>(candidates.Count);
        foreach (var body in candidates)
            if (!paths.ContainsKey(body.ScenarioId))
                paths.Add(body.ScenarioId, CoastPath.ForGroundForecast(body, central, local));
        var sites = stations.SampleAt(now, central.radius);
        double mu = PhysicsConstants.GDouble * central.TotalMassKilograms;
        job.Start(token =>
        {
            var result = new Dictionary<string, ContactStrip>();
            foreach (var pair in paths)
                result.Add(pair.Key, ContactStrip.Predict(pair.Value, mu, now, sites, token, pair.Key == findFirst));
            return result;
        });
    }
}
