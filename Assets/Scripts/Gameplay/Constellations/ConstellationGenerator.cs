using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Converts a constellation definition into individual satellite spawn states.
/// This class has no Unity scene side effects, which keeps generation testable.
/// </summary>
public static class ConstellationGenerator
{
    public const int DefaultMaxSatellites = SimulationLimits.DefaultMaxConstellationSatellites;

    public readonly struct MemberSpawn
    {
        public readonly PlacementSpawnBuilder.SpawnData Spawn;
        public readonly int PlaneIndex;
        public readonly int SlotIndex;
        public readonly int MemberIndex;

        public MemberSpawn(
            PlacementSpawnBuilder.SpawnData spawn,
            int planeIndex,
            int slotIndex,
            int memberIndex)
        {
            Spawn = spawn;
            PlaneIndex = planeIndex;
            SlotIndex = slotIndex;
            MemberIndex = memberIndex;
        }
    }

    public static IReadOnlyList<MemberSpawn> Generate(
        ConstellationDefinition definition,
        double mu,
        double metersPerUnit,
        int maxSatellites = DefaultMaxSatellites)
    {
        if (!NBody.IsValidMassComposition(definition.Mass, definition.FuelMassKg))
            throw new ArgumentException("Invalid constellation dry/fuel mass.");
        if (definition.Planes <= 0)
            throw new ArgumentException("Plane count must be greater than zero.");

        if (definition.SatellitesPerPlane <= 0)
            throw new ArgumentException("Satellites per plane must be greater than zero.");

        long requested = (long)definition.Planes * definition.SatellitesPerPlane;
        if (maxSatellites <= 0 || requested > maxSatellites)
            throw new ArgumentException($"Constellation cannot exceed {maxSatellites} satellites.");
        var spawns = new List<MemberSpawn>((int)requested);
        double start = definition.TrueAnomalyOffsetDeg % 360;
        double e = definition.Eccentricity;
        bool timeSpaced = e > 0 && !definition.LegacyAngleSpacing;
        double startMean = timeSpaced ? KeplerUtils.MeanFromTrue(e, start * Math.PI / 180) : 0;

        for (int plane = 0; plane < definition.Planes; plane++)
        {
            double raanDeg = (definition.RaanStartDeg % 360.0) +
                             (definition.RaanSpreadDeg / definition.Planes) * plane;

            for (int slot = 0; slot < definition.SatellitesPerPlane; slot++)
            {
                int memberIndex = spawns.Count + 1;
                // The offset still locates the first spacecraft in true anomaly.
                // Slot and inter-plane phase offsets are fractions of a period.
                double turns = definition.WalkerTurns(slot, plane);
                double trueAnomalyDeg = timeSpaced && turns % 1 != 0
                    ? KeplerUtils.TrueFromMean(e, startMean + 2 * Math.PI * (turns % 1)) * 180 / Math.PI
                    : WrapDegrees(start + 360 * turns);

                var (rEci, vEci) = KeplerUtils.FromElements(
                    definition.SemiMajorAxisMeters,
                    definition.Eccentricity,
                    definition.InclinationDeg,
                    raanDeg,
                    definition.ArgumentOfPerigeeDeg,
                    trueAnomalyDeg,
                    mu
                );

                string name = BuildMemberName(definition.NamePrefix, plane, slot);
                var spawn = new PlacementSpawnBuilder.SpawnData(
                    name,
                    definition.Mass,
                    FrameUtils.EciToSimulation(rEci, metersPerUnit),
                    FrameUtils.EciToSimulation(vEci, metersPerUnit),
                    definition.FuelMassKg
                );

                spawns.Add(new MemberSpawn(spawn, plane, slot, memberIndex));
            }
        }

        return spawns;
    }

    private static string BuildMemberName(string prefix, int planeIndex, int slotIndex)
    {
        return $"{prefix} P{planeIndex + 1:D2}-{slotIndex + 1:D2}";
    }

    private static double WrapDegrees(double degrees)
    {
        degrees %= 360.0;
        if (degrees < 0.0)
            degrees += 360.0;

        return degrees;
    }
}
