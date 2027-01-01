using NUnit.Framework;
using UnityEngine;
using UnityEngine.UI;
using System.Collections.Generic;
using System.Reflection;
using Unity.Mathematics;

/// <summary>
/// Edit-mode tests for TrajectoryRenderer:
/// verifies initialization, tracked-body changes, line setup,
/// clear/reset flows, and fresh-prediction checks.
/// </summary>
public class TrajectoryRenderer_EditModeTests
{
    private SimTestRig rig;
    private TrajectoryRenderer tr;

    [TearDown]
    public void TearDown()
    {
        rig?.Dispose();
        rig = null;
    }

    private static void SetPrivateField(object obj, string fieldName, object value)
    {
        var f = obj.GetType().GetField(fieldName, BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.NotNull(f, $"Field '{fieldName}' not found.");
        f.SetValue(obj, value);
    }

    private static T GetPrivateField<T>(object obj, string fieldName)
    {
        var f = obj.GetType().GetField(fieldName, BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.NotNull(f, $"Field '{fieldName}' not found.");
        return (T)f.GetValue(obj);
    }

    private static object InvokePrivateMethod(object obj, string methodName, params object[] args)
    {
        var m = obj.GetType().GetMethod(methodName, BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.NotNull(m, $"Method '{methodName}' not found.");
        return m.Invoke(obj, args);
    }

    private TrajectoryPredictionState PredictionState =>
        GetPrivateField<TrajectoryPredictionState>(tr, "predictionState");

    private TrajectoryPredictionRunner PredictionRunner =>
        GetPrivateField<TrajectoryPredictionRunner>(tr, "predictionRunner");

    private TrajectoryDragRefreshPolicy DragRefreshPolicy =>
        GetPrivateField<TrajectoryDragRefreshPolicy>(tr, "dragRefreshPolicy");

    private static Button MakeButton(Transform parent, string name)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        go.AddComponent<RectTransform>();
        return go.AddComponent<Button>();
    }

    [Test]
    public void Drag_coast_reduces_step_on_descent_and_reaches_requested_time()
    {
        double mu = PhysicsConstants.EarthMuMeters / 1e12;
        double radius = PhysicsConstants.EarthRadiusUnits + 12;
        var r = new double3(radius, 0, 0);
        var v = new double3(-.03, 0, math.sqrt(mu / radius));
        var referenceR = new[] { r };
        var referenceV = new[] { v };
        const float dt = 52;
        double next = NativePhysics.PreviewDragCoast(ref r, ref v, mu, dt, 600, 2.2f, 2e-8f, 0, 10);
        Assert.That(next, Is.GreaterThan(0).And.LessThan(10));
        NativePhysics.BatchTwoBodyIntegrateMuEx(referenceR, referenceV, new[] { 600d },
            new Vector3[1], new[] { 2.2f }, new[] { 2e-8f }, new sbyte[1], new byte[1],
            new sbyte[1], 1, mu, dt, 2600);
        Assert.Less(math.distance(r, referenceR[0]) * SimulationUnits.MetersPerUnit, .05);
        Assert.Less(math.distance(v, referenceV[0]) * SimulationUnits.MetersPerUnit, .001);

        var beforeR = r;
        var beforeV = v;
        Assert.AreEqual(0, NativePhysics.PreviewDragCoast(ref r, ref v, mu, 61, 600, 2.2f, 2e-8f, 0, next));
        Assert.AreEqual(beforeR, r);
        Assert.AreEqual(beforeV, v);
    }

    [TestCase(200, 384)]
    [TestCase(300, 1600)]
    [TestCase(400, 384)]
    [TestCase(500, 1600)]
    [TestCase(600, 384)]
    [TestCase(1000, 1600)]
    public void Adaptive_coast_keeps_drag_and_matches_fine_integration(int altitudeKm, int samples)
    {
        BuildRenderer();
        float radius = 637f + altitudeKm / 10f;
        var body = CreateBodyWithState("High coast", new double3(radius, 0, 0),
            new double3(0, 0, ComputePerigeeSpeed(radius, radius)));
        DragRefreshPolicy.Update(body, rig.BodyService, false);
        Assert.IsTrue(TrajectoryPredictionPlanner.TryBuildFinalPassRequest(body, rig.BodyService, null, 5, out var request));
        Assert.IsTrue(DragRefreshPolicy.DragRefreshOrbitActive);
        Assert.IsFalse(DragRefreshPolicy.ShouldSuppressContinuousRefresh(body, body));
        Assert.AreEqual(TrajectoryPredictionBackend.NativeMatched,
            request.Backend);
        double mu = PhysicsConstants.GDouble * rig.Earth.TotalMassKilograms;
        var work = new TrajectoryInitialState(body.state.position, body.state.velocity,
            600, 2.2f, 2e-8f, mu, PhysicsConstants.EarthJ2Scale);
        var preview = TrajectoryMatchedPredictor.Predict(work, 20000, 1, samples);
        var r = new[] { work.StartPosition };
        var v = new[] { work.StartVelocity };
        var mass = new[] { work.Mass };
        var thrust = new Vector3[1];
        var cd = new[] { work.DragCoefficient };
        var area = new[] { work.CrossSectionArea };
        var signs = new sbyte[1];
        var burning = new byte[1];
        var parity = new sbyte[1];
        Assert.AreEqual(samples, preview.Points.Length);
        float dt = preview.SampleDeltaTime;
        double worst = 0;
        foreach (var point in preview.Points)
        {
            NativePhysics.BatchTwoBodyIntegrateMuEx(r, v, mass, thrust, cd, area, signs, burning, parity,
                1, mu, dt, Mathf.CeilToInt(dt / .02f), work.J2Scale);
            worst = math.max(worst, math.distance(point.ToDouble3(), r[0]) * SimulationUnits.MetersPerUnit);
        }
        TestContext.WriteLine($"Worst display error {worst:F3} m");
        Assert.Less(worst, 1.0);
    }

    private void BuildRenderer()
    {
        rig = SimTestBootstrap.CreateWithUI(2);

        var bodyRuntimeCoordinator = new GameObject("BodyRuntimeCoordinator").AddComponent<BodyRuntimeCoordinator>();
        bodyRuntimeCoordinator.transform.SetParent(rig.Root.transform, false);

        rig.Ctx.BodyRuntimeCoordinator = bodyRuntimeCoordinator;

        tr = new GameObject("TrajectoryRenderer").AddComponent<TrajectoryRenderer>();
        tr.transform.SetParent(rig.Root.transform, false);

        rig.Ctx.TrajectoryRenderer = tr;

        tr.Initialize(rig.Ctx);
    }

    private NBody CreateBodyWithState(
        string name,
        double3 position,
        double3 velocity,
        float dragCoefficient = 2.2f,
        float atmosphericDensity0 = 1.225e9f)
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
        body.radius = 1f;
        body.dragCoefficient = dragCoefficient;
        body.atmosphericDensity0 = atmosphericDensity0;
        body.state = new NBody.OrbitalState(position, velocity);
        body.transform.position = position.ToVector3();
        body.velocity = velocity.ToVector3();
        return body;
    }

    private NBody SetUpDescendingOrbit(float perigee = 500)
    {
        BuildRenderer();
        var body = CreateBodyWithState("Descending", new double3(700, 0, 0),
            new double3(0, 0, ComputeApoapsisSpeed(perigee, 700)), 0);
        InvokePrivateMethod(tr, "RefreshCentralBodyCache", true);
        tr.SetTrackedBody(body);
        return body;
    }

    private void AssertEndsAtEarth(ProceduralLineRenderer line)
    {
        var points = line.GetWorldPointsCopy();
        Assert.GreaterOrEqual(points.Length, 2);
        Assert.AreEqual(Vector3.right * 700, points[0]);
        Assert.AreEqual(rig.Earth.radius, points[^1].magnitude, .001f);
        Assert.Greater(points[^1].z, 0, "Must end at entry, not exit.");
        for (int i = 0; i + 1 < points.Length; i++)
            Assert.GreaterOrEqual(points[i].magnitude, rig.Earth.radius - .001f);
    }

    [Test]
    public void A_short_burn_updates_the_displayed_perigee_before_the_next_periodic_sample()
    {
        var body = SetUpDescendingOrbit(670);
        var readout = rig.UIRefs.trajectory.perigeeText;
        InvokePrivateMethod(tr, "RefreshOrbitUIIfNeeded");
        StringAssert.Contains(">330 km<", readout.text);

        body.state.velocity = new double3(0, 0, ComputeApoapsisSpeed(680, 700));
        tr.NotifyNodeFinished(body);
        InvokePrivateMethod(tr, "UpdateThrustState");
        InvokePrivateMethod(tr, "RefreshOrbitUIIfNeeded");
        StringAssert.Contains(">430 km<", readout.text);
    }

    [Test]
    public void EarthImpact_placement_and_planned_maneuver_stop_at_first_contact()
    {
        var body = SetUpDescendingOrbit();
        tr.QuickPreviewOnceLong(body.transform.position, body.velocity, body.mass);
        AssertEndsAtEarth(tr.Lines.Preview);
        tr.CommitPreviewAsPlannedManeuver();
        AssertEndsAtEarth(tr.Lines.PlannedManeuver);
    }

    [Test]
    public void EarthImpact_immediate_post_burn_orbit_stops_at_first_contact()
    {
        SetUpDescendingOrbit();
        InvokePrivateMethod(tr, "HandleThrustStopped");
        AssertEndsAtEarth(tr.Lines.Prediction);
    }

    [Test]
    public void EarthImpact_on_final_display_segment_overrides_a_safe_ballistic_orbit()
    {
        var body = SetUpDescendingOrbit(670);
        InvokePrivateMethod(tr, "HandleThrustStopped");
        var orbit = tr.Lines.Prediction.GetWorldPointsCopy();
        Assert.Greater(orbit.Length, 2);
        Assert.AreEqual(orbit[0], orbit[^1]);
        var timed = new[] { new Vector3(650, 0, 10) };
        var display = new[] { body.transform.position, timed[0], new Vector3(625, 0, 20) };
        var request = new TrajectoryPredictionRequest(2, 5, 0, 1, false,
            TrajectoryPredictionBackend.NativeMatched, 2);
        InvokePrivateMethod(tr, "ApplyPredictionResult", body, timed, request, 5f, display);
        AssertEndsAtEarth(tr.Lines.Prediction);
        CollectionAssert.AreEqual(timed, tr.latestPrediction);
    }

    [Test]
    public void EarthImpact_safe_preview_still_draws_a_closed_orbit()
    {
        var body = SetUpDescendingOrbit(670);
        tr.QuickPreviewOnceLong(body.transform.position, body.velocity, body.mass);
        var points = tr.Lines.Preview.GetWorldPointsCopy();
        Assert.Greater(points.Length, 2);
        Assert.AreEqual(points[0], points[^1]);
    }

    [Test]
    public void EarthImpact_crossing_between_two_exterior_samples_stops_at_polar_surface()
    {
        SetUpDescendingOrbit();
        var center = new Vector3(12, -24, 8);
        rig.Earth.transform.position = center;
        var cache = new TrajectoryCentralBodyCache(rig.Earth);
        var path = new[] { center + Vector3.up * 700, center - Vector3.up * 700 };
        var clipped = cache.ClipTrajectorySphere(path);
        Assert.AreNotSame(path, clipped);
        Assert.AreEqual(2, clipped.Length);
        Assert.AreEqual(rig.Earth.radius * Wgs84.AxisRatio, clipped[1].y - center.y, .001);
        Assert.AreEqual(center - Vector3.up * 700, path[1]);
    }

    [Test]
    public void EarthImpact_no_outbound_arc_when_prediction_starts_inside_Earth()
    {
        SetUpDescendingOrbit();
        var cache = new TrajectoryCentralBodyCache(rig.Earth);
        Assert.IsEmpty(cache.ClipTrajectorySphere(new[] { Vector3.right * 620, Vector3.right * 700 }));
    }

    private double SetUpCrossing(double phase, bool prograde = false)
    {
        BuildRenderer();
        rig.Earth.trueMass = 5.972e24;
        double mu = PhysicsConstants.GDouble * rig.Earth.TotalMassKilograms;
        double speed = math.sqrt(mu / 700);
        var ship = rig.Satellites[0];
        var target = rig.Satellites[1];
        ship.radius = target.radius = .001f; // 10 m each
        ship.dragCoefficient = target.dragCoefficient = 0;
        ship.state.position = new double3(700, 0, 0);
        ship.state.velocity = new double3(0, 0, speed);
        target.state.position = new double3(math.cos(phase), 0, math.sin(phase)) * 700;
        target.state.velocity = new double3(-math.sin(phase), 0, math.cos(phase)) * (prograde ? speed : -speed);
        tr.SetTrackedBody(ship);
        return mu;
    }

    private SatelliteContactForecast.Coast CoastOf(NBody body) =>
        new SatelliteContactForecast.Coast(body, rig.Earth, 0);

    [Test]
    public void SatelliteImpact_stops_at_first_contact_between_samples_even_if_the_later_target_is_first()
    {
        double mu = SetUpCrossing(.01);
        var ship = rig.Satellites[0];
        var target = rig.Satellites[1];
        var nearTarget = CoastOf(target);
        var first = SatelliteContactForecast.Predict(CoastOf(ship), new[] { nearTarget },
            double3.zero, mu, rig.Earth.radius, 60, default);
        double expected = (.005 - math.asin(.001 / 700)) * 700 / math.sqrt(mu / 700);
        Assert.AreEqual(expected, first.Seconds, .00001);
        Assert.Less(first.Seconds, 5);
        Assert.AreEqual(2, first.Points.Length);
        Assert.AreEqual(700 * math.sin(.005) - .001, first.Points[^1].z, .0001);

        target.state.position = new double3(math.cos(.02), 0, math.sin(.02)) * 700;
        target.state.velocity = new double3(math.sin(.02), 0, -math.cos(.02)) * math.sqrt(mu / 700);
        var result = SatelliteContactForecast.Predict(CoastOf(ship), new[] { CoastOf(target), nearTarget },
            double3.zero, mu, rig.Earth.radius, 60, default);
        Assert.AreEqual(1, result.Index);
        Assert.AreEqual(expected, result.Seconds, .00001);
    }

    [Test]
    public void SatelliteImpact_shared_orbit_at_different_times_does_not_produce_a_collision()
    {
        double mu = SetUpCrossing(.01, prograde: true);
        var result = SatelliteContactForecast.Predict(CoastOf(rig.Satellites[0]),
            new[] { CoastOf(rig.Satellites[1]) }, double3.zero, mu, rig.Earth.radius, 6000, default);
        Assert.IsNull(result.Points);
    }

    [TestCase(0)]
    [TestCase(1)]
    public void SatelliteImpact_cannot_assume_a_coast_beyond_either_ships_next_burn(int index)
    {
        double mu = SetUpCrossing(.01);
        rig.Satellites[index].Onboard.Schedule(new ManeuverNode { targetBody = rig.Satellites[index], isFinalized = true, burnTime = 2 });
        var result = SatelliteContactForecast.Predict(CoastOf(rig.Satellites[0]),
            new[] { CoastOf(rig.Satellites[1]) }, double3.zero, mu, rig.Earth.radius, 60, default);
        Assert.IsNull(result.Points);
    }

    [TestCase(true)]
    [TestCase(false)]
    public void SatelliteImpact_clips_only_the_display_and_restores_it_if_the_target_burns(bool kepler)
    {
        SetUpCrossing(.01);
        var ship = rig.Satellites[0];
        var request = new TrajectoryPredictionRequest(3000, 5, 0, 1, false,
            kepler ? TrajectoryPredictionBackend.GpuGravity : TrajectoryPredictionBackend.NativeMatched, 2500);
        if (kepler)
            Assert.IsTrue((bool)InvokePrivateMethod(tr, "TryDisplayKeplerOrbit", ship, request));
        else
        {
            var points = new[] { new Vector3(700, 0, 4), new Vector3(700, 0, 8), new Vector3(700, 0, 12) };
            var display = new[] { ship.state.position.ToVector3(), points[0], points[1], points[2] };
            InvokePrivateMethod(tr, "ApplyPredictionResult", ship, points, request, 5f, display);
        }
        var original = tr.Lines.Prediction.GetWorldPointsCopy();
        var guidance = tr.latestPrediction.ToArray();
        Assert.IsNotEmpty(original);
        Vector3[] visible = null;
        Assert.IsTrue(System.Threading.SpinWait.SpinUntil(() =>
        {
            InvokePrivateMethod(tr, "UpdateSatelliteContacts");
            visible = tr.Lines.Prediction.GetWorldPointsCopy();
            return visible.Length > 0 && visible[^1] != original[^1];
        }, 3000));
        Assert.AreEqual(3.49899f, visible[^1].z, .0001f);
        CollectionAssert.AreEqual(guidance, tr.latestPrediction);
        rig.Satellites[1].isThrusting = true;
        InvokePrivateMethod(tr, "UpdateSatelliteContacts");
        CollectionAssert.AreEqual(original, tr.Lines.Prediction.GetWorldPointsCopy());
    }

    [Test]
    public void SatelliteImpact_clears_a_published_orbit_while_removal_is_pending()
    {
        SetUpCrossing(.01);
        tr.Lines.Prediction.UpdateLine(new[] { Vector3.right * 700, Vector3.forward * 700 });
        var runtime = rig.Ctx.BodyRuntimeCoordinator;
        runtime.ResolveCollision(rig.Satellites[0], rig.Satellites[1], double3.zero, runtime.SimulationTimeSeconds, 0);
        InvokePrivateMethod(tr, "Update");
        Assert.IsFalse(tr.Lines.Prediction.HasPoints);
    }

    [Test]
    public void SatelliteImpact_high_speed_near_miss_keeps_the_orbit()
    {
        double mu = SetUpCrossing(.01);
        // Thirty metres between orbit planes at the crossing, with 20 m combined radii.
        rig.Satellites[1].state.position.y += .003;
        var result = SatelliteContactForecast.Predict(CoastOf(rig.Satellites[0]),
            new[] { CoastOf(rig.Satellites[1]) }, double3.zero, mu, rig.Earth.radius, 10, default);
        Assert.IsNull(result.Points);
    }

    [Test]
    public void SatelliteImpact_already_touching_leaves_no_future_line()
    {
        double mu = SetUpCrossing(0);
        var hit = SatelliteContactForecast.Predict(CoastOf(rig.Satellites[0]),
            new[] { CoastOf(rig.Satellites[1]) }, double3.zero, mu, rig.Earth.radius, 60, default);
        Assert.IsEmpty(hit.Points);
    }

    [Test]
    public void SatelliteImpact_cannot_follow_an_earlier_Earth_impact()
    {
        double mu = SetUpCrossing(.01);
        var ship = rig.Satellites[0];
        var other = rig.Satellites[1];
        ship.state.position = new double3(638, 0, 0);
        other.state.position = new double3(640, 0, 0);
        ship.state.velocity = new double3(-.5, 0, 0);
        other.state.velocity = new double3(-1, 0, 0);
        var hit = SatelliteContactForecast.Predict(CoastOf(ship), new[] { CoastOf(other) },
            double3.zero, mu, rig.Earth.radius, 6, default);
        Assert.IsNull(hit.Points);
    }

    private static float ComputePerigeeSpeed(float perigeeRadiusUnits, float apogeeRadiusUnits)
    {
        float mu = PhysicsConstants.G * 5.972e24f;
        float semiMajorAxis = (perigeeRadiusUnits + apogeeRadiusUnits) * 0.5f;
        return Mathf.Sqrt(mu * ((2f / perigeeRadiusUnits) - (1f / semiMajorAxis)));
    }

    private static float ComputeApoapsisSpeed(float perigeeRadiusUnits, float apogeeRadiusUnits)
    {
        float mu = PhysicsConstants.G * 5.972e24f;
        float semiMajorAxis = (perigeeRadiusUnits + apogeeRadiusUnits) * 0.5f;
        return Mathf.Sqrt(mu * ((2f / apogeeRadiusUnits) - (1f / semiMajorAxis)));
    }

    [Test]
    public void Initialize_creates_all_line_renderers()
    {
        BuildRenderer();

        Assert.NotNull(tr.Lines.Prediction);
        Assert.NotNull(tr.Lines.Origin);
        Assert.NotNull(tr.Lines.Apogee);
        Assert.NotNull(tr.Lines.Perigee);
        Assert.NotNull(tr.Lines.PreManeuver);
        Assert.NotNull(tr.Lines.Preview);
        Assert.NotNull(tr.Lines.PreviewApogee);
        Assert.NotNull(tr.Lines.PreviewPerigee);
        Assert.NotNull(tr.Lines.PlannedManeuver);
        Assert.NotNull(tr.Lines.Burn);
    }

    // With no attractors the GPU path synchronously queues an empty result.
    private void BufferPrediction(NBody satellite)
    {
        var request = new TrajectoryPredictionRequest(512, 2f, 6f, 1f, true,
            TrajectoryPredictionBackend.GpuGravity, 128);
        Assert.IsTrue(PredictionRunner.Begin(satellite, null, null, request, null));
        Assert.IsTrue(PredictionRunner.HasBufferedResult);
        Assert.IsTrue(PredictionRunner.IsComputing);
    }

    [Test]
    public void Reinitializing_the_renderer_releases_the_previous_lines_and_results()
    {
        BuildRenderer();
        var previous = tr.Lines;
        previous.Preview.UpdateLine(new[] { Vector3.zero, Vector3.one });
        tr.latestPrediction.Add(Vector3.up);
        BufferPrediction(rig.Satellites[0]);
        tr.Initialize(rig.Ctx);
        Assert.IsNull(previous.Root);
        Assert.AreNotSame(previous, tr.Lines);
        Assert.IsFalse(tr.Lines.Preview.HasPoints);
        Assert.IsEmpty(tr.latestPrediction);
        Assert.IsFalse(PredictionRunner.IsComputing);
        Assert.IsFalse(PredictionRunner.TryTakeCompletedResult(out _));
    }

    [Test]
    public void Retiring_the_owner_drops_the_prediction_without_leaving_the_runner_busy()
    {
        BuildRenderer();
        var request = new TrajectoryPredictionRequest(512, 2f, 6f, 1f, true,
            TrajectoryPredictionBackend.GpuGravity, 128);
        Assert.IsTrue(PredictionRunner.Begin(rig.Satellites[0], null, null, request, () => false));
        Assert.IsFalse(PredictionRunner.IsComputing);
        Assert.IsFalse(PredictionRunner.TryTakeCompletedResult(out _));
    }

    [Test]
    public void Clearing_the_target_drops_a_buffered_orbit()
    {
        BuildRenderer();
        BufferPrediction(rig.Satellites[0]);
        Assert.IsFalse(PredictionRunner.Begin(null, null, null, default, null));
        Assert.IsFalse(PredictionRunner.IsComputing);
        Assert.IsFalse(PredictionRunner.TryTakeCompletedResult(out _));
    }

    [Test]
    public void Failed_replacement_cannot_publish_the_previous_orbit()
    {
        BuildRenderer();
        BufferPrediction(rig.Satellites[0]);
        var replacement = new TrajectoryPredictionRequest(512, 2f, 6f, 1f, true,
            TrajectoryPredictionBackend.NativeMatched, 128);
        // Without Earth, capturing the requested trajectory must fail.
        Assert.IsFalse(PredictionRunner.Begin(rig.Satellites[1], null, null, replacement, null));
        Assert.IsFalse(PredictionRunner.IsComputing);
        Assert.IsFalse(PredictionRunner.TryTakeCompletedResult(out _));
    }

    [Test]
    public void Initialize_caches_core_references()
    {
        BuildRenderer();

        Assert.AreEqual(rig.Ctx.BodyService, tr.bodyService);
        Assert.AreEqual(rig.Ctx.CameraMovement, tr.cameraMovement);
        Assert.AreEqual(rig.Ctx.CameraController, GetPrivateField<CameraController>(tr, "cameraController"));
    }

    [Test]
    public void SetTrackedBody_sets_body_and_marks_orbit_dirty()
    {
        BuildRenderer();

        var sat = rig.Satellites[0];
        tr.orbitIsDirty = false;

        tr.SetTrackedBody(sat);

        Assert.AreEqual(sat, tr.trackedBody);
        Assert.IsTrue(tr.orbitIsDirty);
    }

    [Test]
    public void SetTrackedBody_null_clears_tracked_body_and_stops_prediction_state()
    {
        BuildRenderer();

        tr.SetTrackedBody(rig.Satellites[0]);
        tr.SetTrackedBody(null);

        Assert.IsNull(tr.trackedBody);
        Assert.IsFalse(tr.orbitIsDirty);
    }

    [Test]
    public void SetTrackedBody_same_body_keeps_body_and_marks_orbit_dirty()
    {
        BuildRenderer();

        var sat = rig.Satellites[0];
        tr.SetTrackedBody(sat);
        tr.orbitIsDirty = false;

        tr.SetTrackedBody(sat);

        Assert.AreEqual(sat, tr.trackedBody);
        Assert.IsTrue(tr.orbitIsDirty);
    }

    [Test]
    public void SetTrackedBody_raises_TrackedBodyChanged_event()
    {
        BuildRenderer();

        tr.SetTrackedBody(null);

        NBody oldBody = null;
        NBody newBody = null;

        tr.TrackedBodyChanged += (oldB, newB) =>
        {
            oldBody = oldB;
            newBody = newB;
        };

        var sat1 = rig.Satellites[0];
        tr.SetTrackedBody(sat1);

        Assert.IsNull(oldBody);
        Assert.AreEqual(sat1, newBody);
    }

    [Test]
    public void ClearAllLines_clears_prediction_state()
    {
        BuildRenderer();

        tr.latestPrediction = new List<Vector3>
        {
            Vector3.zero,
            Vector3.one
        };
        tr.latestPredictionBody = rig.Satellites[0];
        tr.latestPredictionStartTime = 123f;
        tr.latestPredictionDeltaTime = 7f;

        tr.ClearAllLines();

        Assert.NotNull(tr.latestPrediction);
        Assert.AreEqual(0, tr.latestPrediction.Count);
        Assert.IsNull(tr.latestPredictionBody);
        Assert.AreEqual(0f, tr.latestPredictionStartTime);
        Assert.AreEqual(0f, tr.latestPredictionDeltaTime);
    }

    [TestCase(true)]
    [TestCase(false)]
    public void Burn_trace_survives_thrust_stop_only_with_a_reference_orbit(bool removeDuringBurn)
    {
        BuildRenderer();
        var trace = GetPrivateField<BurnTraceModule>(tr, "burnTrace");
        tr.Lines.PreManeuver.UpdateLine(new[] { Vector3.zero, Vector3.one });
        SetPrivateField(tr, "isThrusting", true);
        trace.Update(true, tr.transform, 0);
        tr.transform.position = Vector3.right * 100;
        trace.Update(true, tr.transform, 10);
        if (removeDuringBurn)
            InvokePrivateMethod(tr, "OnClearPreManeuverClicked");
        Assert.IsTrue(tr.Lines.Burn.HasPoints);

        SetPrivateField(tr, "isThrusting", false);
        InvokePrivateMethod(tr, "HandleThrustStopped");
        tr.transform.position = Vector3.right * 200;
        trace.Update(false, tr.transform, 20);
        Assert.AreEqual(!removeDuringBurn, tr.Lines.Burn.HasPoints);
        InvokePrivateMethod(tr, "OnClearPreManeuverClicked");
        Assert.IsFalse(tr.Lines.Burn.HasPoints);
    }

    [Test]
    public void ClearPreManeuverOrbit_clears_reference_orbit_body()
    {
        BuildRenderer();

        var refObj = new GameObject("ReferenceOrbit");
        tr.referenceOrbitBody = refObj.AddComponent<NBody>();

        tr.ClearPreManeuverOrbit();

        Assert.IsNull(tr.referenceOrbitBody);
    }

    [Test]
    public void Only_the_outer_registration_batch_requests_a_new_orbit_pass()
    {
        BuildRenderer();
        var bodies = rig.BodyService;
        var tracked = rig.Controller.CurrentBody;
        var other = rig.Satellites[1];
        Assert.AreNotSame(tracked, other);
        SetPrivateField(tr, "fullPassRequested", false);

        bodies.BeginBulkRegistration();
        bodies.BeginBulkRegistration();
        bodies.Deregister(other);
        bodies.EndBulkRegistration();
        Assert.IsFalse(GetPrivateField<bool>(tr, "fullPassRequested"));
        bodies.Register(other);
        Assert.IsFalse(GetPrivateField<bool>(tr, "fullPassRequested"));
        bodies.EndBulkRegistration();

        Assert.IsTrue(GetPrivateField<bool>(tr, "fullPassRequested"));
        Assert.AreSame(tracked, rig.Controller.CurrentBody);
    }

    [Test]
    public void RequestPredictionRefresh_sets_dirty_flag()
    {
        BuildRenderer();

        tr.orbitIsDirty = false;

        tr.RequestPredictionRefresh();

        Assert.IsTrue(tr.orbitIsDirty);
    }

    [Test]
    public void SetLineVisibility_does_not_throw_when_lines_exist()
    {
        BuildRenderer();

        Assert.DoesNotThrow(() => tr.SetLineVisibility(true, true, true));
        Assert.DoesNotThrow(() => tr.SetLineVisibility(false, false, false));
    }

    [Test]
    public void HasFreshPredictionFor_returns_false_when_body_is_null()
    {
        BuildRenderer();

        Assert.IsFalse(tr.HasFreshPredictionFor(null));
    }

    [Test]
    public void HasFreshPredictionFor_returns_false_when_orbit_is_dirty()
    {
        BuildRenderer();

        var sat = rig.Satellites[0];
        tr.latestPredictionBody = sat;
        tr.latestPrediction = new List<Vector3> { sat.transform.position, sat.transform.position + Vector3.forward };
        tr.orbitIsDirty = true;

        Assert.IsFalse(tr.HasFreshPredictionFor(sat));
    }

    [Test]
    public void HasFreshPredictionFor_returns_false_when_prediction_body_does_not_match()
    {
        BuildRenderer();

        tr.orbitIsDirty = false;
        tr.latestPredictionBody = rig.Satellites[0];
        tr.latestPrediction = new List<Vector3>
        {
            rig.Satellites[0].transform.position,
            rig.Satellites[0].transform.position + Vector3.forward
        };

        Assert.IsFalse(tr.HasFreshPredictionFor(rig.Satellites[1]));
    }

    [Test]
    public void HasFreshPredictionFor_returns_false_when_prediction_has_too_few_points()
    {
        BuildRenderer();

        var sat = rig.Satellites[0];
        tr.orbitIsDirty = false;
        tr.latestPredictionBody = sat;
        tr.latestPrediction = new List<Vector3> { sat.transform.position };

        Assert.IsFalse(tr.HasFreshPredictionFor(sat));
    }

    [Test]
    public void HasFreshPredictionFor_returns_true_when_prediction_matches_body_and_is_clean()
    {
        BuildRenderer();

        var sat = rig.Satellites[0];
        tr.orbitIsDirty = false;
        tr.latestPredictionBody = sat;
        tr.latestPrediction = new List<Vector3>
        {
            sat.transform.position,
            sat.transform.position + Vector3.forward * 10f
        };

        Assert.IsTrue(tr.HasFreshPredictionFor(sat));
    }

    [Test]
    public void HasFreshPredictionFor_returns_false_when_first_point_is_too_far_from_body()
    {
        BuildRenderer();

        var sat = rig.Satellites[0];
        tr.orbitIsDirty = false;
        tr.latestPredictionBody = sat;
        tr.latestPrediction = new List<Vector3>
        {
            sat.transform.position + Vector3.right * 100f,
            sat.transform.position + Vector3.forward * 10f
        };

        Assert.IsFalse(tr.HasFreshPredictionFor(sat));
    }

    [Test]
    public void J2_native_orbit_refreshes_outside_dense_drag_and_keeps_precessed_endpoint()
    {
        BuildRenderer();
        var sat = rig.Satellites[0];
        rig.Ctx.EnableJ2 = true;
        sat.Initialize(rig.Ctx);
        tr.SetTrackedBody(sat);
        SetPrivateField(DragRefreshPolicy, "<DragRefreshOrbitActive>k__BackingField", true);
        var request = new TrajectoryPredictionRequest(1024, 5f, 10f, 1f, true,
            TrajectoryPredictionBackend.NativeMatched, 256);
        PredictionState.CacheSourceState(sat, request, Time.unscaledTime - 10f, .05f);
        tr.latestPredictionBody = sat;
        tr.latestPrediction = new List<Vector3> { Vector3.right, Vector3.up };
        Assert.IsTrue((bool)InvokePrivateMethod(tr, "ShouldContinuouslyRefreshPrediction", sat));

        PredictionState.CacheSourceState(sat, request, 0f, .05f);
        bool Refresh(float wall, float sim) => PredictionState.ShouldContinuouslyRefresh(
            sat, sat, tr.latestPrediction, wall, sim, .05f, 1f, 1f);
        Assert.IsFalse(Refresh(.01f, 500f));
        Assert.IsFalse(Refresh(.1f, 11f));
        Assert.IsTrue(Refresh(.1f, 500f));

        var cache = new TrajectoryCentralBodyCache(rig.Ctx.BodyService.CentralBody);
        var path = new Vector3[130];
        for (int i = 0; i < path.Length; i++)
        {
            float angle = 2 * Mathf.PI * i / 128;
            path[i] = Quaternion.AngleAxis(97.8f, Vector3.right) *
                new Vector3(698 * Mathf.Cos(angle), .008f * i, 698 * Mathf.Sin(angle));
        }
        var open = cache.ClipToSingleOrbit(path, .001f, closeLoop: false);
        Assert.AreNotSame(path, open);
        Assert.Greater(Vector3.Distance(open[0], open[open.Length - 1]), .9f);
        var closed = cache.ClipToSingleOrbit(path, .001f);
        Assert.AreEqual(closed[0], closed[closed.Length - 1]);
    }

    [Test]
    public void ShouldContinuouslyRefreshPrediction_returns_false_for_gpu_requests()
    {
        BuildRenderer();

        var sat = rig.Satellites[0];
        tr.SetTrackedBody(sat);

        PredictionState.CacheSourceState(
            sat,
            new TrajectoryPredictionRequest(
                steps: 1024,
                deltaTime: 5f,
                epoch: 10f,
                refreshInterval: 1f,
                requiresContinuousRefresh: true,
                backend: TrajectoryPredictionBackend.GpuGravity,
                maxOutputPoints: 256),
            Time.unscaledTime,
            0.05f);

        bool shouldRefresh = (bool)InvokePrivateMethod(tr, "ShouldContinuouslyRefreshPrediction", sat);

        Assert.IsFalse(shouldRefresh);
    }

    [Test]
    public void ShouldContinuouslyRefreshPrediction_returns_false_for_drag_relevant_orbit_outside_drag_passage()
    {
        BuildRenderer();

        var sat = rig.Satellites[0];
        tr.SetTrackedBody(sat);

        SetPrivateField(DragRefreshPolicy, "<DragRefreshOrbitActive>k__BackingField", true);
        SetPrivateField(DragRefreshPolicy, "<LongDragPassageRefreshActive>k__BackingField", false);
        PredictionState.CacheSourceState(
            sat,
            new TrajectoryPredictionRequest(
                steps: 1024,
                deltaTime: 5f,
                epoch: 10f,
                refreshInterval: 1f,
                requiresContinuousRefresh: true,
                backend: TrajectoryPredictionBackend.NativeMatched,
                maxOutputPoints: 256),
            Time.unscaledTime - 10f,
            0.05f);
        tr.latestPredictionBody = sat;
        tr.latestPrediction = new List<Vector3> { sat.transform.position, sat.transform.position + Vector3.forward };

        bool shouldRefresh = (bool)InvokePrivateMethod(tr, "ShouldContinuouslyRefreshPrediction", sat);

        Assert.IsFalse(shouldRefresh);
    }

    [Test]
    public void ClearAllLines_resets_continuous_refresh_state()
    {
        BuildRenderer();

        PredictionState.CacheSourceState(
            rig.Satellites[0],
            new TrajectoryPredictionRequest(
                steps: 512,
                deltaTime: 2f,
                epoch: 6f,
                refreshInterval: 1f,
                requiresContinuousRefresh: true,
                backend: TrajectoryPredictionBackend.NativeMatched,
                maxOutputPoints: 128),
            1f,
            0.05f);
        PredictionState.ScheduleNextHighQualityPass(1f, 2f);

        tr.ClearAllLines();

        Assert.AreEqual(0f, PredictionState.NextContinuousPredictionTime);
        Assert.AreEqual(0f, PredictionState.NextContinuousHighQualityTime);
        Assert.AreEqual(0f, PredictionState.LastEpoch);
        Assert.IsFalse(PredictionState.HasSourceState);
        Assert.AreEqual(default(TrajectoryPredictionRequest), PredictionState.LastRequest);
    }

    [Test]
    public void UpdateTrackedPredictionOwnership_losing_camera_ownership_invalidates_prediction_state()
    {
        BuildRenderer();

        var sat = rig.Satellites[0];
        tr.SetTrackedBody(sat);

        SetPrivateField(tr, "trackedPredictionOwnershipActive", true);
        BufferPrediction(sat);
        PredictionState.CacheSourceState(
            sat,
            new TrajectoryPredictionRequest(
                steps: 512,
                deltaTime: 2f,
                epoch: 6f,
                refreshInterval: 1f,
                requiresContinuousRefresh: true,
                backend: TrajectoryPredictionBackend.NativeMatched,
                maxOutputPoints: 128),
            1f,
            0.05f);

        InvokePrivateMethod(tr, "UpdateTrackedPredictionOwnership", false);

        Assert.IsFalse(GetPrivateField<bool>(tr, "trackedPredictionOwnershipActive"));
        Assert.IsFalse(PredictionRunner.IsComputing);
        Assert.IsFalse(PredictionRunner.HasBufferedResult);
        Assert.IsFalse(PredictionState.HasSourceState);
    }

    [Test]
    public void UpdateTrackedPredictionOwnership_losing_camera_ownership_clears_pre_maneuver_state()
    {
        BuildRenderer();

        var sat = rig.Satellites[0];
        tr.SetTrackedBody(sat);

        SetPrivateField(tr, "trackedPredictionOwnershipActive", true);
        tr.Lines.PreManeuver.UpdateLine(new[]
        {
            sat.transform.position,
            sat.transform.position + Vector3.forward
        });

        Assert.IsTrue(tr.Lines.PreManeuver.HasPoints);
        InvokePrivateMethod(tr, "UpdateTrackedPredictionOwnership", false);
        Assert.IsFalse(tr.Lines.PreManeuver.HasPoints);
    }

    [Test]
    public void UpdateTrackedPredictionOwnership_regaining_camera_ownership_requests_fresh_prediction()
    {
        BuildRenderer();

        var sat = rig.Satellites[0];
        tr.SetTrackedBody(sat);
        tr.orbitIsDirty = false;
        SetPrivateField(tr, "trackedPredictionOwnershipActive", false);
        SetPrivateField(tr, "fullPassRequested", false);
        SetPrivateField(tr, "forceFastSwitchPreview", false);

        InvokePrivateMethod(tr, "UpdateTrackedPredictionOwnership", true);

        Assert.IsTrue(GetPrivateField<bool>(tr, "trackedPredictionOwnershipActive"));
        Assert.IsTrue(tr.orbitIsDirty);
        Assert.IsTrue(GetPrivateField<bool>(tr, "fullPassRequested"));
        Assert.IsTrue(GetPrivateField<bool>(tr, "forceFastSwitchPreview"));
    }

    [Test]
    public void UpdateDragRefreshPolicy_entering_drag_passage_marks_orbit_dirty()
    {
        BuildRenderer();

        const float perigeeRadiusUnits = 651f;
        const float apogeeRadiusUnits = 2636.7f;
        var transferSat = CreateBodyWithState(
            "TransferSatPerigee",
            position: new double3(perigeeRadiusUnits, 0f, 0f),
            velocity: new double3(0f, 0f, ComputePerigeeSpeed(perigeeRadiusUnits, apogeeRadiusUnits)));

        tr.SetTrackedBody(transferSat);
        tr.orbitIsDirty = false;
        SetPrivateField(tr, "fullPassRequested", true);
        SetPrivateField(tr, "forceFastSwitchPreview", true);

        InvokePrivateMethod(tr, "UpdateDragRefreshPolicy");

        Assert.IsTrue(DragRefreshPolicy.DragRefreshOrbitActive);
        Assert.IsTrue(DragRefreshPolicy.LongDragPassageRefreshActive);
        Assert.IsTrue(tr.orbitIsDirty);
        Assert.IsFalse(GetPrivateField<bool>(tr, "fullPassRequested"));
        Assert.IsFalse(GetPrivateField<bool>(tr, "forceFastSwitchPreview"));
    }

    [Test]
    public void UpdateDragRefreshPolicy_exiting_drag_passage_requests_locked_recompute()
    {
        BuildRenderer();

        const float perigeeRadiusUnits = 651f;
        const float apogeeRadiusUnits = 2636.7f;
        var transferSat = CreateBodyWithState(
            "TransferSatApogee",
            position: new double3(apogeeRadiusUnits, 0f, 0f),
            velocity: new double3(0f, 0f, ComputeApoapsisSpeed(perigeeRadiusUnits, apogeeRadiusUnits)));

        tr.SetTrackedBody(transferSat);
        tr.orbitIsDirty = false;
        SetPrivateField(DragRefreshPolicy, "<LongDragPassageRefreshActive>k__BackingField", true);
        PredictionState.CacheSourceState(
            transferSat,
            new TrajectoryPredictionRequest(
                steps: 512,
                deltaTime: 2f,
                epoch: 6f,
                refreshInterval: 1f,
                requiresContinuousRefresh: true,
                backend: TrajectoryPredictionBackend.NativeMatched,
                maxOutputPoints: 128),
            1f,
            0.05f);
        SetPrivateField(tr, "fullPassRequested", false);

        InvokePrivateMethod(tr, "UpdateDragRefreshPolicy");

        Assert.IsTrue(DragRefreshPolicy.DragRefreshOrbitActive);
        Assert.IsFalse(DragRefreshPolicy.LongDragPassageRefreshActive);
        Assert.IsTrue(tr.orbitIsDirty);
        Assert.IsTrue(GetPrivateField<bool>(tr, "fullPassRequested"));
        Assert.IsFalse(PredictionState.HasSourceState);
    }
}
