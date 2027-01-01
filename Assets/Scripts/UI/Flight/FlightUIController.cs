using System;
using TMPro;

public class FlightUIController
{
    public enum ThrustUiMode
    {
        FreeThrust,
        ManeuverNodes
    }

    private readonly UIReferences.Flight refs;
    private readonly UnityEngine.UI.Button thrust;
    private readonly TMPro.TMP_Text thrustLabel;
    private readonly string thrustCaption;
    private readonly ICameraTracker tracker;
    private readonly ManeuverNodeManager maneuverNodeManager;
    private readonly EnginePanelUIController enginePanel;
    private readonly RendezvousPanelUIController rendezvousPanel;
    public RendezvousPanelUIController Rendezvous => rendezvousPanel;

    private ThrustUiMode thrustUiMode = ThrustUiMode.FreeThrust;

    internal FlightUIController(UIReferences refs, SimContext ctx, Action onRendezvousModeChanged)
    {
        this.refs = refs.flight;
        tracker = ctx?.CameraController;
        if (this.refs.thrustButtons)
        {
            thrust = this.refs.thrustButtons.GetComponentInChildren<UnityEngine.UI.Button>(true);
            if (thrust) thrustLabel = thrust.GetComponentInChildren<TMPro.TMP_Text>(true);
            if (thrustLabel) thrustCaption = thrustLabel.text;
        }
        maneuverNodeManager = ctx != null ? ctx.ManeuverNodeManager : null;
        enginePanel = new EnginePanelUIController(refs.engine, ctx?.CameraController, maneuverNodeManager);
        rendezvousPanel = new RendezvousPanelUIController(refs.rendezvous, ctx?.CameraController, ctx?.BodyService,
            ctx?.CameraMovement, ctx?.TrajectoryRenderer, ctx?.BodyRuntimeCoordinator,
            maneuverNodeManager, onRendezvousModeChanged);
    }

    public void Initialize()
    {
        enginePanel.Initialize();
        rendezvousPanel.Initialize();
    }

    public void Dispose()
    {
        enginePanel.Dispose();
        rendezvousPanel.Dispose();
    }
    public void Tick()
    {
        enginePanel.Tick();
        rendezvousPanel.Tick();
    }

    private UnityEngine.UI.Button attitudeButton;
    private bool expanded;
    internal int PanelState => enginePanel.IsOpen ? 3 : !expanded ? 0 : thrustUiMode==ThrustUiMode.FreeThrust ? 1 : 2;
    internal void RestorePanel(int value)
    {
        expanded = value==1 || value==2;
        thrustUiMode = value==2 ? ThrustUiMode.ManeuverNodes : ThrustUiMode.FreeThrust;
        if (value==3) enginePanel.RestoreOpen();
    }

    public void SetAttitudeButton(UnityEngine.UI.Button button) => attitudeButton = button;

    public void SelectPanel(ThrustUiMode mode)
    {
        if (mode == ThrustUiMode.FreeThrust && ShouldLockBurnMode()) return;
        bool fromRendezvous = rendezvousPanel.IsModeActive;
        if (!rendezvousPanel.LeaveDraft()) return;
        bool sameMode = mode == thrustUiMode;
        expanded = fromRendezvous || !sameMode || enginePanel.IsOpen || !expanded;
        enginePanel.Close();
        thrustUiMode = mode;
        // Only a deliberate switch to free thrust cancels a draft.
        if (!sameMode && mode == ThrustUiMode.FreeThrust)
            maneuverNodeManager?.ClearNode();
    }

    public void Apply(UIRoot.Visibility view)
    {
        enginePanel.Apply(view);
        if (ShouldForceManeuverMode() && thrustUiMode != ThrustUiMode.ManeuverNodes)
        {
            thrustUiMode = ThrustUiMode.ManeuverNodes;
            expanded = true;
        }

        bool freeThrust = thrustUiMode == ThrustUiMode.FreeThrust;
        bool visible = view.Flight && expanded && !enginePanel.IsOpen;
        UIHelpers.SetInteractable(attitudeButton, !ShouldLockBurnMode());
        UIHelpers.SetActive(refs.burnControlsPanel, view.FlightTabs);
        UIHelpers.SetActive(refs.thrustButtons, visible && freeThrust);
        if (thrust && visible && freeThrust)
        {
            var ship = tracker?.CurrentBody;
            UIHelpers.SetInteractable(thrust, view.Running && ship && ship.HasUsableThrust);
            if (thrustLabel)
                thrustLabel.text = !ship ? "Select a satellite"
                    : !ship.HasUsableThrust ? ship.EffectiveThrustNewtons <= 0 ? "Engine thrust is zero" : "Out of fuel"
                    : !view.Running ? "Resume to thrust"
                    : ship.isThrusting ? "Release to stop" : thrustCaption;
        }
        UIHelpers.SetActive(refs.attitudeControlPanel, visible && freeThrust);
        UIHelpers.SetActive(refs.maneuverNodePanel, visible && !freeThrust);
        RefreshButtonLabel();
    }

    public void RefreshButtonLabel()
    {
        bool shown = expanded && !enginePanel.IsOpen && !rendezvousPanel.IsModeActive;
        SetLabel(attitudeButton, ShouldLockBurnMode() ? "<color=#92A6BA>Attitude</color>" : "Attitude",
            shown && thrustUiMode == ThrustUiMode.FreeThrust);
        SetLabel(refs.burnControlButton, "Maneuvers", shown && thrustUiMode == ThrustUiMode.ManeuverNodes);
    }

    private static void SetLabel(UnityEngine.UI.Button button, string title, bool active)
    {
        FlightHud.Disclosure(button,title,active);
    }

    private bool ShouldForceManeuverMode()
    {
        if (maneuverNodeManager?.TrackedBurnInProgress == true)
            return true;

        ManeuverNode node = maneuverNodeManager != null ? maneuverNodeManager.CurrentNode : null;
        return node != null && node.isFinalized && !maneuverNodeManager.HasRendezvousPlan;
    }

    private bool ShouldLockBurnMode()
    {
        if (maneuverNodeManager?.TrackedBurnInProgress == true)
            return true;

        ManeuverNode node = maneuverNodeManager != null ? maneuverNodeManager.CurrentNode : null;
        return node != null && node.isFinalized;
    }
}
