using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Unity.Mathematics;
using UnityEngine;

internal sealed partial class GroundTrackMap
{
    internal readonly struct Link
    {
        internal readonly int Site;
        internal readonly double Elevation, Range;
        internal Link(int site, double elevation, double range)
        {
            Site = site;
            Elevation = elevation;
            Range = range;
        }
    }

    // All stations participate regardless of the scope or station selected on the map.
    internal Link Contact(NBody craft) => ctx.Uplinks.Contact(craft);

    // Only the visible page and inspector need forecasts. Worker inputs contain no Unity objects.
    internal sealed class ContactStrip
    {
        internal const int Step = 30, Count = 180;
        internal readonly bool[] Samples = new bool[Count + 1];
        internal int Valid;
        internal double Epoch;

        internal static ContactStrip Predict(CoastPath path, double mu, double epoch, CoverageMask mask,
            double3[] normals, double3[] surfaces, CancellationToken token, StationRule[] rules=null)
        {
            var strip = new ContactStrip { Epoch = epoch };
            for (int i = 0; i <= Count; i++)
            {
                token.ThrowIfCancellationRequested();
                int seconds = i * Step;
                if (!path.At(mu, seconds, out var p)) break;
                double angle = math.radians(BodyPhysicsStepper.EarthRotationRate * seconds);
                double c = Math.Cos(angle), s = Math.Sin(angle);
                var local = new double3(c*p.x + s*p.z, p.y, -s*p.x + c*p.z);
                for (int j = 0; j < normals.Length; j++)
                    if (rules==null ? mask.Linked(local,normals[j],surfaces[j]) : rules[j].Linked(local,normals[j],surfaces[j],seconds))
                    {
                        strip.Samples[i] = true;
                        break;
                    }
                strip.Valid++;
            }
            return strip;
        }

        // Coasting forecast only. This is a possible pass, never a channel reservation.
        internal double NextWindow(double now)
        {
            int first=Math.Max(0,(int)Math.Ceiling((now-Epoch)/Step));
            for(int i=first;i<Valid;i++)
                if (Samples[i]) return Epoch+i*Step;
            return double.PositiveInfinity;
        }

        internal string Transition(double now, bool linked)
        {
            int first = Math.Max(1, (int)Math.Floor((now - Epoch) / Step) + 1);
            for (int i = first; i < Valid; i++)
                if (Samples[i] != linked)
                    return (linked ? "LOS  " : "AOS  ") + FleetClock(Epoch + i * Step - now);
            return Valid <= first ? "Unavailable" : linked ? "In view" : "No pass";
        }
    }

    private static string FleetClock(double seconds)
    {
        if (!double.IsFinite(seconds) || seconds < 0 || seconds > 1e10) return "-";
        var span = TimeSpan.FromSeconds(Math.Ceiling(seconds));
        return $"{(int)span.TotalHours:00}:{span.Minutes:00}:{span.Seconds:00}";
    }

    private sealed class FleetForecast
    {
        private readonly GroundTrackMap map;
        private readonly Dictionary<string, ContactStrip> strips = new();
        private Task<Dictionary<string, ContactStrip>> job;
        private CancellationTokenSource cancel;
        private float retry;
        internal FleetForecast(GroundTrackMap map) => this.map = map;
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

        internal void Update(IEnumerable<NBody> visible, double now)
        {
            if (map.Stations.Count == 0) return;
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
            var central = map.ctx.BodyService.CentralBody;
            var local = Quaternion.Inverse(central.transform.rotation);
            var paths = new Dictionary<string, CoastPath>();
            bool dirty = false;
            foreach (var b in visible)
            {
                if (!b || paths.ContainsKey(b.ScenarioId)) continue;
                var old = Get(b);
                dirty |= old == null || now - old.Epoch >= ContactStrip.Step || now < old.Epoch;
                paths.Add(b.ScenarioId, new CoastPath(
                    (local * (b.state.position - central.state.position).ToVector3()).ToDouble3(),
                    (local * (b.state.velocity - central.state.velocity).ToVector3()).ToDouble3(), b));
            }
            if (!dirty) return;
            var normals = new double3[map.Stations.Count];
            var surfaces = new double3[normals.Length];
            for (int i = 0; i < normals.Length; i++)
            {
                normals[i] = map.Stations[i].ToDouble3();
                surfaces[i] = Wgs84.Surface(normals[i], central.radius);
            }
            var rules=map.StationRules();
            var mask = map.Mask;
            double mu = PhysicsConstants.GDouble * central.TotalMassKilograms;
            cancel = new CancellationTokenSource();
            var token = cancel.Token;
            job = Task.Run(() =>
            {
                var result = new Dictionary<string, ContactStrip>();
                foreach (var pair in paths)
                    result.Add(pair.Key, ContactStrip.Predict(pair.Value, mu, now, mask, normals, surfaces, token,rules));
                return result;
            }, token);
        }
    }
}
