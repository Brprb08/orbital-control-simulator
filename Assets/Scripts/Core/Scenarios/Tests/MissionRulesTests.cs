using System;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;
using Difficulty = MissionDefinition.Difficulty;
using Objective = MissionDefinition.Objective;

public sealed class MissionRulesTests
{
    private static SimContext Mission(MissionRules rules)
    {
        var ctx = new SimContext();
        ctx.ConfigureMission(rules);
        return ctx;
    }

    [Test]
    public void TrainingFlightsKeepSandboxEditingDisabled()
    {
        foreach (Objective task in Enum.GetValues(typeof(Objective)))
        foreach (Difficulty level in Enum.GetValues(typeof(Difficulty)))
        {
            var mission = new MissionDefinition(level, task);
            if (mission.IsEncounter || mission.IsCoverage) continue;
            var rules = mission.Rules;
            Assert.AreSame(MissionRules.Training, rules);
            var ctx = Mission(rules);
            ctx.EnableJ2 = ctx.DisableDrag = ctx.RequireUplink = true;
            Assert.False(ctx.EnableJ2 || ctx.DisableDrag || ctx.GroundControl);
            Assert.False(ctx.UsesWorkspace || ctx.CanCommandFleet || ctx.CanPlace ||
                         ctx.CanEditOrbits || ctx.CanEditEngines || ctx.Uplinks.Stations.Editable);
            Assert.IsNull(rules.Constellation);
        }
    }

    [Test]
    public void HigherDifficultyTightensTheScoredObjective([Values] Objective task)
    {
        var easy = new MissionDefinition(Difficulty.Easy, task);
        var normal = new MissionDefinition(Difficulty.Normal, task);
        var hard = new MissionDefinition(Difficulty.Hard, task);
        if (hard.IsCoverage || hard.IsEncounter)
        {
            Assert.Greater(normal.Target, easy.Target);
            Assert.Greater(hard.Target, normal.Target);
            if (hard.IsCoverage) Assert.Less(hard.Rules.SatelliteLimit, normal.Rules.SatelliteLimit);
            if (hard.IsEncounter)
            {
                Assert.Less(normal.AvoidanceBudget, easy.AvoidanceBudget);
                Assert.Less(hard.AvoidanceBudget, normal.AvoidanceBudget);
            }
            return;
        }

        Assert.IsFalse(easy.Finite);
        Assert.IsTrue(normal.Finite && hard.Finite);
        Assert.Less(normal.Tolerance, easy.Tolerance);
        Assert.Less(hard.Tolerance, normal.Tolerance);
        if (hard.IsRendezvous) Assert.Less(hard.SpeedLimit, normal.SpeedLimit);
        if (hard.HasPlaneGoal) Assert.Less(hard.TiltTolerance, normal.TiltTolerance);
        if (hard.ChecksShape) Assert.Less(hard.ShapeTolerance, normal.ShapeTolerance);
    }

    [Test]
    public void InvalidMeasurementsCannotCompleteAFlight()
    {
        var apogee = new MissionDefinition(Difficulty.Normal);
        Assert.False(apogee.MeetsGoal(1000, double.NaN));
        var plane = new MissionDefinition(Difficulty.Hard, Objective.Realign);
        var orbit = new OrbitalParameters { isValid = true, orbitalPeriod = 5900, inclination = float.NaN };
        Assert.False(plane.MeetsGoal(plane.Target, plane.LowTarget, orbit));
        orbit.inclination = 0;
        Assert.True(plane.MeetsGoal(plane.Target, plane.LowTarget, orbit));
        orbit.orbitalPeriod = float.PositiveInfinity;
        Assert.False(plane.MeetsGoal(plane.Target, plane.LowTarget, orbit));
    }

    [Test]
    public void FleetDesignCanChangeWhileSitesAndHardwareStayFixed()
    {
        var sites = GroundNetwork.Preset(0);
        var original = ScenarioSnapshot.Vec(sites[0].normal);
        var rules = new MissionRules(allowPlacement: true, allowOrbitEdit: true, stations: sites,
            beamWidth: 135, minimumElevation: 8, disableDrag: true);
        sites[0].normal[0] += 1;
        var ctx = Mission(rules);
        Assert.True(ctx.UsesWorkspace && ctx.CanPlace && ctx.CanEditOrbits && ctx.DisableDrag);
        Assert.False(ctx.CanEditEngines || ctx.CanCommandFleet);
        var network = ctx.Uplinks.Stations;
        network.SetMask(90, 20);
        network.RemoveAt(0);
        Assert.False(network.TryPlace(Vector3.right));
        Assert.Throws<InvalidOperationException>(() => network.Apply(Array.Empty<ScenarioData.Site>(), 0, 1, 0));
        Assert.AreEqual(3, network.Count);
        Assert.AreEqual(135, network.Mask.Width);
        Assert.AreEqual(8, network.Mask.Elevation);
        Assert.Less(Vector3.Distance(original, network.Direction(0)), 1e-6f);
        ctx.IsMissionReview = true;
        Assert.False(ctx.CanPlace || ctx.CanEditOrbits);
    }

    [Test]
    public void RetryRestoresEditableStationsAndChecksStartingCapacity()
    {
        var design = new ConstellationDefinition("Atlas", 600, 7000000, 0, 45, 0, 0, 180, 2, 2, 1, 0, 100);
        var rules = new MissionRules(constellation: design, satelliteLimit: 4,
            allowNetworkEdit: true, stations: GroundNetwork.Preset(0));
        var network = Mission(rules).Uplinks.Stations;
        network.RemoveAt(0);
        Assert.True(network.TryPlace(Vector3.right));
        Assert.AreEqual(4, network.Id(2));
        Assert.AreEqual("Arctic", Mission(rules).Uplinks.Stations.Name(0));
        Assert.Throws<ArgumentException>(() => new MissionRules(constellation: design, satelliteLimit: 3));
        Assert.Throws<ArgumentException>(() => new MissionDefinition(Difficulty.Normal, Objective.Crossing, rules));
    }

    [TestCase(.02f)]
    [TestCase(50f)]
    public void SameEncounterUploadBurnAndCoverageInBothModes(float step)
    {
        var sandbox = Fly(false, step);
        var mission = Fly(true, step);
        Assert.AreEqual(sandbox.contact, mission.contact, 1e-8);
        Assert.AreEqual(sandbox.ack, mission.ack, 1e-8);
        Assert.AreEqual(sandbox.dv, mission.dv, 1e-8);
        Assert.Less(math.distance(sandbox.position, mission.position), 1e-9);
        Assert.Less(math.distance(sandbox.velocity, mission.velocity), 1e-9);
        Assert.AreEqual(sandbox.coverage.LongestGap, mission.coverage.LongestGap);
        CollectionAssert.AreEqual(sandbox.coverage.Serving, mission.coverage.Serving);
    }

    private static SimContext Build(GameObject root, bool mission, bool fleetCommands)
    {
        var sites = new[] { new ScenarioData.Site { id = 1, normal = ScenarioSnapshot.Vec(Vector3.right) } };
        var ctx = mission
            ? Mission(new MissionRules(enableJ2: true, groundControl: true, fleetCommands: fleetCommands,
                stations: sites, satelliteLimit: 2))
            : new SimContext { EnableJ2 = true, RequireUplink = true };
        if (!mission) ctx.Uplinks.Stations.Restore(sites, 0, 2);
        ctx.BodyService = root.AddComponent<BodyService>();
        ctx.CameraController = root.AddComponent<CameraController>();
        ctx.BodyRuntimeCoordinator = root.AddComponent<BodyRuntimeCoordinator>();
        ctx.ThrustController = root.AddComponent<ThrustController>();
        ctx.TimeController = root.AddComponent<TimeController>();
        ctx.ManeuverNodeManager = root.AddComponent<ManeuverNodeManager>();
        ctx.BodyService.Initialize(ctx);
        ctx.BodyRuntimeCoordinator.Initialize(ctx);
        ctx.ManeuverNodeManager.Initialize(ctx);
        var earth = Add(ctx, "Earth", true);
        earth.trueMass = 5.972e24;
        var ship = Add(ctx, "Lead");
        ship.state.position = new double3(700, 0, 0);
        ship.state.velocity = new double3(0, 0, math.sqrt(PhysicsConstants.GDouble * earth.TotalMassKilograms / 700));
        Assert.True(ship.TrySetMassesKilograms(900, 100));
        Assert.True(ship.TryConfigurePropulsion(1000, 350));
        ctx.CameraController.TrackBody(ship);
        return ctx;
    }

    private static NBody Add(SimContext ctx, string name, bool central = false)
    {
        var go = new GameObject(name);
        go.transform.SetParent(ctx.BodyService.transform, false);
        if (!central) go.tag = "Satellite";
        var body = go.AddComponent<NBody>();
        body.isCentralBody = central;
        body.radius = central ? 637 : .0001f;
        ctx.BodyService.Register(body);
        return body;
    }

    [Test]
    public void ManualBurnAndCancellationStillNeedAnUplinkWithoutFleetTools()
    {
        var root = new GameObject("Single ship");
        try
        {
            var ctx = Build(root, true, false);
            var ship = ctx.CameraTracker.CurrentBody;
            var cmd = new FleetCommand();
            Assert.IsNotNull(cmd.Blocked(ctx, ship));
            var node = new ManeuverNode { targetBody = ship, burnTime = 30, duration = 1, burnType = BurnType.Prograde };
            Assert.True(ctx.Uplinks.Queue(cmd, new FleetCommand.Review { Body = ship, Node = node }));
            using var runner = new BodyPhysicsStepper(ctx.BodyService, ctx);
            Assert.IsNull(ship.NextCommand);
            runner.Step(6);
            Assert.NotNull(ship.NextCommand);
            // The scene's trajectory renderer normally attaches the tracked ship's schedule.
            ctx.ManeuverNodeManager.AttachSchedule(ship);
            ctx.ManeuverNodeManager.RemoveFromEditor();
            Assert.True(ctx.Uplinks.Active);
            Assert.NotNull(ship.NextCommand);
            runner.Step(6);
            Assert.IsNull(ship.NextCommand);
            Assert.False(ctx.Uplinks.LastReport(ship.ScenarioId).Missed);
        }
        finally { UnityEngine.Object.DestroyImmediate(root); }
    }

    private static (double contact, double ack, double dv, double3 position, double3 velocity,
        CoverageAnalysis.Report coverage) Fly(bool mission, float step)
    {
        var root = new GameObject("Flight comparison");
        try
        {
            var ctx = Build(root, mission, true);
            var earth = ctx.BodyService.CentralBody;
            double mu = PhysicsConstants.GDouble * earth.TotalMassKilograms;
            var ship = ctx.CameraTracker.CurrentBody;
            Assert.Greater(ship.J2Scale, 0);
            Assert.Greater(ship.EffectiveDrag, 0);

            // First compare the normal orbit line for a head-on encounter, then remove
            // the opposing craft so the lead can complete an independent ground order.
            var other = Add(ctx, "Opposing");
            other.state.position = 700 * new double3(math.cos(.02), 0, math.sin(.02));
            other.state.velocity = math.sqrt(mu / 700) * new double3(math.sin(.02), 0, -math.cos(.02));
            if (mission) Assert.Zero(ctx.BodyService.RemainingSatelliteSlots);
            var hit = SatelliteContactForecast.Predict(new SatelliteContactForecast.Coast(ship, earth, 0),
                new[] { new SatelliteContactForecast.Coast(other, earth, 0) }, double3.zero, mu, earth.radius, 30, default);
            Assert.That(hit.Seconds, Is.InRange(8d, 11d));
            ctx.BodyService.Deregister(other);
            if (mission) Assert.AreEqual(1, ctx.BodyService.RemainingSatelliteSlots);

            MissionFlight observer = null;
            if (mission)
            {
                var definition = new MissionDefinition(Difficulty.Normal, Objective.Apogee, ctx.Mission);
                observer = new MissionFlight(ctx, definition, (ship, null));
                ctx.BodyRuntimeCoordinator.SimulationAdvanced += observer.Sample;
            }
            var hardware = new FleetCommand { Action = FleetCommand.Kind.Engine };
            Assert.AreEqual(mission, hardware.Blocked(ctx, ship) != null);
            var burn = new FleetCommand { Delay = 15, Amount = 1, ByDuration = true, Direction = BurnType.Prograde };
            var review = burn.Preview(ctx, ship);
            Assert.IsNull(review.Error, review.Error);
            Assert.AreEqual(1, ctx.Uplinks.Journal.Submit(ctx, burn, new[] { review }));
            Assert.IsNull(ship.NextCommand);
            using var runner = new BodyPhysicsStepper(ctx.BodyService, ctx);
            for (int i = 0; i < Mathf.RoundToInt(50 / step); i++) runner.Step(step);
            if (observer != null)
            {
                ctx.BodyRuntimeCoordinator.SimulationAdvanced -= observer.Sample;
                observer.Disconnect();
                Assert.AreEqual(1, observer.Burns);
                Assert.AreEqual(ship.DeliveredDeltaVMetersPerSecond, observer.DeltaV, 1e-6);
            }
            var report = ctx.Uplinks.LastReport(ship.ScenarioId);
            Assert.False(report.Missed);
            Assert.AreEqual(6, report.ended, 1e-5);
            Assert.Greater(ship.DeliveredDeltaVMetersPerSecond, 0);
            var network = ctx.Uplinks.Stations;
            var coverage = CoverageAnalysis.Forecast(new[] { new CoastPath(ship.state.position, ship.state.velocity, ship) },
                new[] { network.Direction(0).ToDouble3() }, 0, network.Mask, earth.radius, mu, 1, default);
            Assert.IsNull(coverage.Error);
            Assert.That(coverage.LongestGap, Is.InRange(1, 3599));
            return (hit.Seconds, report.ended, ship.DeliveredDeltaVMetersPerSecond,
                ship.state.position, ship.state.velocity, coverage);
        }
        finally { UnityEngine.Object.DestroyImmediate(root); }
    }
}
