using System;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;
using Mode = RendezvousPlanner.ArrivalMode;
using Direction = RendezvousPlanner.WaypointDirection;

public partial class FlightExecution_EditModeTests
{
    [Test]
    public void Circular600([Values(false,true)] bool j2, [Values(false,true)] bool drag,
        [Values(false,true)] bool viaEditor)
    {
        PrepareFlight(j2, drag);
        double r = PhysicsConstants.EarthRadiusUnits + 60;
        double inc = 97.8 * Math.PI / 180;
        body.state.position = new double3(r, 0, 0);
        body.state.velocity = new double3(0, Math.Sin(inc), Math.Cos(inc)) * Math.Sqrt(Mu / r);
        if (viaEditor)
        {
            rig.Earth.radius = 637.81f; // Rounded collider in OrbitSimulation.
            var edit = new OrbitEdit(rig.Ctx, body, null);
            var design = new ConstellationDefinition("Circle", 600, (edit.RadiusKm + 600) * 1000,
                0, 97.8, 0, 0, 360, 1, 1, 0, 0, 400);
            Assert.IsTrue(edit.Prepare(design, out var error), error);
            var spawn = edit.Draft[0].Spawn;
            body.state.position = spawn.Position.ToDouble3();
            body.state.velocity = spawn.Velocity.ToDouble3();
            Assert.That(math.length(body.state.position) * Metres, Is.EqualTo(r * Metres).Within(1));
        }
        var initial = BodyOrbit.Parameters(body, rig.BodyService);
        Assert.AreEqual(j2, TrajectoryRenderer.ResolveDisplayApsides(body, rig.Earth, ref initial));
        float low = initial.perigeeRadius, high = initial.apogeeRadius;
        double min = 600, max = 600, peakE = 0;
        for (int i = 0; i < 1161; i++)
        {
            rig.BodyService.AdvancePhysics(5);
            double altitude = (math.length(body.state.position) - PhysicsConstants.EarthRadiusUnits) * 10;
            min = Math.Min(min, altitude);
            max = Math.Max(max, altitude);
            var p = BodyOrbit.Parameters(body, rig.BodyService);
            peakE = Math.Max(peakE, p.eccentricity);
            Assert.IsTrue(p.isValid);
            if (i % 100 == 0)
                Assert.AreEqual(j2, TrajectoryRenderer.ResolveDisplayApsides(body, rig.Earth, ref p));
        }
        TestContext.WriteLine($"Altitude {min:F6} to {max:F6} km, peak e {peakE:G6}");
        if (!j2) Assert.Less(max - min, drag || viaEditor ? .01 : .00001);
        else Assert.That(min, Is.EqualTo(592.775).Within(.01));
        Assert.That((low - PhysicsConstants.EarthRadiusUnits) * 10, Is.EqualTo(min).Within(.01));
        Assert.That((high - PhysicsConstants.EarthRadiusUnits) * 10, Is.EqualTo(max).Within(.01));

        body.state.velocity *= Math.Sqrt(1.05);
        var ellipse = BodyOrbit.Parameters(body, rig.BodyService);
        Assert.IsTrue(TrajectoryRenderer.ResolveDisplayApsides(body, rig.Earth, ref ellipse));
    }

    [Test]
    public void IssLikeApsides([Values(false, true)] bool j2, [Values(false, true)] bool drag)
    {
        PrepareFlight(j2, drag);
        double rp = PhysicsConstants.EarthRadiusUnits + 40.6;
        double ra = PhysicsConstants.EarthRadiusUnits + 40.8;
        double inc = 51.6 * Math.PI / 180;
        var tangent = new double3(0, Math.Sin(inc), Math.Cos(inc));
        body.state.position = new double3(rp, 0, 0);
        body.state.velocity = tangent * Math.Sqrt(Mu * (2 / rp - 2 / (ra + rp)));
        rig.BodyService.AdvancePhysics(120);
        var display = BodyOrbit.Parameters(body, rig.BodyService);
        Assert.IsTrue(TrajectoryRenderer.ResolveDisplayApsides(body, rig.Earth, ref display));
        if (!j2)
        {
            Assert.That(display.perigeePosition.x, Is.EqualTo(rp).Within(.001));
            Assert.That(display.apogeePosition.x, Is.EqualTo(-ra).Within(.001));
            Assert.Less(Math.Abs(display.perigeePosition.z), .1);
        }
        else
        {
            CheckTurn(display.timeToPerigee, display.perigeePosition, display.perigeeRadius, true);
            CheckTurn(display.timeToApogee, display.apogeePosition, display.apogeeRadius, false);
        }

        void CheckTurn(float time, Vector3 marker, float radius, bool low)
        {
            var path = new CoastPath(body.state.position, body.state.velocity, body);
            Assert.That(time, Is.InRange(0f, display.orbitalPeriod));
            Assert.IsTrue(path.At(Mu, time - 2, out var before, out var v0));
            Assert.IsTrue(path.At(Mu, time, out var point));
            Assert.IsTrue(path.At(Mu, time + 2, out var after, out var v1));
            Assert.AreEqual(low, math.dot(before, v0) < 0);
            Assert.AreEqual(low, math.dot(after, v1) > 0);
            Assert.Less(math.distance(point, marker.ToDouble3()), .005);
            Assert.That(math.length(point), Is.EqualTo(radius).Within(.0001));
        }
    }

    // Inclined LEO with enough atmosphere for the drag switch to affect both craft.
    private const double FlightRadius = 675;

    private void PrepareFlight(bool j2, bool drag, TrajectoryComputeController gpu = null)
    {
        var ctx = rig.Ctx;
        ctx.EnableJ2 = j2;
        ctx.DisableDrag = !drag;
        ctx.TrajectoryRenderer = rig.Root.AddComponent<TrajectoryRenderer>();
        ctx.TrajectoryRenderer.trackedBody = body;
        nodes.previewController = rig.Root.AddComponent<ManeuverPreviewController>();
        nodes.Initialize(ctx, gpu);
        body.dragCoefficient = 2.2f;
        Assert.IsTrue(body.TrySetDragAreaSquareMeters(10));
        Assert.IsTrue(body.TrySetUnlimitedPropellant(false));
        body.state.position = new double3(FlightRadius, 0, 0);
        body.state.velocity = new double3(0, .8, .6) * Math.Sqrt(Mu / FlightRadius);
    }

    [Test]
    public void Model_transfer([Values(false, true)] bool j2, [Values(false, true)] bool drag,
        [Values(Mode.Safe, Mode.Waypoint, Mode.Intercept)] Mode mode)
    {
        PrepareFlight(j2, drag);
        var target = new GameObject("Transfer target").AddComponent<NBody>();
        target.transform.SetParent(rig.Root.transform);
        target.radius = body.radius;
        rig.BodyService.Register(target);
        Assert.IsTrue(target.TrySetMassesKilograms(1000, 0));
        target.dragCoefficient = 2.2f;
        Assert.IsTrue(target.TrySetDragAreaSquareMeters(4));
        double c = Math.Cos(.05), s = Math.Sin(.05);
        var tangent = math.normalize(body.state.velocity);
        var radial = math.normalize(body.state.position);
        target.state.position = (radial * c + tangent * s) * FlightRadius;
        target.state.velocity = (tangent * c - radial * s) * Math.Sqrt(Mu / FlightRadius);

        var a = Snapshot();
        Assert.IsTrue(TrajectoryInitialState.TryCapture(target, rig.BodyService.CentralBody, out var b));
        Assert.AreEqual(j2, a.J2Scale > 0 && b.J2Scale > 0);
        Assert.AreEqual(drag, a.DragCoefficient > 0 && b.DragCoefficient > 0);
        var goal = new RendezvousPlanner.ArrivalGoal(mode,
            mode == Mode.Waypoint ? Direction.RadialOut : Direction.Retrograde,
            mode == Mode.Waypoint ? 500 : mode == Mode.Safe ? 102 : 0, 2);
        var engine = new RendezvousPlanner.Propulsion(10000, 600, 400, 350, true);
        // Limit the search to two hours to keep routine Edit Mode runs affordable.
        var d = RendezvousPlanner.Settings.Default;
        var settings = new RendezvousPlanner.Settings(7200, 7200, d.ScalarCandidates, d.VectorCandidates,
            d.ExplicitVectorCandidates, d.ScalarIterations, d.VectorIterations, d.FuelIterations,
            d.BalancedWaitCost, d.StartSoonerWaitCost, d.MaxBurnDeltaV, d.MaxVectorDeltaV,
            d.MaxBurnDuration, d.OptimizerDistance, d.OptimizerSpeed, d.ValidationDistance, d.ValidationSpeed, goal);
        var plan = RendezvousPlanner.Solve(a, b, engine, default, settings: settings);
        Assert.IsTrue(plan.Success, plan.Message);
        TestContext.WriteLine($"{mode} {plan.Burns.Length} burns, {plan.ArrivalSeconds:F3} s, {plan.DeltaV:F3} m/s, {plan.FuelKg:F3} kg");
        Assert.IsTrue(TrajectoryMatchedPredictor.TryPropagatePairToTime(a, b, plan.ArrivalSeconds,
            default, out var predicted, plan.Burns));
        if (mode != Mode.Intercept)
            Assert.IsTrue(plan.Prediction.MaintainsClearance(goal.ClearanceMeters));
        else
            Assert.LessOrEqual(math.distance(predicted.A, predicted.B) * Metres, goal.ContactDistanceMeters);

        ManeuverNodeManager.RendezvousOutcome? outcome = null;
        string reason = null;
        int collisions = 0;
        double impactFuel = 0, impactDv = 0;
        nodes.RendezvousEnded += (result, message) => { outcome = result; reason = message; };
        double3? predictedContact = null;
        rig.Ctx.BodyRuntimeCoordinator.SatellitesCollided += (x, y, contact) =>
        {
            Assert.IsTrue((x == body && y == target) || (x == target && y == body));
            Assert.IsTrue(predictedContact.HasValue, "Missing coast prediction before intercept.");
            double miss = math.distance(predictedContact.Value, contact) * Metres;
            TestContext.WriteLine($"Coast line endpoint vs. live contact: {miss:F3} m");
            Assert.Less(miss, 5);
            impactFuel = body.FuelMassKilograms;
            impactDv = body.DeliveredDeltaVMetersPerSecond;
            collisions++;
        };
        Assert.IsTrue(nodes.TryScheduleRendezvousPlan(body, target, plan, 0));
        // Stop at the first outcome. Impact removes both bodies and stops the test clock.
        var runtime = rig.Ctx.BodyRuntimeCoordinator;
        for (int i = 0; i <= plan.ArrivalSeconds / 5 + 2 && outcome == null; i++)
        {
            double remaining = plan.ArrivalSeconds - runtime.SimulationTimeSeconds;
            // Check the line from the final coast against the actual live collision.
            if (mode == Mode.Intercept && !predictedContact.HasValue && remaining <= 240 && body.NextCommand == null)
            {
                var earth = rig.Earth;
                var ship = new SatelliteContactForecast.Coast(body, earth, runtime.SimulationTimeSeconds);
                var other = new SatelliteContactForecast.Coast(target, earth, runtime.SimulationTimeSeconds);
                var hit = SatelliteContactForecast.Predict(ship, new[] { other }, earth.state.position,
                    Mu, earth.radius, remaining + 5, default);
                Assert.NotNull(hit.Points);
                predictedContact = hit.Points[^1].ToDouble3();
            }
            rig.BodyService.AdvancePhysics((float)Math.Clamp(remaining, .00001, 5));
        }
        Assert.AreEqual(ManeuverNodeManager.RendezvousOutcome.Succeeded, outcome, reason);
        Assert.AreEqual(mode == Mode.Intercept ? 1 : 0, collisions);
        Assert.IsFalse(nodes.HasRendezvousPlan);
        Assert.IsFalse(nodes.HasNode);
        bool impact = mode == Mode.Intercept;
        double delivered = impact ? impactDv : body.DeliveredDeltaVMetersPerSecond;
        double spent = 400 - (impact ? impactFuel : body.FuelMassKilograms);
        TestContext.WriteLine($"Execution error {delivered - plan.DeltaV:G5} m/s, {spent - plan.FuelKg:G5} kg");
        Assert.That(delivered, Is.EqualTo(plan.DeltaV).Within(.01));
        Assert.That(spent, Is.EqualTo(plan.FuelKg).Within(.01));
        if (impact)
        {
            Assert.IsTrue(body == null && target == null, "Both impact objects should be removed.");
            Assert.AreEqual(0, rig.BodyService.SatelliteCount);
            return;
        }

        var r = target.state.position;
        var v = target.state.velocity;
        double distance = math.length(body.state.position - r - goal.Offset(r, v)) * Metres;
        double speed = math.length(body.state.velocity - v - goal.OffsetVelocity(r, v, Mu)) * Metres;
        TestContext.WriteLine($"Goal error {distance:F4} m, {speed:F5} m/s");
        Assert.LessOrEqual(distance, goal.PositionTolerance(plan.ArrivalDistanceTolerance));
        Assert.LessOrEqual(speed, plan.ArrivalSpeedTolerance);
        CheckState("Flight vs replay", predicted.A, predicted.VA, 1, .002);
    }

    [Test]
    public void Model_chain([Values(false, true)] bool j2, [Values(false, true)] bool drag)
    {
        // The first draft uses the GPU when the renderer has no analytical path.
        if (j2)
        {
            PrepareFlight(j2, drag);
            nodes.OnAddManeuverNode();
        }
        else WithGpu(gpu =>
        {
            PrepareFlight(j2, drag, gpu);
            body.Initialize(rig.Ctx);
            body.RestoredState = true;
            typeof(NBody).GetMethod("Start", System.Reflection.BindingFlags.NonPublic |
                System.Reflection.BindingFlags.Instance).Invoke(body, null);
            nodes.OnAddManeuverNode();
            UnityEngine.Rendering.AsyncGPUReadback.WaitAllRequests();
        });

        var directions = new[] { BurnType.Prograde, BurnType.Normal, BurnType.RadialOut, BurnType.Retrograde };
        double[] starts = { 90.013, 1260.107, 3100.023, 5480.359 };
        var expected = new (double time, double3 position, double3 velocity, double fuel, double dv)[4];
        double dv = 0;
        for (int i = 0; i < directions.Length; i++)
        {
            if (i > 0) nodes.OnAddManeuverNode();
            var node = nodes.EditingNode;
            Assert.NotNull(node, $"No draft for burn {i + 1}");
            Assert.IsFalse(node.isFinalized);
            if (i > 0)
            {
                Assert.IsTrue(node.hasPredictionSeed);
                Assert.AreEqual(expected[i - 1].time, node.predictionSeedTime);
                Assert.AreEqual(expected[i - 1].position, node.predictionSeedPosition);
                Assert.AreEqual(expected[i - 1].velocity, node.predictionSeedVelocity);
                Assert.AreEqual(expected[i - 1].fuel, node.predictionSeedFuelKg);
            }
            node.burnType = directions[i];
            node.burnTime = starts[i];
            node.duration = 1.235 + .35 * i;
            node.marker = new GameObject("Draft marker");
            try { nodes.FinalizeManeuver(); }
            finally { UnityEngine.Object.DestroyImmediate(node.marker); }
            Assert.IsTrue(node.isFinalized && node.hasPredictedPostBurnState);
            Assert.AreEqual(i + 1, nodes.ManualNodeCount);
            dv += node.predictedPropulsiveDeltaVMetersPerSecond;
            expected[i] = (node.predictedBurnEndTime, node.predictedPostBurnPosition,
                node.predictedPostBurnVelocity, node.predictedPostBurnFuelKg, dv);
        }

        // Predictions are frozen before the first step, including all later fuel states.
        for (int i = 0; i < expected.Length; i++)
        {
            var end = expected[i];
            FlyTo(end.time, 5);
            CheckState($"Burn {i + 1} {directions[i]}", end.position, end.velocity, 1, .002);
            Assert.That(body.FuelMassKilograms, Is.EqualTo(end.fuel).Within(.001));
            Assert.That(body.DeliveredDeltaVMetersPerSecond, Is.EqualTo(end.dv).Within(.001));
        }
        // The thrust controller retires completed nodes at the start of the next tick.
        rig.BodyService.AdvancePhysics(.001f);
        Assert.IsFalse(nodes.HasNode);
        Assert.That(body.DeliveredDeltaVMetersPerSecond, Is.EqualTo(dv).Within(.001));
    }
}
