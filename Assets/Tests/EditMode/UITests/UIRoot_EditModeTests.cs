using System.Collections;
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

    [TearDown]
    public void TearDown()
    {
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
        Assert.NotNull(rig.UI.InstructionsUI);
        Assert.NotNull(rig.UI.VectorUI);
        Assert.NotNull(rig.UI.TutorialUI);
        Assert.NotNull(rig.UI.PlacementUI);
        Assert.NotNull(rig.UI.FlightUI);
        Assert.NotNull(rig.UI.CameraModeUI);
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
        Assert.IsTrue(objectPlacementPanel.activeSelf);
        Assert.IsFalse(placementSelectPanel.activeSelf);
        Assert.IsTrue(freeCamButton.gameObject.activeSelf);
        Assert.IsTrue(trackCamButton.gameObject.activeSelf);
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
    }

    [Test]
    public void SetGameplayUiVisibleForPause_false_hides_runtime_panels()
    {
        rig = SimTestBootstrap.CreateWithUI(satelliteCount: 2, withTMP: true);

        rig.UI.SetGameplayUiVisibleForPause(false);

        Assert.IsFalse(rig.UIRefs.flight.thrustButtons.activeSelf);
        Assert.IsFalse(rig.UIRefs.flight.maneuverNodePanel.activeSelf);
        Assert.IsFalse(rig.UIRefs.flight.burnControlsPanel.activeSelf);
        Assert.IsFalse(rig.UIRefs.flight.attitudeControlPanel.activeSelf);
        Assert.IsFalse(rig.UIRefs.trajectory.toggleOptionsPanel.activeSelf);
        // The Earth Cam button shares this parent with the hidden satellite picker.
        Assert.IsTrue(rig.UIRefs.navigation.dropdown.activeSelf);
        Assert.IsFalse(rig.UIRefs.navigation.trackedSatellites.gameObject.activeSelf);

        Assert.IsFalse(rig.UIRefs.placement.objectPlacementPanel.activeSelf);
        Assert.IsFalse(rig.UIRefs.placement.placeTLEPanel.activeSelf);
        Assert.IsFalse(rig.UIRefs.placement.placeKeplerPanel.activeSelf);
        Assert.IsFalse(rig.UIRefs.placement.placementSelectPanel.activeSelf);
        Assert.IsFalse(rig.UIRefs.placement.randomPlacementPanel.activeSelf);

        Assert.IsFalse(rig.UIRefs.navigation.cameraControls.activeSelf);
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

        rig.UI.SetGameplayUiVisibleForPause(false);
        rig.UI.RefreshAllUi();
        Assert.IsFalse(rig.UIRefs.rendezvous.rendezvousPanel.activeSelf);
        Assert.IsTrue(rig.UIRefs.navigation.dropdown.activeSelf);
        Assert.IsTrue(ui.navigation.earthView.gameObject.activeSelf);
        Assert.IsFalse(ui.navigation.cameraControls.activeSelf);
        Assert.IsFalse(ui.flight.burnControlsPanel.activeSelf);
        rig.UI.SetGameplayUiVisibleForPause(true);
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
        rig.UI.SetGameplayUiVisibleForPause(false);
        var ui = rig.UIRefs;
        Assert.IsTrue(ui.navigation.earthView.gameObject.activeInHierarchy);
        Assert.IsFalse(ui.navigation.removeSatellite.gameObject.activeSelf);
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
        rig.UI.SetGameplayUiVisibleForPause(false);
        rig.UI.RefreshAllUi();
        Assert.IsFalse(rig.UIRefs.placement.objectPlacementPanel.activeSelf);
        Assert.IsFalse(rig.UIRefs.placement.placementSelectPanel.activeSelf);
        rig.UI.SetGameplayUiVisibleForPause(true);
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
