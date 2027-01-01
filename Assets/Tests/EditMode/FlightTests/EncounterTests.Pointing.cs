using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;

public sealed partial class EncounterTests
{
    [Test]
    public void EachSteeringCopyRetainsItsOwnLastValidOrbitalPlane()
    {
        var live = default(BurnAxis);
        var position = new double3(700, 0, 0);
        Assert.True(live.TryCommand(BurnType.Normal, false, default, position,
            new double3(0, 1, 0), default, 1000, .02, out var initial, out _));

        var preview = live;
        Assert.True(preview.TryCommand(BurnType.Normal, false, default, position,
            new double3(0, -1, 0), default, 1000, .02, out var reversed, out _));
        // A radial state cannot define a normal, so each branch must use its own last frame.
        var radial = new double3(1, 0, 0);
        Assert.True(live.TryCommand(BurnType.Normal, false, default, position,
            radial, default, 1000, .02, out var actual, out _));
        Assert.True(preview.TryCommand(BurnType.Normal, false, default, position,
            radial, default, 1000, .02, out var predicted, out _));
        Assert.AreEqual(initial, actual);
        Assert.AreEqual(reversed, predicted);
        Assert.Less(Vector3.Dot(actual, predicted), 0);
    }

    [Test]
    public void PausedLaunchHasTheSameNozzleBeforeAndAfterRestoringAttitude()
    {
        Build();
        var go = new GameObject("Polar", typeof(NBody)) { tag = "Satellite" };
        go.transform.SetParent(root.transform);
        go.transform.position = Vector3.right * 715;
        var body = SatelliteSpawner.InitializeSatellite(go, 600, Vector3.one * 2, Vector3.up * .745f);
        ctx.BodyService.Register(body);
        var attitude = go.GetComponent<AttitudeController>();
        var burn = new FleetCommand { Amount = 1, Direction = BurnType.Retrograde, Delay = 1 };
        var expected = burn.Preview(ctx, body);
        Assert.IsNull(expected.Error);
        Assert.Greater(expected.Node.ignitionErrorDegrees, 119);
        // Saving while paused records the transform. RestoreMode must not
        // turn an uninitialized prefab orientation into the new flight axis.
        attitude.RestoreMode(attitude.mode, attitude.ResumeMode);
        var restored = burn.Preview(ctx, body);
        Assert.AreEqual(expected.Node.ignitionErrorDegrees, restored.Node.ignitionErrorDegrees, .001);
        Assert.Less(math.distance(expected.Node.predictedPostBurnVelocity,
            restored.Node.predictedPostBurnVelocity) * SimulationUnits.MetersPerUnit, .0001);
        Assert.Less(Vector3.Angle(go.transform.forward, Vector3.up), .01);

        go.transform.rotation = Quaternion.LookRotation(Vector3.left);
        attitude.FreezeCurrentAttitude();
        ctx.BodyService.Deregister(body);
        ctx.BodyService.Register(body);
        Assert.Less(Vector3.Angle(go.transform.forward, Vector3.left), .01);
    }

    [TestCase(BurnType.Prograde, 1)]
    [TestCase(BurnType.Retrograde, 1.25)]
    [TestCase(BurnType.Prograde, .85)]
    [TestCase(BurnType.RadialOut, 1.25)]
    [TestCase(BurnType.Normal, 1.25)]
    public void TrackingLimitMatchesTheInstantaneousRotationOfTheRequestedAxis(BurnType type, double speedFactor)
    {
        Build();
        var r = new double3(700, 0, 0);
        var v = new double3(0, 0, speedFactor * math.sqrt(Mu / r.x));
        const float thrust = 6000;
        const double mass = 500;
        // Use a short independent differential of the commanded direction.
        // At an apsis of an ellipse the velocity and radius turn at different rates.
        double3 start = BurnAxis.Target(type, false, default, r, v);
        double3 acceleration = -math.normalize(r) * (Mu / math.lengthsq(r)) +
            start * (thrust / (mass * SimulationUnits.MetersPerUnit));
        const double dt = .001;
        double3 end = BurnAxis.Target(type, false, default, r + v * dt, v + acceleration * dt);
        double rate = math.degrees(math.distance(start, end) / dt);

        foreach (double ratio in new[] { .99, 1.01 })
        {
            var axis = BurnAxis.Capture(HoldPrograde((float)(rate * ratio)), v);
            axis.StartFrom(start);
            Assert.AreEqual(0, axis.Prepare(start, 0));
            axis.CheckTracking(type, false, r, v, Mu, thrust, mass);
            Assert.AreEqual(ratio < 1, axis.Turning, $"Command turns at {rate:F6} degrees per second, available {rate * ratio:F6}");
        }
    }

    private AttitudeController HoldPrograde(float rate)
    {
        var attitude = ship.GetComponent<AttitudeController>();
        ship.transform.rotation = Quaternion.LookRotation(Vector3.forward, Vector3.right);
        attitude.FreezeCurrentAttitude();
        attitude.snapAttitude = false;
        attitude.maxSlewRateDegPerSec = rate;
        return attitude;
    }

    private FleetCommand.Review QueueBurn(BurnType type, double delay, double duration)
    {
        var order = new FleetCommand { Direction = type, Delay = delay, ByDuration = true, Amount = duration };
        var review = order.Preview(ctx, ship);
        Assert.True(order.Apply(ctx, review), review.Error);
        return review;
    }

    [TestCase(0, false, .02)]
    [TestCase(2, false, .02)]
    [TestCase(2, false, 2)]
    [TestCase(2, true, 2)]
    [TestCase(60, false, .37)]
    public void LateReversalUsesActualNozzleDuringTheEntirePulse(float rate, bool snap, double step)
    {
        Build();
        var attitude = HoldPrograde(rate);
        attitude.snapAttitude = snap;
        var coast = new CoastPath(ship.state.position, ship.state.velocity, ship);
        Assert.True(coast.At(Mu, 2, out _, out var v));
        var review = QueueBurn(BurnType.Retrograde, 1, 1);
        if (snap) Assert.AreEqual(0, review.Node.ignitionErrorDegrees);
        else Assert.AreEqual(180 - rate, review.Node.ignitionErrorDegrees, .1);

        while (ctx.BodyRuntimeCoordinator.SimulationTimeSeconds < 2)
            ctx.BodyService.AdvancePhysics(math.min(step, 2 - ctx.BodyRuntimeCoordinator.SimulationTimeSeconds));

        double3 impulse = ship.state.velocity - v;
        if (snap) Assert.Less(impulse.z, 0);
        else if (rate <= 2) Assert.Greater(impulse.z, 0, "The engine is still facing forward.");
        else Assert.Greater(impulse.x, 0, "A turning engine has a transverse component.");
        if (!snap) Assert.AreEqual(2 * rate, Vector3.Angle(ship.transform.forward, Vector3.forward), .01);
        Assert.IsNull(ship.NextCommand);
        Assert.Less(math.distance(ship.state.position, review.Node.predictedPostBurnPosition) * SimulationUnits.MetersPerUnit, .001);
        Assert.Less(math.distance(ship.state.velocity, review.Node.predictedPostBurnVelocity) * SimulationUnits.MetersPerUnit, .0001);
        Assert.AreEqual(review.Node.predictedPostBurnFuelKg, ship.FuelMassKilograms, 1e-6);
        Assert.AreEqual(review.Cost, ship.DeliveredDeltaVMetersPerSecond, .00001);
    }

    [TestCase(.02)]
    [TestCase(5)]
    public void QueuedReversalStartsAtTheActualCutoffHeading(double step)
    {
        Build();
        HoldPrograde(25);
        var first = QueueBurn(BurnType.Normal, 1, 1);
        var second = QueueBurn(BurnType.AntiNormal, 3, 2);
        Assert.AreEqual(65, first.Node.ignitionErrorDegrees, .01);
        Assert.AreEqual(115, second.Node.ignitionErrorDegrees, .1);
        while (ctx.BodyRuntimeCoordinator.SimulationTimeSeconds < 5)
            ctx.BodyService.AdvancePhysics(math.min(step, 5 - ctx.BodyRuntimeCoordinator.SimulationTimeSeconds));
        Assert.AreEqual(0, ship.Onboard.Count);
        Assert.Less(math.distance(ship.state.position, second.Node.predictedPostBurnPosition) * SimulationUnits.MetersPerUnit, .001);
        Assert.Less(math.distance(ship.state.velocity, second.Node.predictedPostBurnVelocity) * SimulationUnits.MetersPerUnit, .0001);
        Assert.Greater(math.dot(ship.transform.forward.ToDouble3(), second.Node.predictedPostBurnForward), .999999);
        Assert.AreEqual(first.Cost + second.Cost, ship.DeliveredDeltaVMetersPerSecond, .0001);
    }

    [Test]
    public void EncounterSearchAndPreviewUseTheSameReversalAsFlight()
    {
        Build();
        HoldPrograde(18);
        Assert.True(TrajectoryInitialState.TryCapture(ship, ctx.BodyService?.CentralBody, out var a));
        Assert.True(TrajectoryInitialState.TryCapture(relay, ctx.BodyService?.CentralBody, out var b));
        var burns = new[] {
            new TrajectoryMatchedPredictor.EncounterBurn(1, 1, BurnType.Normal, ship.EffectiveThrustNewtons,
                ship.DryMassKilograms, ship.FuelMassKilograms, ship.SpecificImpulseSeconds, true),
            new TrajectoryMatchedPredictor.EncounterBurn(3, 2, BurnType.Retrograde, ship.EffectiveThrustNewtons,
                ship.DryMassKilograms, ship.FuelMassKilograms, ship.SpecificImpulseSeconds, true)
        };
        var timeline = TrajectoryMatchedPredictor.PredictEncounterTimeline(a, b, 60, default, sequence: burns);
        Assert.True(timeline.TrySample(5, out var preview));
        Assert.True(TrajectoryMatchedPredictor.TryPropagatePairToTime(a, b, 5, default, out var search, burns));

        QueueBurn(BurnType.Normal, 1, 1);
        QueueBurn(BurnType.Retrograde, 3, 2);
        ctx.BodyService.AdvancePhysics(5);
        foreach (var state in new[] { (preview.A, preview.VA), (search.A, search.VA) })
        {
            Assert.Less(math.distance(ship.state.position, state.Item1) * SimulationUnits.MetersPerUnit, .001);
            Assert.Less(math.distance(ship.state.velocity, state.Item2) * SimulationUnits.MetersPerUnit, .0001);
        }
    }

    [Test]
    public void TransferExpiryDependsOnTheAngleLeftToTurn()
    {
        Build();
        var attitude = HoldPrograde(2);
        Assert.True(TrajectoryInitialState.TryCapture(ship, ctx.BodyService?.CentralBody, out var a));
        Assert.True(TrajectoryInitialState.TryCapture(relay, ctx.BodyService?.CentralBody, out var b));
        var plan = new RendezvousPlanner.Result
        {
            Prediction = TrajectoryMatchedPredictor.PredictEncounterTimeline(a, b, 120, default),
            Burns = new[] { new TrajectoryMatchedPredictor.EncounterBurn(100, 1, new double3(0, 0, -1),
                ship.EffectiveThrustNewtons, ship.DryMassKilograms, ship.FuelMassKilograms, ship.SpecificImpulseSeconds, true) }
        };
        Assert.True(ManeuverNodeManager.DepartureOpen(ship, plan, 10));
        Assert.False(ManeuverNodeManager.DepartureOpen(ship, plan, 10.01));
        ship.transform.rotation = Quaternion.LookRotation(Vector3.back);
        attitude.FreezeCurrentAttitude();
        Assert.True(ManeuverNodeManager.DepartureOpen(ship, plan, 94));
        Assert.False(ManeuverNodeManager.DepartureOpen(ship, plan, 95));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void DelayedUploadLeavesOnlyOneSecondToPoint(bool rotating)
    {
        Build(new MissionDefinition(MissionDefinition.Difficulty.Normal, MissionDefinition.Objective.LastWindow));
        var attitude = HoldPrograde(rotating ? 1 : 12);
        if (rotating)
        {
            attitude.SetInertialDirection(Vector3.left);
            attitude.SetMode(AttitudeController.PointingMode.Inertial);
        }
        double error = rotating ? 89 : 78;
        var route = new UplinkForecast(ctx.Uplinks, new[] { ship }, 37, ship, null, 37);
        while (route.Step()) { }
        Assert.AreEqual(36, route.Receipts[ship]);
        var order = new FleetCommand { Direction = BurnType.Normal, Delay = 37, Amount = 1,
            EstimatedReceipts = route.Receipts };
        var review = order.Preview(ctx, ship);
        Assert.True(order.Apply(ctx, review), review.Error);
        Assert.AreEqual(error, review.Node.ignitionErrorDegrees, .01);
        ctx.BodyService.AdvancePhysics(35);
        Assert.IsNull(ship.NextCommand);
        Assert.AreEqual(rotating ? AttitudeController.PointingMode.Inertial :
            AttitudeController.PointingMode.HoldCurrent, attitude.mode);
        ctx.BodyService.AdvancePhysics(1);
        Assert.AreEqual(36, ctx.Uplinks.LastReport(ship.ScenarioId).ended, 1e-5);
        ctx.BodyService.AdvancePhysics(1);
        Assert.AreEqual(error, Vector3.Angle(ship.transform.forward, Vector3.up), .01);
        Assert.AreEqual(error, ship.NextCommand.ignitionErrorDegrees, .01);
        ctx.BodyService.AdvancePhysics(review.Node.predictedBurnEndTime - 37);
        Assert.Less(math.distance(ship.state.position, review.Node.predictedPostBurnPosition) * SimulationUnits.MetersPerUnit, .001);
        Assert.Less(math.distance(ship.state.velocity, review.Node.predictedPostBurnVelocity) * SimulationUnits.MetersPerUnit, .0001);
    }

    [Test]
    public void EarlySlowTurnMakesAReversalFeasibleWithoutSnapping()
    {
        Build();
        HoldPrograde(2);
        var review = QueueBurn(BurnType.Retrograde, 100, 1);
        Assert.AreEqual(0, review.Node.ignitionErrorDegrees);
        Assert.False(ScheduledBurn.ControlsAttitude(ship.NextCommand, 9.99));
        ctx.BodyService.AdvancePhysics(10);
        Assert.True(ScheduledBurn.ControlsAttitude(ship.NextCommand, 10));
        Assert.AreEqual(0, Vector3.Angle(ship.transform.forward, Vector3.forward), .01);
        ctx.BodyService.AdvancePhysics(45);
        Assert.AreEqual(90, Vector3.Angle(ship.transform.forward, Vector3.forward), .01);
        ctx.BodyService.AdvancePhysics(45);
        Assert.Greater(Vector3.Dot(ship.transform.forward, -ship.velocity.normalized), .999999);
        ctx.BodyService.AdvancePhysics(1);
        Assert.Less(math.distance(ship.state.velocity, review.Node.predictedPostBurnVelocity) * SimulationUnits.MetersPerUnit, .0001);
    }
}
