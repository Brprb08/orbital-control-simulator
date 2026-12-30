using System;
using System.Threading;
using System.Collections.Generic;
using Difficulty = MissionDefinition.Difficulty;

// The player designs one circular Walker constellation. Both the preview and the
// actual launch consume this same definition, including phase and start time.
internal static class FillTheGaps
{
    internal const int Limit = 12, MinAltitude = 450, MaxAltitude = 1200;
    internal const int Beam = 120, Elevation = 15;
    internal static readonly MissionRules Start = Rules(3, 3, 700, 55, 1);

    internal static int Capacity(Difficulty level, bool outage) =>
        level == Difficulty.Hard ? (outage ? 9 : 10) : Limit;

    internal static int Target(Difficulty level) => level switch
    {
        Difficulty.Easy => 80,
        Difficulty.Normal => 90,
        Difficulty.Hard => 98,
        _ => throw new ArgumentOutOfRangeException(nameof(level))
    };

    internal static MissionRules Rules(int planes, int perPlane, int altitude, int inclination, int phase,
        bool outage = false, Difficulty level = Difficulty.Normal)
    {
        int capacity = Capacity(level, outage);
        if (planes < 1 || perPlane < 1 || (long)planes * perPlane > capacity)
            throw new ArgumentOutOfRangeException(nameof(planes));
        if (altitude < MinAltitude || altitude > MaxAltitude) throw new ArgumentOutOfRangeException(nameof(altitude));
        if (inclination < 0 || inclination > 90) throw new ArgumentOutOfRangeException(nameof(inclination));
        if (phase < 0 || phase >= planes) throw new ArgumentOutOfRangeException(nameof(phase));

        var layout = Layout(planes, perPlane, altitude, inclination, phase);
        var stations = new[] { GroundNetwork.Make("Fairbanks", 65, -148),
            GroundNetwork.Make("Tromsø", 69, 19), GroundNetwork.Make("Yakutsk", 62, 130) };
        for (int i = 0; i < stations.Length; i++)
        {
            stations[i].id = i + 1;
            stations[i].localMask = false;
        }
        if (outage)
        {
            stations[2].offlineFrom = CoverageSurvey.Hour;
            stations[2].offlineUntil = CoverageSurvey.Day;
        }
        return new MissionRules(enableJ2: true, satelliteLimit: capacity, constellation: layout,
            contactStart: outage ? CoverageSurvey.Hour : 0,
            stations: stations, beamWidth: Beam, minimumElevation: Elevation);
    }

    private static ConstellationDefinition Layout(int planes, int perPlane, int altitude, int inclination, int phase) =>
        new("Atlas", 600, PhysicsConstants.EarthRadiusMeters + altitude * 1000,
            0, inclination, 0, 0, 360, planes, perPlane, phase, 0, 0);

    // Opposite planes share their nodes. A valid phase number can still put two
    // slots at one node. Test the actual launch states, including equatorial layouts.
    internal static List<int> SafePhases(int planes, int perPlane, int altitude, int inclination)
    {
        var safe = new List<int>();
        for (int phase = 0; phase < planes; phase++)
        {
            var members = ConstellationGenerator.Generate(Layout(planes, perPlane, altitude, inclination, phase),
                PhysicsConstants.EarthMuMeters, SimulationUnits.MetersPerUnit, Limit);
            if (PlacementSafety.ClearWithinFleet(members, out _)) safe.Add(phase);
        }
        return safe;
    }

    internal static int Altitude(ConstellationDefinition d) =>
        (int)Math.Round((d.SemiMajorAxisMeters - PhysicsConstants.EarthRadiusMeters) / 1000);

    // Called on the main thread. Capture value types only for the forecast worker.
    internal static CoastPath[] PreviewPaths(MissionRules rules, double muMeters)
    {
        var layout = rules.Constellation.Value;
        const double unit = SimulationUnits.MetersPerUnit;
        var members = ConstellationGenerator.Generate(layout, muMeters, unit, Limit);
        if (!PlacementSafety.ClearWithinFleet(members, out var error)) throw new ArgumentException(error);
        var paths = new CoastPath[members.Count];
        float area = (float)(NBody.DefaultDragAreaSquareMeters(layout.Mass) / (unit * unit));
        for (int i = 0; i < paths.Length; i++)
        {
            var s = members[i].Spawn;
            paths[i] = new CoastPath(s.ExactPosition, s.ExactVelocity, s.Mass + s.FuelMassKg,
                rules.EnableJ2 ? PhysicsConstants.EarthJ2Scale : 0, rules.DisableDrag ? 0 : NBody.DefaultDragCoefficient, area);
        }
        return paths;
    }

    internal static CoverageSurvey Forecast(CoverageSurvey survey, CoastPath[] paths, double mu, CancellationToken token)
    {
        for (int t = 0; t <= CoverageSurvey.Day; t += 50)
        {
            token.ThrowIfCancellationRequested();
            for (int i = 0; i < paths.Length; i++)
                if (!paths[i].At(mu, t, out survey.Positions[i], out survey.Velocities[i]))
                    throw new InvalidOperationException("Could not project this orbit.");
            survey.Advance(t);
        }
        return survey;
    }
}
