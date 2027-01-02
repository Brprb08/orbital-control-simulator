using System;
using System.Collections;
using System.Linq;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using UnityEngine.UI;
using Object = UnityEngine.Object;

public sealed class SceneHandoffTests
{
    private const string Simulation = "OrbitSimulation";
    private float timeScale, fixedStep;

    [UnitySetUp]
    public IEnumerator StartSandbox()
    {
        timeScale = Time.timeScale;
        fixedStep = Time.fixedDeltaTime;
        // Use the new-sandbox path before Start can resume a personal save.
        SceneManager.sceneLoaded += StartFresh;
        try { yield return SceneManager.LoadSceneAsync(Simulation, LoadSceneMode.Single); }
        finally { SceneManager.sceneLoaded -= StartFresh; }
        yield return null;
    }

    private static void StartFresh(Scene scene, LoadSceneMode mode)
    {
        if (scene.name == Simulation && mode == LoadSceneMode.Single)
            Object.FindFirstObjectByType<ScenarioMenu>().Restore(null, null, false);
    }

    [UnityTearDown]
    public IEnumerator CloseSandbox()
    {
        var empty = SceneManager.CreateScene("Test cleanup");
        SceneManager.SetActiveScene(empty);
        for (int i = SceneManager.sceneCount - 1; i >= 0; i--)
        {
            var scene = SceneManager.GetSceneAt(i);
            if (scene.name == Simulation) yield return SceneManager.UnloadSceneAsync(scene);
        }
        Time.fixedDeltaTime = fixedStep;
        Time.timeScale = timeScale;
    }

    private static IEnumerator Until(Func<bool> condition, string failure)
    {
        double deadline = Time.realtimeSinceStartupAsDouble + 25;
        while (!condition() && Time.realtimeSinceStartupAsDouble < deadline) yield return null;
        Assert.IsTrue(condition(), failure);
        yield return null;
    }

    [UnityTest]
    public IEnumerator FirstFlightMeasuresARealBurnAndReturnsToAHideableHud()
    {
        var hud = Object.FindFirstObjectByType<UIRoot>();
        var guide = Object.FindFirstObjectByType<TutorialController>();
        var engine = Object.FindFirstObjectByType<ThrustController>();
        var bodies = Object.FindFirstObjectByType<BodyService>();
        var camera = Object.FindFirstObjectByType<CameraController>();
        var clock = Object.FindFirstObjectByType<TimeController>();
        if (clock.Paused) clock.TogglePause();

        guide.StartFirstFlight();
        yield return null;
        Assert.True(guide.IsOpen && guide.FirstBurn);
        Assert.True(hud.References.flight.attitudeControlPanel.activeInHierarchy);
        var body = camera.CurrentBody;
        float initial = BodyOrbit.Parameters(body, bodies).apogeeRadius;
        var result = Object.FindObjectsByType<TMPro.TMP_Text>(FindObjectsSortMode.None)
            .Single(t => t.text.Contains("APOGEE GAIN"));
        Assert.False(result.text.Contains("complete"));

        engine.StartForwardThrust();
        try
        {
            yield return Until(() => (BodyOrbit.Parameters(body, bodies).apogeeRadius - initial)
                * SimulationUnits.KilometersPerUnit >= 50, "Prograde burn never raised apogee by 50 km.");
            StringAssert.Contains("Release thrust", result.text);
        }
        finally { engine.StopForwardThrust(); }
        yield return null;
        StringAssert.Contains("First burn complete", result.text);

        hud.TutorialUI.MinimizeTutorial();
        hud.ToggleHud();
        yield return null;
        Assert.True(hud.HudHidden);
        Assert.AreEqual(0, hud.SimulationButton.GetComponentInParent<Canvas>().rootCanvas.GetComponent<CanvasGroup>().alpha);
        hud.ToggleHud();
        hud.TutorialUI.OpenTutorial();
        StringAssert.Contains("First burn complete", result.text);
    }

    [UnityTest]
    public IEnumerator ScenarioMenuPrefabBindsAndDismissesWithoutChangingFlight()
    {
        var hud = Object.FindFirstObjectByType<UIRoot>();
        var clock = Object.FindFirstObjectByType<TimeController>();
        var camera = Object.FindFirstObjectByType<CameraController>();
        var tracked = camera.CurrentBody;
        hud.SimulationButton.onClick.Invoke();
        yield return null;
        Assert.True(hud.Scenarios.Open && clock.IsPlanningHeld);
        hud.Scenarios.GetComponentsInChildren<Button>().Single(b => b.name == "Save as...").onClick.Invoke();
        yield return null;
        Assert.IsNotNull(hud.Scenarios.GetComponentInChildren<TMPro.TMP_InputField>());
        hud.Scenarios.GetComponentsInChildren<Button>().Single(b => b.name == "Cancel").onClick.Invoke();
        yield return null;
        hud.Scenarios.GetComponentsInChildren<Button>().Single(b => b.name == "Resume").onClick.Invoke();
        yield return null;
        Assert.False(hud.Scenarios.Open || clock.IsPlanningHeld);
        Assert.AreSame(tracked, camera.CurrentBody);
    }

    [UnityTest]
    public IEnumerator OrbitLessonSamplesBothEndsOfTheSameFlight()
    {
        var hud = Object.FindFirstObjectByType<UIRoot>();
        var clock = Object.FindFirstObjectByType<TimeController>();
        var bodies = Object.FindFirstObjectByType<BodyService>();
        var runtime = Object.FindFirstObjectByType<BodyRuntimeCoordinator>();
        var ship = bodies.Satellites.Single(b => b.name == "Sat1");
        Object.FindFirstObjectByType<CameraController>().TrackBody(ship);
        hud.TutorialUI.OpenTutorial();
        var panel = hud.References.tutorial.tutorialPanel;
        panel.GetComponentsInChildren<Button>().Single(b => b.name == "Read the orbit").onClick.Invoke();
        var speeds = panel.GetComponentsInChildren<TMPro.TMP_Text>().Single(t => t.text.Contains("Awaiting warp"));

        IEnumerator Visit(CoastStop.Event kind)
        {
            Assert.IsNull(CoastStop.Find(kind, ship, bodies.CentralBody, runtime.SimulationTimeSeconds, out double at));
            Assert.True(clock.WarpTo(new CoastStop(kind, at, ship)));
            yield return Until(() => clock.Destination == null, "Warp did not finish.");
        }

        yield return Visit(CoastStop.Event.Perigee);
        StringAssert.Contains("m/s", speeds.text);
        StringAssert.Contains("Awaiting warp", speeds.text);
        hud.TutorialUI.MinimizeTutorial();
        yield return Visit(CoastStop.Event.Apogee);
        hud.TutorialUI.OpenTutorial();
        StringAssert.DoesNotContain("Awaiting warp", speeds.text);
        Assert.True(panel.GetComponentsInChildren<TMPro.TMP_Text>().Any(t => t.text.Contains("faster at perigee")));
    }

    [UnityTest]
    public IEnumerator ToolbarIconAndCaptionStayCenteredWhenLabelsChange()
    {
        var hud = Object.FindFirstObjectByType<UIRoot>();
        var pause = hud.References.timeControls.pauseButton;
        var tutorial = hud.References.tutorial.instructionsButton;

        void AssertCentered(Button button)
        {
            Canvas.ForceUpdateCanvases();
            var icon = button.GetComponentInChildren<FlightGlyph>().rectTransform;
            var label = button.GetComponentInChildren<TMPro.TMP_Text>();
            label.ForceMeshUpdate();
            float left = icon.localPosition.x + icon.rect.xMin;
            float right = label.rectTransform.localPosition.x + label.textBounds.max.x;
            Assert.AreEqual(0, (left + right) / 2, 1, button.name);
            Assert.AreEqual(icon.localPosition.y, label.rectTransform.localPosition.y, 1, button.name);
            Assert.False(label.isTextTruncated, button.name);
        }

        yield return null;
        AssertCentered(hud.SimulationButton);
        AssertCentered(pause);
        AssertCentered(tutorial);
        pause.onClick.Invoke();
        hud.TutorialUI.OpenTutorial();
        yield return null;
        AssertCentered(pause);
        AssertCentered(tutorial);
        hud.TutorialUI.MinimizeTutorial();
        pause.onClick.Invoke();
    }

    [UnityTest]
    public IEnumerator GeoCloseUpKeepsTheDistantTargetOrbitAroundEarth()
    {
        var bodies = Object.FindFirstObjectByType<BodyService>();
        var movement = Object.FindFirstObjectByType<CameraMovement>();
        var ui = Object.FindFirstObjectByType<UIRoot>().References.rendezvous;
        var geo = bodies.Satellites.Single(b => b.name == "GEO");
        Object.FindFirstObjectByType<CameraController>().TrackBody(geo);
        ui.rendezvousPanelButton.onClick.Invoke();
        ui.rendezvousTargetDropdown.value = ui.rendezvousTargetDropdown.options.FindIndex(o => o.text == "Sat1");
        yield return null;

        // Inspect the fallback mesh so the test also runs without a graphics device.
        var line = GameObject.Find("RendezvousTargetOrbit").GetComponent<ProceduralLineRenderer>();
        line.useGpuBufferRendering = false;
        movement.height = 0;
        foreach (float range in new[] { .1f, 6f })
        {
            movement.distance = range;
            movement.MainCamera.transform.localPosition = Vector3.back * range;
            yield return null;
            Assert.AreEqual(range < 1, movement.CloseUp.Active);
            Assert.IsTrue(line.GetComponent<MeshRenderer>().enabled);
            var vertex = line.GetComponent<MeshFilter>().sharedMesh.vertices[0];
            var point = line.GetWorldPointsCopy()[0];
            var expected = movement.CloseUp.Active ? point - geo.RenderPosition : point;
            Assert.Less(Vector3.Distance(expected, line.transform.TransformPoint(vertex)), .01f);
        }
    }

    [UnityTest]
    public IEnumerator TargetCaptionRealignsItsTextOnTheFirstFrameAfterSwitchingSides()
    {
        var bodies = Object.FindFirstObjectByType<BodyService>();
        var movement = Object.FindFirstObjectByType<CameraMovement>();
        var ui = Object.FindFirstObjectByType<UIRoot>().References.rendezvous;
        var geo = bodies.Satellites.Single(b => b.name == "GEO");
        Object.FindFirstObjectByType<CameraController>().TrackBody(geo);
        ui.rendezvousPanelButton.onClick.Invoke();
        ui.rendezvousTargetDropdown.value = ui.rendezvousTargetDropdown.options.FindIndex(o => o.text == "Sat1");
        movement.distance = 6;
        movement.height = 0;
        movement.MainCamera.transform.localPosition = Vector3.back * 6;
        movement.cameraPivotTransform.rotation = Quaternion.Euler(0, -85, 0);
        yield return null;
        yield return null;
        var label = ui.rendezvousTargetMarkerText;
        Assert.AreEqual("Sat1", label.text);
        // The glyphs should hug the edge of the label nearest the satellite.
        float last = label.rectTransform.anchoredPosition.x;
        foreach (float yaw in new[] { -95f, -85f, -95f })
        {
            movement.cameraPivotTransform.rotation = Quaternion.Euler(0, yaw, 0);
            yield return null;
            Assert.True(label.isActiveAndEnabled);
            float side = label.rectTransform.anchoredPosition.x;
            Assert.Less(last * side, 0, "The caption should have changed sides.");
            Assert.Less(side * label.textBounds.center.x, 0, "Glyphs should face the marker on the first frame.");
            last = side;
        }
    }

    [UnityTest]
    public IEnumerator InspectAndFlightTabsKeepAnInterceptOnItsFinalCoast()
    {
        var root = Object.FindFirstObjectByType<UIRoot>();
        var ui = root.References.rendezvous;
        var clock = Object.FindFirstObjectByType<TimeController>();
        if (!clock.Paused) clock.TogglePause();
        var bodies = Object.FindFirstObjectByType<BodyService>();
        var nodes = Object.FindFirstObjectByType<ManeuverNodeManager>();
        var ship = bodies.Satellites[0];
        var target = bodies.Satellites[1];

        // A restored head-on approach has no remaining burns but still owns its target.
        ship.state.position = new double3(700, 0, -30);
        target.state.position = new double3(700, 0, 30);
        ship.state.velocity = new double3(0, 0, .75);
        target.state.velocity = -ship.state.velocity;
        ship.SyncAfterBatch();
        target.SyncAfterBatch();
        Object.FindFirstObjectByType<CameraController>().TrackBody(ship);
        root.References.flight.burnControlButton.onClick.Invoke();
        Assert.True(TrajectoryInitialState.TryCapture(ship, bodies.CentralBody, out var a));
        Assert.True(TrajectoryInitialState.TryCapture(target, bodies.CentralBody, out var b));
        var path = TrajectoryMatchedPredictor.PredictEncounterTimeline(a, b, 60, default);
        Assert.True(path.TryGetClosest(0, out var pass));
        var plan = new RendezvousPlanner.Result
        {
            Burns = Array.Empty<TrajectoryMatchedPredictor.EncounterBurn>(),
            Goal = new RendezvousPlanner.ArrivalGoal(RendezvousPlanner.ArrivalMode.Intercept, default, 0,
                (ship.radius + target.radius) * SimulationUnits.MetersPerUnit),
            ArrivalSeconds = pass.Seconds, Mu = a.Mu, Prediction = path
        };
        var runtime = Object.FindFirstObjectByType<BodyRuntimeCoordinator>();
        Assert.True(nodes.InstallSchedule(ship, target, plan, runtime.SimulationTimeSeconds,
            ManeuverNodeManager.ScheduleSource.Restore));
        ui.rendezvousViewTargetButton.onClick.Invoke();
        yield return Until(() => GameObject.Find("Close approach/Inspect"), "Expected a collision warning.");
        GameObject.Find("Close approach/Inspect").GetComponent<Button>().onClick.Invoke();
        yield return null;
        Assert.True(root.FlightViewCovered);
        Assert.False(ui.rendezvousTargetMarker.gameObject.activeInHierarchy);
        GameObject.Find("Inspect approach/Back").GetComponent<Button>().onClick.Invoke();
        yield return null;

        Assert.False(ui.rendezvousPanelButton.interactable);
        ui.rendezvousPanelButton.onClick.Invoke();
        root.References.flight.burnControlButton.onClick.Invoke();
        yield return null;
        Assert.AreSame(plan, nodes.ActiveRendezvous);
        Assert.AreSame(target, root.FlightUI.Rendezvous.TargetBody);
        Assert.IsFalse(root.References.flight.maneuverNodePanel.activeSelf);
        Assert.True(ui.rendezvousTargetMarker.gameObject.activeInHierarchy);
        Assert.True(GameObject.Find("RendezvousTargetOrbit").GetComponent<MeshRenderer>().enabled);

        ui.rendezvousCancelPlanButton.onClick.Invoke();
        yield return null;
        Assert.False(nodes.HasRendezvousPlan);
        Assert.True(ui.rendezvousPanelButton.interactable);
    }

    [UnityTest]
    public IEnumerator PairImpactKeepsTheLastViewingAngleUntilTrackingResumes() => CheckImpact(false);

    [UnityTest]
    public IEnumerator LastPairImpactKeepsTheTrackingAngleBeforeFreeFlight() => CheckImpact(true);

    private static IEnumerator CheckImpact(bool lastPair)
    {
        var clock = Object.FindFirstObjectByType<TimeController>();
        if (!clock.Paused) clock.TogglePause();
        var bodies = Object.FindFirstObjectByType<BodyService>();
        var runtime = Object.FindFirstObjectByType<BodyRuntimeCoordinator>();
        var tracker = Object.FindFirstObjectByType<CameraController>();
        var movement = Object.FindFirstObjectByType<CameraMovement>();
        var lens = movement.MainCamera;
        var ship = bodies.Satellites[0];
        var other = bodies.Satellites[1];
        other.state.position = ship.state.position + new double3(ship.radius + other.radius, 0, 0);
        other.SyncAfterBatch();
        tracker.TrackBody(ship);
        if (lastPair)
        {
            foreach (var craft in bodies.Satellites.Skip(2)) runtime.QueueRemoval(craft);
            runtime.FlushPendingRemovals();
            movement.cameraPivotTransform.rotation = Quaternion.Euler(18, 34, 0);
        }
        else
        {
            Assert.True(movement.FrameRendezvousTarget(ship, other,
                new ScenarioData.PairCamera { yaw = 35, pitch = 23, zoom = 1.8f }));
        }
        yield return null;
        if (!lastPair) Assert.True(movement.CloseUp.Active);
        var rotation = lens.transform.rotation;
        var point = ship.state.position + new double3(ship.radius, 0, 0);
        runtime.ResolveCollision(ship, other, point, runtime.SimulationTimeSeconds, 100);
        runtime.FlushPendingRemovals();
        yield return null;
        Assert.True(movement.ShowingImpact);
        Assert.Less(Quaternion.Angle(rotation, lens.transform.rotation), .1f);
        var center = lens.WorldToViewportPoint(point.ToVector3());
        Assert.Positive(center.z);
        Assert.Less(Vector2.Distance(Vector2.one * .5f, center), .001f);
        yield return Until(() => !movement.ShowingImpact, "The impact camera did not release the lens.");
        Assert.AreEqual(lastPair ? CameraMode.Free : CameraMode.Track, tracker.Mode);
        Assert.AreEqual(!lastPair, movement.enabled);
        if (!lastPair)
        {
            Assert.True(tracker.CurrentBody);
            var tracked = lens.WorldToViewportPoint(tracker.CurrentBody.RenderPosition);
            Assert.Positive(tracked.z);
            Assert.Less(Vector2.Distance(Vector2.one * .5f, tracked), .001f);
        }
    }

    [UnityTest]
    public IEnumerator RandomPlacementUsesTheSameFreeCameraGateAndRegistersTheNewTarget()
    {
        var placement = Object.FindFirstObjectByType<UIRoot>().References.placement;
        var camera = Object.FindFirstObjectByType<CameraController>();
        var bodies = Object.FindFirstObjectByType<BodyService>();
        int initial = bodies.Satellites.Count;
        placement.placementModeDropdown.value = 0;
        camera.TrackBody(bodies.Satellites[0]);
        placement.randomSatelliteButton.onClick.Invoke();
        Assert.AreEqual(initial, bodies.Satellites.Count);

        camera.BreakToFreeCam();
        yield return null;
        Assert.IsTrue(placement.randomSatelliteButton.isActiveAndEnabled);
        var state = UnityEngine.Random.state;
        try
        {
            UnityEngine.Random.InitState(103);
            placement.randomSatelliteButton.onClick.Invoke();
        }
        finally { UnityEngine.Random.state = state; }
        yield return null;

        Assert.AreEqual(initial + 1, bodies.Satellites.Count);
        Assert.AreSame(bodies.Satellites[initial], camera.CurrentBody);
        Assert.AreEqual(CameraMode.Track, camera.Mode);
    }

    [UnityTest]
    public IEnumerator TutorialRemembersActionsWhileMinimizedWithoutCountingThemTwice()
    {
        var guide = Object.FindFirstObjectByType<TutorialController>();
        var camera = Object.FindFirstObjectByType<CameraController>();
        var dropdown = Object.FindFirstObjectByType<UIRoot>().References.navigation.trackedSatellites;
        var bodies = Object.FindFirstObjectByType<BodyService>();
        guide.OpenTutorial();
        guide.OnNextClicked();
        guide.OnNextClicked();
        yield return null;
        var practice = Object.FindObjectsByType<TMPro.TMP_Text>(FindObjectsSortMode.None)
            .Single(text => text.text.Contains("Change satellite") && text.text.Contains("Use Earth Cam"));
        StringAssert.Contains("0/2", practice.text);
        guide.MinimizeTutorial();

        var other = bodies.Satellites.First(body => body != camera.CurrentBody);
        int index = dropdown.options.FindIndex(option => option.text == other.name);
        Assert.GreaterOrEqual(index, 0);
        dropdown.value = index;
        Assert.AreSame(other, camera.CurrentBody);
        dropdown.onValueChanged.Invoke(index);
        guide.OpenTutorial();
        StringAssert.Contains("1/2", practice.text);

        camera.SwitchToEarthCam();
        yield return null;
        StringAssert.Contains("COMPLETE", practice.text);
        StringAssert.Contains("2/2", practice.text);
    }

    [UnityTest]
    public IEnumerator SatellitePickerFollowsRegistrationAndConfirmedRemoval()
    {
        var nav = Object.FindFirstObjectByType<UIRoot>().References.navigation;
        var picker = Object.FindFirstObjectByType<BodyDropdownManager>();
        var clock = Object.FindFirstObjectByType<TimeController>();
        var bodies = Object.FindFirstObjectByType<BodyService>();
        var spawner = Object.FindFirstObjectByType<SatelliteSpawner>();
        var camera = Object.FindFirstObjectByType<CameraController>();
        var dropdown = nav.trackedSatellites;
        const string name = "Picker test";
        int originalCount = bodies.SatelliteCount;
        var ship = spawner.SpawnSatellite(name, new Vector3(1400f, 0, 0), 500, Vector3.forward * 0.53f, true);
        yield return null;
        Assert.AreSame(ship, camera.CurrentBody);
        Assert.AreEqual(1, dropdown.options.Count(option => option.text == name));
        Assert.AreEqual(name, dropdown.captionText.text);

        nav.removeSatellite.onClick.Invoke();
        Assert.IsTrue(nav.removalDialog.panel.activeInHierarchy);
        Assert.IsTrue(clock.IsPlanningHeld);
        camera.TrackBody(bodies.Satellites.First(other => other != ship));
        Assert.IsFalse(nav.removalDialog.panel.activeSelf);
        Assert.IsFalse(clock.IsPlanningHeld, "Retargeting must release the removal hold.");
        Assert.IsTrue(bodies.IsRegistered(ship));

        camera.TrackBody(ship);
        nav.removeSatellite.onClick.Invoke();
        nav.removalDialog.yesButton.onClick.Invoke();
        Assert.IsFalse(clock.IsPlanningHeld);
        yield return null;
        Assert.AreEqual(originalCount, bodies.SatelliteCount);
        Assert.IsFalse(dropdown.options.Any(option => option.text == name));
        Assert.AreEqual(camera.CurrentBody.name, dropdown.captionText.text);

        picker.enabled = false;
        var otherShip = spawner.SpawnSatellite(name, new Vector3(1500f, 0, 0), 500, Vector3.forward * 0.52f, true);
        picker.enabled = true;
        Assert.AreEqual(otherShip.name, dropdown.captionText.text);
        Assert.AreEqual(1, dropdown.options.Count(option => option.text == name));
    }

    [UnityTest]
    public IEnumerator FailedActivationRestoresOnlyPreviouslyActiveRootsAndTheClock()
    {
        var origin = SceneManager.GetActiveScene();
        var craft = Object.FindFirstObjectByType<BodyService>().Satellites[0];
        var runtime = Object.FindFirstObjectByType<BodyRuntimeCoordinator>();
        Object.FindFirstObjectByType<TimeController>().BeginPlanningHold();
        double epoch = runtime.SimulationTimeSeconds;
        float originalStep = Time.fixedDeltaTime;
        var inactive = new GameObject("Inactive before handoff");
        inactive.SetActive(false);

        var expected = new InvalidOperationException("Simulated failure at mission activation");
        Exception failure = null;
        var transfer = new SceneHandoff(origin, next =>
        {
            Assert.IsTrue(next.IsMission);
            Time.fixedDeltaTime = .087f;
            throw expected;
        }, error => failure = error);
        transfer.Load(MissionRules.Training);
        yield return Until(() => failure != null, "Failed activation did not restore the original scene.");

        Assert.AreSame(expected, failure);
        Assert.AreEqual(origin, SceneManager.GetActiveScene());
        Assert.IsFalse(SceneHandoff.Suspended(origin));
        Assert.IsFalse(inactive.activeSelf);
        Assert.IsTrue(craft.isActiveAndEnabled);
        Assert.AreEqual(originalStep, Time.fixedDeltaTime, 1e-7f);
        Assert.AreEqual(0, Time.timeScale);
        Assert.AreEqual(epoch, runtime.SimulationTimeSeconds);
    }

    [UnityTest]
    public IEnumerator MissionRetryReturnsToTheSameSandbox()
    {
        var origin = SceneManager.GetActiveScene();
        var bodies = Object.FindFirstObjectByType<BodyService>();
        int count = bodies.SatelliteCount;
        var craft = bodies.Satellites[0];
        var console = Object.FindFirstObjectByType<UIRoot>().References.Missions;
        console.Browse();
        Assert.IsTrue(console.Browsing);
        var session = MissionSession.Start(console, new MissionDefinition(MissionDefinition.Difficulty.Easy));
        yield return Until(() => SceneManager.GetActiveScene() != origin && !craft.isActiveAndEnabled,
            "Mission did not start.");
        var first = SceneManager.GetActiveScene();
        Assert.IsTrue(SceneHandoff.Suspended(origin));

        session.Leave(new MissionDefinition(MissionDefinition.Difficulty.Normal));
        yield return Until(() => SceneManager.GetActiveScene() != origin && SceneManager.GetActiveScene() != first,
            "Retry did not activate a second mission.");
        Assert.IsFalse(first.isLoaded);
        Assert.IsTrue(SceneHandoff.Suspended(origin));
        session.Leave(null, returnToSandbox: true);
        yield return Until(() => !SceneHandoff.Suspended(origin) && craft && craft.isActiveAndEnabled,
            "Mission did not return to the original sandbox.");
        Assert.AreEqual(origin, SceneManager.GetActiveScene());
        Assert.IsFalse(console.Browsing);
        Assert.AreEqual(count, bodies.SatelliteCount);
        Assert.IsFalse(Object.FindFirstObjectByType<TimeController>().IsPlanningHeld);
    }

    [UnityTest]
    public IEnumerator ReplacingSandboxRestoresFleetAndDisplaySettingsWithoutMarkingTheSaveDirty()
    {
        SimContext flight = null;
        IEnumerator Open(ScenarioData save)
        {
            var origin = SceneManager.GetActiveScene();
            Exception failure = null;
            var transfer = new SceneHandoff(origin, next =>
            {
                next.UIRoot.Scenarios.Restore(save, null, false);
                flight = next;
            }, error => failure = error);
            transfer.Load(fromSave: save != null);
            yield return Until(() => failure != null || !origin.isLoaded, "Sandbox replacement did not finish.");
            Assert.IsNull(failure, failure?.ToString());
        }

        yield return Open(null);
        flight.TimeController.BeginPlanningHold();
        var ids = flight.BodyService.Satellites.Select(b => b.ScenarioId).ToArray();
        Assert.IsNotEmpty(ids);
        var panel = flight.UIRoot.References.trajectory.toggleOptionsPanel;
        const LineVisibilityController.LineType originLine = LineVisibilityController.LineType.Origin;
        var toggle = panel.GetComponentsInChildren<ToggleButton>(true).Single(t => t.lineType == originLine);
        bool visible = flight.UIRoot.CaptureWorkspace().origin;
        int revision = flight.Changes.Revision;
        toggle.ToggleState();
        Assert.AreEqual(!visible, flight.UIRoot.CaptureWorkspace().origin);
        Assert.AreEqual(revision + 1, flight.Changes.Revision);
        Assert.IsTrue(flight.Changes.Unsaved);

        var saved = ScenarioSnapshot.Capture(flight, "Scene handoff", null);
        var previous = flight;
        yield return Open(saved);
        Assert.AreNotSame(previous, flight);
        Assert.IsFalse(flight.IsMission);
        CollectionAssert.AreEquivalent(ids, flight.BodyService.Satellites.Select(b => b.ScenarioId));
        Assert.IsTrue(flight.TimeController.Paused);
        Assert.IsFalse(flight.Changes.Unsaved);
        Assert.AreEqual(!visible, flight.UIRoot.CaptureWorkspace().origin);
    }
}
