using System;
using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using Unity.Mathematics;

public partial class FlightExecution_EditModeTests
{
    private const double Mu = PhysicsConstants.EarthMuMeters / 1e12;
    private SimTestRig rig;
    private NBody body;
    private ManeuverNodeManager nodes;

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
    }

    [TearDown]
    public void TearDown() => rig?.Dispose();

    private void Queue(int count, double epoch = 0)
    {
        for (int i = 0; i < count; i++)
        {
            var node = new ManeuverNode { targetBody = body, isFinalized = true, burnType = BurnType.Prograde,
                burnTime = epoch + .1 + i * 1.2, duration = .2 };
            body.Onboard.Schedule(node);
            if (i == 0) nodes.AttachSchedule(body);
        }
    }

    [TestCase(.02f)]
    [TestCase(.6f)]
    [TestCase(1.5f)]
    [TestCase(5f)]
    public void Four_burn_flight_delivers_all_commands(float tick)
    {
        var initial = new TrajectoryInitialState(body.state.position, body.state.velocity, 1000, 0, 0, Mu);
        var burns = new TrajectoryMatchedPredictor.EncounterBurn[4];
        for (int i = 0; i < burns.Length; i++)
            burns[i] = new TrajectoryMatchedPredictor.EncounterBurn(.1 + 1.2 * i, .2, BurnType.Prograde, 10000, 600, 400, 350, false);
        Assert.IsTrue(TrajectoryMatchedPredictor.TryPropagatePairToTime(initial, initial, 15, default, out var expected, burns));
        Queue(4);
        for (int i = 0; i < Math.Round(15 / tick); i++) rig.BodyService.AdvancePhysics(tick);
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
        rig.BodyService.AdvancePhysics(5);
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
        for (double t = 0; t < duration; t += 5) rig.BodyService.AdvancePhysics((float)Math.Min(5, duration - t));
        double energy = math.lengthsq(body.state.velocity) / 2 - Mu / math.length(body.state.position);
        Assert.That(energy, Is.EqualTo(-Mu / (2 * a)).Within(1e-9));
        Assert.That(math.length(math.cross(body.state.position, body.state.velocity)), Is.EqualTo(h).Within(h * 1e-9));
    }

    [Test]
    public void Retrograde_intercept_is_repeatable_and_replays_inside_contact_radius()
    {
        var a = new TrajectoryInitialState(body.state.position, body.state.velocity, 1000, 0, 0, Mu);
        var b = new TrajectoryInitialState(new double3(0, 720, 0),
            new double3(Math.Sqrt(Mu / 720), 0, 0), 1000, 0, 0, Mu);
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
        var a = new TrajectoryInitialState(body.state.position, body.state.velocity, 1000, 0, 0, Mu);
        var b = new TrajectoryInitialState(new double3(-700, 0, 0),
            new double3(0, -Math.Cos(tilt), -Math.Sin(tilt)) * Math.Sqrt(Mu / 700), 1000, 0, 0, Mu);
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
        TrajectoryInitialState Initial(NBody sat) => new(sat.state.position, sat.state.velocity,
            sat.TotalMassKilograms, 0, 0, mu);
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
        for (int i = 0; i <= plan.ArrivalSeconds / 5 + 1 && outcome == null; i++) rig.BodyService.AdvancePhysics(5);
        Assert.AreEqual(ManeuverNodeManager.RendezvousOutcome.Succeeded, outcome, reason);
        Assert.That(body.DeliveredDeltaVMetersPerSecond, Is.EqualTo(plan.DeltaV).Within(.01));
        Assert.That(400 - body.FuelMassKilograms, Is.EqualTo(plan.FuelKg).Within(.01));
    }

    [TestCase(MissionDefinition.Difficulty.Easy, 0, .02f)]
    [TestCase(MissionDefinition.Difficulty.Normal, 0, 1.5f)]
    [TestCase(MissionDefinition.Difficulty.Hard, 0, 5f)]
    [TestCase(MissionDefinition.Difficulty.Hard, -30, .6f)]
    [TestCase(MissionDefinition.Difficulty.Hard, 30, 1.5f)]
    [TestCase(MissionDefinition.Difficulty.Hard, 0, 5f, true)]
    public void Apogee_mission_reference_flight(MissionDefinition.Difficulty level, int offset, float tick,
        bool wasteFuelAtApogee = false)
    {
        var mission = new MissionDefinition(level);
        rig.Earth.radius = 637.81f;
        rig.Earth.trueMass = 5.972168e24;
        double mu = PhysicsConstants.GDouble * rig.Earth.trueMass;
        body.dragCoefficient = 2.2f;
        Assert.IsTrue(body.TrySetMassesKilograms(MissionDefinition.DryMass, mission.Fuel));
        Assert.IsTrue(body.TrySetUnlimitedPropellant(!mission.Finite));
        mission.InitialState(rig.Earth.radius, mu, out var p, out var v);
        body.state.position = p.ToVector3().ToDouble3();
        body.state.velocity = v.ToVector3().ToDouble3();
        var initial = BodyOrbit.Parameters(body, rig.BodyService);
        double Km(float r) => (r - rig.Earth.radius) * SimulationUnits.KilometersPerUnit;
        Assert.That(Km(initial.apogeeRadius), Is.EqualTo(mission.Apogee).Within(.02));
        Assert.That(Km(initial.perigeeRadius), Is.EqualTo(mission.Perigee).Within(.02));

        double rp = rig.Earth.radius + mission.Perigee / 10d;
        double Speed(double altitude) => Math.Sqrt(mu * (2 / rp - 2 / (rp + rig.Earth.radius + altitude / 10)));
        double dv = (Speed(MissionDefinition.Goal) - Speed(mission.Apogee)) * SimulationUnits.MetersPerUnit;
        double exhaust = MissionDefinition.Isp * PhysicsConstants.StandardGravityMetersPerSecondSquared;
        double duration = body.TotalMassKilograms / MissionDefinition.Thrust *
            (mission.Finite ? exhaust * (1 - Math.Exp(-dv / exhaust)) : dv);
        var node = new ManeuverNode
        {
            targetBody = body, isFinalized = true, burnType = BurnType.Prograde,
            burnTime = wasteFuelAtApogee || !mission.Finite ? 1 : initial.timeToPerigee + offset - duration / 2,
            duration = wasteFuelAtApogee ? 12 : duration
        };
        body.Onboard.Schedule(node);
        nodes.AttachSchedule(body);
        Assert.That(node.burnTime, Is.InRange(0d, 3100d));
        for (double t = 0; t < node.burnTime + node.duration + 2; t += tick) rig.BodyService.AdvancePhysics(tick);
        var final = BodyOrbit.Parameters(body, rig.BodyService);
        TestContext.WriteLine($"Apogee {Km(final.apogeeRadius):F2} km, fuel left {body.FuelMassKilograms:F3} kg");
        Assert.AreEqual(!wasteFuelAtApogee, mission.MeetsGoal(Km(final.apogeeRadius), Km(final.perigeeRadius)));
        if (mission.Finite) Assert.AreEqual(wasteFuelAtApogee, body.FuelMassKilograms == 0);
    }

    [Test]
    public void Mission_review_rejects_manual_thrust_and_new_nodes()
    {
        nodes.Initialize(rig.Ctx);
        rig.Ctx.IsMissionReview = true;
        rig.Ctx.ThrustController.ApplyThrust(body, UnityEngine.Vector3.forward);
        nodes.OnAddManeuverNode();
        Assert.IsFalse(nodes.HasNode);
        Assert.AreEqual(UnityEngine.Vector3.zero, body.state.force);
        rig.BodyService.AdvancePhysics(1);
        Assert.AreEqual(0, body.DeliveredDeltaVMetersPerSecond);
        Assert.AreEqual(1, rig.Ctx.BodyRuntimeCoordinator.SimulationTimeSeconds);
    }

    [Test]
    public void Draft_refreshes_on_radio_changes_even_when_time_is_still()
    {
        var ctx = rig.Ctx;
        var preview = rig.Root.AddComponent<ManeuverPreviewController>();
        preview.Initialize(rig.BodyService, ctx.BodyRuntimeCoordinator, rig.Root.AddComponent<TrajectoryRenderer>(), ctx.Uplinks);
        var node = new ManeuverNode { targetBody = body, burnTime = 5, duration = 1, burnType = BurnType.Prograde };
        preview.RequestReadoutRefresh(node, true);
        Assert.IsNull(preview.UploadHint);
        int initial = preview.PredictionRevision;

        ctx.GroundControl = true;
        preview.LateUpdate();
        StringAssert.Contains("6 s", preview.UploadHint);
        Assert.AreEqual(initial + 1, preview.PredictionRevision);
        preview.LateUpdate();
        Assert.AreEqual(initial + 1, preview.PredictionRevision);

        ctx.Uplinks.Stations.SetMask(120, 10);
        preview.LateUpdate();
        Assert.AreEqual(initial + 2, preview.PredictionRevision);
        ctx.GroundControl = false;
        preview.LateUpdate();
        Assert.IsNull(preview.UploadHint);
        Assert.AreEqual(initial + 3, preview.PredictionRevision);
        ctx.Uplinks.Stations.SetMask(180, 0);
        preview.LateUpdate();
        Assert.AreEqual(initial + 3, preview.PredictionRevision);

        ctx.GroundControl = true;
        preview.LateUpdate();
        Assert.IsNotNull(preview.UploadHint);
        preview.Clear();
        preview.LateUpdate();
        Assert.IsNull(preview.UploadHint);
        Assert.IsNull(preview.SettledPreview);
        Assert.Zero(ctx.BodyRuntimeCoordinator.SimulationTimeSeconds);
        Assert.IsNull(body.NextCommand);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Draft_and_scheduled_previews_agree_between_simulation_ticks(bool queued)
    {
        var preview = rig.Root.AddComponent<ManeuverPreviewController>();
        preview.Initialize(rig.BodyService, rig.Ctx.BodyRuntimeCoordinator, rig.Root.AddComponent<TrajectoryRenderer>());
        var node = new ManeuverNode
        {
            targetBody = body, burnTime = 61.01, duration = 3.9f, burnType = BurnType.Prograde,
            hasPredictionSeed = queued, predictionSeedTime = queued ? 20 : 0,
            predictionSeedPosition = body.state.position, predictionSeedVelocity = body.state.velocity,
            predictionSeedMassKg = body.TotalMassKilograms, predictionSeedFuelKg = body.FuelMassKilograms
        };
        preview.RequestReadoutRefresh(node, true);
        Assert.AreEqual(64.92, node.predictedBurnEndTime, .00001);
        Assert.AreEqual(61.01, node.burnTime, "The preview must preserve the editable input.");
        var draftPosition = node.predictedPostBurnPosition;
        var draftFuel = node.predictedPostBurnFuelKg;
        node.isFinalized = true;
        node.burnTime = 3051d * BodyRuntimeCoordinator.BaseSimulationStep;
        node.duration = 195d * BodyRuntimeCoordinator.BaseSimulationStep;
        preview.RequestReadoutRefresh(node, true);
        Assert.Less(math.distance(node.predictedPostBurnPosition, draftPosition) * SimulationUnits.MetersPerUnit, .001);
        Assert.AreEqual(draftFuel, node.predictedPostBurnFuelKg, .00001);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Preview_explains_fuel_cutoff_and_clears_it_for_shorter_burns(bool queued)
    {
        Assert.IsTrue(body.TrySetFuelMassKilograms(queued ? 100 : 24));
        Assert.IsTrue(body.TrySetUnlimitedPropellant(false));
        var preview = rig.Root.AddComponent<ManeuverPreviewController>();
        var readout = rig.Root.AddComponent<OrbitPreviewUI>();
        var label = new UnityEngine.GameObject("Heading", typeof(UnityEngine.RectTransform));
        label.transform.SetParent(rig.Root.transform);
        readout.previewHeading = label.AddComponent<TMPro.TextMeshProUGUI>();
        typeof(ManeuverPreviewController).GetField("orbitPreviewUI", BindingFlags.NonPublic | BindingFlags.Instance)
            .SetValue(preview, readout);
        preview.Initialize(rig.BodyService, rig.Ctx.BodyRuntimeCoordinator, rig.Root.AddComponent<TrajectoryRenderer>());
        var node = new ManeuverNode
        {
            targetBody = body, burnTime = 20, duration = 20, burnType = BurnType.Prograde,
            hasPredictionSeed = queued, predictionSeedFuelKg = 24, predictionSeedMassKg = 624,
            predictionSeedPosition = body.state.position, predictionSeedVelocity = body.state.velocity
        };
        preview.RequestReadoutRefresh(node, true);
        Assert.IsTrue(node.insufficientPropellant);
        StringAssert.Contains($"FUEL EMPTY AT {24 / body.FuelFlowKilogramsPerSecond:0.00} s", readout.previewHeading.text);
        node.duration = 4;
        preview.RequestReadoutRefresh(node, true);
        Assert.IsFalse(node.insufficientPropellant);
        StringAssert.Contains("AFTER BURN", readout.previewHeading.text);
    }


    [Test]
    public void Recovery_fails_only_on_actual_entry_and_freezes_the_report([Values] MissionDefinition.Difficulty level)
    {
        var mission = new MissionDefinition(level, MissionDefinition.Objective.Recovery);
        rig.Earth.radius = 637.81f;
        mission.InitialState(rig.Earth.radius, Mu, out var p, out var v);
        body.state.position = p;
        body.state.velocity = v;
        var flight = new MissionFlight(rig.Ctx, mission, (body, null));
        var clock = rig.Ctx.BodyRuntimeCoordinator;
        clock.SimulationAdvanced += flight.Sample;
        try
        {
            Assert.Less(flight.Perigee, MissionDefinition.Floor);
            Assert.IsFalse(flight.Ended);
            double Altitude() => (math.length(body.state.position - rig.Earth.state.position) - rig.Earth.radius)
                * SimulationUnits.KilometersPerUnit;
            for (int i = 0; i < 150 && !flight.Ended; i++)
            {
                Assert.GreaterOrEqual(Altitude(), MissionDefinition.Floor);
                rig.BodyService.AdvancePhysics(50);
            }
            Assert.AreEqual("Below 250 km", flight.Failure);
            Assert.IsFalse(flight.Complete);
            Assert.Less(Altitude(), MissionDefinition.Floor);
            double end = flight.Time;
            rig.BodyService.AdvancePhysics(50);
            Assert.Greater(clock.SimulationTimeSeconds, end);
            Assert.AreEqual(end, flight.Time);
        }
        finally
        {
            clock.SimulationAdvanced -= flight.Sample;
            flight.Disconnect();
        }
    }

    [Test]
    public void Navigation_and_transfer_reference_flights(
        [Values(MissionDefinition.Objective.Apogee, MissionDefinition.Objective.Circularize,
            MissionDefinition.Objective.Descend, MissionDefinition.Objective.Trim, MissionDefinition.Objective.Reshape,
            MissionDefinition.Objective.Widen, MissionDefinition.Objective.Climb, MissionDefinition.Objective.Recovery,
            MissionDefinition.Objective.LongExposure, MissionDefinition.Objective.InclinedArrival, MissionDefinition.Objective.Period, MissionDefinition.Objective.Tilt,
            MissionDefinition.Objective.TimedOrbit, MissionDefinition.Objective.Realign,
            MissionDefinition.Objective.Shape, MissionDefinition.Objective.Transfer,
            MissionDefinition.Objective.Switchback, MissionDefinition.Objective.Phase,
            MissionDefinition.Objective.Pursuit, MissionDefinition.Objective.DropIn, MissionDefinition.Objective.Crossing)] MissionDefinition.Objective task,
        [Values] MissionDefinition.Difficulty level)
    {
        var mission = new MissionDefinition(level, task);
        rig.Earth.radius = 637.81f;
        rig.Earth.trueMass = 5.972168e24;
        double mu = PhysicsConstants.GDouble * rig.Earth.trueMass;
        Assert.IsTrue(body.TrySetMassesKilograms(MissionDefinition.DryMass, mission.Fuel));
        Assert.IsTrue(body.TrySetUnlimitedPropellant(!mission.Finite));
        mission.InitialState(rig.Earth.radius, mu, out var p, out var v);
        body.radius = SatelliteSizing.DefaultPhysicalRadiusMeters / SimulationUnits.MetersPerUnit;
        body.dragCoefficient = 2.2f;
        body.state.position = p.ToVector3().ToDouble3();
        body.state.velocity = v.ToVector3().ToDouble3();
        var initial = BodyOrbit.Parameters(body, rig.BodyService);
        Assert.IsFalse(mission.MeetsGoal(mission.Apogee, mission.Perigee, initial));

        double Radius(double km) => rig.Earth.radius + km / SimulationUnits.KilometersPerUnit;
        double Speed(double r, double other) => Math.Sqrt(mu * (2 / r - 2 / (r + other)));
        double HalfLap(double r, double other) => Math.PI * Math.Sqrt(Math.Pow((r + other) / 2, 3) / mu);
        double Axis(double period) => Math.Pow(mu * Math.Pow(period / (2 * Math.PI), 2), 1d / 3);
        double mass = body.TotalMassKilograms;
        double end = 0;
        void Burn(double center, double change, bool plane = false)
        {
            double dv = Math.Abs(change) * SimulationUnits.MetersPerUnit;
            double exhaust = MissionDefinition.Isp * PhysicsConstants.StandardGravityMetersPerSecondSquared;
            double burned = mass * (1 - Math.Exp(-dv / exhaust));
            double duration = (mission.Finite ? burned * exhaust : mass * dv) / MissionDefinition.Thrust;
            // Use only durations available on the maneuver controls.
            duration = Math.Round(duration / .02) * .02;
            if (mission.Finite) mass -= duration * MissionDefinition.Thrust / exhaust;
            var node = new ManeuverNode
            {
                targetBody = body, isFinalized = true, burnType = plane ?
                    (task == MissionDefinition.Objective.InclinedArrival ? BurnType.AntiNormal : BurnType.Normal) :
                    change < 0 ? BurnType.Retrograde : BurnType.Prograde,
                burnTime = center - duration / 2, duration = duration
            };
            typeof(ManeuverNodeManager).GetMethod("BuildNodeFixedStepSchedule", BindingFlags.Instance | BindingFlags.NonPublic)
                .Invoke(nodes, new object[] { node });
            Assert.Greater(node.burnTime, end);
            body.Onboard.Schedule(node);
            if (end == 0) nodes.AttachSchedule(body);
            end = center + duration / 2;
        }

        double low = Radius(mission.Perigee), high = Radius(mission.Apogee);
        double outer = Radius(mission.Target), inner = Radius(mission.LowTarget);
        double atLow = low == high || initial.timeToPerigee < 25 ? 60 : initial.timeToPerigee;
        double atHigh = low == high || initial.timeToApogee < 25 ? 60 : initial.timeToApogee;
        NBody relay = null;
        RendezvousHold hold = null;
        switch (task)
        {
            case MissionDefinition.Objective.Recovery:
                Burn(atHigh, Speed(high, inner) - Speed(high, low));
                break;
            case MissionDefinition.Objective.LongExposure:
                double major = Axis(mission.MetricTarget);
                outer = major * (1 + mission.TargetEccentricity);
                inner = major * (1 - mission.TargetEccentricity);
                Burn(atLow, Speed(low, outer) - Speed(low, high));
                Burn(atLow + HalfLap(low, outer), Speed(outer, inner) - Speed(outer, low));
                break;
            case MissionDefinition.Objective.TimedOrbit:
                double circular = Axis(5700);
                Burn(atHigh, Speed(high, circular) - Speed(high, low));
                Burn(atHigh + HalfLap(high, circular), Speed(circular, circular) - Speed(circular, high));
                break;
            case MissionDefinition.Objective.Realign:
                Burn(atHigh, Speed(high, low) * mission.InitialTilt * Math.PI / 180, true);
                Burn(atHigh + 25, Speed(high, inner) - Speed(high, low));
                Burn(atHigh + HalfLap(high, inner), Speed(inner, outer) - Speed(inner, high));
                break;
            case MissionDefinition.Objective.Apogee:
            case MissionDefinition.Objective.Trim:
                Burn(atLow, Speed(low, outer) - Speed(low, high));
                break;
            case MissionDefinition.Objective.Circularize:
                Burn(atHigh, Speed(high, high) - Speed(high, low));
                break;
            case MissionDefinition.Objective.Descend:
            case MissionDefinition.Objective.Reshape:
                Burn(atHigh, Speed(high, inner) - Speed(high, low));
                Burn(atHigh + HalfLap(high, inner), Speed(inner, outer) - Speed(inner, high));
                break;
            case MissionDefinition.Objective.Widen:
            case MissionDefinition.Objective.Climb:
            case MissionDefinition.Objective.Switchback:
            case MissionDefinition.Objective.Transfer:
                Burn(atLow, Speed(low, outer) - Speed(low, high));
                double arrival = atLow + HalfLap(low, outer);
                if (mission.HasPlaneGoal)
                {
                    Burn(arrival, Speed(outer, low) * mission.TargetTilt * Math.PI / 180, true);
                    arrival += 28;
                }
                Burn(arrival, Speed(outer, inner) - Speed(outer, low));
                break;
            case MissionDefinition.Objective.Pursuit:
            case MissionDefinition.Objective.DropIn:
            case MissionDefinition.Objective.InclinedArrival:
            case MissionDefinition.Objective.Crossing:
            case MissionDefinition.Objective.Phase:
                relay = new UnityEngine.GameObject("Relay").AddComponent<NBody>();
                relay.transform.SetParent(rig.Root.transform);
                relay.radius = body.radius;
                relay.dragCoefficient = body.dragCoefficient;
                rig.BodyService.Register(relay);
                relay.trueMass = 600;
                mission.TargetState(rig.Earth.radius, mu, out p, out v);
                relay.state.position = p.ToVector3().ToDouble3();
                relay.state.velocity = v.ToVector3().ToDouble3();
                hold = new RendezvousHold(mission);
                if (task != MissionDefinition.Objective.Phase)
                {
                    double departure;
                    if (task is MissionDefinition.Objective.Crossing or MissionDefinition.Objective.InclinedArrival)
                    {
                        double turn = Math.Abs(mission.InitialTilt - mission.RelayTilt) * Math.PI / 180;
                        Burn(HalfLap(low, low), Speed(low, low) * turn, true);
                        departure = HalfLap(low, low) + 25;
                    }
                    else
                    {
                        int index = (int)level;
                        departure = task == MissionDefinition.Objective.Pursuit
                            ? new[] { 180, 450, 900 }[index] : new[] { 240, 600, 1200 }[index];
                    }
                    Burn(departure, Speed(low, outer) - Speed(low, low));
                    Burn(departure + HalfLap(low, outer), Speed(outer, outer) - Speed(outer, low));
                    break;
                }
                int laps = level == MissionDefinition.Difficulty.Hard ? 2 : 1;
                // Finish on the side of Relay that avoids crossing through it during braking.
                double gap = mission.PhaseDegrees / 360;
                double period = 2 * HalfLap(low, low) * (1 - gap / laps);
                double change = Speed(low, 2 * Axis(period) - low) - Speed(low, low);
                if (level != MissionDefinition.Difficulty.Hard)
                    change += Math.Sign(change) * .3 / SimulationUnits.MetersPerUnit;
                Burn(atLow, change);
                double duration = nodes.CurrentNode.duration;
                double ve = MissionDefinition.Isp * PhysicsConstants.StandardGravityMetersPerSecondSquared;
                double delivered = mission.Finite ? ve * Math.Log(body.TotalMassKilograms / mass)
                    : duration * MissionDefinition.Thrust / mass;
                double speed = Speed(low, low) + Math.Sign(change) * delivered / SimulationUnits.MetersPerUnit;
                double a = 1 / (2 / low - speed * speed / mu);
                period = 2 * Math.PI * Math.Sqrt(a * a * a / mu);
                Burn(atLow + period * laps, -Math.Sign(change) * delivered / SimulationUnits.MetersPerUnit);
                break;
            case MissionDefinition.Objective.Tilt:
                Burn(atHigh, Speed(high, low) * Math.PI / 60, true);
                break;
            default:
                double axis = task == MissionDefinition.Objective.Shape ? low / (1 - .05) : Axis(6000);
                Burn(atLow, Speed(low, 2 * axis - low) - Speed(low, high));
                break;
        }

        double finish = end + 2 + (hold != null ? MissionDefinition.HoldSeconds : 0);
        for (double t = 0; t < finish; t += .6f)
        {
            rig.BodyService.AdvancePhysics(.6f);
            if (hold != null)
                hold.Sample(t, relay.state.position - body.state.position, relay.state.velocity - body.state.velocity, t > end);
        }
        var final = BodyOrbit.Parameters(body, rig.BodyService);
        double Km(float radius) => (radius - rig.Earth.radius) * SimulationUnits.KilometersPerUnit;
        double ap = Km(final.apogeeRadius), pe = Km(final.perigeeRadius);
        TestContext.WriteLine($"{task} {level} Pe {pe:F3}, Ap {ap:F3}, i {final.inclination:F4}, e {final.eccentricity:F6}, T {final.orbitalPeriod:F3}, fuel {body.FuelMassKilograms:F3}");
        if (hold != null)
        {
            TestContext.WriteLine($"Gap {hold.RangeKm:F3} km, relative speed {hold.Speed:F3} m/s");
            Assert.IsTrue(hold.Complete);
            Assert.Greater(hold.RangeKm, .1);
            return;
        }
        Assert.IsTrue(mission.MeetsGoal(ap, pe, final));
        Assert.IsFalse(mission.MeetsGoal(ap, 249, final));
        if (mission.HasPlaneGoal) final.inclination = (float)mission.InitialTilt;
        else if (mission.ChecksShape) final.eccentricity = .05f;
        else return;
        Assert.IsFalse(mission.MeetsGoal(ap, pe, final));
    }

    [TestCase(1.28f, 64)]
    [TestCase(2.54f, 127)]
    [TestCase(3.98f, 199)]
    [TestCase(3.981f, 200)]
    public void Duration_alignment_preserves_whole_steps_and_rounds_partial_steps_up(float seconds, int steps)
    {
        Assert.AreEqual(steps, ManeuverNodeTiming.DurationSteps(seconds));
        Assert.AreEqual(steps, ManeuverNodeTiming.DurationSteps((float)(steps * BodyRuntimeCoordinator.BaseSimulationStep)));
    }

    [Test]
    public void Rendezvous_requires_continuous_slow_coast()
    {
        var mission = new MissionDefinition(MissionDefinition.Difficulty.Hard, MissionDefinition.Objective.Phase);
        var hold = new RendezvousHold(mission);
        var gap = new double3(.1, 0, 0);
        hold.Sample(0, gap, double3.zero, true);
        hold.Sample(29, gap, new double3(0, .001, 0), true);
        Assert.IsFalse(hold.Holding, "A sideways flyby has zero range rate but too much relative speed.");
        hold.Sample(30, gap, double3.zero, true);
        hold.Sample(59, gap, double3.zero, false);
        hold.Sample(60, gap, double3.zero, true);
        hold.Sample(89, gap, double3.zero, true);
        Assert.IsFalse(hold.Complete);
        hold.Sample(90, gap, double3.zero, true);
        Assert.IsTrue(hold.Complete);
        hold.Sample(91, gap * 10, double3.zero, true);
        Assert.IsFalse(hold.Holding);
    }
}

