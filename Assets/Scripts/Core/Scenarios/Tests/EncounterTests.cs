using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;
using Coast = SatelliteContactForecast.Coast;
using Objective = MissionDefinition.Objective;
using Difficulty = MissionDefinition.Difficulty;

public sealed class EncounterTests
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
        double angle = 2 * math.sqrt(Mu / (700d * 700 * 700)) * EncounterFlight.PassTime;
        relay.state.position = 700 * new double3(math.cos(angle), 0, math.sin(angle));
        relay.state.velocity = math.sqrt(Mu / 700) * new double3(math.sin(angle), 0, -math.cos(angle));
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
        var burn = new FleetCommand { Direction = direction, Amount = 2, Delay = 60 };
        Assert.True(burn.Apply(ctx, burn.Preview(ctx, ship)));
        using var runner = new BodyPhysicsStepper(ctx.BodyService, ctx);
        for (int t = 0; t < CoverageSurvey.Hour; t += dt) runner.Step(dt);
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
