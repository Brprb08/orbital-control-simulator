using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;

public partial class FlightExecution_EditModeTests
{
    [TestCase(false)]
    [TestCase(true)]
    public void WarpEntryChecksDragInsideTheFirstStep(bool j2)
    {
        rig.Ctx.EnableJ2 = j2;
        body.dragCoefficient = 2.2f;
        Assert.IsTrue(body.TrySetDragAreaSquareMeters(100));
        var initial = body.state;
        initial.position = new double3(PhysicsConstants.EarthRadiusUnits + 111, 0, 0);
        initial.velocity = new double3(-.45, 0, -.68);
        double Momentum(bool drag, int steps)
        {
            rig.Ctx.DisableDrag = !drag;
            body.state = initial;
            for (int i = 0; i < steps; i++) rig.BodyService.AdvancePhysics(50f / steps);
            return math.cross(body.state.position, body.state.velocity).y;
        }
        double loss = Momentum(false, 1) - Momentum(true, 1);
        double reference = Momentum(false, 50) - Momentum(true, 50);
        Assert.Greater(reference, 1e-11);
        Assert.That(loss, Is.EqualTo(reference).Within(reference * .02));
    }

    [Test]
    public void TransferClearanceUsesLocalHeight()
    {
        double a = PhysicsConstants.EarthRadiusUnits;
        Assert.AreEqual(1, RendezvousPlanner.ClearanceDeficit(new double3(a + 1, 0, 0)), 1e-8);
        Assert.AreEqual(0, RendezvousPlanner.ClearanceDeficit(new double3(0, a + 1, 0)));
        Assert.AreEqual(.1, RendezvousPlanner.ClearanceDeficit(new double3(0, a * Wgs84.AxisRatio + 1.9, 0)), 1e-8);
    }

    [Test]
    public void CachedStationLinksFollowGeometryMaskAndMembership()
    {
        var plot = new GameObject("Links", typeof(RectTransform)).AddComponent<GroundTrackPlot>();
        try
        {
            plot.Sites.Add(Vector3.up);
            plot.Sites.Add(Vector3.right);
            const float radius = (float)PhysicsConstants.EarthRadiusUnits;
            foreach (float width in new[] {180f, 30f})
            {
                var mask = new CoverageMask(width, 5);
                plot.ResetPositions(mask, radius);
                plot.AddPosition(new Vector3(30, 680, 0));
                plot.AddPosition(Vector3.right * 680);
                Assert.AreEqual(width == 180 ? 1 : 0, plot.LinkCount(0));
                Assert.IsTrue(plot.IsLinked(1, 1));
            }
            plot.Sites.RemoveAt(0);
            Assert.IsTrue(plot.IsLinked(0, 1));
            plot.ResetPositions(new CoverageMask(180, 0), radius);
            plot.AddPosition(Vector3.left * 680);
            plot.AddPosition(Vector3.down * 680);
            Assert.AreEqual(0, plot.LinkCount(0));
        }
        finally { Object.DestroyImmediate(plot.gameObject); }
    }
}
