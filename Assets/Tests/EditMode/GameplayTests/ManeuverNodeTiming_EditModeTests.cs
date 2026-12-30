using Unity.Mathematics;
using NUnit.Framework;

public class ManeuverNodeTiming_EditModeTests
{
    [TestCase(60.00000109, 3000, 60)]
    [TestCase(59.99999866, 3000, 60)]
    [TestCase(60.01, 3001, 61)]
    [TestCase(60.02, 3001, 61)]
    public void Manual_ignition_and_countdown_ignore_slider_roundoff(double delay, int expectedStep, int seconds)
    {
        const double step = BodyRuntimeCoordinator.BaseSimulationStep;
        foreach (int tick in new[] { 0, 10, 100000000 })
        {
            double now = tick * step;
            double start = ManeuverNodeTiming.ManualStartStep(now + delay, now);
            Assert.AreEqual(tick + expectedStep, start);
            Assert.AreEqual(seconds, UIHelpers.BurnCountdown(delay));
            Assert.AreEqual(seconds, UIHelpers.BurnCountdown(start * step - now));
        }
    }

    [Test]
    public void Manual_ignition_never_backdates_a_burn()
    {
        double now = 60.0001;
        double start = ManeuverNodeTiming.ManualStartStep(60, now);
        Assert.GreaterOrEqual(start * BodyRuntimeCoordinator.BaseSimulationStep, now);
    }

    [Test]
    public void Only_an_uncommitted_first_burn_wraps_to_the_next_pass()
    {
        using var rig = SimTestBootstrap.CreateBasic(1);
        var sat = rig.Satellites[0];
        const double mu = 398.6004418;
        rig.Earth.trueMass = mu / PhysicsConstants.GDouble;
        rig.Earth.state.position = double3.zero;
        sat.state.position = new double3(700, 0, 0);
        sat.state.velocity = new double3(0, 0, math.sqrt(mu / 700));
        Assert.True(ManeuverNodeTiming.TryGetBoundOrbitPeriod(rig.BodyService, sat, out float period));
        var node = new ManeuverNode { targetBody = sat, burnTime = 20 };
        Assert.AreEqual(20, ManeuverNodeTiming.IgnitionTime(node, rig.BodyService, 5));
        Assert.AreEqual(20d + period, ManeuverNodeTiming.IgnitionTime(node, rig.BodyService, 21), .001);
        node.hasPredictionSeed = true;
        Assert.AreEqual(20, ManeuverNodeTiming.IgnitionTime(node, rig.BodyService, 21));
        node.hasPredictionSeed = false;
        node.isFinalized = true;
        Assert.AreEqual(20, ManeuverNodeTiming.IgnitionTime(node, rig.BodyService, 21));
    }

    [Test]
    public void DoesBurnOverlap_detects_burn_start_inside_large_step()
    {
        var target = new UnityEngine.GameObject("Target").AddComponent<NBody>();
        var node = new ManeuverNode
        {
            isFinalized = true,
            targetBody = target,
            burnTime = 10f,
            duration = 2f
        };

        Assert.IsTrue(ManeuverBurnMath.DoesBurnOverlap(node, target, 9f, 11f));

        UnityEngine.Object.DestroyImmediate(target.gameObject);
    }

    [Test]
    public void DoesBurnOverlap_ignores_step_touching_burn_end()
    {
        var target = new UnityEngine.GameObject("Target").AddComponent<NBody>();
        var node = new ManeuverNode
        {
            isFinalized = true,
            targetBody = target,
            burnTime = 10f,
            duration = 2f
        };

        Assert.IsFalse(ManeuverBurnMath.DoesBurnOverlap(node, target, 12f, 14f));

        UnityEngine.Object.DestroyImmediate(target.gameObject);
    }

    [Test]
    public void ResolveFutureBurnTime_wraps_past_node_to_next_orbit()
    {
        double resolved = ManeuverNodeTiming.ResolveFutureBurnTime(
            burnTime: 20f,
            simulationTime: 21f,
            orbitalPeriod: 5000f
        );

        Assert.AreEqual(5020f, resolved, 0.001f);
    }

    [Test]
    public void GetTimeToNode_wraps_countdown_after_zero()
    {
        double timeToNode = ManeuverNodeTiming.GetTimeToNode(
            burnTime: 20f,
            simulationTime: 21f,
            orbitalPeriod: 5000f
        );

        Assert.AreEqual(4999f, timeToNode, 0.001f);
    }

    [Test]
    public void ResolveFutureBurnTime_moves_exact_zero_to_next_orbit()
    {
        double resolved = ManeuverNodeTiming.ResolveFutureBurnTime(
            burnTime: 20f,
            simulationTime: 20f,
            orbitalPeriod: 5000f
        );

        Assert.AreEqual(5020f, resolved, 0.001f);
    }

    [Test]
    public void GetTimeToNode_keeps_positive_countdown_unwrapped()
    {
        double timeToNode = ManeuverNodeTiming.GetTimeToNode(
            burnTime: 20f,
            simulationTime: 5f,
            orbitalPeriod: 5000f
        );

        Assert.AreEqual(15f, timeToNode, 0.001f);
    }

    [Test]
    public void QueuedNodes_CoverTwoRevolutionsAfterEachProgradeBurn()
    {
        var rig = SimTestBootstrap.CreateBasic(1);
        try
        {
            const double mu = 398.6004418;
            const double radius = 1000;
            rig.Earth.trueMass = mu / PhysicsConstants.GDouble;
            rig.Earth.state.position = double3.zero;
            var manager = rig.Root.AddComponent<ManeuverNodeManager>();
            manager.Initialize(rig.Ctx);
            var snapshot = typeof(ManeuverNodeManager).GetMethod("RequestPostBurnNodeSnapshot",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            var previous = new ManeuverNode
            {
                targetBody = rig.Satellites[0],
                hasPredictedPostBurnState = true,
                predictedPostBurnPosition = new double3(radius, 0, 0),
                predictedBurnEndTime = 100
            };
            previous.targetBody.dragCoefficient = 0;
            foreach (double axis in new[] { 1300d, 2400d, 4200d })
            {
                double speed = System.Math.Sqrt(mu * (2 / radius - 1 / axis));
                previous.predictedPostBurnVelocity = new double3(0, speed, 0);
                double period = 2 * System.Math.PI * System.Math.Sqrt(axis * axis * axis / mu);
                bool received = false;
                System.Action<System.Collections.Generic.List<UnityEngine.Vector3>, double, float> check =
                    (points, start, dt) =>
                    {
                        received = true;
                        Assert.AreEqual(previous.predictedBurnEndTime, start);
                        Assert.AreEqual(2 * period, (points.Count - 1) * dt, 2 * period * 1e-5);
                        Assert.LessOrEqual(points.Count, 6001);
                        // Both apogees must be selectable on the slider, with the same sample budget.
                        int steps = points.Count - 1;
                        Assert.AreEqual(radius - 2 * axis, points[steps / 4].x, 0.1);
                        Assert.AreEqual(radius, points[steps / 2].x, 0.1);
                        Assert.AreEqual(radius - 2 * axis, points[3 * steps / 4].x, 0.1);
                        Assert.Less(UnityEngine.Vector3.Distance(points[0], points[points.Count - 1]), 0.2f);
                    };
                snapshot.Invoke(manager, new object[] { previous, check });
                Assert.IsTrue(received);
                previous.predictedBurnEndTime += period;
            }
        }
        finally
        {
            rig.Dispose();
        }
    }

}
