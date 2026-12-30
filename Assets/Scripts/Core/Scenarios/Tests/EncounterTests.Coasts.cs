using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;
using Coast = SatelliteContactForecast.Coast;
using Pointing = AttitudeController.PointingMode;
using Objective = MissionDefinition.Objective;
using Difficulty = MissionDefinition.Difficulty;

public sealed partial class EncounterTests
{
    [Test]
    public void DraftCenterUsesLiveStateOrPreviousCutoffAndRespectsSnapshot()
    {
        Build();
        var draft = new ManeuverNode
        {
            targetBody = ship, duration = 5.01,
            trajectorySnapshot = new List<Vector3> { Vector3.zero, Vector3.one },
            snapshotDeltaTime = 8000
        };
        string Find(FleetTiming apsis, out double at) =>
            ManeuverNodeTiming.FindApsis(draft, earth, 0, apsis, out at);
        StringAssert.Contains("Circular", Find(FleetTiming.Apogee, out _));
        const double a = 750;
        double period = 2 * System.Math.PI * math.sqrt(a * a * a / Mu);
        ship.state.velocity.z = math.sqrt(Mu * (2d / 700 - 1d / a));
        Assert.IsNull(Find(FleetTiming.Apogee, out double high));
        Assert.AreEqual(period / 2, high, .0001);
        Assert.IsNull(Find(FleetTiming.Perigee, out double low));
        Assert.AreEqual(period, low, .0001, "The current perigee is too soon to center a burn.");
        Assert.AreEqual(5.02, ManeuverNodeTiming.ScheduledDuration(draft.duration), .000001);

        draft.hasPredictionSeed = true;
        draft.snapshotStartTime = draft.predictionSeedTime = 123;
        draft.predictionSeedMassKg = 675;
        draft.predictionSeedPosition = new double3(-800, 0, 0);
        draft.predictionSeedVelocity = new double3(0, 0, -math.sqrt(Mu * (2d / 800 - 1d / a)));
        Assert.IsNull(Find(FleetTiming.Perigee, out double next));
        Assert.AreEqual(123 + period / 2, next, .0001);
        draft.snapshotDeltaTime = 600;
        Assert.IsNotNull(Find(FleetTiming.Perigee, out _));
        draft.isFinalized = true;
        draft.snapshotDeltaTime = 8000;
        Assert.IsNotNull(Find(FleetTiming.Apogee, out _));
    }

    [TestCase(true)]
    [TestCase(false)]
    public void J2CoastUsesTheMarkedExtremeRatherThanTheFirstTurningPoint(bool high)
    {
        Build();
        ctx.EnableJ2 = true;
        // ISS-like coast with a small peak near the equator, then a higher one.
        ship.state.position = new double3(678.053877077298, 21.6155254819242, 17.1323524973591);
        ship.state.velocity = new double3(-.0311658382816095, .600437114484338, .475903921014404);
        var displayed = OrbitalCalculations.TryParams(ship, ctx.BodyService);
        Assert.True(TrajectoryRenderer.ResolveDisplayApsides(ship, earth, ref displayed));
        var kind = high ? CoastStop.Event.Apogee : CoastStop.Event.Perigee;
        Assert.IsNull(CoastStop.Find(kind, ship, earth, 0, out double at));
        Assert.AreEqual(high ? displayed.timeToApogee : displayed.timeToPerigee, at, .01);
        Assert.Greater(at, 100);
        var draft = new ManeuverNode
        {
            targetBody = ship, duration = 10,
            trajectorySnapshot = new List<Vector3> { Vector3.zero, Vector3.one },
            snapshotDeltaTime = 7000
        };
        Assert.IsNull(ManeuverNodeTiming.FindApsis(draft, earth, 0,
            high ? FleetTiming.Apogee : FleetTiming.Perigee, out double middle));
        Assert.AreEqual(at, middle, .01);
        using var runner = new BodyPhysicsStepper(ctx.BodyService, ctx);
        for (double t = 0; t < at; t += 50) runner.Step((float)math.min(at - t, 50));
        double marked = high ? displayed.apogeeRadius : displayed.perigeeRadius;
        Assert.AreEqual(marked, math.length(ship.state.position), .0001);
        Assert.Less(math.abs(math.dot(ship.state.position, ship.state.velocity)), 1e-4);
    }

    [Test]
    public void EventWarpClipsLastStepAndContinuesAtOneSpeedAtApogee()
    {
        Build();
        ship.state.velocity.z = math.sqrt(Mu * (2d / 700 - 1d / 750));
        var clock = ctx.TimeController;
        clock.Initialize(ctx);
        clock.TogglePause();
        Assert.IsNull(CoastStop.Find(CoastStop.Event.Apogee, ship, earth, 0, out double at));
        var stop = new CoastStop(CoastStop.Event.Apogee, at, ship);
        CoastStop arrival = null;
        clock.Arrived += s => arrival = s;
        Assert.True(clock.WarpTo(stop));
        Assert.AreEqual(TimeController.MaxWarp, clock.ActiveTimeScale);
        Assert.AreEqual(1, clock.SavedScale);
        Assert.AreEqual(1, Time.timeScale, "The event driver owns the acceleration.");
        Assert.AreEqual(BodyRuntimeCoordinator.BaseSimulationStep, Time.fixedDeltaTime, 1e-7f);
        for (int i = 0; i < 100 && clock.Destination != null; i++) ctx.BodyService.AdvanceEventWarp();
        Assert.AreSame(stop, arrival);
        Assert.AreEqual(1, clock.ActiveTimeScale);
        Assert.AreEqual(at, ctx.BodyRuntimeCoordinator.SimulationTimeSeconds, 1e-9);
        Assert.AreEqual(800, math.length(ship.state.position), .000001);
        Assert.Less(math.abs(math.dot(ship.state.position, ship.state.velocity)), .00001);
        Assert.IsNull(clock.Destination);
        Assert.AreEqual(1f, Time.timeScale);
        Assert.AreEqual(.02f, clock.NextPhysicsStep());
    }

    [Test]
    public void PeriodWarpMatchesFineCoastingWithJ2AndAtmosphericDrag()
    {
        Build();
        ctx.BodyService.Deregister(relay);
        ctx.EnableJ2 = true;
        ctx.DisableDrag = false;
        double radius = earth.radius + 325000 / SimulationUnits.MetersPerUnit;
        double tilt = math.radians(51.6);
        ship.state.position = new double3(radius, 0, 0);
        ship.state.velocity = math.sqrt(Mu / radius) * new double3(0, math.sin(tilt), math.cos(tilt));
        ship.dragCoefficient = 2.2f;
        Assert.True(ship.TrySetDragAreaSquareMeters(30));
        Assert.Greater(ship.J2Scale, 0);
        Assert.Greater(ship.EffectiveDrag, 0);
        var reference = new CoastPath(ship.state.position, ship.state.velocity, ship);
        var clock = ctx.TimeController;
        clock.Initialize(ctx);
        Assert.IsNull(CoastStop.Find(CoastStop.Event.Period, ship, earth, 0, out double at));
        Assert.True(clock.WarpTo(new CoastStop(CoastStop.Event.Period, at, ship)));
        for (int i = 0; i < 100 && clock.Destination != null; i++) ctx.BodyService.AdvanceEventWarp();
        Assert.AreEqual(1, clock.ActiveTimeScale);
        double end = ctx.BodyRuntimeCoordinator.SimulationTimeSeconds;
        Assert.AreEqual(at, end, 1e-9);

        // Match the actual epoch, isolating propagation error from clock rounding.
        for (double t = .02; t < end; t += .02)
            if (!reference.At(Mu, t, out _)) Assert.Fail($"Invalid reference at {t} s");
        Assert.True(reference.At(Mu, end, out var p, out var v));
        double meters = math.distance(p, ship.state.position) * SimulationUnits.MetersPerUnit;
        double metersPerSecond = math.distance(v, ship.state.velocity) * SimulationUnits.MetersPerUnit;
        TestContext.WriteLine($"Warp at {end:F8} s, error {meters:G6} m, {metersPerSecond:G6} m/s");
        Assert.Less(meters, .001);
        Assert.Less(metersPerSecond, .000001);
    }

    [Test]
    public void OnePeriodUsesInstantaneousEnergyAndRespectsEarlierOrders()
    {
        Build();
        double period = 2 * System.Math.PI * math.sqrt(700d * 700 * 700 / Mu);
        string Find(out double at) => CoastStop.Find(CoastStop.Event.Period, ship, earth, 123, out at);
        Assert.IsNull(Find(out double stop));
        Assert.AreEqual(123 + period, stop, .000001);
        ship.ScheduleCommand(new ManeuverNode { targetBody = ship, isFinalized = true,
            burnTime = stop + CoastStop.BurnLead - 1, duration = 1 });
        Assert.IsNotNull(Find(out _));
        ship.ClearOnboard();
        ship.state.velocity *= 1.5;
        Assert.IsNotNull(Find(out _));
    }

    [Test]
    public void ReopeningWarpDoesNotOfferTheSameIgnitionWithinClockRounding()
    {
        Build();
        ctx.TimeController.Initialize(ctx);
        ship.ScheduleCommand(new ManeuverNode { targetBody = ship, isFinalized = true,
            burnTime = 2804.199937321, duration = 6.82 });
        const double actualStop = 2794.199936360;
        Assert.AreEqual("Imminent", CoastStop.Find(CoastStop.Event.Ignition, ship, earth, actualStop, out _));
        Assert.IsNull(CoastStop.Find(CoastStop.Event.Ignition, ship, earth, actualStop - .02, out _));
        Assert.False(ctx.TimeController.WarpTo(new CoastStop(CoastStop.Event.Ignition, .000001, ship)));
        Assert.IsNull(ctx.TimeController.Destination);
    }

    [Test]
    public void CoastingToAPassRequiresBothTracksToStayValid()
    {
        Build();
        var clock = ctx.TimeController;
        clock.Initialize(ctx);
        var stop = new CoastStop(CoastStop.Event.Pass, EncounterFlight.PassTime - CoastStop.ApproachLead,
            ship, other: relay);
        Assert.True(clock.WarpTo(stop));
        Assert.True(relay.TrySetMassKilograms(650));
        Assert.IsNull(clock.Destination);
        Assert.True(clock.WarpTo(stop));
        relay.ScheduleCommand(new ManeuverNode { targetBody = relay, isFinalized = true, burnTime = 100, duration = 5 });
        clock.NextPhysicsStep();
        Assert.IsNull(clock.Destination);
        relay.ClearOnboard();
        Assert.True(clock.WarpTo(stop));
        ctx.BodyRuntimeCoordinator.QueueRemoval(relay);
        clock.NextPhysicsStep();
        Assert.IsNull(clock.Destination);
        Assert.False(clock.WarpTo(stop));
    }

    [Test]
    public void AcceleratedCoastWaitsForScreeningAndYieldsToANewWarning()
    {
        Build();
        using var watch = new ConjunctionMonitor(ctx);
        ctx.Approaches = watch;
        var clock = ctx.TimeController;
        clock.Initialize(ctx);
        Assert.True(clock.WarpTo(new CoastStop(CoastStop.Event.Descending, 1800, ship)));
        Assert.True(System.Threading.SpinWait.SpinUntil(() =>
        {
            ctx.BodyService.AdvanceEventWarp();
            return clock.Paused;
        }, 5000));
        Assert.True(watch.AutoPaused);
        Assert.IsNull(clock.Destination);
        Assert.AreEqual(915, watch.Current.When, .001);
        Assert.Zero(ctx.BodyRuntimeCoordinator.SimulationTimeSeconds);
        watch.Dismiss();
        Assert.True(clock.WarpTo(new CoastStop(CoastStop.Event.Descending, 600, ship)));
        for (int i = 0; i < 20 && clock.Destination != null; i++) ctx.BodyService.AdvanceEventWarp();
        Assert.AreEqual(1, clock.ActiveTimeScale);
        Assert.AreEqual(600, ctx.BodyRuntimeCoordinator.SimulationTimeSeconds, .00001);
    }

    [Test]
    public void EachCraftResumesItsOwnTrackingThroughReselectionAndRestore()
    {
        Build();
        var first = ship.GetComponent<AttitudeController>();
        var other = relay.GetComponent<AttitudeController>();
        first.SetMode(Pointing.Retrograde);
        first.FreezeCurrentAttitude();
        first.FreezeCurrentAttitude();
        other.SetMode(Pointing.Nadir);
        other.FreezeCurrentAttitude();
        var saved = first.ResumeMode;
        first.ResumeTracking();
        Assert.AreEqual(Pointing.Retrograde, first.mode);
        other.ResumeTracking();
        Assert.AreEqual(Pointing.Nadir, other.mode);

        other.RestoreMode(Pointing.HoldCurrent, saved);
        other.ResumeTracking();
        Assert.AreEqual(Pointing.Retrograde, other.mode);
        var legacy = JsonUtility.FromJson<ScenarioData.Craft>("{\"pointing\":8}");
        first.RestoreMode((Pointing)legacy.pointing, (Pointing)legacy.resumePointing);
        first.ResumeTracking();
        Assert.AreEqual(Pointing.Velocity, first.mode);
    }

    [TestCase(2f, false)]
    [TestCase(60f, false)]
    [TestCase(60f, true)]
    public void CoastingIntoPointingLeadProtectsTheBurnAndChargesOnlyActualSlewTime(float slew, bool spam)
    {
        Build();
        ctx.BodyService.Deregister(relay);
        var controller = ship.GetComponent<AttitudeController>();
        var start = ship.transform.rotation = Quaternion.LookRotation(Vector3.forward, Vector3.right);
        controller.FreezeCurrentAttitude();
        controller.snapAttitude = false;
        controller.maxSlewRateDegPerSec = slew;
        var order = new FleetCommand { Direction = BurnType.Retrograde, Delay = 60, ByDuration = true, Amount = 5 };
        var review = order.Preview(ctx, ship);
        Assert.True(order.Apply(ctx, review), review.Error);
        var clock = ctx.TimeController;
        clock.Initialize(ctx);
        Assert.True(clock.WarpTo(new CoastStop(CoastStop.Event.Ignition, 50, ship)));
        ctx.BodyService.AdvanceEventWarp();
        Assert.AreEqual(1, clock.ActiveTimeScale);
        Assert.AreEqual(10, ship.NextCommand.burnTime - ctx.BodyRuntimeCoordinator.SimulationTimeSeconds, .00001);
        Assert.AreEqual(AttitudeController.PointingMode.Retrograde, controller.mode);
        // At 2°/s the 90 s preparation window was already open when the
        // order arrived. Credit exactly the subsequent 50 s of body slew.
        if (slew == 2) Assert.AreEqual(100, Vector3.Angle(start * Vector3.forward, ship.transform.forward), .01);
        else Assert.Greater(Vector3.Dot(ship.transform.forward, -ship.velocity.normalized), .999999);
        using var runner = new BodyPhysicsStepper(ctx.BodyService, ctx);
        for (int i = 0; i < 15; i++)
        {
            if (spam)
            {
                var point = new FleetCommand { Epoch = i + 50, Action = FleetCommand.Kind.Point,
                    Pointing = AttitudeController.PointingMode.Nadir };
                var wrong = point.Preview(ctx, ship);
                Assert.IsNotNull(wrong.Error);
                Assert.False(point.Apply(ctx, wrong));
            }
            runner.Step(1);
            Assert.AreEqual(AttitudeController.PointingMode.Retrograde, controller.mode);
        }
        Assert.IsNull(ship.NextCommand);
        Assert.Less(math.distance(review.Node.predictedPostBurnPosition, ship.state.position) *
            SimulationUnits.MetersPerUnit, .01);
        Assert.AreEqual(review.Node.predictedPropulsiveDeltaVMetersPerSecond, ship.DeliveredDeltaVMetersPerSecond, .0001);
        var after = new FleetCommand { Epoch = 65, Action = FleetCommand.Kind.Point, Pointing = AttitudeController.PointingMode.Nadir };
        Assert.True(after.Apply(ctx, after.Preview(ctx, ship)));
    }

    [Test]
    public void EventWarpCancelsOnManualChangesSelectionAndPlanningHolds()
    {
        Build();
        var clock = ctx.TimeController;
        clock.Initialize(ctx);
        var stop = new CoastStop(CoastStop.Event.Ascending, 200, ship);
        Assert.False(clock.WarpTo(new CoastStop(CoastStop.Event.Perigee, double.NaN, ship)));
        Assert.False(clock.WarpTo(new CoastStop(CoastStop.Event.Perigee, 0, ship)));
        Assert.True(clock.WarpTo(stop));
        clock.SetTimeScale(15);
        Assert.IsNull(clock.Destination);
        Assert.AreEqual(15, clock.SavedScale);
        Assert.True(clock.WarpTo(stop));
        clock.TogglePause();
        Assert.True(clock.Paused);
        Assert.IsNull(clock.Destination);
        Assert.True(clock.WarpTo(stop));
        clock.BeginPlanningHold();
        Assert.IsNull(clock.Destination);
        Assert.False(clock.WarpTo(stop));
        clock.EndPlanningHold();
        Assert.AreEqual(1, clock.ActiveTimeScale);
        Assert.True(clock.WarpTo(stop));
        Assert.True(ship.TrySetMassKilograms(650));
        Assert.IsNull(clock.Destination);
        Assert.True(clock.WarpTo(stop));
        ctx.CameraController.TrackBody(relay);
        Assert.AreEqual(BodyRuntimeCoordinator.BaseSimulationStep, clock.NextPhysicsStep());
        Assert.IsNull(clock.Destination);
        Assert.False(clock.WarpTo(stop));
    }

    [Test]
    public void EventWarpRespectsTheNextOnboardIgnitionAndPlanRemoval()
    {
        Build();
        var clock = ctx.TimeController;
        clock.Initialize(ctx);
        var burn = new FleetCommand { Delay = 60, Amount = 2 };
        Assert.True(burn.Apply(ctx, burn.Preview(ctx, ship)));
        Assert.IsNull(CoastStop.Find(CoastStop.Event.Ignition, ship, earth, 0, out double at));
        Assert.AreEqual(60 - CoastStop.BurnLead, at);
        Assert.IsNotNull(CoastStop.Find(CoastStop.Event.Ignition, ship, earth, 59, out _));
        Assert.False(clock.WarpTo(new CoastStop(CoastStop.Event.Perigee, 61, ship)));
        Assert.True(clock.WarpTo(new CoastStop(CoastStop.Event.Ignition, at, ship)));
        ctx.ManeuverNodeManager.CancelFor(ship);
        Assert.AreEqual(BodyRuntimeCoordinator.BaseSimulationStep, clock.NextPhysicsStep());
        Assert.IsNull(clock.Destination);
    }

    [Test]
    public void ContactWarpFindsTheActualShortStationWindowWithoutReservingIt()
    {
        Build(new MissionDefinition(Difficulty.Normal, Objective.LastWindow));
        var net = ctx.Uplinks;
        var clock = ctx.TimeController;
        clock.Initialize(ctx);
        Assert.Zero(net.Contact(ship).Site);
        double at = CoastStop.ContactAsync(ship, earth, net.Stations, 0, default).GetAwaiter().GetResult();
        Assert.That(at, Is.InRange(30, 30.12));
        Assert.True(clock.WarpTo(new CoastStop(CoastStop.Event.Contact, at, ship, net.StationRevision)));
        using var runner = new BodyPhysicsStepper(ctx.BodyService, ctx);
        runner.StepUntil(clock.NextPhysicsStep(), null);
        clock.CheckArrival();
        Assert.AreEqual(1, clock.ActiveTimeScale);
        Assert.AreNotEqual(0, net.Contact(ship).Site);
        Assert.False(net.Active);
    }

    [TestCase(true)]
    [TestCase(false)]
    public void EventWarpCannotSkipFromUploadThroughIgnitionInOneTick(bool reachable)
    {
        Build();
        ctx.BodyService.Deregister(relay);
        ctx.RequireUplink = true;
        var sites = ctx.Uplinks.Stations;
        var site = new ScenarioData.Site { id = 1, normal = ScenarioSnapshot.Vec(reachable ? Vector3.right : Vector3.left) };
        sites.Restore(new[] { site }, sites.Budget, 2);
        var clock = ctx.TimeController;
        clock.Initialize(ctx);
        var burn = new FleetCommand { Delay = 30, Amount = 2 };
        var review = burn.Preview(ctx, ship);
        Assert.True(burn.Apply(ctx, review), review.Error);
        Assert.IsNotNull(ctx.Uplinks.First(ship));
        Assert.IsNull(ship.NextCommand);
        Assert.True(clock.WarpTo(new CoastStop(CoastStop.Event.Period, 5800, ship)));
        ctx.BodyService.AdvanceEventWarp();
        Assert.AreEqual(reachable ? GroundUplinks.Seconds : 30, ctx.BodyRuntimeCoordinator.SimulationTimeSeconds, .00001);
        Assert.AreEqual(ship.state.position.ToVector3(), ship.transform.position);
        Assert.AreEqual(ship.state.position.ToVector3(), ship.RenderPosition);
        Assert.AreEqual(1, clock.ActiveTimeScale);
        Assert.Zero(ship.DeliveredDeltaVMetersPerSecond);
        Assert.AreEqual(reachable ? FleetState.Onboard : FleetState.Expired, ctx.Uplinks.LastReport(ship.ScenarioId).state);
        Assert.IsNull(ctx.Uplinks.First(ship));
        if (!reachable) return;

        Assert.IsNull(CoastStop.Find(CoastStop.Event.Ignition, ship, earth, GroundUplinks.Seconds, out double at));
        Assert.True(clock.WarpTo(new CoastStop(CoastStop.Event.Ignition, at, ship)));
        ctx.BodyService.AdvanceEventWarp();
        Assert.AreEqual(1, clock.ActiveTimeScale);
        Assert.AreEqual(30 - CoastStop.BurnLead, ctx.BodyRuntimeCoordinator.SimulationTimeSeconds, .00001);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void EventWarpStopsOnPartialEngineUploadForEitherOfTwoTracks(bool partner)
    {
        Build();
        ctx.RequireUplink = true;
        var body = partner ? relay : ship;
        var sites = ctx.Uplinks.Stations;
        var site = new ScenarioData.Site { id = 1, normal = ScenarioSnapshot.Vec(body.state.position.ToVector3().normalized) };
        sites.Restore(new[] { site }, sites.Budget, 2);
        var order = new FleetCommand { Action = FleetCommand.Kind.Engine, Amount = 1250, Isp = 310, Scale = .8 };
        var review = order.Preview(ctx, body);
        Assert.True(order.Apply(ctx, review), review.Error);
        var ticket = ctx.Uplinks.First(body);
        using var runner = new BodyPhysicsStepper(ctx.BodyService, ctx);
        runner.Step(3.125f);
        Assert.AreEqual(3.125, ticket.Data.progress, .00001);
        var stop = partner ? new CoastStop(CoastStop.Event.Pass, 900, ship, other: relay) :
            new CoastStop(CoastStop.Event.Upload, 86400, ship, ctx.Uplinks.StationRevision);
        CoastStop arrival = null;
        var clock = ctx.TimeController;
        clock.Initialize(ctx);
        clock.Arrived += s => arrival = s;
        Assert.True(clock.WarpTo(stop));
        ctx.BodyService.AdvanceEventWarp();
        Assert.AreSame(stop, arrival);
        Assert.AreSame(ticket, stop.Receipt);
        Assert.AreEqual(FleetState.Onboard, stop.Receipt.Result.state);
        Assert.AreEqual(1250, body.EngineThrustNewtons);
        Assert.AreEqual(GroundUplinks.Seconds, ctx.BodyRuntimeCoordinator.SimulationTimeSeconds, .00001);
        Assert.AreEqual(1, clock.ActiveTimeScale);
        Assert.IsNull(clock.Destination);
        Assert.AreEqual(1, clock.RequestedScale);
    }

    [TestCase(true)]
    [TestCase(false)]
    public void EventWarpStopsAtFirstCollisionEvenWhenWatchingAnotherShip(bool tracked)
    {
        Build();
        const double meet = 17.25;
        (relay.state.position, relay.state.velocity) = OpposingOrbit(meet);
        var witness = Body("Witness", new double3(800, 0, 0), new double3(0, 0, math.sqrt(Mu / 800)));
        if (!tracked) ctx.CameraController.TrackBody(witness);
        var clock = ctx.TimeController;
        clock.Initialize(ctx);
        int arrivals = 0;
        clock.Arrived += _ => arrivals++;
        Assert.True(clock.WarpTo(new CoastStop(CoastStop.Event.Period, 500, tracked ? ship : witness)));
        for (int i = 0; i < 10 && clock.Destination != null; i++) ctx.BodyService.AdvanceEventWarp();
        Assert.IsNull(clock.Destination);
        Assert.Zero(arrivals);
        Assert.AreEqual(1, ctx.BodyService.SatelliteCount);
        Assert.AreEqual(1, clock.ActiveTimeScale);
        double speed = 2 * math.sqrt(Mu / 700);
        double touch = meet - .004 / speed;
        double now = ctx.BodyRuntimeCoordinator.SimulationTimeSeconds;
        Assert.That(now, Is.InRange(touch - .00001, touch + .02001));
        var expected = 800 * math.sin(math.sqrt(Mu / (800d * 800 * 800)) * now);
        Assert.AreEqual(expected, witness.state.position.z, 1e-6);
    }

    [TestCase(50, .004002, true)]
    [TestCase(1, .004002, true)]
    [TestCase(50, .004012, false)]
    [TestCase(1, .004012, false)]
    public void ConvoySweepPreservesGravityGradientAtGrazingDistance(int stepSeconds, double offset, bool impact)
    {
        Build();
        ctx.EnableJ2 = true;
        ctx.DisableDrag = false;
        // No initial closing speed. Tidal acceleration closes about 6 cm in 50 s.
        relay.state.position = ship.state.position + new double3(0, offset, 0);
        relay.state.velocity = ship.state.velocity;
        int contacts = 0;
        ctx.BodyRuntimeCoordinator.SatellitesCollided += (a, b, p) => contacts++;
        using var runner = new BodyPhysicsStepper(ctx.BodyService, ctx);
        for (int i = 0; i < 50 && contacts == 0; i += stepSeconds) runner.Step(stepSeconds);
        Assert.AreEqual(impact ? 1 : 0, contacts);
    }

    [TestCase(10)]
    [TestCase(1)]
    public void ConvoySweepAccountsForDifferentDragEvenWithEqualVelocity(int stepSeconds)
    {
        Build();
        ctx.DisableDrag = false;
        double radius = earth.radius + 32.5;
        ship.state.position = new double3(radius, 0, 0);
        relay.state.position = ship.state.position + new double3(0, 0, .0041);
        ship.state.velocity = relay.state.velocity = new double3(0, 0, math.sqrt(Mu / radius));
        Assert.True(relay.TrySetDragAreaSquareMeters(100000));
        int contacts = 0;
        ctx.BodyRuntimeCoordinator.SatellitesCollided += (a, b, p) => contacts++;
        using var runner = new BodyPhysicsStepper(ctx.BodyService, ctx);
        for (int i = 0; i < 10 && contacts == 0; i += stepSeconds) runner.Step(stepSeconds);
        Assert.AreEqual(1, contacts);
    }

    [Test]
    public void CancelingAnAvoidanceOrderWhilePausedRestoresTheClippedTrajectory()
    {
        Build();
        var (p, v) = OpposingOrbit(300);
        relay.state.position = p;
        relay.state.velocity = v;
        var forecast = new SatelliteContactForecast();
        var request = new TrajectoryPredictionRequest(1000, 1, 0, 1, false, TrajectoryPredictionBackend.NativeMatched, 1000);
        void Refresh() => forecast.Update(ship, ctx.BodyService, ctx.BodyRuntimeCoordinator, request, false);
        void Queue() => relay.ScheduleCommand(new ManeuverNode
            { targetBody = relay, isFinalized = true, burnTime = 100, duration = 1 });
        try
        {
            Refresh();
            Assert.True(System.Threading.SpinWait.SpinUntil(() => { Refresh(); return forecast.Line != null; }, 2000));
            Queue();
            Refresh();
            Assert.IsNull(forecast.Line);
            relay.ClearOnboard();
            Assert.True(System.Threading.SpinWait.SpinUntil(() => { Refresh(); return forecast.Line != null; }, 2000));
            Assert.Zero(ctx.BodyRuntimeCoordinator.SimulationTimeSeconds);
            var path = new Coast(ship, earth, 0);
            Assert.True(path.Advance(Mu, 300));
            Assert.That(Vector3.Distance(forecast.Line[^1], path.Position.ToVector3()) *
                SimulationUnits.MetersPerUnit, Is.InRange(19, 21));
            ctx.BodyRuntimeCoordinator.QueueRemoval(relay);
            Refresh();
            Assert.IsNull(forecast.Line);
        }
        finally { forecast.Reset(); }
    }

    private static (double3 position, double3 velocity) OpposingOrbit(double meetAt)
    {
        double angle = 2 * math.sqrt(Mu / (700d * 700 * 700)) * meetAt;
        return (700 * new double3(math.cos(angle), 0, math.sin(angle)),
            math.sqrt(Mu / 700) * new double3(math.sin(angle), 0, -math.cos(angle)));
    }

    [Test]
    public void MultiLapDisplayKeepsEveryBurnAndTheArrivalWithoutBridgingTheGap()
    {
        double period = 2 * System.Math.PI * math.sqrt(700d * 700 * 700 / Mu);
        var p = new double3(700, 0, 0);
        var v = new double3(0, 0, math.sqrt(Mu / 700));
        var samples = new List<TrajectoryMatchedPredictor.EncounterSample>();
        foreach (double t in new double[] { 0, 10, 30, 71000, 71005, 71100 })
            samples.Add(new TrajectoryMatchedPredictor.EncounterSample(t, p, default, v, default));
        var plan = new RendezvousPlanner.Result
        {
            Prediction = new TrajectoryMatchedPredictor.EncounterTimeline(samples,
                new List<TrajectoryMatchedPredictor.Encounter>(), null),
            Mu = Mu, ArrivalSeconds = 71100,
            Burns = new[]
            {
                new TrajectoryMatchedPredictor.EncounterBurn(10, 20, BurnType.Prograde, 1, 700, 0, 300, false),
                new TrajectoryMatchedPredictor.EncounterBurn(71000, 5, BurnType.Retrograde, 1, 700, 0, 300, false)
            }
        };
        var arcs = TrajectoryRenderer.TransferArcs(plan, 0).ToArray();
        Assert.AreEqual(3, arcs.Length);
        Assert.AreEqual(10, arcs[0].start);
        Assert.AreEqual(30 + period, arcs[0].end, .000001);
        Assert.AreEqual(71000 - period, arcs[1].start, .000001);
        Assert.AreEqual(71000, arcs[1].end);
        Assert.AreEqual((71000d, 71100d), arcs[2]);
        Assert.AreEqual(arcs[2], TrajectoryRenderer.TransferArcs(plan, 1).Single());
        Assert.True(plan.Prediction.TrySample(40000, out _));
    }

    [Test]
    public void HighCoastChecksPerigeeAndPerturbationsBeforeChoosingTwoBodyPropagation()
    {
        const double apogee = 850, duration = 4500;
        foreach (var (perigee, scale) in new[] { (780d, 0d), (660d, 0d), (780d, PhysicsConstants.EarthJ2Scale) })
        {
            var p = new double3(apogee, 0, 0);
            var v = new double3(0, 0, math.sqrt(Mu * (2 / apogee - 2 / (apogee + perigee))));
            var path = new CoastPath(p, v, 700, scale, 2.2f, .000001f);
            Assert.True(path.At(Mu, duration, out var end, out var speed));
            Assert.True(KeplerPropagator.TryPropagateUniversal(p, v, Mu, duration, out var free, out _));
            if (perigee > PhysicsConstants.AtmosphereRadius && scale == 0)
                Assert.AreEqual(free, end);
            else Assert.Greater(math.distance(free, end) * SimulationUnits.MetersPerUnit, 1);
            NativePhysics.CoastEarth(ref p, ref v, Mu, duration, 700, 2.2f, .000001f, scale);
            Assert.Less(math.distance(p, end) * SimulationUnits.MetersPerUnit, .01);
            Assert.Less(math.distance(v, speed) * SimulationUnits.MetersPerUnit, .00001);
        }
    }

    [Test]
    public void LargeSweepFindsCrossingAcrossRangesAndDropsExpiredArcs()
    {
        Build();
        var paths = new Coast[101];
        for (int i = 1; i < paths.Length - 1; i++)
        {
            double phase = 2 * math.PI * i / paths.Length;
            var p = 900 * new double3(math.cos(phase), 0, math.sin(phase));
            var v = math.sqrt(Mu / 900) * new double3(-math.sin(phase), 0, math.cos(phase));
            paths[i] = new Coast(p, v, ship, i % 3 == 0 ? 45 : 2000);
        }
        paths[0] = new Coast(ship, earth, 0);
        paths[^1] = new Coast(relay, earth, 0);
        var pass = ConjunctionSweep.Find((Coast[])paths.Clone(), Mu, earth.radius, 1100, default).Single();
        CollectionAssert.AreEquivalent(new[] { 0, paths.Length - 1 }, new[] { pass.A, pass.B });
        Assert.AreEqual(915, pass.Seconds, .001);
        Assert.AreEqual(80, pass.Meters, .01);
        Assert.Throws<System.OperationCanceledException>(() =>
            ConjunctionSweep.Find(paths, Mu, earth.radius, 1100, new System.Threading.CancellationToken(true)));
        paths[0] = new Coast(ship.state.position, ship.state.velocity, ship, 914.99);
        Assert.IsEmpty(ConjunctionSweep.Find(paths, Mu, earth.radius, 1100, default));
    }

    [Test]
    public void LargeContactForecastKeepsEarliestHitAndBreaksTiesInRegistrationOrder()
    {
        Build();
        Coast Crossing(double at)
        {
            var (p, v) = OpposingOrbit(at);
            return new Coast(p, v, relay, double.PositiveInfinity);
        }
        var craft = new Coast(ship, earth, 0);
        var fleet = Enumerable.Repeat(new Coast(relay, earth, 0), 127).ToArray();
        fleet[0] = Crossing(400);
        fleet[34] = fleet[117] = Crossing(300);
        var hit = SatelliteContactForecast.Predict(craft, fleet, default, Mu, earth.radius, 500, default);
        Assert.AreEqual(34, hit.Index);
        Assert.AreEqual(300 - .004 / (2 * math.sqrt(Mu / 700)), hit.Seconds, .00001);
        Assert.Throws<System.OperationCanceledException>(() =>
            SatelliteContactForecast.Predict(craft, fleet, default, Mu, earth.radius, 500, new System.Threading.CancellationToken(true)));
    }
}
