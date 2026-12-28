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

    private static int LinkAt(ref CoastPath path, double mu, int seconds, GroundStations.Sample[] stations)
    {
        if (!path.At(mu, seconds, out var p)) return -2;
        double angle = math.radians(BodyPhysicsStepper.EarthRotationRate * seconds);
        double c = Math.Cos(angle), s = Math.Sin(angle);
        var local = new double3(c*p.x + s*p.z, p.y, -s*p.x + c*p.z);
        for (int j = 0; j < stations.Length; j++)
            if (stations[j].Linked(local, seconds)) return j;
        return -1;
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
