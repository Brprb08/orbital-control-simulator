using Unity.Mathematics;
using NUnit.Framework;

public class ManeuverNodeTiming_EditModeTests
{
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
    public void QueuedNodes_CoverOneRevolutionAfterEachProgradeBurn()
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
                        Assert.AreEqual(period, (points.Count - 1) * dt, period * 1e-5);
                        Assert.LessOrEqual(points.Count, 6001);
                        Assert.AreEqual(radius - 2 * axis, points[points.Count / 2].x, 0.1);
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
