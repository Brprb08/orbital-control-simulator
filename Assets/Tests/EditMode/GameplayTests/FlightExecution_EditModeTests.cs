using System;
using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using Unity.Mathematics;

public class FlightExecution_EditModeTests
{
    private const double Mu = PhysicsConstants.EarthMuMeters / 1e12;
    private SimTestRig rig;
    private NBody body;
    private ManeuverNodeManager nodes;
    private Action<float> step;

    [SetUp]
    public void SetUp()
    {
        rig = SimTestBootstrap.CreateBasic(1);
        var ctx = rig.Ctx;
        ctx.BodyRuntimeCoordinator = rig.Root.AddComponent<BodyRuntimeCoordinator>();
        ctx.BodyRuntimeCoordinator.Initialize(ctx);
        ctx.ThrustController = rig.Root.AddComponent<ThrustController>();
        ctx.ThrustController.thrustParticles = rig.Root.AddComponent<UnityEngine.ParticleSystem>();
        ctx.ThrustController.Initialize(ctx);
        nodes = ctx.ManeuverNodeManager = rig.Root.AddComponent<ManeuverNodeManager>();
        nodes.bodyRuntimeCoordinator = ctx.BodyRuntimeCoordinator;
        rig.Earth.trueMass = Mu / PhysicsConstants.GDouble;
        body = rig.Satellites[0];
        body.radius = .0001f;
        body.dragCoefficient = 0;
        body.state.position = new double3(700, 0, 0);
        body.state.velocity = new double3(0, Math.Sqrt(Mu / 700), 0);
        Assert.IsTrue(body.TrySetMassesKilograms(600, 400));
        Assert.IsTrue(body.TryConfigurePropulsion(10000, 350));
        var physics = typeof(BodyService).GetField("physicsStepper", BindingFlags.Instance | BindingFlags.NonPublic)
            .GetValue(rig.BodyService);
        step = (Action<float>)physics.GetType().GetMethod("Step").CreateDelegate(typeof(Action<float>), physics);
    }

    [TearDown]
    public void TearDown() => rig?.Dispose();

    private void Queue(int count)
    {
        var queue = (Queue<ManeuverNode>)typeof(ManeuverNodeManager)
            .GetField("manualQueue", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(nodes);
        for (int i = 0; i < count; i++)
        {
            var node = new ManeuverNode { targetBody = body, isFinalized = true, burnType = BurnType.Prograde,
                burnTime = .1 + i * 1.2, duration = .2 };
            if (i == 0) typeof(ManeuverNodeManager).GetProperty("CurrentNode").SetValue(nodes, node);
            else queue.Enqueue(node);
        }
    }

    [TestCase(.02f)]
    [TestCase(.6f)]
    [TestCase(1.5f)]
    [TestCase(5f)]
    public void Four_burn_flight_delivers_all_commands(float tick)
    {
        var initial = new TrajectoryMatchedPredictionWorkItem(body.state.position, body.state.velocity, 1000, 0, 0, Mu, 1, .02f, 2);
        var burns = new TrajectoryMatchedPredictor.EncounterBurn[4];
        for (int i = 0; i < burns.Length; i++)
            burns[i] = new TrajectoryMatchedPredictor.EncounterBurn(.1 + 1.2 * i, .2, BurnType.Prograde, 10000, 600, 400, 350, false);
        Assert.IsTrue(TrajectoryMatchedPredictor.TryPropagatePairToTime(initial, initial, 15, default, out var expected, burns));
        Queue(4);
        for (int i = 0; i < Math.Round(15 / tick); i++) step(tick);
        Assert.IsFalse(nodes.HasNode);
        Assert.Less(math.distance(expected.A, body.state.position) * SimulationUnits.MetersPerUnit, .01);
        Assert.Less(math.distance(expected.VA, body.state.velocity) * SimulationUnits.MetersPerUnit, .001);
        Assert.That(body.DeliveredDeltaVMetersPerSecond, Is.EqualTo(8).Within(.0001));
    }

    [Test]
    public void Burnout_inside_first_command_cuts_off_remaining_thrust()
    {
        double fuel = body.FuelFlowKilogramsPerSecond * .075;
        Assert.IsTrue(body.TrySetFuelMassKilograms(fuel));
        Assert.IsTrue(body.TrySetUnlimitedPropellant(false));
        double expected = body.AvailableDeltaVMetersPerSecond;
        Queue(2);
        step(5);
        Assert.AreEqual(0, body.FuelMassKilograms);
        Assert.That(body.DeliveredDeltaVMetersPerSecond, Is.EqualTo(expected).Within(.0001));
    }

    [TestCase(0.0, 100)]
    [TestCase(0.7, 2)]
    public void Coast_preserves_energy_and_angular_momentum(double eccentricity, int revolutions)
    {
        double a = 700 / (1 - eccentricity);
        body.state.velocity = new double3(0, Math.Sqrt(Mu * (1 + eccentricity) / 700), 0);
        double h = math.length(math.cross(body.state.position, body.state.velocity));
        double duration = revolutions * 2 * Math.PI * Math.Sqrt(a * a * a / Mu);
        for (double t = 0; t < duration; t += 5) step((float)Math.Min(5, duration - t));
        double energy = math.lengthsq(body.state.velocity) / 2 - Mu / math.length(body.state.position);
        Assert.That(energy, Is.EqualTo(-Mu / (2 * a)).Within(1e-9));
        Assert.That(math.length(math.cross(body.state.position, body.state.velocity)), Is.EqualTo(h).Within(h * 1e-9));
    }

    [Test]
    public void Retrograde_intercept_is_repeatable_and_replays_inside_contact_radius()
    {
        var a = new TrajectoryMatchedPredictionWorkItem(body.state.position, body.state.velocity, 1000, 0, 0, Mu, 1, .02f, 2);
        var b = new TrajectoryMatchedPredictionWorkItem(new double3(0, 720, 0),
            new double3(Math.Sqrt(Mu / 720), 0, 0), 1000, 0, 0, Mu, 1, .02f, 2);
        var engine = new RendezvousPlanner.Propulsion(10000, 600, 400, 350, true);
        var goal = new RendezvousPlanner.ArrivalGoal(RendezvousPlanner.ArrivalMode.Intercept,
            RendezvousPlanner.WaypointDirection.Retrograde, 0, 2);
        var settings = RendezvousPlanner.Settings.Default.WithGoal(goal);
        var plan = RendezvousPlanner.Solve(a, b, engine, default, settings: settings);
        Assert.IsTrue(plan.Success, plan.Message);
        var repeat = RendezvousPlanner.Solve(a, b, engine, default, settings: settings);
        Assert.AreEqual(plan.ArrivalSeconds, repeat.ArrivalSeconds);
        CollectionAssert.AreEqual(plan.Burns, repeat.Burns);
        Assert.IsTrue(TrajectoryMatchedPredictor.TryPropagatePairToTime(a, b, plan.ArrivalSeconds, default, out var end, plan.Burns));
        Assert.LessOrEqual(math.distance(end.A, end.B) * SimulationUnits.MetersPerUnit, goal.ContactDistanceMeters);
    }

    [TestCase(Math.PI / 2)]
    [TestCase(Math.PI - .001)]
    public void Insufficient_fuel_cannot_match_a_large_plane_change(double tilt)
    {
        var a = new TrajectoryMatchedPredictionWorkItem(body.state.position, body.state.velocity, 1000, 0, 0, Mu, 1, .02f, 2);
        var b = new TrajectoryMatchedPredictionWorkItem(new double3(-700, 0, 0),
            new double3(0, -Math.Cos(tilt), -Math.Sin(tilt)) * Math.Sqrt(Mu / 700), 1000, 0, 0, Mu, 1, .02f, 2);
        var engine = new RendezvousPlanner.Propulsion(10000, 999, 1, 350, true);
        var goal = new RendezvousPlanner.ArrivalGoal(RendezvousPlanner.ArrivalMode.Safe,
            RendezvousPlanner.WaypointDirection.Retrograde, 102, 2);
        var plan = RendezvousPlanner.Solve(a, b, engine, default, settings: RendezvousPlanner.Settings.Default.WithGoal(goal));
        Assert.IsFalse(plan.Success);
        Assert.IsNotEmpty(plan.Message);
    }

    [TestCase(.7, 0.0)]
    [TestCase(0.0, 0.0)]
    [TestCase(.15, .025)]
    public void Scheduled_transfer_reaches_verified_arrival(double eccentricity, double tilt)
    {
        var ctx = rig.Ctx;
        ctx.TrajectoryRenderer = rig.Root.AddComponent<TrajectoryRenderer>();
        ctx.TrajectoryRenderer.trackedBody = body;
        nodes.Initialize(ctx);
        var target = new UnityEngine.GameObject("Target").AddComponent<NBody>();
        target.transform.SetParent(rig.Root.transform);
        target.radius = body.radius;
        target.dragCoefficient = 0;
        ctx.BodyService.Register(target);
        target.trueMass = 1000;
        Assert.IsTrue(body.TrySetUnlimitedPropellant(false));
        double speed = Math.Sqrt(Mu * (1 + eccentricity) / 700);
        body.state.velocity = new double3(0, speed, 0);
        double c = Math.Cos(.05), s = Math.Sin(.05);
        double3 tangent = new double3(0, Math.Cos(tilt), Math.Sin(tilt));
        double3 radial = new double3(1, 0, 0);
        target.state.position = (radial * c + tangent * s) * 700;
        target.state.velocity = (tangent * c - radial * s) * speed;
        double mu = rig.Earth.TotalMassKilograms * PhysicsConstants.GDouble;
        TrajectoryMatchedPredictionWorkItem Initial(NBody sat) => new(sat.state.position, sat.state.velocity,
            sat.TotalMassKilograms, 0, 0, mu, 1, .02f, 2);
        var engine = new RendezvousPlanner.Propulsion(10000, 600, 400, 350, true);
        var goal = new RendezvousPlanner.ArrivalGoal(RendezvousPlanner.ArrivalMode.Safe,
            RendezvousPlanner.WaypointDirection.Retrograde, 102, 2);
        var plan = RendezvousPlanner.Solve(Initial(body), Initial(target), engine, default,
            settings: RendezvousPlanner.Settings.Default.WithGoal(goal));
        Assert.IsTrue(plan.Success, plan.Message);
        ManeuverNodeManager.RendezvousOutcome? outcome = null;
        string reason = null;
        nodes.RendezvousEnded += (result, message) => { outcome = result; reason = message; };
        Assert.IsTrue(nodes.TryScheduleRendezvousPlan(body, target, plan, 0));
        for (int i = 0; i <= plan.ArrivalSeconds / 5 + 1 && outcome == null; i++) step(5);
        Assert.AreEqual(ManeuverNodeManager.RendezvousOutcome.Succeeded, outcome, reason);
        Assert.That(body.DeliveredDeltaVMetersPerSecond, Is.EqualTo(plan.DeltaV).Within(.01));
        Assert.That(400 - body.FuelMassKilograms, Is.EqualTo(plan.FuelKg).Within(.01));
    }
}

