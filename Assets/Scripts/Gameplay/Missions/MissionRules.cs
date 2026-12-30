using System;
using System.Linq;

// A definition is reused on Retry. Never keep live bodies, station reservations or UI state here.
internal sealed class MissionRules
{
    internal static readonly MissionRules Training = new();

    internal readonly bool EnableJ2, DisableDrag, GroundControl;
    internal readonly bool FleetCommands, AllowPlacement, AllowOrbitEdit, AllowNetworkEdit, AllowEngineEdit;
    internal readonly int SatelliteLimit, ContactStart;
    internal readonly ConstellationDefinition? Constellation;
    internal readonly DateTime StartUtc;
    private readonly ScenarioData.Site[] stations;
    private readonly CoverageMask mask;

    internal bool UsesWorkspace => FleetCommands || AllowPlacement || AllowOrbitEdit || AllowNetworkEdit ||
        GroundControl || Constellation.HasValue || stations.Length > 0;

    internal MissionRules(bool enableJ2 = false, bool disableDrag = false, bool groundControl = false,
        bool fleetCommands = false, bool allowPlacement = false, bool allowOrbitEdit = false,
        bool allowNetworkEdit = false, bool allowEngineEdit = false,
        int satelliteLimit = SimulationLimits.MaxSatellites, ConstellationDefinition? constellation = null,
        ScenarioData.Site[] stations = null, float beamWidth = 180, float minimumElevation = 0,
        DateTime? startUtc = null, int contactStart = 0)
    {
        if (satelliteLimit < 1 || satelliteLimit > SimulationLimits.MaxSatellites)
            throw new ArgumentOutOfRangeException(nameof(satelliteLimit));
        if (!(beamWidth >= 1 && beamWidth <= 180)) throw new ArgumentOutOfRangeException(nameof(beamWidth));
        if (!(minimumElevation >= 0 && minimumElevation <= 89)) throw new ArgumentOutOfRangeException(nameof(minimumElevation));
        if (constellation is { } design)
        {
            if (design.ValidationError() is string error) throw new ArgumentException(error, nameof(constellation));
            if (design.TotalSatellites > satelliteLimit)
                throw new ArgumentException("Starting constellation exceeds the mission limit.", nameof(constellation));
        }

        stations ??= Array.Empty<ScenarioData.Site>();
        GroundNetwork.Validate(stations);
        this.stations = stations.Select(s => s.Copy()).ToArray();
        mask = new CoverageMask(beamWidth, minimumElevation);
        EnableJ2 = enableJ2;
        DisableDrag = disableDrag;
        GroundControl = groundControl;
        FleetCommands = fleetCommands;
        AllowPlacement = allowPlacement;
        AllowOrbitEdit = allowOrbitEdit;
        AllowNetworkEdit = allowNetworkEdit;
        AllowEngineEdit = allowEngineEdit;
        SatelliteLimit = satelliteLimit;
        ContactStart = contactStart;
        Constellation = constellation;
        StartUtc = startUtc ?? new DateTime(2000, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        if (StartUtc.Kind != DateTimeKind.Utc) throw new ArgumentException("Use UTC for the mission epoch.", nameof(startUtc));
    }

    internal void InitializeNetwork(GroundStations network) => network.Restore(stations, 0, 1, mask);
}
