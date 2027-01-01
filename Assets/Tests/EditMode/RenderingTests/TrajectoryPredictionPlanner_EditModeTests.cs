using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;

public class TrajectoryPredictionPlanner_EditModeTests
{
    private SimTestRig rig;

    [TestCase(false, 12286, 7f)]
    [TestCase(true, 6000, 14.333333f)]
    public void Preview_caps_quick_work_but_keeps_the_full_period(bool quick, int steps, float dt)
    {
        const double mass = 5.972e24;
        // Select a circular orbit with a period of 68,800 seconds.
        double mu = PhysicsConstants.GDouble * mass;
        float radius = (float)System.Math.Pow(mu * System.Math.Pow(68800 / (2 * System.Math.PI), 2), 1.0 / 3);
        var sample = TrajectoryPredictionPlanner.PreviewSampling(Vector3.right * radius,
            Vector3.forward * ComputeCircularSpeed(radius), mass, quick);
        Assert.AreEqual(steps, sample.steps);
        Assert.AreEqual(dt, sample.dt, .0001f);
        Assert.AreEqual(86000, sample.steps * sample.dt, 7f);
    }

    [Test]
    public void Preview_uses_the_existing_minimum_and_open_orbit_horizons()
    {
        const double mass = 5.972e24;
        var position = Vector3.right * 677;
        var bound = TrajectoryPredictionPlanner.PreviewSampling(position,
            Vector3.forward * ComputeCircularSpeed(677), mass, false);
        Assert.AreEqual((2858, 7f), bound);
        var escape = TrajectoryPredictionPlanner.PreviewSampling(position, Vector3.forward * 2, mass, false);
        Assert.AreEqual((8572, 7f), escape);
        Assert.AreEqual((500, 7f),
            TrajectoryPredictionPlanner.PreviewSampling(position, Vector3.zero, mass, true));
    }

    [Test]
    public void LongInboundPass_refines_the_line_without_changing_timed_samples()
    {
        rig = SimTestBootstrap.CreateBasic(0);
        rig.Earth.radius = 637.8137f;
        // 200 km perigee altitude, 399,900 km apogee radius, inbound at 310 degrees.
        var work = new TrajectoryInitialState(
            new double3(512.9421264767049, -178.72700495850307, -584.5896921623478),
            new double3(.42510799734599863, .2612883845324254, .8546357967273746),
            1000, 2.2f, 4e-8f, 398.600408824, PhysicsConstants.EarthJ2Scale);
        var result = TrajectoryMatchedPredictor.Predict(work, 100000, 11.398083f, 2200);
        var earth = new TrajectoryCentralBodyCache(rig.Earth);
        Assert.AreEqual(2200, result.Points.Length);
        Assert.AreEqual(100000 * (double)11.398083f, result.SampleDeltaTime * 2200d, .1);
        Assert.Less(earth.ClipTrajectorySphere(result.Points).Length, result.Points.Length);
        Assert.Greater(result.DisplayPoints.Length, result.Points.Length);
        Assert.AreSame(result.DisplayPoints, earth.ClipTrajectorySphere(result.DisplayPoints));
    }

    [Test]
    public void LongCoast_keeps_real_impact_segment_out_of_timed_samples()
    {
        rig = SimTestBootstrap.CreateBasic(0);
        rig.Earth.radius = 637.8137f;
        var earth = new TrajectoryCentralBodyCache(rig.Earth);
        var result = TrajectoryMatchedPredictor.Predict(new TrajectoryInitialState(
            new double3(660, 0, 0), new double3(-.1, 0, 0), 1000, 0, 0, 398.600408824), 4, 500, 4);
        Assert.IsEmpty(result.Points);
        var line = earth.ClipTrajectorySphere(result.DisplayPoints);
        Assert.Greater(line.Length, 1);
        Assert.AreEqual(earth.RadiusWorld, line[line.Length - 1].magnitude, .001);
    }

    [Test]
    public void GeneratedOrbit_checks_actual_velocity_near_map_boundary()
    {
        const double ra = 399999, rp = 6600, mu = 398.600408824e12;
        var layout = new ConstellationDefinition("Boundary", 600, (ra + rp) * 500, (ra - rp) / (ra + rp),
            90, 0, 117, 360, 1, 1, 0, 0, 400);
        var initial = ConstellationGenerator.Generate(layout, mu, 10000)[0].Spawn;
        Assert.IsTrue(PlacementSafety.TryValidateGeneratedOrbit(initial, mu, 6378137, 10000, out string error), error);
        var overshoot = new PlacementSpawnBuilder.SpawnData("Overshoot", 600,
            initial.ExactPosition, initial.ExactVelocity * 1.00001);
        Assert.IsFalse(PlacementSafety.TryValidateGeneratedOrbit(overshoot, mu, 6378137, 10000, out _));
    }

    [TearDown]
    public void TearDown()
    {
        rig?.Dispose();
        rig = null;
    }

    [Test]
    public void TryBuildFinalPassRequest_preserves_drag_and_full_horizon_for_long_transfer_orbit()
    {
        rig = SimTestBootstrap.CreateBasic(0);

        NBody body = CreateBodyWithState(
            "TransferSat",
            radiusUnits: 1f,
            position: new double3(677f, 0f, 0f),
            velocity: new double3(0f, 0f, ComputePerigeeSpeed(677f, 4216.4f)),
            dragCoefficient: 2.2f,
            atmosphericDensity0: 1.225e9f
        );

        bool built = TrajectoryPredictionPlanner.TryBuildFinalPassRequest(
            body,
            rig.BodyService,
            runtimeCoordinator: null,
            preferredDeltaTime: 7f,
            out TrajectoryPredictionRequest request
        );

        Assert.IsTrue(built);
        Assert.AreEqual(TrajectoryPredictionBackend.NativeMatched, request.Backend);
        Assert.Greater(request.Steps * request.DeltaTime, 37000f);
    }

    [Test]
    public void TryBuildFinalPassRequest_keeps_matched_backend_for_short_drag_relevant_orbit()
    {
        rig = SimTestBootstrap.CreateBasic(0);

        NBody body = CreateBodyWithState(
            "LowOrbitSat",
            radiusUnits: 1f,
            position: new double3(677f, 0f, 0f),
            velocity: new double3(0f, 0f, ComputeCircularSpeed(677f)),
            dragCoefficient: 2.2f,
            atmosphericDensity0: 1.225e9f
        );

        bool built = TrajectoryPredictionPlanner.TryBuildFinalPassRequest(
            body,
            rig.BodyService,
            runtimeCoordinator: null,
            preferredDeltaTime: 7f,
            out TrajectoryPredictionRequest request
        );

        Assert.IsTrue(built);
        Assert.AreEqual(TrajectoryPredictionBackend.NativeMatched, request.Backend);
    }

    private NBody CreateBodyWithState(
        string name,
        float radiusUnits,
        double3 position,
        double3 velocity,
        float dragCoefficient,
        float atmosphericDensity0)
    {
        rig.Earth.trueMass = 5.972e24;
        rig.Earth.mass = 5.972e24f;
        rig.Earth.radius = 637f;
        rig.Earth.state = new NBody.OrbitalState(double3.zero, double3.zero);

        var go = new GameObject(name);
        go.transform.SetParent(rig.Root.transform, false);
        var body = go.AddComponent<NBody>();
        body.trueMass = 1000d;
        body.mass = 1000f;
        body.radius = radiusUnits;
        body.dragCoefficient = dragCoefficient;
        body.atmosphericDensity0 = atmosphericDensity0;
        body.state = new NBody.OrbitalState(position, velocity);

        return body;
    }

    private static float ComputeCircularSpeed(float radiusUnits)
    {
        float mu = PhysicsConstants.G * 5.972e24f;
        return Mathf.Sqrt(mu / radiusUnits);
    }

    private static float ComputePerigeeSpeed(float perigeeRadiusUnits, float apogeeRadiusUnits)
    {
        float mu = PhysicsConstants.G * 5.972e24f;
        float semiMajorAxis = (perigeeRadiusUnits + apogeeRadiusUnits) * 0.5f;
        return Mathf.Sqrt(mu * ((2f / perigeeRadiusUnits) - (1f / semiMajorAxis)));
    }
}
