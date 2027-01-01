using System.Reflection;
using NUnit.Framework;
using Unity.Mathematics;

public class CollisionLifecycle_EditModeTests
{
    private SimTestRig rig;
    private BodyRuntimeCoordinator runtime;

    [SetUp]
    public void SetUp()
    {
        rig = SimTestBootstrap.CreateBasic(2);
        runtime = rig.Root.AddComponent<BodyRuntimeCoordinator>();
        rig.Ctx.BodyRuntimeCoordinator = runtime;
        runtime.Initialize(rig.Ctx);
        rig.Earth.state.position = double3.zero;
    }

    [TearDown]
    public void TearDown() => rig?.Dispose();

    [Test]
    public void Satellite_collision_queues_both_bodies_and_emits_one_event()
    {
        int events = 0;
        double3 contact = default;
        runtime.SatellitesCollided += (a, b, position) => { events++; contact = position; };
        var position = new double3(700, 1, 2);
        runtime.ResolveCollision(rig.Satellites[0], rig.Satellites[1], position, runtime.SimulationTimeSeconds, 0);
        runtime.ResolveCollision(rig.Satellites[0], rig.Satellites[1], position, runtime.SimulationTimeSeconds, 0);

        Assert.AreEqual(1, events);
        Assert.AreEqual(position, contact);
        Assert.IsTrue(runtime.IsPendingRemoval(rig.Satellites[0]));
        Assert.IsTrue(runtime.IsPendingRemoval(rig.Satellites[1]));
        Assert.IsFalse(runtime.IsPendingRemoval(rig.Earth));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Earth_impact_queues_satellite_without_queuing_central_body(bool satelliteHeavier)
    {
        var satellite = rig.Satellites[0];
        if (satelliteHeavier)
            Assert.IsTrue(satellite.TrySetMassKilograms(rig.Earth.TotalMassKilograms * 2));
        satellite.state.position = new double3(rig.Earth.radius + satellite.radius - 0.01, 0, 0);
        runtime.CheckSatellitePosition(satellite, rig.Earth);

        Assert.IsTrue(runtime.IsPendingRemoval(satellite));
        Assert.IsFalse(runtime.IsPendingRemoval(rig.Earth));
        Assert.IsFalse(runtime.IsPendingRemoval(rig.Satellites[1]));
    }

    [Test]
    public void Escape_queues_satellite_without_queuing_central_body()
    {
        var satellite = rig.Satellites[0];
        satellite.state.position = new double3(SimulationLimits.MaxBodyDistanceUnits + 1, 0, 0);
        runtime.CheckSatellitePosition(satellite, rig.Earth);

        Assert.IsTrue(runtime.IsPendingRemoval(satellite));
        Assert.IsFalse(runtime.IsPendingRemoval(rig.Earth));
    }

    [Test]
    public void Removal_confirmation_cannot_follow_a_camera_retarget()
    {
        var dialog = rig.Root.AddComponent<ConfirmDialog>();
        dialog.panel = new UnityEngine.GameObject("Confirmation");
        dialog.panel.transform.SetParent(rig.Root.transform);
        dialog.message = dialog.panel.AddComponent<TMPro.TextMeshProUGUI>();
        rig.Controller.TrackBody(rig.Satellites[0]);
        dialog.Show(rig.Controller.CurrentBody, runtime, rig.Ctx.ConstellationRegistry, rig.Ctx.TimeController);
        StringAssert.Contains(rig.Satellites[0].name, dialog.message.text);
        rig.Controller.TrackBody(rig.Satellites[1]);
        typeof(ConfirmDialog).GetMethod("Confirm", BindingFlags.NonPublic | BindingFlags.Instance)
            .Invoke(dialog, null);
        Assert.AreEqual(2, rig.BodyService.SatelliteCount);
        Assert.AreSame(rig.Satellites[1], rig.Controller.CurrentBody);
    }
}
