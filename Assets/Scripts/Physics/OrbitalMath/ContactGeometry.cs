using System;
using Unity.Mathematics;

// Shared by the live solver, coast screening and trajectory prediction. Inputs
// are endpoint positions and velocities in the same frame and simulation units.
public static class ContactGeometry
{
    // Geometric tolerance in simulation units (0.1 mm) for curve subdivision.
    public const double ContactTolerance = 1e-8;

    // Project the four Bezier controls onto the initial separation. If
    // even the nearest projection clears the sphere, so does the whole
    // cubic. Fall through to the detailed test at the numerical margin.
    public static bool ArcClearsSphere(double3 p, double3 v, double3 q, double3 w,
        double duration, double radius)
    {
        double third = duration / 3;
        double pp = math.lengthsq(p);
        double low = math.min(pp + math.min(0, math.dot(p, v) * third),
            math.dot(p, q) - math.max(0, math.dot(p, w) * third));
        double limit = radius + ContactTolerance;
        return low > 0 && low * low > pp * limit * limit;
    }

    // Flight and the unpowered orbit preview use the same first-entry test.
    public static bool RelativeContact(double3 r0, double3 v0, double3 r3, double3 v3,
        double duration, double radius, out double fraction)
    {
        if (ArcClearsSphere(r0, v0, r3, v3, duration, radius))
        {
            fraction = 0;
            return false;
        }
        double3 r1 = r0 + v0 * (duration / 3);
        double3 r2 = r3 - v3 * (duration / 3);
        return ContactOnCurve(r0, r1, r2, r3, radius, 0, 1, out fraction);
    }

    public static bool ContactOnCurve(double3 p0, double3 p1, double3 p2, double3 p3,
        double radius, double begin, double end, out double fraction)
    {
        fraction = 0;
        double3 min = math.min(math.min(p0, p1), math.min(p2, p3));
        double3 max = math.max(math.max(p0, p1), math.max(p2, p3));
        // The closest point of the control box can reject an entire arc,
        // including diagonal passes outside a large sphere.
        if (math.lengthsq(math.clamp(double3.zero, min, max)) > radius * radius)
            return false;
        double chordDeviation = Math.Max(math.distance(p1, math.lerp(p0, p3, 1.0 / 3)),
            math.distance(p2, math.lerp(p0, p3, 2.0 / 3)));
        if (chordDeviation > ContactTolerance && end - begin > 1e-12)
        {
            // De Casteljau subdivision retains the cubic while narrowing its time interval.
            double3 a = (p0 + p1) / 2;
            double3 b = (p1 + p2) / 2;
            double3 c = (p2 + p3) / 2;
            double3 d = (a + b) / 2;
            double3 e = (b + c) / 2;
            double3 middle = (d + e) / 2;
            double time = (begin + end) / 2;
            return ContactOnCurve(p0, a, d, middle, radius, begin, time, out fraction) ||
                ContactOnCurve(middle, e, c, p3, radius, time, end, out fraction);
        }
        // Entry root, not the time of closest approach. The padding bounds the
        // curve-to-chord chordDeviation and is at most 0.1 mm per native step.
        double3 travel = p3 - p0;
        double initialDistanceErrorSquared = math.lengthsq(p0) - (radius + chordDeviation) * (radius + chordDeviation);
        if (initialDistanceErrorSquared <= 0)
        {
            fraction = begin;
            return true;
        }
        double travelLengthSquared = math.lengthsq(travel);
        double initialTravelDot = math.dot(p0, travel);
        double discriminant = initialTravelDot * initialTravelDot - travelLengthSquared * initialDistanceErrorSquared;
        if (!(travelLengthSquared > 0) || initialTravelDot >= 0 || discriminant < 0)
            return false;
        // Rationalized entry root avoids subtracting nearly equal values at contact.
        double entryFraction = initialDistanceErrorSquared / (-initialTravelDot + Math.Sqrt(discriminant));
        if (entryFraction < 0 || entryFraction > 1)
            return false;
        fraction = begin + (end - begin) * entryFraction;
        return true;
    }

    public static double3 Hermite(double3 p0, double3 v0, double3 p1, double3 v1,
        double duration, double t)
    {
        // Cubic Hermite interpolation matches positions and velocities at both endpoints.
        double t2 = t * t;
        double t3 = t2 * t;
        return (2 * t3 - 3 * t2 + 1) * p0 + (t3 - 2 * t2 + t) * duration * v0 +
            (-2 * t3 + 3 * t2) * p1 + (t3 - t2) * duration * v1;
    }
}
