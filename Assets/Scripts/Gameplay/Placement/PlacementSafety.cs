using System;
using System.Collections.Generic;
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

    // Compare physical spheres at the placement epoch before registering or moving any member.
    internal static bool ClearAtEpoch(IReadOnlyList<ConstellationGenerator.MemberSpawn> proposed,
        BodyService bodies, out string error, List<NBody> replaced = null, NBody[] assigned = null)
    {
        return CheckLayout(proposed, bodies, out error, out _, replaced, assigned);
    }

    internal static bool CheckLayout(IReadOnlyList<ConstellationGenerator.MemberSpawn> proposed,
        BodyService bodies, out string error, out double closestMeters, List<NBody> replaced = null, NBody[] assigned = null)
    {
        return CheckSeparation(proposed, bodies.Bodies, bodies.CentralBody.state.position, out error,
            out closestMeters, replaced, assigned);
    }

    // Mission designs launch in a new scene, independent of the current sandbox.
    internal static bool ClearWithinFleet(IReadOnlyList<ConstellationGenerator.MemberSpawn> proposed, out string error) =>
        CheckSeparation(proposed, Array.Empty<NBody>(), default, out error, out _, null, null);

    private static bool CheckSeparation(IReadOnlyList<ConstellationGenerator.MemberSpawn> proposed,
        IReadOnlyList<NBody> existingBodies, double3 center, out string error, out double closestMeters,
        List<NBody> replaced, NBody[] assigned)
    {
        var radii = new double[proposed.Count];
        for (int i = 0; i < radii.Length; i++)
            radii[i] = assigned != null && assigned[i] ? assigned[i].radius :
                SatelliteSizing.DefaultPhysicalRadiusMeters / SimulationUnits.MetersPerUnit;
        int pairs = 0;
        double closestSquared = double.PositiveInfinity;
        string first = null;
        void Check(int i, double3 position, double otherRadius, string name)
        {
            var a = proposed[i].Spawn;
            double limit = radii[i] + otherRadius;
            double square = math.distancesq(a.ExactPosition, position);
            closestSquared = math.min(closestSquared, square);
            if (square > limit * limit) return;
            pairs++;
            first ??= $"{a.Name} and {name}";
        }
        for (int i = 0; i < proposed.Count; i++)
            for (int j = 0; j < i; j++)
                Check(i, proposed[j].Spawn.ExactPosition, radii[j], proposed[j].Spawn.Name);
        foreach (var existing in existingBodies)
        {
            if (!existing || existing.isCentralBody || replaced?.Contains(existing) == true) continue;
            var relative = existing.state.position - center;
            string name = existing.name;
            for (int i = 0; i < proposed.Count; i++)
                Check(i, relative, existing.radius, name);
        }
        closestMeters = math.sqrt(closestSquared) * SimulationUnits.MetersPerUnit;
        string noun = pairs == 1 ? "pair" : "pairs";
        error = pairs == 0 ? null : $"{pairs} overlapping {noun} at launch. {first}. Change spacing or phase.";
        return pairs == 0;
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
