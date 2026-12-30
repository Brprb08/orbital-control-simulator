using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.UI;
using Coast = SatelliteContactForecast.Coast;
using Objective = MissionDefinition.Objective;
using Difficulty = MissionDefinition.Difficulty;

public sealed partial class EncounterTests
{
    private const double Mu = PhysicsConstants.GDouble * 5.972168e24;
    private GameObject root;
    private SimContext ctx;
    private NBody earth, ship, relay;
    private float scale, step;

    [SetUp]
    public void SetUp()
    {
        scale = Time.timeScale;
        step = Time.fixedDeltaTime;
        root = new GameObject("Encounter");
        ctx = new SimContext { DisableDrag = true };
    }

    [TearDown]
    public void TearDown()
    {
        Object.DestroyImmediate(root);
        Time.timeScale = scale;
        Time.fixedDeltaTime = step;
    }

    private NBody Body(string name, double3 p, double3 v, bool central = false)
    {
        var o = new GameObject(name);
        o.transform.SetParent(root.transform);
        if (!central) o.tag = "Satellite";
        var b = o.AddComponent<NBody>();
        b.isCentralBody = central;
        b.radius = central ? 637.81f : .002f;
        ctx.BodyService.Register(b);
        if (central) b.trueMass = 5.972168e24;
        else
        {
            Assert.True(b.TrySetMassesKilograms(600, 100));
            Assert.True(b.TryConfigurePropulsion(1000, 350));
            Assert.True(b.TrySetUnlimitedPropellant(false));
        }
        b.state.position = p;
        b.state.velocity = v;
        return b;
    }

    private void Build(MissionDefinition mission = null)
    {
        if (mission != null) ctx.ConfigureMission(mission.Rules);
        ctx.BodyService = root.AddComponent<BodyService>();
        ctx.CameraController = root.AddComponent<CameraController>();
        ctx.BodyRuntimeCoordinator = root.AddComponent<BodyRuntimeCoordinator>();
        ctx.ThrustController = root.AddComponent<ThrustController>();
        ctx.TimeController = root.AddComponent<TimeController>();
        ctx.ManeuverNodeManager = root.AddComponent<ManeuverNodeManager>();
        ctx.BodyService.Initialize(ctx);
        ctx.BodyRuntimeCoordinator.Initialize(ctx);
        ctx.ManeuverNodeManager.Initialize(ctx);
        earth = Body("Earth", default, default, true);
        if (mission != null) ctx.Sky = new SimulationSky(ctx, null, mission.Rules.StartUtc);
        ship = Body("Survey", new double3(700, 0, 0), new double3(0, 0, math.sqrt(Mu / 700)));
        ctx.CameraController.TrackBody(ship);
        var (p, v) = EncounterFlight.Crossing(ship.state.position, ship.state.velocity, Mu);
        relay = Body("Relay", p, v);
    }

    [Test]
    public void ScreenUsesOneClockAndStopsAtTheNextIgnition()
    {
        Build();
        List<ConjunctionSweep.Pass> Scan(double until) => ConjunctionSweep.Find(new[] {
            new Coast(ship.state.position, ship.state.velocity, ship, until), new Coast(relay, earth, 0)
        }, Mu, earth.radius, 1100, default);
        var pass = Scan(1000).Single();
        Assert.AreEqual(915, pass.Seconds, .001);
        Assert.AreEqual(80, pass.Meters, .01);
        Assert.Greater(pass.Speed, 7000);
        Assert.IsEmpty(Scan(914.99));
        var path = new Coast(relay, earth, 0);
        Assert.True(path.Advance(Mu, 15));
        relay.state.position = path.Position;
        relay.state.velocity = path.Velocity;
        Assert.IsEmpty(Scan(1000), "Same tracks, different arrival times.");
    }

    [TestCase(true)]
    [TestCase(false)]
    public void HighWarpWarnsOnceAndNeverResumesAnExistingPause(bool pause)
    {
        Build();
        var time = ctx.TimeController;
        time.SetTimeScale(2500);
        using var monitor = new ConjunctionMonitor(ctx) { PauseOnWarning = pause };
        monitor.Tick();
        Assert.IsNotNull(monitor.Current);
        Assert.AreEqual(pause ? 0 : 1, time.ActiveTimeScale);
        monitor.Dismiss();
        if (time.Paused) time.TogglePause();
        time.SetTimeScale(100);
        monitor.Invalidate();
        monitor.Tick();
        Assert.True(monitor.Current.Dismissed);
        Assert.AreEqual(100, time.ActiveTimeScale);
        // Head-on on the same circle, meeting at precisely the previous epoch.
        (relay.state.position, relay.state.velocity) = OpposingOrbit(EncounterFlight.PassTime);
        monitor.Invalidate();
        monitor.Tick();
        Assert.True(monitor.Current.Impact);
        Assert.IsFalse(monitor.Current.Dismissed);
        Assert.AreEqual(pause ? 0 : 1, time.ActiveTimeScale);
        if (!time.Paused) time.TogglePause();
        using var second = new ConjunctionMonitor(ctx) { PauseOnWarning = !pause };
        second.Tick();
        Assert.True(time.Paused);
        Assert.False(second.AutoPaused);
    }

    [Test]
    public void VerifiedFormationStillScreensInsideClearanceAndAfterOrbitEdits()
    {
        Build();
        using var monitor = new ConjunctionMonitor(ctx);
        monitor.ExpectFormation(ship, relay, 0, 50);
        monitor.Tick();
        Assert.IsNull(monitor.Current, "80 m exceeds the checked clearance.");
        ctx.BodyService.InvalidateCoasts();
        monitor.Tick();
        Assert.AreEqual(80, monitor.Current.Pass.Meters, .01);

        monitor.ExpectFormation(relay, ship, 0, 85);
        monitor.Invalidate();
        monitor.Tick();
        Assert.IsNotNull(monitor.Current, "A non-impact below the clearance still matters.");
        (relay.state.position, relay.state.velocity) = OpposingOrbit(EncounterFlight.PassTime);
        monitor.ExpectFormation(ship, relay, 0, 0);
        monitor.Invalidate();
        monitor.Tick();
        Assert.True(monitor.Current.Impact);
    }

    [Test]
    public void ReloadedFormationKeepsItsOriginalExpiryAndScreensRealEncounters()
    {
        Build();
        var byId = new Dictionary<string, NBody> { [ship.ScenarioId] = ship, [relay.ScenarioId] = relay };
        using var first = new ConjunctionMonitor(ctx);
        first.ExpectFormation(ship, relay, 0, 50);
        var record = first.CaptureFormation(100);
        Assert.NotNull(record);
        using var reloaded = new ConjunctionMonitor(ctx);
        reloaded.RestoreFormation(record, byId);
        reloaded.Tick();
        Assert.IsNull(reloaded.Current);
        Assert.NotNull(reloaded.CaptureFormation(RendezvousPlanner.SafeCoastSeconds - 1));
        Assert.IsNull(reloaded.CaptureFormation(RendezvousPlanner.SafeCoastSeconds));

        (relay.state.position, relay.state.velocity) = OpposingOrbit(EncounterFlight.PassTime);
        reloaded.Invalidate();
        reloaded.RestoreFormation(record, byId);
        reloaded.Tick();
        Assert.True(reloaded.Current.Impact);
        ctx.BodyService.InvalidateCoasts();
        Assert.IsNull(reloaded.CaptureFormation(30));
    }

    [Test]
    public void ObsoletePairOrFutureArrivalDoesNotPreventLoading()
    {
        Build();
        var data = AtlanticWatch.Create(PhysicsConstants.MuMeters(earth));
        data.workspace = new ScenarioData.Workspace { rendezvousTarget = "absent", framePair = true };
        data.formation = new ScenarioData.Formation {
            controlled = data.satellites[0].id, target = data.satellites[1].id, arrival = 15
        };
        Assert.IsEmpty(data.Validate());
        Assert.IsNull(data.formation);
        Assert.IsNull(data.workspace.rendezvousTarget);
    }

    [Test]
    public void FiftySatelliteSandboxScreensWithNoRenderer()
    {
        Build();
        for (int i = 0; i < 48; i++)
        {
            double a = i * math.PI / 24;
            Body("Fleet " + i, 950 * new double3(math.cos(a), 0, math.sin(a)),
                math.sqrt(Mu / 950) * new double3(-math.sin(a), 0, math.cos(a)));
        }
        ctx.TimeController.SetTimeScale(2500);
        using var monitor = new ConjunctionMonitor(ctx);
        Assert.True(System.Threading.SpinWait.SpinUntil(() => { monitor.Tick(); return monitor.Current != null; }, 5000));
        Assert.True(ctx.TimeController.Paused);
        Assert.AreEqual(80, monitor.Current.Pass.Meters, .01);
        ctx.BodyService.Deregister(relay);
        monitor.Tick();
        Assert.IsNull(monitor.Current);
    }

    [TestCase(0, 50, false)]
    [TestCase(1, 50, false)]
    [TestCase(2, 50, true)]
    [TestCase(2, 1, true)]
    public void FlightScoreUsesThePassBetweenWarpTicks(int amount, int dt, bool success)
    {
        var m = new MissionDefinition(Difficulty.Normal, Objective.CloseCall);
        Build(m);
        var flight = new MissionFlight(ctx, m, (ship, relay));
        ctx.BodyRuntimeCoordinator.SimulationAdvanced += flight.Sample;
        double expected = 80;
        if (amount > 0)
        {
            var cmd = new FleetCommand { Amount = amount, Delay = 60 };
            var review = cmd.Preview(ctx, ship);
            Assert.IsNull(review.Error);
            var after = ConjunctionSweep.After(review.Node, relay, earth, 0, 1050);
            Assert.True(after.HasValue);
            expected = after.Value.Meters;
            Assert.True(cmd.Apply(ctx, review));
        }
        using var runner = new BodyPhysicsStepper(ctx.BodyService, ctx);
        for (int t = 0; t < 1050 && !flight.Ended; t += dt) runner.Step(dt);
        Assert.IsTrue(flight.Ended);
        Assert.AreEqual(success, flight.Complete, flight.Failure);
        Assert.AreEqual(expected, flight.Encounter.Minimum, 1);
        Assert.AreEqual(915, flight.Encounter.ClosestTime, 1);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void HardBudgetCountsDeliveredDeltaVIncludingSeparateOnboardCommands(bool extraBurn)
    {
        var m = new MissionDefinition(Difficulty.Hard, Objective.CloseCall);
        Build(m);
        var flight = new MissionFlight(ctx, m, (ship, relay));
        ctx.BodyRuntimeCoordinator.SimulationAdvanced += flight.Sample;
        var first = new FleetCommand { Amount = 2, Direction = BurnType.RadialIn, Delay = 60 };
        Assert.True(first.Apply(ctx, first.Preview(ctx, ship)));
        using var runner = new BodyPhysicsStepper(ctx.BodyService, ctx);
        runner.Step(90);
        Assert.AreEqual(2, ship.DeliveredDeltaVMetersPerSecond, .0001);
        if (extraBurn)
            ship.ScheduleCommand(new ManeuverNode { targetBody = ship, isFinalized = true,
                burnType = BurnType.RadialIn, burnTime = 110, duration = .5f });
        for (int t = 90; t < flight.Encounter.Duration; t += 50) runner.Step(50);
        Assert.Greater(flight.Encounter.Minimum, m.Target);
        Assert.AreEqual(!extraBurn, flight.Complete);
        Assert.AreEqual(extraBurn ? "Burn budget exceeded" : null, flight.Failure);
    }

    [TestCase(true)]
    [TestCase(false)]
    public void LastWindowOneChannelPreviewMatchesDelivery(bool defer)
    {
        Build(new MissionDefinition(Difficulty.Normal, Objective.LastWindow));
        var routine = Body("Atlas", new double3(700, 0, -1.4), new double3(.00151, 0, math.sqrt(Mu / 700)));
        var order = new FleetCommand { Delay = 37, Amount = .5 };
        Assert.True(order.Apply(ctx, order.Preview(ctx, routine)));
        var radio = ctx.Uplinks;
        var ticket = radio.First(routine);
        var route = new GroundUplinks.Coordination(radio, new[] { ship }, 60, ship, defer ? ticket : null, 60);
        while (route.Step()) { }
        Assert.AreEqual(30, route.ContactStart);
        Assert.AreEqual(defer, route.Receipts.ContainsKey(ship));
        if (!defer)
        {
            Assert.AreSame(ticket, route.Competing);
            Assert.AreEqual(38, route.ContactEnd);
        }
        Assert.Zero(ticket.Data.deferUntil, "Preview cannot change the live queue.");
        var burn = new FleetCommand { Delay = 60, Amount = 2 };
        Assert.True(burn.Apply(ctx, burn.Preview(ctx, ship)));
        if (defer)
        {
            Assert.True(radio.Defer(ticket, 60));
            Assert.AreEqual(37, ticket.Data.deferUntil);
            var saved = radio.Capture();
            Assert.True(GroundUplinks.Valid(saved[0], new HashSet<string> { routine.ScenarioId }, 0));
            radio.Restore(saved, new Dictionary<string,NBody> { [routine.ScenarioId] = routine, [ship.ScenarioId] = ship });
        }
        using var runner = new BodyPhysicsStepper(ctx.BodyService, ctx);
        runner.Step(31);
        Assert.False(radio.CanDefer(radio.First(defer ? ship : routine)), "Cannot preempt an active transfer.");
        runner.Step(40);
        Assert.AreEqual(!defer, radio.LastReport(ship.ScenarioId).Missed);
        Assert.AreEqual(defer, radio.LastReport(routine.ScenarioId).Missed);
        if (defer) Assert.AreEqual(route.Receipts[ship], radio.LastReport(ship.ScenarioId).ended, .001);
        Assert.AreEqual(defer ? 2 : 0, ship.DeliveredDeltaVMetersPerSecond, .001);
    }

    [TestCase(1, true)]
    [TestCase(50, true)]
    [TestCase(50, false)]
    public void LastWindowCountsAReceiptTimedBurnAndReportsBothOrders(int step, bool defer)
    {
        var mission = new MissionDefinition(Difficulty.Easy, Objective.LastWindow);
        Build(mission);
        var routine = Body("Atlas", new double3(700, 0, -1.4), new double3(.00151, 0, math.sqrt(Mu / 700)));
        var order = new FleetCommand { Delay = 37, Amount = .5 };
        Assert.True(order.Apply(ctx, order.Preview(ctx, routine)));
        var network = ctx.Uplinks;
        var routineTicket = network.First(routine);
        var flight = new MissionFlight(ctx, mission, (ship, relay));
        ctx.BodyRuntimeCoordinator.SimulationAdvanced += flight.Sample;
        var burn = new FleetCommand { Timing = FleetTiming.Receipt, Amount = 1, Direction = BurnType.RadialIn, Lifetime = 60 };
        var proposal = burn.Preview(ctx, ship);
        Assert.True(burn.Apply(ctx, proposal), proposal.Error);
        if (defer) Assert.True(network.Defer(routineTicket, 60));
        using var runner = new BodyPhysicsStepper(ctx.BodyService, ctx);
        runner.Step(36);
        Assert.AreEqual(defer, flight.Encounter.Received, "Read the completed ACK at the radio boundary, even before the next tick.");
        for (int t = 36; t < 1100 && !flight.Ended; t += step) runner.Step(step);
        Assert.AreEqual(defer, flight.Complete, flight.Failure);
        Assert.AreEqual(defer ? FleetState.Expired : FleetState.Onboard, routineTicket.Result.state);
        Assert.AreEqual(flight.Time, ctx.BodyRuntimeCoordinator.SimulationTimeSeconds, .00001);
        flight.Disconnect();
    }

    [Test]
    public void CloseApproachReadoutLeavesRoomForInspect()
    {
        Build();
        ctx.TimeController.Initialize(ctx);
        using var monitor = new ConjunctionMonitor(ctx);
        monitor.Tick();
        var panel = new ConjunctionPanel(ctx, monitor, root.transform, root.transform,
            TMPro.TMP_Settings.defaultFontAsset, () => { }, () => { });
        panel.Tick(0, double.PositiveInfinity);
        var bar = root.transform.Find("Close approach");
        var label = bar.Find("Label").GetComponent<TMPro.TMP_Text>();
        var inspect = bar.Find("Inspect").GetComponent<RectTransform>();
        var area = label.rectTransform;
        Assert.LessOrEqual(area.anchoredPosition.x + area.rect.xMax,
            inspect.anchoredPosition.x + inspect.rect.xMin - 10f);
        Assert.AreEqual(TMPro.TextOverflowModes.Ellipsis, label.overflowMode);
    }

    [Test]
    public void AvoidanceStartsOnAnExecutablePulseForTheSelectedEngine()
    {
        Build();
        ctx.TimeController.Initialize(ctx);
        Assert.True(ship.TryConfigurePropulsion(50000, 350));
        using var monitor = new ConjunctionMonitor(ctx);
        monitor.Tick();
        var panel = new ConjunctionPanel(ctx, monitor, root.transform, root.transform,
            TMPro.TMP_Settings.defaultFontAsset, () => { }, () => { });
        Button Control(string name) => root.GetComponentsInChildren<Button>().Single(b => b.name == name);
        panel.Tick(0, double.PositiveInfinity);
        Control("Inspect").onClick.Invoke();
        Assert.True(Control("Send burn").interactable);
        // The original 1 m/s preset needs just 14 ms. It should still be
        // possible to inspect it manually, with an explanation and no send.
        Control("Previous Delta-v").onClick.Invoke();
        Assert.False(Control("Send burn").interactable);
        Control("Swap craft").onClick.Invoke();
        Assert.True(Control("Send burn").interactable);
    }

    [TestCase(281, 30, 325, 58)]
    [TestCase(300, 363, 301, 333)]
    [TestCase(-755, -370, -710, -335)]
    public void GroundStationCountClearsTheLiveSpacecraft(int x, int y, int targetX, int targetY)
    {
        var target = new Vector2(targetX, targetY);
        var label = GroundTrackMap.StationLabelPosition(new Vector2(x, y), target);
        Assert.LessOrEqual(Mathf.Abs(label.x) + 52, 768);
        Assert.LessOrEqual(Mathf.Abs(label.y) + 12, 384);
        Assert.True(Mathf.Abs(label.x - target.x) >= 71 || Mathf.Abs(label.y - target.y) >= 31);
    }

    [TestCase(30, 1)]
    [TestCase(-30, 1)]
    [TestCase(179, -1)]
    public void ProjectedPhaseRespectsDirectionOfFlight(int angle, int sign)
    {
        double radians = math.radians((double)angle);
        var relayPosition = new double3(math.cos(radians), .08, math.sin(radians));
        Assert.AreEqual(angle * sign, OrbitalCalculations.PhaseDegrees(new double3(700, 0, 0),
            new double3(0, 0, sign), relayPosition), 1e-8);
    }

    [TestCase(.5f)]
    [TestCase(49f)]
    [TestCase(50f)]
    public void TwoBurnPassAndThirtySecondHoldSurviveWarp(float dt)
    {
        Build();
        var mission = new MissionDefinition(Difficulty.Normal, Objective.Pursuit);
        mission.InitialState(earth.radius, Mu, out ship.state.position, out ship.state.velocity);
        mission.TargetState(earth.radius, Mu, out relay.state.position, out relay.state.velocity);
        Assert.True(ship.TrySetMassesKilograms(MissionDefinition.DryMass, mission.Fuel));
        Assert.True(ship.TryConfigurePropulsion(MissionDefinition.Thrust, MissionDefinition.Isp));
        var flight = new MissionFlight(ctx, mission, (ship, relay));
        ManeuverNode Schedule(double start, double length)
        {
            var order = new FleetCommand { Delay = start, Amount = length, ByDuration = true, Direction = BurnType.Prograde };
            var result = order.Preview(ctx, ship);
            Assert.IsNull(result.Error);
            Assert.True(order.Apply(ctx, result));
            return result.Node;
        }
        var first = Schedule(445.76, 8.50);
        var flyby = ConjunctionSweep.After(first, relay, earth, 0, first.predictedBurnEndTime + 14400);
        Assert.Greater(flyby.Value.Speed, 120);
        Assert.IsNull(flight.Hold.PreviewHold(first, relay, earth, 0));
        var match = Schedule(3440.60, 8.04);
        var pass = ConjunctionSweep.After(match, relay, earth, 0, match.predictedBurnEndTime + 14400);
        Assert.Less(pass.Value.Speed, mission.SpeedLimit);
        double offset = pass.Value.Seconds - match.predictedBurnEndTime;
        Assert.AreEqual(0, offset, .001);
        var expected = flight.Hold.PreviewHold(match, relay, earth, 0);
        Assert.True(expected.HasValue);
        Assert.False(flight.Hold.Holding);
        ctx.BodyRuntimeCoordinator.SimulationAdvanced += flight.Sample;
        try
        {
            using var runner = new BodyPhysicsStepper(ctx.BodyService, ctx);
            for (double t = 0; t < 3700 && !flight.Ended; t += dt) runner.Step(dt);
            Assert.True(flight.Complete, flight.Failure);
            Assert.AreEqual(30, flight.Hold.Seconds, .0001);
            Assert.AreEqual(expected.Value.Seconds, flight.Time, .021);
            Assert.AreEqual(flight.Time, ctx.BodyRuntimeCoordinator.SimulationTimeSeconds, .00001);
            Assert.AreEqual(ship.state.position.ToVector3(), ship.transform.position);
            Assert.AreEqual(expected.Value.Meters, 1000 * flight.Hold.RangeKm, 1);
            Assert.AreEqual(expected.Value.Speed, flight.Hold.Speed, .001);
        }
        finally
        {
            ctx.BodyRuntimeCoordinator.SimulationAdvanced -= flight.Sample;
            flight.Disconnect();
        }
        Assert.IsNull(ctx.BodyRuntimeCoordinator.ObservationInterval);
    }

    [Test]
    public void AvoidanceTuningKeepsPriorityOnlyForTheReviewedUploadWindow()
    {
        Build(new MissionDefinition(Difficulty.Normal, Objective.LastWindow));
        var routine = Body("Atlas", new double3(700, 0, -1.4), new double3(.00151, 0, math.sqrt(Mu / 700)));
        var order = new FleetCommand { Delay = 37, Amount = .5 };
        Assert.True(order.Apply(ctx, order.Preview(ctx, routine)));
        var ticket = ctx.Uplinks.First(routine);
        using var monitor = new ConjunctionMonitor(ctx);
        monitor.Tick();
        var panel = new ConjunctionPanel(ctx, monitor, root.transform, root.transform,
            TMPro.TMP_Settings.defaultFontAsset, () => { }, () => { });
        Button Control(string name) => root.GetComponentsInChildren<Button>().Single(b => b.name == name);
        void Press(string name)
        {
            var button = Control(name);
            Assert.True(button.interactable, name);
            button.onClick.Invoke();
        }
        panel.Tick(1500, 4);
        Press("Inspect");
        Assert.False(Control("Send burn").interactable);
        Press("Defer order");
        Press("Next Delta-v");
        Press("Next Direction");
        Assert.True(Control("Send burn").interactable);
        Press("Next Ignition");
        Press("Previous Ignition");
        Assert.False(Control("Send burn").interactable, "A different upload window needs fresh consent.");
        Assert.Zero(ticket.Data.deferUntil);
        Press("Defer order");
        Press("Send burn");
        Assert.AreEqual(37, ticket.Data.deferUntil);
        Assert.False(panel.Visible);
    }

    [TestCase(BurnType.RadialIn, 1, false)]
    [TestCase(BurnType.RadialIn, 50, false)]
    [TestCase(BurnType.RadialOut, 1, true)]
    [TestCase(BurnType.RadialOut, 7, true)]
    [TestCase(BurnType.RadialOut, 50, true)]
    public void KnockOnEffectRequiresBothClearanceAndCoverage(BurnType direction, int dt, bool success)
    {
        var m = new MissionDefinition(Difficulty.Hard, Objective.KnockOnEffect);
        Build(m);
        var members = ConstellationGenerator.Generate(m.Rules.Constellation.Value, Mu * 1e12, 10000);
        ship.state.position = members[0].Spawn.ExactPosition;
        ship.state.velocity = members[0].Spawn.ExactVelocity;
        var crossing = EncounterFlight.Crossing(ship.state.position, ship.state.velocity, Mu);
        relay.state.position = crossing.position;
        relay.state.velocity = crossing.velocity;
        foreach (var member in members.Skip(1))
            Body(member.Spawn.Name, member.Spawn.ExactPosition, member.Spawn.ExactVelocity);
        var flight = new MissionFlight(ctx, m, (ship, relay));
        ctx.BodyRuntimeCoordinator.SimulationAdvanced += flight.Sample;
        // Start just before a sample on the intermediate tick run.
        var burn = new FleetCommand { Direction = direction, Amount = 2, Delay = dt == 7 ? 59.7 : 60 };
        var review = burn.Preview(ctx, ship);
        int before = flight.Encounter.Survey.Visited(0);
        var forecast = flight.Encounter.ProjectSurvey(review.Node);
        Assert.AreEqual(success ? 128 : 127, forecast);
        Assert.AreEqual(before, flight.Encounter.Survey.Visited(0));
        Assert.True(burn.Apply(ctx, review));
        Assert.IsNull(flight.Encounter.ProjectSurvey(review.Node), "Do not ignore the queued maneuver.");
        using var runner = new BodyPhysicsStepper(ctx.BodyService, ctx);
        for (int t = 0; t < CoverageSurvey.Hour; t += dt) runner.Step(dt);
        Assert.AreEqual(forecast, flight.Encounter.Survey.Visited(0));
        Assert.Greater(flight.Encounter.Minimum, m.Target);
        Assert.AreEqual(m.AvoidanceBudget, flight.DeltaV, .0001);
        Assert.AreEqual(CoverageSurvey.Hour, flight.Time);
        Assert.AreEqual(success, flight.Complete);
        Assert.AreEqual(success ? null : "Coverage below target", flight.Failure);
        Assert.AreEqual(success ? 100 : 100.0 * 127 / 128, flight.Encounter.Survey.Percent(0));
    }

    [Test]
    public void DeadAirDiscardsEarlyContactsAndCanBeWonOnHard()
    {
        var rules = FillTheGaps.Rules(8, 1, 1200, 70, 6, true, Difficulty.Hard);
        var network = new GroundStations(null, false);
        rules.InitializeNetwork(network);
        var score = new CoverageSurvey(rules, network, 637.81f);
        Assert.True(network.Rule(2, 3599).Online());
        Assert.False(network.Rule(2, 3600).Online());
        FillTheGaps.Forecast(score, FillTheGaps.PreviewPaths(rules, Mu * 1e12), Mu, default);
        Assert.True(score.Passes(new MissionDefinition(Difficulty.Hard, Objective.DeadAir).Target));
        for (int i = 0; i < score.Total; i++)
        {
            Assert.That(score.ContactTime(i), Is.InRange(3600, 9000));
            Assert.That(score.FirstStation(i), Is.InRange(0, 1));
        }
    }
}
