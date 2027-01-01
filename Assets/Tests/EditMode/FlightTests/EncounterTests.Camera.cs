using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;

public sealed partial class EncounterTests
{
    private Camera Lens(out Transform pivot)
    {
        pivot = new GameObject("Pivot").transform;
        pivot.SetParent(root.transform);
        var camera = new GameObject("View").AddComponent<Camera>();
        camera.transform.SetParent(pivot);
        camera.transform.localPosition = new Vector3(0, 30, -1350);
        camera.transform.localRotation = Quaternion.Euler(11, 0, 0);
        camera.aspect = 16f / 9;
        camera.nearClipPlane = .3f;
        return camera;
    }

    [Test]
    public void ArrivalReadoutEndsWhenPausedOrStartingAnotherWarp()
    {
        Build();
        ctx.BodyService.Deregister(relay);
        var clock = ctx.TimeController;
        clock.Initialize(ctx);
        var menu = new WarpMenu();
        var bindings = new ButtonBindings();
        var trigger = new GameObject("Warp", typeof(RectTransform), typeof(UnityEngine.UI.Image),
            typeof(UnityEngine.UI.Button));
        trigger.transform.SetParent(root.transform);
        var button = trigger.GetComponent<UnityEngine.UI.Button>();
        button.targetGraphic = trigger.GetComponent<UnityEngine.UI.Image>();
        var panel = new GameObject("Countdown", typeof(RectTransform));
        panel.transform.SetParent(root.transform);
        TMPro.TextMeshProUGUI Label(Transform parent)
        {
            var label = new GameObject("Label", typeof(RectTransform));
            label.transform.SetParent(parent);
            return label.AddComponent<TMPro.TextMeshProUGUI>();
        }

        Label(trigger.transform);
        var text = Label(panel.transform);
        const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance |
            System.Reflection.BindingFlags.NonPublic;
        typeof(WarpMenu).GetField("trigger", flags).SetValue(menu, button);
        typeof(WarpMenu).GetField("countdown", flags).SetValue(menu, text);
        var choices = typeof(WarpMenu).GetField("choices", flags);
        choices.SetValue(menu, System.Array.CreateInstance(choices.FieldType.GetElementType(), 0));
        menu.Bind(ctx, bindings);
        try
        {
            void Reach(double at)
            {
                Assert.True(clock.WarpTo(new CoastStop(CoastStop.Event.Period, at, ship)));
                menu.Refresh(true);
                Assert.False(text.text.Contains("1×"));
                for (int i = 0; i < 10 && clock.Destination != null; i++) ctx.BodyService.AdvanceEventWarp();
                Assert.IsNull(clock.Destination);
                menu.Refresh(true);
                Assert.True(panel.activeSelf);
                StringAssert.Contains("One period", text.text);
                StringAssert.Contains("1×", text.text);
            }

            Reach(10);
            Reach(20);
            clock.TogglePause();
            menu.Refresh(true);
            Assert.False(panel.activeSelf);
            clock.TogglePause();
            menu.Refresh(true);
            Assert.False(panel.activeSelf, "Resuming must not replay the previous arrival.");
            Reach(30);
            ctx.CameraController.TrackBody(earth);
            menu.Refresh(true);
            ctx.CameraController.TrackBody(ship);
            menu.Refresh(true);
            Assert.False(panel.activeSelf);
        }
        finally
        {
            menu.Dispose();
            bindings.Clear();
        }
    }

    [Test]
    public void FirstHudFrameAfterWarpShowsTheArrivalClockAndVelocity()
    {
        Build();
        ctx.BodyService.Deregister(relay);
        ship.state.velocity *= 1.05;
        ctx.Sky = new SimulationSky(ctx.BodyRuntimeCoordinator, null, new System.DateTime(2026, 6, 1, 12, 0, 0, System.DateTimeKind.Utc));
        var ui = ctx.UIRoot = root.AddComponent<UIRoot>();
        var menu = ui.Scenarios = root.AddComponent<ScenarioMenu>();
        var info = root.AddComponent<CameraInfoUIController>();
        TMPro.TextMeshProUGUI Label(string name)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(root.transform);
            return go.AddComponent<TMPro.TextMeshProUGUI>();
        }

        // Wire only the flight readouts. No scenario storage or player settings.
        const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance |
            System.Reflection.BindingFlags.NonPublic;
        var utc = Label("UTC");
        typeof(UIRoot).GetField("ctx", flags).SetValue(ui, ctx);
        typeof(UIRoot).GetField("cameraInfo", flags).SetValue(ui, info);
        typeof(ScenarioMenu).GetField("ctx", flags).SetValue(menu, ctx);
        typeof(ScenarioMenu).GetField("utcLabel", flags).SetValue(menu, utc);
        ctx.TimeController.Initialize(ctx);
        info.SetTextReferences(Label("Velocity"), Label("Altitude"), null);
        info.Initialize(ctx.CameraController);
        menu.RefreshUtcLabel();
        string initialSpeed = info.Speed.text;
        StringAssert.Contains("12:00:00 UTC", utc.text);

        Assert.True(ctx.TimeController.WarpTo(new CoastStop(CoastStop.Event.Descending, 900, ship)));
        for (int i = 0; i < 100 && ctx.TimeController.Destination != null; i++)
            ctx.BodyService.AdvanceEventWarp();
        Assert.IsNull(ctx.TimeController.Destination);
        // Edit mode has not advanced the wall clock or the 10 Hz timers.
        typeof(UIRoot).GetMethod("LateUpdate", flags).Invoke(ui, null);
        StringAssert.Contains("12:15:00 UTC", utc.text);
        Assert.AreNotEqual(initialSpeed, info.Speed.text);
        StringAssert.Contains($"{ship.velocity.magnitude * SimulationUnits.MetersPerUnit:F2} m/s", info.Speed.text);
        StringAssert.Contains($"{(float)ship.altitude * SimulationUnits.KilometersPerUnit:F3} km", info.Height.text);
    }

    [TestCase(655, 144)]
    [TestCase(4216, 144)]
    [TestCase(4216, 41)]
    public void CloseUpKeepsSubpixelAlignmentWhileCrossingFloatBoundaries(double radius, double gapMeters)
    {
        Build();
        var lens = Lens(out var pivot);
        // The flight pivot has a translated parent. Restore its local pose exactly.
        var rig = new GameObject("Camera system").transform;
        rig.SetParent(root.transform);
        rig.position = new Vector3(1668.08f, 889.96f, 35.95f);
        pivot.SetParent(rig);
        pivot.rotation = Quaternion.Euler(42, -65, 0);
        var pair = new RendezvousView(lens, ship, relay);
        var frame = new CloseUpFrame();
        var radial = math.normalize(new double3(-1, .35, -.12));
        var gap = math.normalize(new double3(.12, 0, -1)) * (gapMeters / SimulationUnits.MetersPerUnit);
        var first = Vector2.zero;
        for (int i = 0; i < 96; i++)
        {
            var start = radial * (radius + i * .073 / SimulationUnits.MetersPerUnit);
            ship.state.position = start;
            relay.state.position = start + gap;
            ship.SyncAfterBatch();
            relay.SyncAfterBatch();
            Assert.True(pair.Position(earth, pivot, null));
            var pivotPose = pivot.localPosition;
            frame.Focus(lens, pivot, pair.Center);
            Assert.True(frame.Active);
            var label = frame.Viewport(lens, relay.RenderPositionDouble);
            frame.Begin(ctx.BodyService.Bodies);
            Assert.AreEqual(start, ship.state.position);
            var pixels = new Vector2(3840, 2160);
            Vector2 projected = lens.WorldToViewportPoint(relay.transform.position);
            if (i == 0) first = projected;
            Assert.Less(Vector2.Scale(projected - first, pixels).magnitude, .03f);
            Assert.Less(Vector2.Scale(projected - (Vector2)label, pixels).magnitude, .01f);
            Assert.AreEqual(gapMeters, (relay.transform.position - ship.transform.position).magnitude *
                SimulationUnits.MetersPerUnit, .001);
            frame.Restore();
            Assert.AreEqual(pivotPose, pivot.localPosition);
            Assert.AreEqual(start.ToVector3(), ship.transform.position);
            Assert.AreEqual((start + gap).ToVector3(), relay.transform.position);
            Assert.AreEqual(Vector3.zero, earth.transform.position);
            frame.Clear();
        }
        pair.Restore();
    }

    [Test]
    public void LeavingTheCloseUpRestoresTheWorldEvenIfTheTargetDisappearsMidDraw()
    {
        Build();
        var lens = Lens(out var pivot);
        ship.SyncAfterBatch();
        relay.SyncAfterBatch();
        pivot.position = ship.transform.position;
        lens.transform.localPosition = Vector3.back * .35f;
        var frame = new CloseUpFrame();
        var environment = new GameObject("Atmosphere").transform;
        environment.SetParent(root.transform);
        frame.Focus(lens, pivot, ship.state.position);
        frame.Begin(ctx.BodyService.Bodies, environment);
        Assert.AreEqual(earth.transform.position, environment.position);
        Assert.AreEqual(Vector3.zero, ship.transform.position);
        Assert.AreEqual(-ship.state.position.ToVector3(), earth.transform.position);
        Object.DestroyImmediate(relay.gameObject);
        frame.Clear();
        frame.Restore();
        Assert.False(frame.Active);
        Assert.AreEqual(Vector3.zero, environment.position);
        Assert.AreEqual(Vector3.zero, earth.transform.position);
        Assert.AreEqual(ship.state.position.ToVector3(), ship.transform.position);
        Assert.AreEqual(ship.transform.position, pivot.position);
        lens.transform.localPosition = Vector3.back * 1200;
        frame.Focus(lens, pivot, ship.state.position);
        Assert.False(frame.Active);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void SavedPairCameraKeepsManualTurnZoomAndViewingSide(bool plain)
    {
        Build();
        var lens = Lens(out var pivot);
        ship.transform.position = new Vector3(-655, 0, 0);
        relay.transform.position = ship.transform.position + Vector3.forward * .0144f;
        var tracking = lens.transform.localPosition;
        var view = new RendezvousView(lens, ship, relay);
        view.Rotate(25.2f, -13.5f);
        view.Zoom(-.4f);
        Assert.True(view.Position(earth, pivot, null));
        var chosen = new Pose(lens.transform.localPosition, lens.transform.localRotation);
        var data = AtlanticWatch.Create(PhysicsConstants.MuMeters(earth.TotalMassKilograms));
        data.selectedId = data.satellites[0].id;
        data.workspace = new ScenarioData.Workspace {
            framePair = true, rendezvousTarget = data.satellites[1].id, pairCamera = view.Capture()
        };
        view.Restore();

        string path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), System.IO.Path.GetRandomFileName());
        try
        {
            ScenarioStore.Write(data, path, false, plain);
            var saved = ScenarioStore.Read(path, plain).Data.workspace.pairCamera;
            Assert.NotNull(saved);
            // The Sun now favours the other side of the same approach.
            var sun = new GameObject("Sun").AddComponent<Light>();
            sun.transform.SetParent(root.transform);
            sun.transform.forward = Vector3.up;
            var restored = new RendezvousView(lens, ship, relay, saved);
            Assert.True(restored.Position(earth, pivot, sun));
            Assert.Less(Vector3.Distance(chosen.position, lens.transform.localPosition), 1e-6f);
            Assert.Less(Quaternion.Angle(chosen.rotation, lens.transform.localRotation), .05f);
            restored.Restore();
            Assert.AreEqual(tracking, lens.transform.localPosition);
        }
        finally { System.IO.File.Delete(path); }
    }

    [Test]
    public void UnusableCameraPreferencesDoNotLoseAnOtherwiseValidObservation()
    {
        Build();
        var data = AtlanticWatch.Create(PhysicsConstants.MuMeters(earth.TotalMassKilograms));
        data.selectedId = data.satellites[0].id;
        var state = data.workspace = new ScenarioData.Workspace {
            framePair = true, rendezvousTarget = data.satellites[1].id
        };
        state.pairCamera = new ScenarioData.PairCamera { zoom = float.NaN };
        Assert.IsEmpty(data.Validate());
        Assert.IsNull(state.pairCamera);
        state.pairCamera = new ScenarioData.PairCamera { zoom = 1, side = new[] { .1f, .2f } };
        Assert.IsEmpty(data.Validate());
        Assert.IsNull(state.pairCamera);
        Assert.AreEqual(data.satellites[1].id, state.rendezvousTarget);
        Assert.True(state.framePair);
    }

    [TestCase(4f / 3)]
    [TestCase(16f / 9)]
    [TestCase(21f / 9)]
    public void PairViewTracksApproachWithoutChangingOrbitOrTrackingPose(float aspect)
    {
        Build();
        var lens = Lens(out var pivot);
        lens.aspect = aspect;
        var oldPose = new Pose(lens.transform.localPosition, lens.transform.localRotation);
        var oldScale = ship.transform.localScale;
        var expected = ship.state.position;
        var view = new RendezvousView(lens, ship, relay);
        ship.transform.position = new Vector3(-655, 0, 0);
        float last = float.PositiveInfinity;
        foreach (float gap in new[] { 85f, 2, .2f, .0144f, .0041f })
        {
            relay.transform.position = ship.transform.position + Vector3.forward * gap;
            Assert.True(view.Position(earth, pivot, null));
            var a = lens.WorldToViewportPoint(ship.RenderPosition);
            var b = lens.WorldToViewportPoint(relay.RenderPosition);
            Assert.That(a.z, Is.LessThan(last).And.GreaterThan(lens.nearClipPlane));
            Assert.That(b.z, Is.GreaterThan(lens.nearClipPlane));
            Assert.That(a.x, Is.InRange(.2f, .8f));
            Assert.That(b.x, Is.InRange(.2f, .8f));
            Assert.Greater(Mathf.Abs(a.x - b.x), .09f);
            Assert.False(CameraVisibilityPolicy.IsOccludedByCentralBody(lens.transform.position, ship.RenderPosition, earth));
            last = a.z;
        }
        Assert.AreEqual(ship.radius, ship.transform.localScale.x, 1e-7);
        Assert.AreEqual(expected, ship.state.position);
        view.Restore();
        Assert.AreEqual(.3f, lens.nearClipPlane, 1e-6);
        Assert.AreEqual(oldPose.position, lens.transform.localPosition);
        Assert.Less(Quaternion.Angle(oldPose.rotation, lens.transform.localRotation), .1f);
        Assert.AreEqual(oldScale, ship.transform.localScale);
    }

    [TestCase(4f / 3)]
    [TestCase(16f / 9)]
    [TestCase(21f / 9)]
    public void RotatingAtFullZoomKeepsBothHullsBetweenTheInstruments(float aspect)
    {
        Build();
        var camera = Lens(out var pivot);
        camera.aspect = aspect;
        var pair = new RendezvousView(camera, ship, relay);
        var frame = new CloseUpFrame();
        var area = Rect.MinMaxRect(.34f, .21f, .71f, .89f);
        ship.transform.position = new Vector3(-655, 0, 0);
        pair.Zoom(1);
        foreach (float gap in new[] { .2f, .0144f, .0041f })
        {
            relay.transform.position = ship.transform.position + Vector3.forward * gap;
            for (int i = 0; i < 36; i++)
            {
                pair.Rotate(10, i < 18 ? 3 : -3);
                Assert.True(pair.Position(earth, pivot, null, area));
                frame.Focus(camera, pivot, pair.Center);
                frame.Begin(ctx.BodyService.Bodies);
                var across = camera.transform.right;
                var up = camera.transform.up;
                foreach (var body in new[] { ship, relay })
                foreach (var axis in new[] { across, -across, up, -up })
                {
                    var point = camera.WorldToViewportPoint(body.transform.position + axis * body.radius);
                    Assert.True(area.Contains((Vector2)point), $"Viewport {point}, step {i}, gap {gap}");
                    Assert.Greater(point.z, camera.nearClipPlane);
                }
                frame.Clear();
            }
        }
        pair.Restore();
    }

    [TestCase(655f, 4200f)]
    [TestCase(4200f, 655f)]
    [TestCase(654f, 654f)]
    public void BothSpacecraftRemainVisibleAcrossEarth(float low, float high)
    {
        Build();
        var lens = Lens(out var pivot);
        var view = new RendezvousView(lens, ship, relay);
        ship.transform.position = Vector3.right * low;
        for (int angle = 0; angle <= 360; angle += 3)
        {
            if (angle % 360 == 0 && low == high) continue;
            relay.transform.position = Quaternion.AngleAxis(angle, Vector3.up) * Vector3.right * high;
            Assert.True(view.Position(earth, pivot, null));
            foreach (var craft in new[] { ship, relay })
            {
                var point = lens.WorldToViewportPoint(craft.RenderPosition);
                Assert.That(point.x, Is.InRange(.28f, .72f), $"Angle {angle}");
                Assert.That(point.y, Is.InRange(.14f, .86f), $"Angle {angle}");
                Assert.False(CameraVisibilityPolicy.IsOccludedByCentralBody(
                    lens.transform.position, craft.RenderPosition, earth), $"Angle {angle} hides {craft.name}");
            }
        }
        view.Restore();
    }

    [Test]
    public void PairModelsFitContactRadiiRegardlessOfChildScaleOrOrbitAltitude()
    {
        Build();
        var lens = Lens(out var pivot);
        var oldScale = ship.transform.localScale;
        ship.transform.position = Vector3.right * 4200;
        relay.transform.position = ship.transform.position + Vector3.forward * .005f;
        var nested = GameObject.CreatePrimitive(PrimitiveType.Cube).transform;
        nested.SetParent(ship.transform, false);
        nested.localPosition = Vector3.back * .25f;
        nested.localScale = new Vector3(5, 2, 1);
        var invisible = GameObject.CreatePrimitive(PrimitiveType.Cube);
        invisible.transform.SetParent(nested, false);
        invisible.transform.localScale = Vector3.one * 16;
        invisible.GetComponent<MeshRenderer>().enabled = false;

        var model = SatelliteModel.Measure(ship);
        Assert.AreEqual(-.75f, model.min.z, 1e-6);
        Assert.AreEqual(5, model.size.x, 1e-6);
        var view = new RendezvousView(lens, ship, relay);
        Assert.True(view.Position(earth, pivot, null));
        float farthest = ship.transform.TransformVector(model.min).magnitude;
        Assert.AreEqual(ship.radius, farthest, 1e-7);
        Assert.AreEqual(model, SatelliteModel.Measure(ship));
        view.Restore();
        Assert.AreEqual(oldScale, ship.transform.localScale);
    }

    [TestCase(1f)]
    [TestCase(3f)]
    public void SatelliteZoomClearsTheWholeModelAndRestoresTheLens(float scale)
    {
        Build();
        var lens = Lens(out var pivot);
        var movement = pivot.gameObject.AddComponent<CameraMovement>();
        movement.cameraPivotTransform = pivot;
        movement.cameraTransform = lens.transform;
        movement.Initialize(ctx);
        ship.cameraDistanceRadius = SatelliteSizing.CameraDistanceRadius;
        var panel = GameObject.CreatePrimitive(PrimitiveType.Cube).transform;
        panel.SetParent(ship.transform, false);
        panel.localScale = new Vector3(.4f, 4, 1);
        panel.localPosition = Vector3.up;
        ship.transform.localScale = scale * Vector3.one * .06f;
        var model = SatelliteModel.Measure(ship);
        var closest = CameraZoomSettingsFactory.CalculateRuntimeMinDistance(ship.cameraDistanceRadius, false);
        movement.ApplyBodyFocus(ship, closest);
        movement.height = 0;
        // A restored zoom or a switch from a smaller craft can start inside the new hull.
        lens.transform.localPosition = Vector3.back * closest;
        var update = typeof(CameraMovement).GetMethod("LateUpdate",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        void Step() => update.Invoke(movement, null);
        foreach (float roll in new[] { 0f, 90f, 180f, 270f })
        {
            ship.transform.rotation = Quaternion.Euler(roll, 0, 0);
            Step();
            for (int i = 0; i < 8; ++i)
            {
                var offset = ship.transform.TransformVector(SatelliteModel.Corner(model, i));
                float depth = Vector3.Dot(offset - movement.CloseUp.Eye, lens.transform.forward);
                Assert.Greater(depth, lens.nearClipPlane);
            }
        }
        if (scale == 1) Assert.AreEqual(closest, movement.distance, 1e-6f);
        Assert.True(movement.FrameRendezvousTarget(ship, relay));
        Step();
        movement.ClearRendezvousFocus();
        Step();
        Assert.Less(lens.nearClipPlane, .3f);
        movement.distance = 10;
        Step();
        Assert.AreEqual(.3f, lens.nearClipPlane, 1e-6f);
        movement.distance = closest;
        lens.transform.localPosition = Vector3.back * closest;
        Step();
        Assert.Less(lens.nearClipPlane, .3f);
        movement.ApplyEarthFocus(earth);
        Assert.AreEqual(.3f, lens.nearClipPlane, 1e-6f);
    }

    [Test]
    public void MenuInputPauseKeepsThePairUntilTheCameraModeChanges()
    {
        Build();
        var lens = Lens(out var pivot);
        var movement = pivot.gameObject.AddComponent<CameraMovement>();
        movement.cameraPivotTransform = pivot;
        movement.cameraTransform = lens.transform;
        movement.Initialize(ctx);
        movement.ApplyBodyFocus(ship, 1500);
        ship.transform.position = Vector3.right * 700;
        relay.transform.position = ship.transform.position + Vector3.forward * .015f;
        Assert.True(movement.FrameRendezvousTarget(ship, relay));
        // Edit mode doesn't dispatch play-only Unity messages to the rig.
        const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance |
            System.Reflection.BindingFlags.NonPublic;
        typeof(CameraMovement).GetMethod("LateUpdate", flags).Invoke(movement, null);
        Assert.Less(lens.nearClipPlane, .01f);
        movement.enabled = false;
        typeof(CameraMovement).GetMethod("OnDisable", flags).Invoke(movement, null);
        Assert.True(movement.IsRendezvousView);
        movement.enabled = true;
        movement.ApplyEarthFocus(earth);
        Assert.False(movement.IsRendezvousView);
        Assert.AreEqual(.3f, lens.nearClipPlane, 1e-6f);
        Assert.AreEqual(SatelliteSizing.ResolveVisualScaleFromSimRadius(ship.radius), ship.transform.localScale);
    }

    [Test]
    public void PairViewReleasesTheOtherModelWhenTheTargetIsRemoved()
    {
        Build();
        var lens = Lens(out var pivot);
        var original = ship.transform.localScale;
        ship.transform.position = Vector3.up * 660;
        relay.transform.position = Vector3.up * 660.025f;
        var view = new RendezvousView(lens, ship, relay);
        view.Rotate(12, 3);
        Assert.True(view.Zoom(.1f));
        Assert.True(view.Position(earth, pivot, null));
        Assert.True(CameraVisibilityPolicy.IsInsideViewport(lens.WorldToViewportPoint(ship.RenderPosition), .1f));
        Assert.True(view.Zoom(10));
        Assert.False(view.Zoom(10), "A wheel event at the stop did not zoom the view.");
        Object.DestroyImmediate(relay.gameObject);
        Assert.False(view.Position(earth, pivot, null));
        view.Restore();
        Assert.AreEqual(original, ship.transform.localScale);
        Assert.AreEqual(.3f, lens.nearClipPlane, 1e-6);
    }
}
