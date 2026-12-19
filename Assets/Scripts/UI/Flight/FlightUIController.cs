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

    public void ToggleBurnMode()
    {
        if (ShouldLockBurnMode())
        {
            RefreshButtonLabel();
            return;
        }

        thrustUiMode = thrustUiMode == ThrustUiMode.FreeThrust
            ? ThrustUiMode.ManeuverNodes
            : ThrustUiMode.FreeThrust;

        // Leaving node editing cancels its draft and both prediction visuals.
        // Use the manager's lifecycle so pending preview callbacks are invalidated too.
        if (thrustUiMode == ThrustUiMode.FreeThrust)
            maneuverNodeManager?.ClearNode();
    }

    public void Apply(UIRoot.Visibility view)
    {
        enginePanel.Apply(view);
        if (ShouldForceManeuverMode())
            thrustUiMode = ThrustUiMode.ManeuverNodes;

        bool freeThrust = thrustUiMode == ThrustUiMode.FreeThrust;
        UIHelpers.SetInteractable(refs.burnControlButton, !ShouldLockBurnMode());
        UIHelpers.SetActive(refs.burnControlsPanel, view.Flight);
        UIHelpers.SetActive(refs.thrustButtons, view.Flight && freeThrust);
        UIHelpers.SetActive(refs.attitudeControlPanel, view.Flight && freeThrust);
        UIHelpers.SetActive(refs.maneuverNodePanel, view.Flight && !freeThrust);
        RefreshButtonLabel();
    }

    public void RefreshButtonLabel()
    {
        TMP_Text txt = refs.burnControlButton != null
            ? refs.burnControlButton.GetComponentInChildren<TMP_Text>(true)
            : null;

        if (txt == null) return;

        txt.text = thrustUiMode == ThrustUiMode.FreeThrust
            ? "Use Maneuver Nodes"
            : "Use Free Thrust";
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
