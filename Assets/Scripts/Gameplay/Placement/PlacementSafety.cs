using System;
using Unity.Mathematics;
using UnityEngine;

/// <summary>Numeric and physical limits shared by placement previews and spawn boundaries.</summary>
public static class PlacementSafety
{
    public const float MaxDistanceUnits = SimulationLimits.MaxBodyDistanceUnits;
    public const float MaxVelocityUnitsPerSecond = SimulationLimits.MaxPlacementSpeedUnitsPerSecond; // 100 km/s; manual escape trajectories are allowed.

    public static bool IsFinite(Vector3 v) => float.IsFinite(v.x) && float.IsFinite(v.y) && float.IsFinite(v.z);

    public static bool TryValidateVelocity(Vector3 velocity, out string error)
    {
        if (!IsFinite(velocity) || velocity.sqrMagnitude > MaxVelocityUnitsPerSecond * MaxVelocityUnitsPerSecond)
        {
            error = $"Velocity must be finite and no greater than {SimulationLimits.MaxPlacementSpeedKmPerSecond:0.###} km/s.";
            return false;
        }
        if (velocity.sqrMagnitude <= SimulationLimits.MinPlacementSpeedSquared)
        {
            error = "Set a non-zero velocity before launching this satellite.";
            return false;
        }
        error = null;
        return true;
    }

    public static bool TryValidatePosition(Vector3 position, double minimum, double maximum, out string error)
    {
        double distanceSquared = (double)position.x * position.x + (double)position.y * position.y + (double)position.z * position.z;
        if (!IsFinite(position) || !double.IsFinite(minimum) || !double.IsFinite(maximum) ||
            distanceSquared < minimum * minimum || distanceSquared > maximum * maximum)
        {
            error = $"Position must be finite and between {minimum:0.###} and {maximum:0.###} units from the center.";
            return false;
        }
        error = null;
        return true;
    }

    // Reconstruct the osculating orbit from the state that registration will receive.
    // A valid position alone says nothing about the next apogee or perigee.
    internal static bool TryValidateGeneratedOrbit(PlacementSpawnBuilder.SpawnData spawn, double muMeters,
        double earthRadiusMeters, double metersPerUnit, out string error)
    {
        if (!TryValidateVelocity(spawn.Velocity, out error)) return false;
        double3 r = spawn.ExactPosition * metersPerUnit;
        double3 v = spawn.ExactVelocity * metersPerUnit;
        double radius = math.length(r);
        if (!(radius > 0) || !double.IsFinite(radius) || !(muMeters > 0) || !double.IsFinite(muMeters))
        {
            error = "Invalid generated orbit state.";
            return false;
        }
        double inverseAxis = 2 / radius - math.lengthsq(v) / muMeters;
        double e = math.length(math.cross(v, math.cross(r, v)) / muMeters - r / radius);
        return TryValidateOrbit(1 / inverseAxis, e, earthRadiusMeters, metersPerUnit, out error);
    }

    public static bool TryValidateOrbit(double a, double e, double earthRadiusMeters, double metersPerUnit, out string error)
    {
        if (!double.IsFinite(a) || !double.IsFinite(e) || a <= 0 || e < 0 || e >= 1 ||
            !double.IsFinite(earthRadiusMeters) || earthRadiusMeters <= 0 ||
            !double.IsFinite(metersPerUnit) || metersPerUnit <= 0)
        {
            error = "Orbit values must be finite, with a > 0 and 0 <= eccentricity < 1.";
            return false;
        }
        double perigee = a * (1 - e);
        double apogee = a * (1 + e);
        if (perigee <= earthRadiusMeters * SimulationLimits.OrbitClearanceRadiusMultiplier)
        {
            error = "Orbit intersects Earth or its placement clearance. Increase 'a' or reduce eccentricity.";
            return false;
        }
        if (!double.IsFinite(apogee) || apogee >= MaxDistanceUnits * metersPerUnit)
        {
            error = $"Orbit must remain below {MaxDistanceUnits * metersPerUnit / SimulationUnits.MetersPerKilometer:N0} km from Earth's center. Reduce 'a' or eccentricity.";
            return false;
        }
        error = null;
        return true;
    }
}
