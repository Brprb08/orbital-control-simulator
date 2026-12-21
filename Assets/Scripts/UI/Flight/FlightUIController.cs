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
    private readonly ManeuverNodeManager maneuverNodeManager;
    private readonly ThrustController thrustController;
    private readonly EnginePanelUIController enginePanel;
    private readonly RendezvousPanelUIController rendezvousPanel;
    public RendezvousPanelUIController Rendezvous => rendezvousPanel;

    private ThrustUiMode thrustUiMode = ThrustUiMode.FreeThrust;

    public FlightUIController(UIReferences refs, SimContext ctx, Action onRendezvousModeChanged)
    {
        this.refs = refs.flight;
        maneuverNodeManager = ctx != null ? ctx.ManeuverNodeManager : null;
        thrustController = ctx != null ? ctx.ThrustController : null;
        enginePanel = new EnginePanelUIController(refs.engine, ctx?.CameraTracker, maneuverNodeManager);
        rendezvousPanel = new RendezvousPanelUIController(refs.rendezvous, ctx?.CameraTracker, ctx?.BodyService,
            ctx?.CameraMovement, ctx?.TrajectoryRenderer, ctx?.BodyRuntimeCoordinator,
            maneuverNodeManager, onRendezvousModeChanged);
    }

    public void Initialize()
    {
        RefreshButtonLabel();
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
    private bool expanded = true;

    public void SetAttitudeButton(UnityEngine.UI.Button button) => attitudeButton = button;

    public void ToggleBurnMode() => SelectPanel(thrustUiMode == ThrustUiMode.FreeThrust
        ? ThrustUiMode.ManeuverNodes : ThrustUiMode.FreeThrust);

    public void SelectPanel(ThrustUiMode mode)
    {
        if (mode == ThrustUiMode.FreeThrust && ShouldLockBurnMode()) return;
        bool sameMode = mode == thrustUiMode;
        expanded = !sameMode || enginePanel.IsOpen || !expanded;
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
        UIHelpers.SetActive(refs.burnControlsPanel, view.Flight);
        UIHelpers.SetActive(refs.thrustButtons, visible && freeThrust);
        UIHelpers.SetActive(refs.attitudeControlPanel, visible && freeThrust);
        UIHelpers.SetActive(refs.maneuverNodePanel, visible && !freeThrust);
        RefreshButtonLabel();
    }

    public void RefreshButtonLabel()
    {
        bool shown = expanded && !enginePanel.IsOpen;
        SetLabel(attitudeButton, "Attitude", shown && thrustUiMode == ThrustUiMode.FreeThrust);
        SetLabel(refs.burnControlButton, "Maneuvers", shown && thrustUiMode == ThrustUiMode.ManeuverNodes);
    }

    private static void SetLabel(UnityEngine.UI.Button button, string title, bool active)
    {
        if (!button) return;
        var label = button.GetComponentInChildren<TMP_Text>(true);
        if (label) label.text = active ? title + "  -" : title;
    }

    private bool ShouldForceManeuverMode()
    {
        if (thrustController != null && thrustController.IsNodeBurnActive)
            return true;

        ManeuverNode node = maneuverNodeManager != null ? maneuverNodeManager.CurrentNode : null;
        return node != null && node.isFinalized && !maneuverNodeManager.HasRendezvousPlan;
    }

    private bool ShouldLockBurnMode()
    {
        if (thrustController != null && thrustController.IsNodeBurnActive)
            return true;

        ManeuverNode node = maneuverNodeManager != null ? maneuverNodeManager.CurrentNode : null;
        return node != null && node.isFinalized;
    }
}
