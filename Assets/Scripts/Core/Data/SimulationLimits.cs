/// <summary>
/// Shared application limits. Distances are measured from the central body's center
/// unless explicitly named altitude. Manual placement and orbital clearance are
/// deliberately separate: manual launch may create a re-entry trajectory.
/// </summary>
public static class SimulationLimits
{
    // Shared by sandbox input and scenario files. Placement has narrower dry mass limits.
    public const double MinDryMassKg = 1e-5;
    public const double MaxMassKg = 1e12;
    public const float MinIspSeconds = 0.0001f;
    public const float MaxIspSeconds = 1e10f;
    public const float MaxThrustScale = 1e6f;
    public const float MaxDragAreaM2 = 1e12f;

    public static bool ValidMasses(double dryKg, double fuelKg) =>
        dryKg >= MinDryMassKg && dryKg <= MaxMassKg && fuelKg >= 0 && fuelKg <= MaxMassKg;

    public static bool ValidText(string text, int limit)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > limit) return false;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (char.IsControl(c) || c == '<' || c == '>') return false;
            if (!char.IsSurrogate(c)) continue;
            if (!char.IsSurrogatePair(text, i)) return false;
            i++;
        }
        return true;
    }

    public const float MaxBodyDistanceUnits = 40000f;
    public const float ManualPlacementMinDistanceUnits = 638f;
    public const float ManualPlacementMaxDistanceUnits = 5000f;
    public const double OrbitClearanceRadiusMultiplier = 1.001;
    public const double MinimumTransferAltitudeUnits = 20000.0 / SimulationUnits.MetersPerUnit;
    public const float MaxPlacementSpeedKmPerSecond = 100f;
    public const float MaxPlacementSpeedUnitsPerSecond = MaxPlacementSpeedKmPerSecond / SimulationUnits.KilometersPerUnit;
    public const float MinPlacementSpeedSquared = 1e-6f;
    public const float MinSatelliteMassKg = 500f;
    public const double DefaultSatelliteFuelMassKg = 100.0;
    public const float MaxSatelliteMassKg = 1000000f;
    public const float MinSatelliteRadiusMeters = 2f;
    public const float MaxSatelliteRadiusMeters = 300f;
    public const int DefaultMaxConstellationSatellites = 50;
    public const int MaxSatellites = 1000;
    public static string SatelliteLimitMessage =>
        $"Satellite limit reached ({MaxSatellites:N0}). Remove a satellite to add another.";
}
