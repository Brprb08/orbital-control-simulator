using System;
using System.Collections.Generic;
using TMPro;
using Unity.Mathematics;
using UnityEngine;

/// <summary>
/// Reads placement UI fields and builds validated spawn data for each placement path.
/// </summary>
public sealed class PlacementSpawnBuilder
{
    public readonly struct ManualPlaceholderData
    {
        public readonly string Name;
        public readonly Vector3 Position;
        public readonly Vector3 RadiusMeters;
        public readonly float Mass; // Dry mass in kilograms.
        public readonly double FuelMassKg;

        public ManualPlaceholderData(string name, Vector3 position, Vector3 radiusMeters, float mass,
            double fuelMassKg = SimulationLimits.DefaultSatelliteFuelMassKg)
        {
            Name = name;
            Position = position;
            RadiusMeters = radiusMeters;
            Mass = mass;
            FuelMassKg = fuelMassKg;
        }
    }

    public readonly struct SpawnData
    {
        public readonly string Name;
        public readonly double Mass; // Dry mass in kilograms.
        public readonly double FuelMassKg;
        // Only visual previews and prefab transforms need the float projections.
        public readonly double3 ExactPosition, ExactVelocity;
        public Vector3 Position => ExactPosition.ToVector3();
        public Vector3 Velocity => ExactVelocity.ToVector3();

        public SpawnData(string name, double mass, Vector3 position, Vector3 velocity,
            double fuelMassKg = SimulationLimits.DefaultSatelliteFuelMassKg)
            : this(name, mass, position.ToDouble3(), velocity.ToDouble3(), fuelMassKg) { }

        public SpawnData(string name, double mass, double3 position, double3 velocity,
            double fuelMassKg = SimulationLimits.DefaultSatelliteFuelMassKg)
        {
            Name = name;
            Mass = mass;
            FuelMassKg = fuelMassKg;
            ExactPosition = position;
            ExactVelocity = velocity;
        }
    }

    public readonly struct TleSpawnData
    {
        public readonly SpawnData Spawn;
        public readonly DateTime WhenUtc;
        public readonly DateTime EpochUtc;

        internal TleSpawnData(SpawnData spawn, DateTime whenUtc, DateTime epochUtc)
        {
            Spawn = spawn;
            WhenUtc = whenUtc;
            EpochUtc = epochUtc;
        }
    }

    public readonly struct ConstellationSpawnData
    {
        public readonly ConstellationDefinition Definition;
        public readonly IReadOnlyList<ConstellationGenerator.MemberSpawn> Members;

        public ConstellationSpawnData(
            ConstellationDefinition definition,
            IReadOnlyList<ConstellationGenerator.MemberSpawn> members)
        {
            Definition = definition;
            Members = members;
        }
    }

    public static readonly PlacementValidators.RangeF MassRange = new(SimulationLimits.MinSatelliteMassKg, SimulationLimits.MaxSatelliteMassKg);
    public static readonly PlacementValidators.RangeF RadiusClamp = new(
        SatelliteSizing.MinPhysicalRadiusMeters,
        SatelliteSizing.MaxPhysicalRadiusMeters
    );
    public static readonly PlacementValidators.DistanceBoundsF PositionBounds = new(SimulationLimits.ManualPlacementMinDistanceUnits, SimulationLimits.ManualPlacementMaxDistanceUnits);

    private const int MaxSatelliteNameLength = 15;
    private const int MaxConstellationPrefixLength = 12;

    private readonly PlacementFieldsUI fields;
    private readonly Camera mainCamera;
    private readonly SatelliteSpawner satelliteSpawner;
    private readonly double metersPerUnit;
    private readonly double mu;
    private readonly double earthRadiusMeters;

    public PlacementSpawnBuilder(
        PlacementFieldsUI fields,
        Camera mainCamera,
        SatelliteSpawner satelliteSpawner,
        double metersPerUnit,
        double mu,
        double earthRadiusMeters)
    {
        this.fields = fields;
        this.mainCamera = mainCamera;
        this.satelliteSpawner = satelliteSpawner;
        this.metersPerUnit = metersPerUnit;
        this.mu = mu;
        this.earthRadiusMeters = earthRadiusMeters;
    }

    public bool TryBuildManualPlaceholder(out ManualPlaceholderData data, out string error)
    {
        data = default;

        // Manual names historically start at zero.
        if (!PlacementValidators.TryGetName(fields.ObjectNameInputField, "Satellite",
                satelliteSpawner.SatelliteCount, MaxSatelliteNameLength, out string name, out error))
            return false;

        if (!PlacementValidators.TryGetPositionOrDefault(
                fields.PositionInput,
                mainCamera != null ? mainCamera.transform : null,
                10f,
                PositionBounds,
                out Vector3 position,
                out error))
        {
            return false;
        }

        if (!PlacementValidators.TryGetRadius(fields.RadiusInput, RadiusClamp, out Vector3 radius, out error))
            return false;

        if (!TryGetMasses(fields.MassInput, fields.FuelMassInput,
                out float mass, out double fuelKg, out error))
            return false;

        data = new ManualPlaceholderData(name, position, radius, mass, fuelKg);
        return true;
    }

    public bool TryBuildKeplerSpawn(out SpawnData data, out string error)
    {
        data = default;

        if (!PlacementValidators.TryGetName(fields.KepNameInputField, "Kepler Sat",
                satelliteSpawner.NextSatelliteIndex, MaxSatelliteNameLength, out string name, out error))
            return false;

        if (!TryGetMasses(fields.KepMassInputField, fields.KepFuelMassInputField,
                out float mass, out double fuelKg, out error))
            return false;

        if (!PlacementValidators.TryGetDouble(fields.KepADegOrMetersInputField, out double aMeters))
        {
            error = "Invalid semi-major axis 'a'.";
            return false;
        }

        if (!PlacementValidators.TryGetDouble(fields.KepEccInputField, out double e) || e < 0.0 || e >= 1.0)
        {
            error = "Invalid eccentricity 'e'. Use 0 <= e < 1.";
            return false;
        }

        if (!PlacementValidators.TryGetDouble(fields.KepIncDegInputField, out double iDeg) ||
            !PlacementValidators.TryGetDouble(fields.KepRAANDegInputField, out double raanDeg) ||
            !PlacementValidators.TryGetDouble(fields.KepArgPDegInputField, out double argpDeg) ||
            !PlacementValidators.TryGetDouble(fields.KepTrueAnomDegInputField, out double trueAnomDeg))
        {
            error = "Invalid angle(s): i / RAAN / argument of perigee / true anomaly.";
            return false;
        }

        if (!PlacementSafety.TryValidateOrbit(aMeters, e, earthRadiusMeters, metersPerUnit, out error))
            return false;

        try
        {
            var (rEci, vEci) = KeplerUtils.FromElements(
                aMeters,
                e,
                iDeg,
                raanDeg,
                argpDeg,
                trueAnomDeg,
                mu
            );

            data = new SpawnData(
                name,
                mass,
                FrameUtils.EciToSimulation(rEci, metersPerUnit),
                FrameUtils.EciToSimulation(vEci, metersPerUnit),
                fuelKg
            );
            return ValidateSpawn(data, out error);
        }
        catch (Exception ex)
        {
            error = $"Kepler placement failed: {ex.Message}";
            return false;
        }
    }

    public bool TryBuildTleSpawn(out TleSpawnData data, out string error)
    {
        data = default;
        if (!TryBuildImports(out var rows, out error)) return false;
        if (rows.Count != 1) { error = "Expected one satellite."; return false; }
        data = rows[0];
        return true;
    }

    // Validate every record before opening a registration batch. All spacecraft
    // use a single snapshot of simulation UTC, even under high warp.
    internal bool TryBuildImports(out List<TleSpawnData> result, out string error)
    {
        result = null;
        List<GpElements> rows;
        try { rows = fields.ImportRecords(); }
        catch (FormatException ex) { error = ex.Message; return false; }
        int available = satelliteSpawner.RemainingSatelliteSlots;
        if (rows.Count > available)
        {
            error = $"Import needs {rows.Count} slots. Only {available} remain.";
            return false;
        }
        if (!TryGetMasses(fields.TleMassInputField, fields.TleFuelMassInputField,
                out float mass, out double fuelKg, out error)) return false;

        var utc = satelliteSpawner.PlacementUtc;
        string custom = PlacementValidators.GetText(fields.TleNameInputField)?.Trim();
        var prepared = new List<TleSpawnData>(rows.Count);
        foreach (var row in rows)
        {
            string name = string.IsNullOrEmpty(custom) ? row.DisplayName :
                rows.Count == 1 ? custom : $"{custom} {row.Catalog}";
            string prefix = $"Record {prepared.Count + 1} (NORAD {row.Catalog}): ";
            if (!SimulationLimits.ValidText(name, 128))
            {
                error = prefix + "Invalid name or prefix. Use up to 128 characters without angle brackets.";
                return false;
            }
            if (!row.Propagate(utc, out var r, out var v, out var a, out var e))
            {
                error = prefix + $"SGP4 failed at {utc:yyyy-MM-dd HH:mm:ss} UTC. Check the epoch and simulation date.";
                return false;
            }
            var spawn = new SpawnData(name, mass, FrameUtils.EciToSimulation(r, metersPerUnit),
                FrameUtils.EciToSimulation(v, metersPerUnit), fuelKg);
            if (!PlacementSafety.TryValidateOrbit(a, e, earthRadiusMeters, metersPerUnit, out error) ||
                !ValidateSpawn(spawn, out error))
            {
                error = prefix + error;
                return false;
            }
            prepared.Add(new TleSpawnData(spawn, utc, row.Epoch));
        }
        result = prepared;
        error = null;
        return true;
    }

    public bool TryBuildConstellationSpawn(
        int maxSatellites,
        out ConstellationSpawnData data,
        out string error)
    {
        data = default;

        if (!PlacementValidators.TryGetName(fields.ConstellationNamePrefixInputField, "Const",
                satelliteSpawner.NextSatelliteIndex, MaxConstellationPrefixLength, out string prefix, out error))
            return false;

        if (!TryGetMasses(fields.ConstellationMassInputField, fields.ConstellationFuelMassInputField,
                out float mass, out double fuelKg, out error))
            return false;

        if (!PlacementValidators.TryGetDouble(fields.ConstellationSemiMajorAxisInputField, out double aMeters))
        {
            error = "Invalid constellation semi-major axis 'a'.";
            return false;
        }

        if (!PlacementValidators.TryGetDouble(fields.ConstellationEccInputField, out double e) || e < 0.0 || e >= 1.0)
        {
            error = "Invalid constellation eccentricity 'e'. Use 0 <= e < 1.";
            return false;
        }

        if (!PlacementValidators.TryGetDouble(fields.ConstellationIncDegInputField, out double incDeg) ||
            !PlacementValidators.TryGetDouble(fields.ConstellationArgPDegInputField, out double argpDeg) ||
            !PlacementValidators.TryGetDouble(fields.ConstellationRAANStartDegInputField, out double raanStartDeg) ||
            !PlacementValidators.TryGetDouble(fields.ConstellationRAANSpreadDegInputField, out double raanSpreadDeg))
        {
            error = "Invalid constellation angle(s): inclination / argument of perigee / RAAN start / RAAN spread.";
            return false;
        }

        if (!TryGetInt(fields.ConstellationPlanesInputField, "planes", out int planes, out error) ||
            !TryGetInt(fields.ConstellationSatellitesPerPlaneInputField, "satellites per plane", out int satsPerPlane, out error))
        {
            return false;
        }

        if (!TryGetInt(fields.ConstellationWalkerPhaseInputField, "Walker phase", out int walkerPhase, out error, fallback: 1) ||
            !TryGetOptionalDouble(
                fields.ConstellationTrueAnomalyOffsetDegInputField,
                0.0,
                "true anomaly offset",
                out double trueAnomalyOffsetDeg,
                out error))
        {
            return false;
        }

        if (planes <= 0 || satsPerPlane <= 0)
        {
            error = "Constellation planes and satellites per plane must both be greater than zero.";
            return false;
        }

        long totalSatellites = (long)planes * satsPerPlane;
        if (totalSatellites <= 0 || totalSatellites > maxSatellites)
        {
            error = $"Constellation size must be between 1 and {maxSatellites} satellites.";
            return false;
        }

        var definition = new ConstellationDefinition(prefix, mass, aMeters, e, incDeg, argpDeg,
            raanStartDeg, raanSpreadDeg, planes, satsPerPlane, walkerPhase, trueAnomalyOffsetDeg, fuelKg);
        return TryGenerateConstellation(definition, maxSatellites, out data, out error);
    }

    internal bool TryBuildRandomConstellation(int maxSatellites, out ConstellationSpawnData data, out string error)
    {
        if (maxSatellites < 2)
        {
            data = default;
            error = "A random constellation needs at least two available satellite slots.";
            return false;
        }

        // Prefer several populated planes. Small remaining capacities still fit a single ring.
        int planes = maxSatellites < 6 ? 1 : UnityEngine.Random.Range(2, Math.Min(6, maxSatellites / 3) + 1);
        int slots = UnityEngine.Random.Range(Math.Min(3, maxSatellites), Math.Min(8, maxSatellites / planes) + 1);
        var definition = new ConstellationDefinition(
            $"Const {satelliteSpawner.NextSatelliteIndex}", UnityEngine.Random.Range(500, 5001),
            earthRadiusMeters + UnityEngine.Random.Range(450, 1601) * 1000.0, 0,
            UnityEngine.Random.Range(30f, 98f), 0, UnityEngine.Random.Range(0f, 360f),
            180, planes, slots, UnityEngine.Random.Range(0, planes), UnityEngine.Random.Range(0f, 360f));
        return TryGenerateConstellation(definition, maxSatellites, out data, out error);
    }

    private bool TryGenerateConstellation(ConstellationDefinition definition, int maxSatellites,
        out ConstellationSpawnData data, out string error)
    {
        data = default;
        if (!PlacementSafety.TryValidateOrbit(definition.SemiMajorAxisMeters, definition.Eccentricity,
                earthRadiusMeters, metersPerUnit, out error))
            return false;

        try
        {

            var members = ConstellationGenerator.Generate(definition, mu, metersPerUnit, maxSatellites);
            foreach (var member in members)
                if (!ValidateSpawn(member.Spawn, out error)) return false;
            data = new ConstellationSpawnData(definition, members);
            return true;
        }
        catch (Exception ex)
        {
            error = $"Constellation placement failed: {ex.Message}";
            return false;
        }
    }

    private bool ValidateSpawn(SpawnData spawn, out string error)
    {
        return PlacementSafety.TryValidateGeneratedOrbit(spawn, mu, earthRadiusMeters, metersPerUnit, out error);
    }

    private static bool TryGetMasses(TMP_InputField dryField, TMP_InputField fuelField,
        out float mass, out double fuelKg, out string error)
    {
        fuelKg = default;
        return PlacementValidators.TryGetMass(dryField, MassRange, out mass, out error) &&
               PlacementValidators.TryGetFuelMass(fuelField, mass, out fuelKg, out error);
    }

    private static bool TryGetInt(TMP_InputField field, string label, out int value,
        out string error, int? fallback = null)
    {
        string text = PlacementValidators.GetText(field);
        error = null;
        if (fallback.HasValue && string.IsNullOrWhiteSpace(text))
        {
            value = fallback.Value;
            return true;
        }

        if (int.TryParse(text, out value)) return true;

        error = $"Invalid constellation {label}. Enter a whole number.";
        return false;
    }

    private static bool TryGetOptionalDouble(
        TMP_InputField field,
        double fallback,
        string label,
        out double value,
        out string error)
    {
        string text = PlacementValidators.GetText(field);
        if (string.IsNullOrWhiteSpace(text))
        {
            value = fallback;
            error = null;
            return true;
        }

        if (!PlacementValidators.TryGetDouble(text, out value))
        {
            error = $"Invalid constellation {label}. Enter a number.";
            return false;
        }

        error = null;
        return true;
    }
}
