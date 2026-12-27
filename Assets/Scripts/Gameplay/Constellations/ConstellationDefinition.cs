using System;

/// <summary>
/// User-facing orbital layout for a Walker-style constellation.
/// Angles are degrees; semi-major axis is meters.
/// </summary>
public readonly struct ConstellationDefinition
{
    public readonly string NamePrefix;
    public readonly double Mass; // Dry mass per satellite, kilograms.
    public readonly double FuelMassKg;
    public readonly double SemiMajorAxisMeters;
    public readonly double Eccentricity;
    public readonly double InclinationDeg;
    public readonly double ArgumentOfPerigeeDeg;
    public readonly double RaanStartDeg;
    public readonly double RaanSpreadDeg;
    public readonly int Planes;
    public readonly int SatellitesPerPlane;
    public readonly int WalkerPhase;
    public readonly double TrueAnomalyOffsetDeg;
    internal readonly bool LegacyAngleSpacing;

    public int TotalSatellites => checked(Planes * SatellitesPerPlane);

    internal double WalkerTurns(int slot, int plane) =>
        slot / (double)SatellitesPerPlane + plane * (double)(WalkerPhase % TotalSatellites) / TotalSatellites;

    // Only differences between assigned phases matter. Old ellipses started
    // at equal geometric angles, so recover each slot's original time phase.
    internal double SlotTurns(int slot, int plane)
    {
        double turns = WalkerTurns(slot, plane);
        if (!LegacyAngleSpacing) return turns;
        double angle = (TrueAnomalyOffsetDeg % 360 + 360 * turns) % 360;
        return KeplerUtils.MeanFromTrue(Eccentricity, angle * Math.PI / 180) / (2 * Math.PI);
    }

    public ConstellationDefinition(
        string namePrefix,
        double mass,
        double semiMajorAxisMeters,
        double eccentricity,
        double inclinationDeg,
        double argumentOfPerigeeDeg,
        double raanStartDeg,
        double raanSpreadDeg,
        int planes,
        int satellitesPerPlane,
        int walkerPhase,
        double trueAnomalyOffsetDeg,
        double fuelMassKg = SimulationLimits.DefaultSatelliteFuelMassKg,
        bool legacyAngleSpacing = false)
    {
        NamePrefix = namePrefix;
        Mass = mass;
        FuelMassKg = fuelMassKg;
        SemiMajorAxisMeters = semiMajorAxisMeters;
        Eccentricity = eccentricity;
        InclinationDeg = inclinationDeg;
        ArgumentOfPerigeeDeg = argumentOfPerigeeDeg;
        RaanStartDeg = raanStartDeg;
        RaanSpreadDeg = raanSpreadDeg;
        Planes = planes;
        SatellitesPerPlane = satellitesPerPlane;
        WalkerPhase = walkerPhase;
        TrueAnomalyOffsetDeg = trueAnomalyOffsetDeg;
        LegacyAngleSpacing = legacyAngleSpacing && eccentricity > 0 && (planes > 1 || satellitesPerPlane > 1);
    }
}
