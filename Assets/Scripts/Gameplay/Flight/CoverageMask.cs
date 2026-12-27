using System;
using Unity.Mathematics;
using UnityEngine;

// A circular nadir beam and a uniform station elevation mask on WGS84.
internal readonly struct CoverageMask
{
    internal readonly float Width, Elevation;
    private readonly double sinBeam, cosBeam, sinElevation, cosElevation;

    internal CoverageMask(float fullWidth, float elevation)
    {
        Width=fullWidth;
        Elevation=elevation;
        double half = fullWidth * Math.PI / 360;
        sinBeam = Math.Sin(half);
        cosBeam = Math.Cos(half);
        sinElevation = Math.Sin(elevation * Math.PI / 180);
        cosElevation = Math.Cos(elevation * Math.PI / 180);
    }

    internal bool Linked(Vector3 p, Vector3 up, float radius) =>
        Linked(p.ToDouble3(), up.ToDouble3(), radius);

    internal bool Linked(double3 p, double3 up, float radius) =>
        Linked(p, up, Wgs84.Surface(up, radius));

    internal bool Linked(double3 p, double3 up, double3 site)
    {
        var line = p - site;
        double length = math.length(line);
        return math.dot(line, up) > sinElevation * length &&
            math.dot(p, line) > cosBeam * math.length(p) * length;
    }

    internal bool InBeam(Vector3 p, Vector3 line) =>
        Vector3.Dot(p, line) > cosBeam * p.magnitude * line.magnitude;

    // Compare satellite dot stationUp with distance * cos(geocentric coverage angle).
    // A beam wider than the apparent disc stops at the geometric horizon.
    internal float Beam(float distance, float radius)
    {
        double x = distance * sinBeam / radius;
        if (x >= 1 || distance <= radius) return radius;
        return (float)(distance * (cosBeam * Math.Sqrt(1 - x * x) + x * sinBeam));
    }

    internal float Limit(float distance, float radius)
    {
        float beam = Beam(distance, radius);
        if (sinElevation == 0 || distance <= radius) return beam;
        double adjacent = radius * cosElevation;
        double elevation = adjacent * cosElevation + sinElevation *
            Math.Sqrt((double)distance * distance - adjacent * adjacent);
        return Math.Max(beam, (float)elevation);
    }
}
