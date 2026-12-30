using System;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using Burn = TrajectoryMatchedPredictor.EncounterBurn;

public partial class FlightExecution_EditModeTests
{
    private const double Metres = SimulationUnits.MetersPerUnit;

    // Use the actual float tick contribution, including the last fractional step.
    private void FlyTo(double target, float tick)
    {
        var clock = rig.Ctx.BodyRuntimeCoordinator;
        while (target - clock.SimulationTimeSeconds > 1e-8)
        {
            double before = clock.SimulationTimeSeconds;
            step((float)Math.Min(tick, target - before));
            if (clock.SimulationTimeSeconds <= before) Assert.Fail($"Flight stopped at {before} s");
        }
        Assert.That(clock.SimulationTimeSeconds, Is.EqualTo(target).Within(1e-6));
    }

    private void CheckState(string label, double3 r, double3 v, double metres, double mps)
    {
        double dr = math.distance(body.state.position, r) * Metres;
        double dv = math.distance(body.state.velocity, v) * Metres;
        TestContext.WriteLine($"{label}: {dr:G6} m, {dv:G6} m/s");
        Assert.LessOrEqual(dr, metres, label + " position (m)");
        Assert.LessOrEqual(dv, mps, label + " velocity (m/s)");
    }

    // Independent elliptic solution in the orbital plane, starting at periapsis.
    // Bisect E - e sin(E) = n t to avoid sharing the production universal solver.
    [TestCase(700, 0, 100, 0, TestName = "Accuracy_CircularLEO")]
    [TestCase(665, .06, 100, 0, TestName = "Accuracy_EccentricLEO")]
    [TestCase(700, .7, 30, 0, TestName = "Accuracy_HighEccentricity")]
    [TestCase(4216.4, 0, 0, 30, TestName = "Accuracy_GEO")]
    [TestCase(700, .999, 0, 1, TestName = "Accuracy_NearEscape")]
    [Category("LongFlight")]
    public void LongFlight(double periapsis, double e, int laps, int days)
    {
        double a = periapsis / (1 - e), n = Math.Sqrt(Mu / (a * a * a));
        double period = 2 * Math.PI / n, end = days > 0 ? days * 86400 : laps * period;
        double b = a * Math.Sqrt(1 - e * e);
        body.state.position = new double3(periapsis, 0, 0);
        body.state.velocity = new double3(0, b * n / (1 - e), 0);
        double h = periapsis * body.state.velocity.y;
        foreach (double t in new[] { Math.Min(period / 4, end / 4), end * .537, end })
        {
            FlyTo(t, 5);
            double mean = n * t % (2 * Math.PI), lo = 0, hi = 2 * Math.PI;
            for (int i = 0; i < 60; i++)
            {
                double mid = (lo + hi) / 2;
                if (mid - e * Math.Sin(mid) < mean) lo = mid;
                else hi = mid;
            }
            double c = Math.Cos(hi), s = Math.Sin(hi);
            var r = new double3(a * (c - e), b * s, 0);
            var v = new double3(-a * s, b * c, 0) * (n / (1 - e * c));
            var p = body.state.position;
            var u = body.state.velocity;
            double energyError = Math.Abs((2 / math.length(p) - math.lengthsq(u) / Mu) * a - 1);
            double momentumError = Math.Abs(math.cross(p, u).z / h - 1);
            double phase = Math.Atan2(math.cross(r, p).z, math.dot(r, p));
            double periodError = period * Math.Abs(Math.Pow(2 * a / math.length(p) - a * math.lengthsq(u) / Mu, -1.5) - 1);
            TestContext.WriteLine($"Relative energy {energyError:G5}, relative h {momentumError:G5}, phase {phase:G5} rad, osculating period error {periodError:G5} s");
            CheckState($"{t:F3} s", r, v, 1, .002);
            Assert.Less(energyError, 1e-8);
            Assert.Less(momentumError, 1e-9);
        }
    }

    private TrajectoryMatchedPredictionWorkItem Snapshot()
    {
        Assert.IsTrue(TrajectoryMatchedPredictor.TryBuildWorkItem(body, rig.BodyService, default, out var start));
        return start;
    }

    [TestCase(BurnType.RadialIn)]
    [TestCase(BurnType.RadialOut)]
    public void Radial_burn_applies_no_torque_at_max_warp(BurnType direction)
    {
        // Central gravity and purely radial thrust preserve specific angular momentum.
        var before = math.cross(body.state.position, body.state.velocity);
        Queue(1);
        nodes.CurrentNode.burnType = direction;
        nodes.CurrentNode.burnTime = 3.137;
        nodes.CurrentNode.duration = 6.923;
        step(50);
        Assert.That(body.DeliveredDeltaVMetersPerSecond, Is.EqualTo(69.23).Within(.0001));
        Assert.Less(math.distance(before, math.cross(body.state.position, body.state.velocity)), 1e-8);
    }

    [Test]
    public void J2_projected_maneuver_coast_matches_flight_and_rewinds()
    {
        rig.Ctx.EnableJ2 = true;
        body.dragCoefficient = 2.2f;
        var initial = body.state;
        var path = new CoastPath(initial.position, initial.velocity, body);
        var node = new ManeuverNode { targetBody = body, burnType = BurnType.Prograde };
        var preview = new ManeuverBurnPredictor().Predict(node, rig.Earth, 0, 86400, 0, true, true);
        FlyTo(86400, 5);
        CheckState("24 h J2 coast", preview.StartPosition, preview.StartVelocity, 1, .001);
        Assert.IsTrue(path.At(Mu, 86400, out _));
        Assert.IsTrue(path.At(Mu, 0, out var origin));
        Assert.Less(math.distance(initial.position, origin) * Metres, 1);
    }

    [Test]
    public void J2_station_forecast_and_pass_reconstruction_agree_with_live_flight()
    {
        rig.Ctx.EnableJ2 = true;
        body.dragCoefficient = 2.2f;
        var up = new double3(1, 0, 0);
        var mask = new CoverageMask(180, 5);
        var path = new CoastPath(body.state.position, body.state.velocity, body);
        var report = CoverageAnalysis.Forecast(new[] { path }, new[] { up }, 0, mask, rig.Earth.radius, Mu, 1, default);
        Assert.IsNull(report.Error);
        Assert.AreEqual(1, report.Serving[0]);
        var pass = new StationPass(report, 0);
        Assert.IsTrue(pass.AlreadyUp);
        Assert.IsFalse(pass.StillUp);
        for (int i = 0; i < report.Serving.Length; i++)
        {
            int seconds = i * CoverageAnalysis.StationStep;
            FlyTo(seconds, 5);
            var p = body.state.position;
            double yaw = math.radians(BodyPhysicsStepper.EarthRotationRate * (double)seconds);
            double x = p.x * Math.Cos(yaw) + p.z * Math.Sin(yaw);
            bool visible = x > mask.Limit((float)math.length(p), rig.Earth.radius);
            Assert.AreEqual(visible, report.Serving[i] == 1);
            Assert.That(pass.At(seconds).Position.x, Is.EqualTo(x).Within(1 / Metres));
        }
    }

    [TestCase(51.6)]
    [TestCase(90)]
    [TestCase(97.87377)]
    public void J2_node_drift_matches_first_order_secular_rate(double inclination)
    {
        rig.Ctx.EnableJ2 = true;
        double i = math.radians(inclination);
        double n = Math.Sqrt(Mu / (700 * 700 * 700));
        body.state.velocity = 700 * n * new double3(0, Math.Sin(i), Math.Cos(i));
        Assert.IsTrue(OrbitalCalculations.TryJ2NodeRate(OrbitalCalculations.TryParams(body, rig.BodyService), out var display));
        double duration = 15 * 2 * Math.PI / n;
        FlyTo(duration, 5);
        var h = math.cross(body.state.position, body.state.velocity);
        var elements = OrbitalCalculations.TryParams(body, rig.BodyService);
        double measured = Mathf.DeltaAngle(0, elements.RAAN) * 86400.0 / duration;
        // The reference uses mean elements. Allow short-period and higher-order terms.
        double expected = math.degrees(-1.5 * 1.08262668e-3 * n *
            Math.Pow(6378.137 / 7000, 2) * Math.Cos(i)) * 86400;
        Assert.That(display, Is.EqualTo(expected).Within(1e-5));
        TestContext.WriteLine($"Node drift {measured:F6} vs {expected:F6} deg/day");
        Assert.That(measured, Is.EqualTo(expected).Within(Math.Max(1e-8, Math.Abs(expected) * .012)));
        Assert.That(h.y, Is.EqualTo(-700 * 700 * n * Math.Cos(i)).Within(1e-7));
    }

    [TestCase(false, false)]
    [TestCase(true, false)]
    [TestCase(false, true)]
    [TestCase(true, true)]
    public void Physics_switches_preserve_craft_and_match_prediction(bool j2, bool drag)
    {
        rig.Ctx.EnableJ2 = j2;
        rig.Ctx.DisableDrag = !drag;
        double r = PhysicsConstants.EarthRadiusUnits + 25;
        body.state.position = new double3(r, 0, 0);
        body.state.velocity = new double3(0, .6, -.8) * Math.Sqrt(Mu / r);
        body.dragCoefficient = 2.2f;
        Assert.IsTrue(body.TrySetDragAreaSquareMeters(10));
        var start = Snapshot();
        Assert.AreEqual(drag ? 2.2f : 0, start.DragCoefficient);
        Assert.AreEqual(j2 ? PhysicsConstants.EarthJ2Scale : 0, start.J2Scale);
        FlyTo(600, 5);
        CheckMatched(start, 600);
        double axialLoss = math.cross(start.StartPosition, start.StartVelocity).y -
            math.cross(body.state.position, body.state.velocity).y;
        if (drag) Assert.Greater(axialLoss, 1e-7);
        else Assert.Less(Math.Abs(axialLoss), 1e-8);
        Assert.AreEqual(2.2f, body.dragCoefficient);
        Assert.AreEqual(10, body.DragAreaSquareMeters);
    }

    [TestCase(0)]
    [TestCase(.8)]
    public void Coast_predictions_match_flight(double e)
    {
        body.state.velocity *= Math.Sqrt(1 + e);
        var start = Snapshot();
        foreach (int t in new[] { 30, 600, 3600 })
        {
            FlyTo(t, 5);
            Assert.IsTrue(KeplerPropagator.TryPropagateUniversal(start.StartPosition, start.StartVelocity,
                Mu, t, out var r, out var v));
            CheckState($"Kepler {t}s", r, v, .1, .0001);
            CheckMatched(start, t);
        }
    }

    private void CheckMatched(TrajectoryMatchedPredictionWorkItem start, int t, Burn[] burns = null)
    {
        Assert.IsTrue(TrajectoryMatchedPredictor.TryPropagatePairToTime(start, start, t, default, out var predicted, burns));
        CheckState($"Matched {t}s", predicted.A, predicted.VA, .1, .001);
    }

    [Test]
    public void Atmospheric_prediction_matches_one_hour_of_decay()
    {
        double radius = PhysicsConstants.EarthRadiusUnits + 25; // 250 km altitude
        body.state.position = new double3(radius, 0, 0);
        body.state.velocity = new double3(0, Math.Sqrt(Mu / radius), 0);
        body.dragCoefficient = 2.2f;
        Assert.IsTrue(body.TrySetDragAreaSquareMeters(10));
        var start = Snapshot();
        foreach (int t in new[] { 60, 600, 3600 })
        {
            FlyTo(t, 5);
            CheckMatched(start, t);
            double energy = math.lengthsq(body.state.velocity) / 2 - Mu / math.length(body.state.position);
            Assert.Less(energy, -Mu / (2 * radius), "Drag must dissipate energy");
        }
    }

    [TestCase(false, false)]
    [TestCase(true, false)]
    [TestCase(true, true)]
    public void Sustained_thrust_prediction_including_cutoff(bool finite, bool j2)
    {
        rig.Ctx.EnableJ2 = j2;
        Assert.IsTrue(body.TrySetUnlimitedPropellant(!finite));
        double fuel = finite ? body.FuelFlowKilogramsPerSecond * 7.375 : 400;
        Assert.IsTrue(body.TrySetFuelMassKilograms(fuel));
        var start = Snapshot();
        Queue(1);
        nodes.CurrentNode.duration = 20;
        var burns = new[] { new Burn(.1, 20, BurnType.Prograde, 10000, 600, fuel, 350, finite) };
        foreach (int t in new[] { 5, 10, 30 })
        {
            FlyTo(t, 5);
            CheckMatched(start, t, burns);
        }
        Assert.IsFalse(nodes.HasNode);
        Assert.Greater(body.DeliveredDeltaVMetersPerSecond, 0);
        if (finite) Assert.AreEqual(0, body.FuelMassKilograms);
    }

    [Test]
    public void Warp_matches_one_speed_four_burn_flight([Values] bool j2, [Values] bool singleTickBurns)
    {
        rig.Ctx.EnableJ2 = j2;
        float original = Time.timeScale, fixedDt = Time.fixedDeltaTime;
        try
        {
            var controller = rig.Root.AddComponent<TimeController>();
            var start = Snapshot();
            int[] times = singleTickBurns ? new[] { 600, 6000 } : new[] { 3, 15, 600 };
            var reference = new (double3 position, double3 velocity)[times.Length];
            foreach (int scale in new[] { 1, 30, 75, 100, 250, 500, 1000, 2000, 2500 })
            {
                controller.SetTimeScale(scale);
                Assert.That(controller.SimulationStepSeconds, Is.EqualTo(.02 * scale).Within(1e-6));
                // Autonomous gravity and unlimited fuel allow replay at a later clock epoch.
                double epoch = rig.Ctx.BodyRuntimeCoordinator.SimulationTimeSeconds;
                double initialDv = body.DeliveredDeltaVMetersPerSecond;
                body.state.position = start.StartPosition;
                body.state.velocity = start.StartVelocity;
                // Replay the original pointing as well as the orbit. A burn
                // at +0.1 s cannot undo the previous lap's heading.
                body.transform.rotation = Quaternion.LookRotation(start.StartVelocity.ToVector3(), start.StartPosition.ToVector3());
                body.GetComponent<AttitudeController>().SetMode(AttitudeController.PointingMode.Velocity);
                Queue(4, epoch);
                for (int i = 0; i < times.Length; i++)
                {
                    FlyTo(epoch + times[i], controller.SimulationStepSeconds);
                    if (scale == 1) reference[i] = (body.state.position, body.state.velocity);
                    else CheckState($"{scale}x vs 1x at {times[i]}s", reference[i].position,
                        reference[i].velocity, .01, .0001);
                }
                Assert.IsFalse(nodes.HasNode);
                Assert.That(body.DeliveredDeltaVMetersPerSecond - initialDv, Is.EqualTo(8).Within(.0001));
            }
        }
        finally
        {
            Time.timeScale = original;
            Time.fixedDeltaTime = fixedDt;
        }
    }

    [TestCase(0)]
    [TestCase(.6)]
    public void J2_preview_full_period(double e)
    {
        rig.Ctx.EnableJ2 = true;
        double a = 700 / (1 - e);
        body.state.velocity = new double3(0, .8, .6) * Math.Sqrt(Mu * (1 + e) / 700);
        const int count = 2000;
        float dt = (float)(2 * Math.PI * Math.Sqrt(a * a * a / Mu) / count);
        var points = GpuTrack(dt, count + 1);
        var path = new CoastPath(body.state.position, body.state.velocity, body);
        double worst = 0;
        for (int i = 10; i <= count; i += 10)
        {
            double time = i * (double)dt;
            FlyTo(time, 5);
            Assert.IsTrue(path.At(Mu, time, out var sample));
            Assert.Less(math.distance(sample, body.state.position) * Metres, 1);
            worst = Math.Max(worst, math.distance(points[i].ToDouble3(), body.state.position) * Metres);
        }
        TestContext.WriteLine($"Maximum sampled GPU error {worst:F2} m");
        Assert.Less(worst, 1000, "Display tolerance over one orbit");
    }

    [TestCase(false)]
    [TestCase(true)]
    public void GPU_preview_tracks_live_coast(bool j2)
    {
        rig.Ctx.EnableJ2 = j2;
        var points = GpuTrack(1, 601);
        foreach (int t in new[] { 60, 300, 600 })
        {
            FlyTo(t, 5);
            double error = math.distance(points[t].ToDouble3(), body.state.position) * Metres;
            TestContext.WriteLine($"GPU {t}s: {error:G5} m");
            Assert.Less(error, 25);
        }
    }

    private Vector3[] GpuTrack(float dt, int count)
    {
        Vector3[] points = null;
        WithGpu(gpu =>
        {
            gpu.CalculateTrajectoryGPU_Async(body.state.position.ToVector3(), body.state.velocity.ToVector3(),
                1000, new[] { Vector3.zero }, new[] { (float)rig.Earth.trueMass }, dt, count,
                data => points = data, j2Scale: (float)body.J2Scale);
            AsyncGPUReadback.WaitAllRequests();
            Assert.AreEqual(count, points?.Length);
        });
        return points;
    }

    private static void WithGpu(Action<TrajectoryComputeController> run)
    {
        if (!SystemInfo.supportsComputeShaders || !SystemInfo.supportsAsyncGPUReadback)
            Assert.Ignore("Requires compute and async readback.");
        var gpu = new GameObject("GPU preview test").AddComponent<TrajectoryComputeController>();
        try
        {
            gpu.trajectoryComputeShader = AssetDatabase.LoadAssetAtPath<ComputeShader>(
                "Assets/Scripts/Rendering/Trajectories/TrajectoryRenderShaderCompute.compute");
            Assert.IsNotNull(gpu.trajectoryComputeShader);
            run(gpu);
        }
        finally
        {
            // Edit Mode does not reliably dispatch MonoBehaviour destruction callbacks.
            typeof(TrajectoryComputeController).GetMethod("OnDestroy",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).Invoke(gpu, null);
            UnityEngine.Object.DestroyImmediate(gpu.gameObject);
        }
    }
}
