using System.Collections;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UI;

/// <summary>
/// Edit-mode tests for the new UIRoot-based UI wiring.
/// These replace the old UIManager-centric tests.
/// </summary>
public class UIRoot_EditModeTests
{
    private SimTestRig rig;

    [Test]
    public void Pass_caption_avoids_the_live_target_at_a_short_encounter()
    {
        var point = new Vector2(288, 54);
        var space = Rect.MinMaxRect(-960, -452, 960, 450);
        var size = new Vector2(180, 24);
        var blocked = new[]
        {
            new Rect(260, 75, 24, 24),   // Current target dot
            new Rect(294, 59, 196, 56),  // Current spacecraft name
            new Rect(276, 42, 24, 24)    // Predicted target dot
        };
        Assert.True(RendezvousPanelUIController.TryPlaceCaption(point, size, false, space, blocked, out var offset));
        var label = new Rect(point + offset - size * .5f, size);
        Assert.IsFalse(blocked.Any(x => x.Overlaps(label)));
        Assert.Less(offset.y, 0);
    }

    [Test]
    public void Rendezvous_captions_stay_on_screen_or_leave_the_dot_unlabeled()
    {
        var area = Rect.MinMaxRect(-960, -452, 960, 450);
        var point = new Vector2(906, 200);
        var size = new Vector2(196, 56);
        Assert.True(RendezvousPanelUIController.TryPlaceCaption(point, size, true, area,
            System.Array.Empty<Rect>(), out var offset));
        Assert.Less(offset.x, 0);
        Assert.IsFalse(RendezvousPanelUIController.TryPlaceCaption(point, size, true, area,
            new[] { area }, out _));
    }

    [Test]
    public void Flight_canvas_keeps_its_controls_wired_and_the_burn_controls_separate()
    {
        // Preview scenes are isolated from the user's open (possibly unsaved) scene.
        var scene = UnityEditor.SceneManagement.EditorSceneManager.OpenPreviewScene("Assets/Scenes/OrbitSimulation.unity");
        try
        {
            T FindSingle<T>() where T : Component => scene.GetRootGameObjects()
                .SelectMany(root => root.GetComponentsInChildren<T>(true)).Single();
            var ui = FindSingle<UIReferences>();
            var missions = ui.Missions;
            var canvas = missions.GetComponentInParent<Canvas>(true);
            Assert.IsNotNull(canvas);
            Assert.IsFalse(missions.tracker.activeSelf || missions.modal.activeSelf);
            using var serializedRoot = new UnityEditor.SerializedObject(FindSingle<UIRoot>());
            var instruments = serializedRoot.FindProperty("flightHud").objectReferenceValue as CanvasGroup;
            Assert.IsTrue(instruments && instruments.interactable && instruments.blocksRaycasts);
            Assert.AreEqual(1f, instruments.alpha);
            Assert.IsFalse(missions.modal.transform.IsChildOf(instruments.transform));
            // Header and footer stay open to the star field at every aspect ratio.
            foreach (Transform child in instruments.transform)
                if (child.TryGetComponent<Image>(out var plateImage) && plateImage.color.a > 0)
                    Assert.Less(plateImage.rectTransform.anchorMax.x - plateImage.rectTransform.anchorMin.x, 1, child.name);
            foreach (var glyph in canvas.GetComponentsInChildren<FlightGlyph>(true))
                Assert.IsFalse(glyph.raycastTarget, glyph.name);
            Assert.IsNotNull(ui.timeControls.pauseButton.GetComponentInChildren<FlightGlyph>(true));
            using var tracked = new UnityEditor.SerializedObject(FindSingle<TrackedTargetIndicator>());
            var marker = tracked.FindProperty("_iconRect").objectReferenceValue as RectTransform;
            Assert.IsTrue(marker && !marker.GetComponent<Graphic>().raycastTarget);
            foreach (var control in new[] { missions.missions, ui.timeControls.pauseButton,
                ui.navigation.trackCamButton, ui.flight.burnControlButton, ui.tutorial.instructionsButton })
                Assert.IsTrue(control.transform.IsChildOf(instruments.transform), control.name);

            // These lists open near the lower edge. Their last row must stay visible on resize.
            var rv = ui.rendezvous;
            foreach (var dropdown in new[] { rv.rendezvousTargetDropdown,
                rv.rendezvousWaypointDirectionDropdown, rv.rendezvousArrivalModeDropdown,
                rv.rendezvousBurnCountDropdown, rv.rendezvousTimingPreferenceDropdown, rv.rendezvousPlanChoiceDropdown })
            {
                var template = dropdown.template;
                Assert.AreEqual(1, template.anchorMin.y, dropdown.name);
                Assert.AreEqual(1, template.anchorMax.y, dropdown.name);
                Assert.AreEqual(0, template.pivot.y, dropdown.name);
                Assert.GreaterOrEqual(template.anchoredPosition.y, 0, dropdown.name);
            }

            Assert.IsEmpty(canvas.GetComponentsInChildren<Text>(true), "Use the flight font on every UI label.");
            foreach (var label in canvas.GetComponentsInChildren<TMPro.TextMeshProUGUI>(true))
            {
                Assert.AreSame(missions.title.font, label.font, label.name);
                if (label.raycastTarget)
                    Assert.IsNotNull(label.GetComponent<TelemetryTooltip>(), "Unexpected text hit target at " + label.name);
            }

            foreach (var control in canvas.GetComponentsInChildren<Selectable>(true))
            {
                Assert.IsTrue(control.targetGraphic && control.targetGraphic.raycastTarget,
                    "No click target for " + control.name);
            }

            var nodes = FindSingle<ManeuverNodeUIController>();
            var panel = ui.flight.maneuverNodePanel.transform;
            using var fields = new UnityEditor.SerializedObject(nodes);
            foreach (var key in new[] { "maneuverPanel", "draftSettings", "scheduledBurns", "burnPrompt",
                "durationPrecision", "thrustPrecision", "timePrecision", "burnTimeline", "timeLabel",
                "setupNodeButton", "placeNodeButton", "removeNodeButton", "burnDropdown" })
            {
                var element = fields.FindProperty(key).objectReferenceValue as Component;
                Assert.IsTrue(element && element.transform.IsChildOf(panel), key);
            }
            var message = fields.FindProperty("maneuverFeedbackText").objectReferenceValue as TMPro.TMP_Text;
            var notice = fields.FindProperty("feedbackPanel").objectReferenceValue as GameObject;
            Assert.IsTrue(notice && !notice.activeSelf && message.transform.IsChildOf(notice.transform));
            Assert.AreEqual(Vector4.zero, message.margin);
            Assert.IsTrue(ui.placement.feedbackPanel && !ui.placement.feedbackPanel.gameObject.activeSelf);
            Assert.IsTrue(ui.placement.feedbackText.transform.IsChildOf(ui.placement.feedbackPanel));
            Assert.AreEqual(Vector4.zero, ui.placement.feedbackText.margin);
            Assert.AreEqual(Vector4.zero, ui.rendezvous.rendezvousTargetMarkerText.margin);
            using var preview = new UnityEditor.SerializedObject(FindSingle<OrbitPreviewUI>());
            var plate = preview.FindProperty("panel").objectReferenceValue as RectTransform;
            Assert.IsTrue(plate && !plate.gameObject.activeSelf && plate.IsChildOf(panel));

            var controls = panel.GetComponentsInChildren<Selectable>(true)
                .Where(c => c is Button || c is Slider || c is TMPro.TMP_InputField || c is TMPro.TMP_Dropdown)
                .ToArray();
            // With no display attached, a preview canvas keeps Unity's serialized zero scale.
            canvas.transform.localScale = Vector3.one;
            var corners = new Vector3[4];
            Rect Bounds(Component control)
            {
                ((RectTransform)control.transform).GetWorldCorners(corners);
                var low = panel.InverseTransformPoint(corners[0]);
                var high = panel.InverseTransformPoint(corners[2]);
                return Rect.MinMaxRect(low.x, low.y, high.x, high.y);
            }
            var header = new Component[] { ui.timeControls.pauseButton, ui.timeControls.timeSlider,
                ui.tutorial.instructionsButton, missions.missions, serializedRoot.FindProperty("mapButton").objectReferenceValue as Button,
                serializedRoot.FindProperty("dataMode").objectReferenceValue as Button,
                serializedRoot.FindProperty("fitOrbit").objectReferenceValue as Button };
            for (int i = 0; i < header.Length; i++)
            {
                var box = Bounds(header[i]);
                Assert.IsFalse(box.Overlaps(Bounds(missions.tracker.transform)), header[i].name);
                for (int j = 0; j < i; j++)
                    Assert.IsFalse(box.Overlaps(Bounds(header[j])), $"{header[i].name} overlaps {header[j].name}");
            }
            for (int i = 0; i < controls.Length; i++)
            {
                var a = Bounds(controls[i]);
                Assert.Greater(a.width, 0, controls[i].name);
                Assert.Greater(a.height, 0, controls[i].name);
                for (int j = 0; j < i; j++)
                    Assert.IsFalse(a.Overlaps(Bounds(controls[j])), $"{controls[i].name} overlaps {controls[j].name}");
            }
        }
        finally
        {
            UnityEditor.SceneManagement.EditorSceneManager.ClosePreviewScene(scene);
        }
    }

    [Test]
    public void Hiding_the_HUD_blocks_input_and_back_restores_the_same_flight()
    {
        rig = SimTestBootstrap.CreateWithUI();
        var ui = rig.UI;
        var canvas = ui.GetComponentInParent<Canvas>();
        var mode = rig.Controller.Mode;
        var speed = Time.timeScale;
        ui.ToggleHud();
        var group = canvas.GetComponent<CanvasGroup>();
        Assert.IsTrue(ui.HudHidden);
        Assert.IsTrue(ui.HideCurrentOrbit);
        Assert.AreEqual(0f, group.alpha);
        Assert.IsFalse(group.blocksRaycasts);
        Assert.IsFalse(group.interactable);
        Assert.AreEqual(mode, rig.Controller.Mode);
        Assert.AreEqual(speed, Time.timeScale);

        Assert.IsTrue(ui.DismissTool());
        Assert.IsFalse(ui.HudHidden);
        Assert.IsFalse(ui.HideCurrentOrbit);
        Assert.AreEqual(1f, group.alpha);
        Assert.IsTrue(group.blocksRaycasts);
        Assert.IsTrue(group.interactable);
        ui.ToggleHud();
        ui.ToggleHud();
        Assert.AreEqual(1, canvas.GetComponents<CanvasGroup>().Length);
        Assert.IsFalse(ui.HudHidden);
    }

    [TearDown]
    public void TearDown()
    {
        if (clock)
        {
            Time.timeScale = originalScale;
            Time.fixedDeltaTime = originalFixedStep;
            Application.targetFrameRate = originalFrameRate;
        }
        rig?.Dispose();
        rig = null;
    }

    [Test]
    public void Flight_disposes_after_rendezvous_dropdown_is_destroyed()
    {
        rig = SimTestBootstrap.CreateWithUI();
        rig.Controller.TrackBody(rig.Satellites[0]);
        rig.UIRefs.rendezvous.rendezvousPanelButton.onClick.Invoke();
        Object.DestroyImmediate(rig.UIRefs.rendezvous.rendezvousTargetDropdown.gameObject);
        Assert.DoesNotThrow(rig.UI.FlightUI.Dispose);
    }

    [UnityTest]
    public IEnumerator Initialize_builds_all_UI_facades()
    {
        rig = SimTestBootstrap.CreateWithUI(satelliteCount: 2, withTMP: true);
        yield return null;

        Assert.NotNull(rig.UI);
        Assert.NotNull(rig.UIRefs);

        Assert.NotNull(rig.UI.TimeUI);
        Assert.NotNull(rig.UI.TrajectoryUI);
        Assert.NotNull(rig.UI.VectorUI);
        Assert.NotNull(rig.UI.TutorialUI);
        Assert.NotNull(rig.UI.PlacementUI);
        Assert.NotNull(rig.UI.FlightUI);
        Assert.NotNull(rig.UI.CameraModeUI);
    }

    [Test]
    public void Tutorial_toggle_opens_and_minimizes_when_the_scene_has_no_guide_controller()
    {
        var panel = new GameObject("Tutorial test");
        try
        {
            panel.SetActive(false);
            var guide = new TutorialUIController(new UIReferences.Tutorial { tutorialPanel = panel }, null);
            guide.Initialize();
            guide.ToggleTutorial();
            Assert.IsTrue(panel.activeSelf);
            guide.MinimizeTutorial();
            Assert.IsFalse(panel.activeSelf);
        }
        finally { Object.DestroyImmediate(panel); }
    }

    [UnityTest]
    public IEnumerator FreeCam_and_TrackCam_buttons_drive_camera_mode()
    {
        rig = SimTestBootstrap.CreateWithUI(satelliteCount: 2, withTMP: true);
        yield return null;

        var freeCamButton = rig.UIRefs.navigation.freeCamButton;
        var trackCamButton = rig.UIRefs.navigation.trackCamButton;

        Assert.NotNull(freeCamButton, "UIReferences.freeCamButton was not created.");
        Assert.NotNull(trackCamButton, "UIReferences.trackCamButton was not created.");

        trackCamButton.onClick.Invoke();
        yield return null;

        freeCamButton.onClick.Invoke();
        yield return null;

        Assert.AreEqual(CameraMode.Free, rig.Controller.Mode);

        trackCamButton.onClick.Invoke();
        yield return null;

        Assert.AreNotEqual(CameraMode.Free, rig.Controller.Mode);
    }

    [Test]
    public void Placement_dropdown_immediately_switches_forms_and_preserves_unfinished_input()
    {
        rig = SimTestBootstrap.CreateWithUI(satelliteCount: 2, withTMP: true);
        var placement = rig.UIRefs.placement;
        var dropdown = placement.placementModeDropdown;
        dropdown.ClearOptions();
        dropdown.AddOptions(new System.Collections.Generic.List<string> { "Cartesian", "TLE / GP", "Kepler", "Constellation" });
        rig.UIRefs.navigation.freeCamButton.onClick.Invoke();
        placement.nameInputField.text = "Test satellite";
        var forms = new[] { placement.objectPlacementPanel, placement.placeTLEPanel,
            placement.placeKeplerPanel, placement.placeConstellationPanel };

        foreach (int selected in new[] { 0, 3, 1, 2, 0 })
        {
            dropdown.value = selected;
            for (int i = 0; i < forms.Length; i++)
                Assert.AreEqual(i == selected, forms[i].activeSelf, forms[i].name);
        }
        Assert.AreEqual("Test satellite", placement.nameInputField.text);
    }

    [Test]
    public void SetPlacementButtonsLocked_updates_dropdown_and_random_button()
    {
        rig = SimTestBootstrap.CreateWithUI(satelliteCount: 2, withTMP: true);

        var placementModeDropdown = rig.UIRefs.placement.placementModeDropdown;
        var randomSatelliteButton = rig.UIRefs.placement.randomSatelliteButton;

        Assert.NotNull(placementModeDropdown, "UIReferences.placementModeDropdown was not created.");
        Assert.NotNull(randomSatelliteButton, "UIReferences.randomSatelliteButton was not created.");

        rig.UI.SetPlacementButtonsLocked(true);

        Assert.IsFalse(placementModeDropdown.interactable);
        Assert.IsFalse(randomSatelliteButton.interactable);

        rig.UI.SetPlacementButtonsLocked(false);

        Assert.IsTrue(placementModeDropdown.interactable);
        Assert.IsTrue(randomSatelliteButton.interactable);
    }

    [Test]
    public void SetTrackCamButtonInteractable_updates_button_interactable_state()
    {
        rig = SimTestBootstrap.CreateWithUI(satelliteCount: 2, withTMP: true);

        var trackCamButton = rig.UIRefs.navigation.trackCamButton;
        Assert.NotNull(trackCamButton, "UIReferences.trackCamButton was not created.");

        rig.UI.SetTrackCamButtonInteractable(false);
        Assert.IsFalse(trackCamButton.interactable);

        rig.UI.SetTrackCamButtonInteractable(true);
        Assert.IsTrue(trackCamButton.interactable);
    }

    [UnityTest]
    public IEnumerator EnterTrackingMode_returns_from_free_cam()
    {
        rig = SimTestBootstrap.CreateWithUI(satelliteCount: 2, withTMP: true);
        yield return null;

        rig.Controller.BreakToFreeCam();
        yield return null;

        Assert.AreEqual(CameraMode.Free, rig.Controller.Mode);

        rig.UI.EnterTrackingMode();
        yield return null;

        Assert.AreNotEqual(CameraMode.Free, rig.Controller.Mode);
    }

    [UnityTest]
    public IEnumerator Entering_free_cam_disables_free_button_and_enables_track_button()
    {
        rig = SimTestBootstrap.CreateWithUI(satelliteCount: 2, withTMP: true);
        yield return null;

        rig.Controller.BreakToFreeCam();
        rig.UI.RefreshAllUi();
        yield return null;

        var freeCamButton = rig.UIRefs.navigation.freeCamButton;
        var trackCamButton = rig.UIRefs.navigation.trackCamButton;

        Assert.NotNull(freeCamButton);
        Assert.NotNull(trackCamButton);
        Assert.IsFalse(freeCamButton.interactable);
        Assert.IsTrue(trackCamButton.interactable);
    }

    [UnityTest]
    public IEnumerator Free_cam_keeps_time_controls_visible()
    {
        rig = SimTestBootstrap.CreateWithUI(satelliteCount: 2, withTMP: true);
        yield return null;

        rig.Controller.BreakToFreeCam();
        yield return null;

        var timeControlsPanel = rig.UIRefs.timeControls.timeControlsPanel;
        Assert.NotNull(timeControlsPanel);
        Assert.IsTrue(timeControlsPanel.activeSelf);
    }

    [UnityTest]
    public IEnumerator RefreshAllUi_shows_pending_manual_velocity_state_without_remove_confirmation()
    {
        rig = SimTestBootstrap.CreateWithUI(satelliteCount: 2, withTMP: true);
        yield return null;

        rig.Controller.BreakToFreeCam();
        yield return null;

        var placementController = new GameObject("PendingVelocityPlacementController").AddComponent<PendingVelocityPlacementController>();
        placementController.transform.SetParent(rig.Root.transform, false);
        rig.Ctx.PendingVelocityPlacementController = placementController;

        var pendingPlaceholder = new GameObject("PendingPlaceholder");
        pendingPlaceholder.transform.SetParent(rig.Root.transform, false);
        var inputs = rig.UIRefs.placement;
        inputs.nameInputField.SetTextWithoutNotify("Surveyor");
        inputs.massInputField.SetTextWithoutNotify("500");
        inputs.positionInputField.SetTextWithoutNotify("700,0,0");
        placementController.ConfigurePendingPlacement(pendingPlaceholder, 1000f, Vector3.one * 20f);

        rig.UI.RefreshAllUi();

        var earthButton = rig.UIRefs.navigation.earthView;
        var apogeePerigeePanel = rig.UIRefs.trajectory.apogeePerigeePanel;
        var toggleOptionsPanel = rig.UIRefs.trajectory.toggleOptionsPanel;
        var objectPlacementPanel = rig.UIRefs.placement.objectPlacementPanel;
        var placementSelectPanel = rig.UIRefs.placement.placementSelectPanel;
        var freeCamButton = rig.UIRefs.navigation.freeCamButton;
        var trackCamButton = rig.UIRefs.navigation.trackCamButton;
        var removeSatelliteButton = rig.UIRefs.navigation.removeSatellite;
        var confirmRemoveSatPanel = rig.UIRefs.navigation.confirmRemoveSatPanel;

        Assert.NotNull(earthButton);
        Assert.NotNull(apogeePerigeePanel);
        Assert.NotNull(toggleOptionsPanel);
        Assert.NotNull(objectPlacementPanel);
        Assert.NotNull(placementSelectPanel);
        Assert.NotNull(freeCamButton);
        Assert.NotNull(trackCamButton);
        Assert.NotNull(removeSatelliteButton);
        Assert.NotNull(confirmRemoveSatPanel);

        confirmRemoveSatPanel.SetActive(true);
        rig.UI.RefreshAllUi();

        Assert.IsTrue(earthButton.gameObject.activeSelf);
        Assert.IsFalse(apogeePerigeePanel.activeSelf);
        Assert.IsFalse(toggleOptionsPanel.activeSelf);
        Assert.IsFalse(objectPlacementPanel.activeSelf);
        Assert.IsFalse(placementSelectPanel.activeSelf);
        Assert.IsFalse(freeCamButton.gameObject.activeSelf);
        Assert.IsFalse(trackCamButton.gameObject.activeSelf);
        Assert.IsFalse(freeCamButton.interactable);
        Assert.IsFalse(trackCamButton.interactable);
        Assert.IsFalse(removeSatelliteButton.gameObject.activeSelf);
        Assert.IsFalse(confirmRemoveSatPanel.activeSelf);

        placementController.ResetVelocityManager();
        placementController.planet = null;
        rig.UI.RefreshAllUi();

        Assert.IsFalse(earthButton.gameObject.activeSelf);
        Assert.IsFalse(apogeePerigeePanel.activeSelf);
        Assert.IsFalse(toggleOptionsPanel.activeSelf);
        Assert.IsTrue(objectPlacementPanel.activeSelf);
        Assert.IsTrue(placementSelectPanel.activeSelf);
        Assert.IsTrue(freeCamButton.gameObject.activeSelf);
        Assert.IsTrue(trackCamButton.gameObject.activeSelf);
        Assert.AreEqual("Surveyor", inputs.nameInputField.text);
        Assert.AreEqual("500", inputs.massInputField.text);
        Assert.AreEqual("700,0,0", inputs.positionInputField.text);
    }

    private float originalScale, originalFixedStep;
    private int originalFrameRate;
    private TimeController clock;

    private void PauseFlight()
    {
        originalScale = Time.timeScale;
        originalFixedStep = Time.fixedDeltaTime;
        originalFrameRate = Application.targetFrameRate;
        clock = rig.Ctx.TimeController = rig.Root.AddComponent<TimeController>();
        clock.Initialize(rig.Ctx);
        clock.TogglePause();
        Assert.IsTrue(clock.Paused);
        Assert.AreEqual(0, clock.ActiveTimeScale);
    }

    [Test]
    public void Paused_flight_can_plan_a_maneuver_without_starting_the_clock()
    {
        rig = SimTestBootstrap.CreateWithUI(satelliteCount: 2, withTMP: true);

        rig.Controller.TrackBody(rig.Satellites[0]);
        PauseFlight();
        rig.UIRefs.flight.burnControlButton.onClick.Invoke();
        Assert.IsTrue(clock.Paused);
        Assert.IsFalse(rig.UIRefs.flight.thrustButtons.activeSelf);
        Assert.IsTrue(rig.UIRefs.flight.maneuverNodePanel.activeSelf);
        Assert.IsTrue(rig.UIRefs.flight.burnControlsPanel.activeSelf);
        Assert.IsFalse(rig.UIRefs.flight.attitudeControlPanel.activeSelf);
        Assert.IsFalse(rig.UIRefs.trajectory.toggleOptionsPanel.activeSelf);
        Assert.IsTrue(rig.UIRefs.navigation.dropdown.activeSelf);
        Assert.IsTrue(rig.UIRefs.navigation.trackedSatellites.gameObject.activeSelf);

        Assert.IsFalse(rig.UIRefs.placement.objectPlacementPanel.activeSelf);
        Assert.IsFalse(rig.UIRefs.placement.placeTLEPanel.activeSelf);
        Assert.IsFalse(rig.UIRefs.placement.placeKeplerPanel.activeSelf);
        Assert.IsFalse(rig.UIRefs.placement.placementSelectPanel.activeSelf);
        Assert.IsFalse(rig.UIRefs.placement.randomPlacementPanel.activeSelf);

        Assert.IsTrue(rig.UIRefs.navigation.cameraControls.activeSelf);
        Assert.IsFalse(rig.UIRefs.navigation.confirmRemoveSatPanel.activeSelf);
    }

    [Test]
    public void Rendezvous_draft_keeps_flight_tabs_and_Earth_view_across_pause()
    {
        rig = SimTestBootstrap.CreateWithUI();
        var ui = rig.UIRefs;
        rig.Controller.TrackBody(rig.Satellites[0]);
        ui.engine.enginePanelButton.onClick.Invoke();
        Assert.IsTrue(ui.engine.enginePanel.activeSelf);
        ui.rendezvous.rendezvousPanelButton.onClick.Invoke();
        Assert.IsTrue(ui.rendezvous.rendezvousPanel.activeSelf);
        Assert.IsTrue(ui.navigation.dropdown.activeSelf && ui.navigation.earthView.gameObject.activeSelf);
        Assert.IsFalse(ui.navigation.trackedSatellites.gameObject.activeSelf);
        // Drafts allow switching tabs. Only the active rendezvous panel should be expanded.
        Assert.IsTrue(ui.navigation.cameraControls.activeSelf);
        Assert.IsTrue(ui.navigation.freeCamButton.interactable);
        Assert.IsFalse(ui.navigation.trackCamButton.interactable);
        Assert.IsFalse(rig.UIRefs.engine.enginePanel.activeSelf);
        Assert.IsTrue(ui.flight.burnControlsPanel.activeSelf);
        Assert.IsFalse(ui.flight.thrustButtons.activeSelf);
        Assert.IsFalse(ui.flight.maneuverNodePanel.activeSelf);

        PauseFlight();
        rig.UI.RefreshAllUi();
        Assert.IsTrue(rig.UIRefs.rendezvous.rendezvousPanel.activeSelf);
        Assert.IsTrue(rig.UIRefs.navigation.dropdown.activeSelf);
        Assert.IsTrue(ui.navigation.earthView.gameObject.activeSelf);
        Assert.IsTrue(ui.navigation.cameraControls.activeSelf);
        Assert.IsTrue(ui.flight.burnControlsPanel.activeSelf);
        clock.TogglePause();
        Assert.IsTrue(ui.rendezvous.rendezvousPanel.activeSelf);
        Assert.IsTrue(ui.flight.burnControlsPanel.activeSelf);
        Assert.IsFalse(ui.flight.thrustButtons.activeSelf);
        Assert.IsFalse(ui.flight.maneuverNodePanel.activeSelf);
        ui.rendezvous.rendezvousPanelButton.onClick.Invoke();
        Assert.IsTrue(ui.navigation.cameraControls.activeSelf && ui.flight.burnControlsPanel.activeSelf);
        Assert.IsTrue(ui.navigation.trackedSatellites.gameObject.activeSelf);
        Assert.IsTrue(ui.engine.enginePanelButton.gameObject.activeSelf);
    }

    [Test]
    public void Paused_tracking_keeps_camera_and_overlays_available()
    {
        rig = SimTestBootstrap.CreateWithUI();
        rig.Controller.TrackBody(rig.Satellites[0]);
        PauseFlight();
        var ui = rig.UIRefs;
        Assert.IsTrue(ui.navigation.earthView.gameObject.activeInHierarchy);
        Assert.IsTrue(ui.navigation.removeSatellite.gameObject.activeSelf);
        var overlays = (Button)typeof(UIRoot).GetField("displayButton",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).GetValue(rig.UI);
        Assert.IsTrue(overlays.gameObject.activeInHierarchy);
        if (!ui.trajectory.toggleOptionsPanel.activeSelf) overlays.onClick.Invoke();
        Assert.IsTrue(ui.trajectory.toggleOptionsPanel.activeInHierarchy);
        Assert.IsTrue(ui.trajectory.vectorToggleButton.gameObject.activeInHierarchy);
        rig.Controller.SwitchToEarthCam();
        Assert.IsTrue(rig.Controller.IsEarthView);
        Assert.IsTrue(ui.navigation.earthView.gameObject.activeInHierarchy);
        rig.Controller.SwitchToEarthCam();
        Assert.AreSame(rig.Satellites[0], rig.Controller.CurrentBody);
    }

    [Test]
    public void Paused_refresh_preserves_unfinished_placement()
    {
        rig = SimTestBootstrap.CreateWithUI();
        rig.Controller.BreakToFreeCam();
        var ui = rig.UIRefs;
        ui.placement.nameInputField.SetTextWithoutNotify("Test satellite");
        PauseFlight();
        rig.UI.RefreshAllUi();
        Assert.IsTrue(rig.UIRefs.placement.objectPlacementPanel.activeSelf);
        Assert.IsTrue(rig.UIRefs.placement.placementSelectPanel.activeSelf);
        clock.TogglePause();
        Assert.IsTrue(ui.placement.objectPlacementPanel.activeSelf);
        Assert.AreEqual("Test satellite", ui.placement.nameInputField.text);
    }

    [Test]
    public void Burn_mode_stays_selected_through_rendezvous_and_camera_switches()
    {
        rig = SimTestBootstrap.CreateWithUI();
        var ui = rig.UIRefs;
        rig.Controller.TrackBody(rig.Satellites[0]);
        ui.flight.burnControlButton.onClick.Invoke();
        Assert.IsTrue(ui.flight.maneuverNodePanel.activeSelf);
        ui.rendezvous.rendezvousPanelButton.onClick.Invoke();
        rig.Controller.SwitchToEarthCam();
        rig.UI.RefreshAllUi();
        Assert.IsFalse(rig.UIRefs.flight.maneuverNodePanel.activeSelf);
        Assert.IsFalse(rig.UIRefs.flight.thrustButtons.activeSelf);
        Assert.IsTrue(ui.navigation.earthView.gameObject.activeSelf);
        ui.rendezvous.rendezvousPanelButton.onClick.Invoke();
        Assert.IsTrue(ui.flight.maneuverNodePanel.activeSelf);
        Assert.IsFalse(rig.UIRefs.flight.thrustButtons.activeSelf);
        rig.Controller.BreakToFreeCam();
        Assert.IsFalse(rig.UIRefs.flight.maneuverNodePanel.activeSelf);
        Assert.IsTrue(ui.placement.placementSelectPanel.activeSelf);
    }
}
