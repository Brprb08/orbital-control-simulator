using System;
using UnityEngine;

// Earth equatorial axes, mapped through FrameUtils' convention (ECI X,Z,Y).
// USNO low-precision solar coordinates and GMST, approximating UT1 and TT by UTC.
// https://aa.usno.navy.mil/faq/sun_approx  https://aa.usno.navy.mil/faq/GAST
internal sealed class SimulationSky
{
    private static readonly DateTime J2000 = new(2000, 1, 1, 12, 0, 0, DateTimeKind.Utc);
    private const double Rad = Math.PI / 180;
    internal const double GreenwichDegreesPerDay = 15 * 24.065709824279;
    internal const float EarthRotationRate = (float)(GreenwichDegreesPerDay / 86400);
    private readonly BodyRuntimeCoordinator runtime;
    internal readonly Light Sun;
    private readonly Quaternion sceneLight;
    private DateTime anchor;
    private double anchorSeconds;
    private Quaternion anchorRotation;
    internal bool Sidereal { get; private set; }
    internal bool DynamicSun { get; private set; }
    internal DateTime Utc => UtcAt(runtime.SimulationTimeSeconds);

    internal DateTime UtcAt(double seconds)
    {
        double ticks = (seconds - anchorSeconds) * TimeSpan.TicksPerSecond;
        if (ticks >= DateTime.MaxValue.Ticks - anchor.Ticks) return DateTime.SpecifyKind(DateTime.MaxValue, DateTimeKind.Utc);
        if (ticks <= -anchor.Ticks) return DateTime.SpecifyKind(DateTime.MinValue, DateTimeKind.Utc);
        return anchor.AddTicks((long)Math.Round(ticks));
    }

    internal SimulationSky(BodyRuntimeCoordinator runtime, Light sun, DateTime utc)
    {
        this.runtime = runtime;
        Sun = sun;
        sceneLight = sun ? sun.transform.rotation : Quaternion.identity;
        Set(utc, true, true);
    }

    internal static Light FindSun()
    {
        if (RenderSettings.sun && RenderSettings.sun.isActiveAndEnabled) return RenderSettings.sun;
        foreach (var light in UnityEngine.Object.FindObjectsByType<Light>(FindObjectsSortMode.None))
            if (light.type == LightType.Directional && light.isActiveAndEnabled) return light;
        return null;
    }

    internal void Set(DateTime utc, bool sidereal, bool dynamicSun)
    {
        anchor = utc;
        anchorSeconds = runtime.SimulationTimeSeconds;
        anchorRotation = runtime.CentralBody.transform.rotation;
        Sidereal = sidereal;
        DynamicSun = dynamicSun;
        if (Sun && !dynamicSun) Sun.transform.rotation = sceneLight;
        Refresh();
    }

    internal void Refresh()
    {
        var earth = runtime.CentralBody;
        if (!earth) return;
        earth.transform.rotation = RotationAt(runtime.SimulationTimeSeconds);
        if (Sun && DynamicSun) Sun.transform.rotation = Quaternion.LookRotation(-Direction(Utc), Vector3.up);
    }

    // Observers sample inside a physics tick, before the visual globe is refreshed.
    // Greenwich lies on local -X. Positive east goes from world +X toward +Z.
    internal Quaternion RotationAt(double seconds)
    {
        double elapsed = seconds - anchorSeconds;
        if (!Sidereal)
            return Quaternion.AngleAxis((float)(-elapsed * EarthRotationRate % 360), Vector3.up) * anchorRotation;
        return Quaternion.AngleAxis((float)(180 - Greenwich(UtcAt(seconds))), Vector3.up);
    }

    private static double Wrap(double degrees) => degrees - 360 * Math.Floor(degrees / 360);

    internal static double Greenwich(DateTime utc) =>
        Wrap(15 * 18.697375 + GreenwichDegreesPerDay * (utc - J2000).TotalDays);

    internal static Vector3 Direction(DateTime utc)
    {
        double d = (utc - J2000).TotalDays;
        double g = Rad * Wrap(357.529 + .98560028 * d);
        double longitude = Rad * Wrap(280.459 + .98564736 * d + 1.915 * Math.Sin(g) + .020 * Math.Sin(2 * g));
        double obliquity = Rad * (23.439 - .00000036 * d);
        return new Vector3((float)Math.Cos(longitude), (float)(Math.Sin(longitude) * Math.Sin(obliquity)),
            (float)(Math.Sin(longitude) * Math.Cos(obliquity)));
    }

    // Mean solar time at the northbound equator crossing. The actual Sun
    // leads or trails the mean Sun seasonally (equation of time).
    internal static double NodeLongitude(DateTime utc, double hours) =>
        Wrap(Greenwich(utc) + 15 * (hours - utc.TimeOfDay.TotalHours));

    internal static bool TryInclination(double axisMeters, double eccentricity, out double inclination)
    {
        inclination = 0;
        if (!(axisMeters > 0 && eccentricity >= 0 && eccentricity < 1)) return false;
        double p = axisMeters * (1 - eccentricity * eccentricity);
        double motion = Math.Sqrt(PhysicsConstants.EarthMuMeters / (axisMeters * axisMeters * axisMeters));
        double rate = 1.5 * PhysicsConstants.EarthJ2 * motion * Math.Pow(PhysicsConstants.EarthRadiusMeters / p, 2);
        double cosine = -(.98564736 * Rad / 86400) / rate;
        if (!double.IsFinite(cosine) || cosine <= -1) return false;
        inclination = Math.Acos(cosine) / Rad;
        return true;
    }
}
