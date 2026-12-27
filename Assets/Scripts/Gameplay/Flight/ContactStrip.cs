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

    internal static ContactStrip Predict(CoastPath path, double mu, double epoch,
        GroundStations.Sample[] stations, CancellationToken token)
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
            for (int j = 0; j < stations.Length; j++)
                if (stations[j].Linked(local,seconds))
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
}
