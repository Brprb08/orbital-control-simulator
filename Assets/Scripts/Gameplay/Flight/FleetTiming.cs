using System;
using Unity.Mathematics;

internal enum FleetTiming { Simultaneous, Position, Ascending, Descending, Apogee, Perigee, Reference, ReferenceAltitude, Receipt, AfterReceipt, Coordinated, Formation }

internal static class FleetEvents
{
    internal const string Circular = "Circular orbit has no distinct apsides";
    internal const string Equatorial = "Equatorial orbit has no distinct nodes";
    internal const string NoCrossing = "No crossing within the available coast.";

    // Argument of latitude, measured in the direction of flight from the ascending node.
    // Equatorial orbits use the projection of +X as their origin.
    internal static double3 Origin(double3 normal)
    {
        var node = math.cross(new double3(0,1,0), normal);
        if (math.lengthsq(node) > 1e-12) return math.normalize(node);
        return math.normalize(new double3(1,0,0) - normal * normal.x);
    }

    internal static string Find(NBody body, NBody earth, double mass, double3 r, double3 v,
        double epoch, double earliest, double deadline, FleetTiming mode, double degrees,
        out double start, out double3 point, out double3 speed)
    {
        start = earliest;
        point = speed = default;
        double mu = PhysicsConstants.GDouble * earth.TotalMassKilograms;
        var coast = new CoastPath(r,v,body,mass);
        double t = earliest - epoch, limit = deadline - epoch;
        if (t < 0 || t > limit || !coast.At(mu,t,out r,out v) || math.length(r) <= earth.radius)
            return "No valid coast within 48 h";
        double a = 1 / (2 / math.length(r) - math.lengthsq(v) / mu);
        var h = math.cross(r,v);
        if (!(a > 0 && math.lengthsq(h) > 1e-12)) return "Requires a bound orbit";
        bool apsis = mode == FleetTiming.Apogee || mode == FleetTiming.Perigee;
        double period = 2 * Math.PI * Math.Sqrt(a*a*a / mu);
        if (apsis)
        {
            double eccentricity = math.length(math.cross(v, h) / mu - math.normalize(r));
            if (CoastApsides.NeedsScan(a, eccentricity, body.J2Scale))
            {
                var path = new CoastPath(r, v, body, mass);
                if (!CoastApsides.TryFind(path, mu, earth.radius, period, out var turns))
                    return "Coast ends before event";
                if (!turns.Resolved) return Circular;
                double offset = mode == FleetTiming.Apogee ? turns.HighTime : turns.LowTime;
                start = earliest + offset;
                if (start > deadline) return NoCrossing;
                return path.At(mu, offset, out point, out speed) ? null : "Event prediction failed";
            }
            if (eccentricity < OrbitalCalculations.SmallEccentricity) return Circular;
        }
        if ((mode == FleetTiming.Ascending || mode == FleetTiming.Descending) &&
            math.lengthsq(h.xz) <= 1e-12 * math.lengthsq(h)) return Equatorial;
        double angle = degrees * Math.PI / 180;
        double sin = Math.Sin(angle), cos = Math.Cos(angle);
        double Signal(double3 p, double3 u)
        {
            if (apsis) return math.dot(p,u) * (mode == FleetTiming.Perigee ? 1 : -1);
            if (mode == FleetTiming.Ascending) return p.y;
            if (mode == FleetTiming.Descending) return -p.y;
            var normal = math.normalize(math.cross(p,u));
            var x = Origin(normal);
            return math.dot(p,math.cross(normal,x)) * cos - math.dot(p,x) * sin;
        }

        limit = Math.Min(limit,t + 1.25 * period);
        double left = Signal(r,v);
        // Restrict angular travel near periapsis and refine only a rising crossing.
        for (int i=0; i<512 && t<limit; i++)
        {
            var before = coast;
            double step = Math.Min(period/64, .08 * math.lengthsq(r)/math.length(math.cross(r,v)));
            double next = Math.Min(limit,t+step);
            if (!coast.At(mu,next,out r,out v) || math.length(r) <= earth.radius)
                return "Coast ends before event";
            double right = Signal(r,v);
            if (left <= 0 && right >= 0 && right > left)
            {
                double lo=t, hi=next;
                for (int j=0; j<32 && hi-lo>1e-5; j++)
                {
                    double mid=(lo+hi)*.5;
                    var sample=before;
                    if (!sample.At(mu,mid,out var p,out var u)) return "Event prediction failed";
                    if (Signal(p,u)<0) lo=mid;
                    else hi=mid;
                }
                start=epoch+hi;
                return before.At(mu,hi,out point,out speed) ? null : "Event prediction failed";
            }
            t=next;
            left=right;
        }
        return NoCrossing;
    }
}
