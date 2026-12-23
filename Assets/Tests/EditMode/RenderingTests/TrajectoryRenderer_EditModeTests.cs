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
        var request = new TrajectoryPredictionRequest(20000, 1, 0, 1, true,
            TrajectoryPredictionBackend.NativeMatched, samples);
        Assert.IsTrue(DragRefreshPolicy.DragRefreshOrbitActive);
        Assert.IsFalse(DragRefreshPolicy.ShouldSuppressContinuousRefresh(body, body));
        Assert.AreEqual(TrajectoryPredictionBackend.NativeMatched,
            DragRefreshPolicy.ResolveRequest(body, body, request).Backend);
        double mu = PhysicsConstants.GDouble * rig.Earth.TotalMassKilograms;
        var work = new TrajectoryMatchedPredictionWorkItem(body.state.position, body.state.velocity,
            600, 2.2f, 2e-8f, mu, 20000, 1, samples, PhysicsConstants.EarthJ2Scale);
        var preview = TrajectoryMatchedPredictor.Predict(work);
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
        rig.Earth.state = new NBody.OrbitalState(
            position: double3.zero,
            velocity: double3.zero,
            centralBodyMass: 0f,
            mass: rig.Earth.trueMass,
            radius: rig.Earth.radius,
            dragCoefficient: 0f,
            force: Vector3.zero
        );

        var go = new GameObject(name);
        go.transform.SetParent(rig.Root.transform, false);
        var body = go.AddComponent<NBody>();
        body.trueMass = 1000d;
        body.mass = 1000f;
        body.radius = 1f;
        body.dragCoefficient = dragCoefficient;
        body.atmosphericDensity0 = atmosphericDensity0;
        body.state = new NBody.OrbitalState(
            position: position,
            velocity: velocity,
            centralBodyMass: (float)rig.Earth.trueMass,
            mass: body.trueMass,
            radius: body.radius,
            dragCoefficient: body.dragCoefficient,
            force: Vector3.zero
        );
        body.transform.position = position.ToVector3();
        body.velocity = velocity.ToVector3();
        return body;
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

        Assert.NotNull(tr.predictionLine);
        Assert.NotNull(tr.originLine);
        Assert.NotNull(tr.apogeeLine);
        Assert.NotNull(tr.perigeeLine);
        Assert.NotNull(tr.preManeuverLine);
        Assert.NotNull(tr.previewLine);
        Assert.NotNull(tr.previewApogeeLine);
        Assert.NotNull(tr.previewPerigeeLine);
        Assert.NotNull(tr.plannedManeuverLine);
        Assert.NotNull(tr.burnLine);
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
        SetPrivateField(tr, "preManeuverSnapshot", new List<Vector3> { Vector3.zero, Vector3.one });
        SetPrivateField(tr, "isThrusting", true);
        trace.Update(true, tr.transform, 0);
        tr.transform.position = Vector3.right * 100;
        trace.Update(true, tr.transform, 10);
        if (removeDuringBurn)
            InvokePrivateMethod(tr, "OnClearPreManeuverClicked");
        Assert.IsTrue(tr.burnLine.HasPoints);

        SetPrivateField(tr, "isThrusting", false);
        InvokePrivateMethod(tr, "HandleThrustStopped");
        tr.transform.position = Vector3.right * 200;
        trace.Update(false, tr.transform, 20);
        Assert.AreEqual(!removeDuringBurn, tr.burnLine.HasPoints);
        InvokePrivateMethod(tr, "OnClearPreManeuverClicked");
        Assert.IsFalse(tr.burnLine.HasPoints);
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
    public void RequestFullOrbitPass_does_not_throw()
    {
        BuildRenderer();

        Assert.DoesNotThrow(() => tr.RequestFullOrbitPass());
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
    public void J2_gpu_orbit_refreshes_outside_dense_drag_and_keeps_precessed_endpoint()
    {
        BuildRenderer();
        var sat = rig.Satellites[0];
        rig.Ctx.EnableJ2 = true;
        sat.Initialize(rig.Ctx);
        tr.SetTrackedBody(sat);
        SetPrivateField(DragRefreshPolicy, "<DragRefreshOrbitActive>k__BackingField", true);
        var request = new TrajectoryPredictionRequest(1024, 5f, 10f, 1f, true,
            TrajectoryPredictionBackend.NativeMatched, 256);
        request = DragRefreshPolicy.ResolveRequest(sat, sat, request);
        Assert.AreEqual(TrajectoryPredictionBackend.GpuGravity, request.Backend);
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
        SetPrivateField(PredictionRunner, "<IsComputing>k__BackingField", true);
        InvokePrivateMethod(
            PredictionRunner,
            "QueueResult",
            sat,
            new[] { sat.transform.position, sat.transform.position + Vector3.forward },
            new TrajectoryPredictionRequest(
                steps: 512,
                deltaTime: 2f,
                epoch: 6f,
                refreshInterval: 1f,
                requiresContinuousRefresh: true,
                backend: TrajectoryPredictionBackend.NativeMatched,
                maxOutputPoints: 128),
            2f);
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
        SetPrivateField(tr, "preManeuverSnapshot", new List<Vector3>
        {
            sat.transform.position,
            sat.transform.position + Vector3.forward
        });
        tr.preManeuverLine.UpdateLine(new[]
        {
            sat.transform.position,
            sat.transform.position + Vector3.forward
        });

        InvokePrivateMethod(tr, "UpdateTrackedPredictionOwnership", false);

        Assert.IsNull(GetPrivateField<List<Vector3>>(tr, "preManeuverSnapshot"));
        Assert.IsFalse(tr.preManeuverLine.HasPoints);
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
