using System;
using System.Threading;
using Unity.Mathematics;

// Time samples for one coasting spacecraft, independent of the map and display refresh.
internal sealed class ContactStrip
{
    internal const int Step = 30, Count = 180, Horizon = Step * Count;
    internal readonly bool[] Samples = new bool[Count + 1];
    internal int Valid;
    internal double Epoch;

    // Only the selected pending upload needs the longer search. A missing result
    // is distinct from a failed propagation or a complete day without a link.
    internal double? FirstAt;
    internal int FirstSiteIndex;

    private static int LinkAt(ref CoastPath path, double mu, double seconds, GroundStations.Sample[] stations)
    {
        if (!path.At(mu, seconds, out var p)) return -2;
        double angle = math.radians(BodyPhysicsStepper.EarthRotationRate * seconds);
        double c = Math.Cos(angle), s = Math.Sin(angle);
        var local = new double3(c*p.x + s*p.z, p.y, -s*p.x + c*p.z);
        for (int j = 0; j < stations.Length; j++)
            if (stations[j].Linked(local, seconds)) return j;
        return -1;
    }

    // If already connected, wait for loss and reacquisition. Search on the same
    // cadence as the network forecast, then refine the first detected transition.
    internal static double NextAcquisition(CoastPath path, double mu, GroundStations.Sample[] sites,
        double horizon, CancellationToken token)
    {
        int previous = LinkAt(ref path, mu, 0, sites);
        double start = 0;
        while (start < horizon && previous != -2)
        {
            token.ThrowIfCancellationRequested();
            double end = Math.Min(start + NetworkForecast.SampleSeconds, horizon);
            var before = path;
            int current = LinkAt(ref path, mu, end, sites);
            if (previous == -1 && current >= 0)
            {
                double hi = end;
                while (hi - start > .01)
                {
                    var sample = before;
                    double mid = (start + hi) / 2;
                    int link = LinkAt(ref sample, mu, mid, sites);
                    if (link == -2) return double.NaN;
                    if (link >= 0) hi = mid;
                    else start = mid;
                }
                // Aim just inside the pass, allowing for rotation and propagation roundoff.
                return Math.Min(end, hi + .1);
            }
            previous = current;
            start = end;
        }
        return previous == -2 ? double.NaN : double.PositiveInfinity;
    }

    internal static ContactStrip Predict(CoastPath path, double mu, double epoch,
        GroundStations.Sample[] stations, CancellationToken token, bool findFirst = false)
    {
        var strip = new ContactStrip { Epoch = epoch };
        var search = path;
        for (int i = 0; i <= Count; i++)
        {
            token.ThrowIfCancellationRequested();
            int site = LinkAt(ref path, mu, i * Step, stations);
            if (site == -2) break;
            strip.Samples[i] = site >= 0;
            strip.Valid++;
        }
        if (!findFirst) return strip;
        strip.FirstAt = double.PositiveInfinity;
        for (int t = 0; t < NetworkForecast.HorizonSeconds; t += NetworkForecast.SampleSeconds)
        {
            token.ThrowIfCancellationRequested();
            int site = LinkAt(ref search, mu, t, stations);
            if (site == -1) continue;
            strip.FirstAt = site < 0 ? double.NaN : epoch + t;
            strip.FirstSiteIndex = site;
            break;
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
}
