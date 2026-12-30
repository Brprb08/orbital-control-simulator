using TMPro;
using UnityEngine;
using UnityEngine.UI;

public partial class UIRoot
{
    private RectTransform hud;
    [SerializeField] private CanvasGroup flightHud;
    [SerializeField] private Button inspector, dataMode;
    private TMP_Text modeLabel;
    [SerializeField] private Button fitOrbit;
    [SerializeField] private RectTransform toolSurface;
    private Vector2 pausePosition;
    private int inspectorLayout=-1;
    private bool pauseOnMap;
    private TMP_Text fleetLabel;
    private float nextFleetStatus;
    [SerializeField] private Button[] overlayRows;
    [SerializeField] private GameObject strip, fullStrip;
    [SerializeField] private TMP_Text[] compactValues, fullValues;
    [SerializeField] private CanvasGroup[] inspection, detailed;
    [SerializeField] private CanvasGroup removeAction;
    private bool folded;
    private int telemetry=1;
    private TMP_Text[] sources, values;
    private int displayedLevel=-1;
    private readonly string[] previousValues=new string[12];
    private static readonly string[] modes={"Data   /   Hidden","Data   /   Compact","Data   /   Detailed"};

    private static void Reveal(CanvasGroup g,bool visible)
    {
        if (!g) return;
        float alpha = visible ? 1 : 0;
        if (g.alpha != alpha) g.alpha = alpha;
        if (g.interactable != visible) g.interactable = visible;
        if (g.blocksRaycasts != visible) g.blocksRaycasts = visible;
    }

    private void BindWorkspace()
    {
        hud=(RectTransform)mapButton.GetComponentInParent<Canvas>(true).rootCanvas.transform;
        pausePosition=((RectTransform)refs.timeControls.pauseButton.transform).anchoredPosition;
        flightUI.Rendezvous.DetailedTelemetry = fullStrip ? (RectTransform)fullStrip.transform : null;
        if (refs.timeControls.utcLabel) refs.timeControls.utcLabel.gameObject.SetActive(!ctx.IsMission);
        modeLabel=dataMode.GetComponentInChildren<TMP_Text>(true);
        simulationButton.gameObject.SetActive(!ctx.IsMission);
        if (!ctx.UsesWorkspace)
        {
            // Training flights omit Ground Track. Keep the other two tools centered.
            ((RectTransform)dataMode.transform).anchoredPosition=new Vector2(-78,-39);
            if (fitOrbit) ((RectTransform)fitOrbit.transform).anchoredPosition=new Vector2(108,-39);
        }
        if (ctx.IsMission && refs.tutorial.instructionsButton)
            ((RectTransform)refs.tutorial.instructionsButton.transform).anchoredPosition=
                ((RectTransform)simulationButton.transform).anchoredPosition;
        buttons.Bind(fitOrbit, FitOrbit);
        buttons.Bind(inspector,()=>{folded=!folded; ctx.Scenarios?.Modified();UpdateWorkspace();});
        buttons.Bind(dataMode,()=>{telemetry=(telemetry+1)%3;ctx.Scenarios?.Modified();UpdateWorkspace();});
        var orbit=refs.trajectory;
        sources=new TMP_Text[]{ctx.CameraInfoUIController.Height,ctx.CameraInfoUIController.Speed,
            orbit.perigeeText,orbit.apogeeText,orbit.inclinationText,orbit.orbitalPeriodText,
            orbit.timeToPerigeeText,orbit.timeToApogeeText,orbit.semiMajorAxisText,orbit.eccentricityText,
            orbit.raanText,orbit.meanAnomalyText};
    }

    private void FitOrbit()
    {
        // Measure the visible panels only when asked to fit. Their anchors move on resize.
        Vector2 Corner(GameObject panel, bool upperRight)
        {
            var rt = (RectTransform)panel.transform;
            var corner = rt.TransformPoint(upperRight ? rt.rect.max : rt.rect.min);
            return Rect.PointToNormalized(hud.rect, hud.InverseTransformPoint(corner));
        }

        var area = new Rect(0, 0, 1, 1);
        var left = refs.engine.enginePanel.activeInHierarchy ? refs.engine.enginePanel :
            refs.flight.attitudeControlPanel.activeInHierarchy ? refs.flight.attitudeControlPanel :
            refs.flight.maneuverNodePanel;
        if (left.activeInHierarchy) area.xMin = Corner(left, true).x;
        if (toolSurface && toolSurface.gameObject.activeInHierarchy) area.xMax = Corner(toolSurface.gameObject, false).x;
        var data = telemetry == 2 ? fullStrip : strip;
        if (data.activeInHierarchy) area.yMin = Corner(data, true).y;
        var mission = refs.Missions;
        var top = fitOrbit.gameObject;
        if (mission && mission.tracker.activeInHierarchy)
            top = mission.expanded.activeInHierarchy ? mission.expanded : mission.tracker;
        area.yMax = Corner(top, false).y;

        var nodes = ctx.ManeuverNodeManager;
        var planned = nodes && nodes.HasNode && nodes.EditingNode.targetBody == cameraTracker.CurrentBody
            ? nodes.PreviewOrbitParams : default;
        ctx.CameraMovement.FitSelectedOrbit(area, planned);
    }

    private void UpdateWorkspace()
    {
        if (!dataMode || !hud) return;
        if (pauseOnMap!=GroundTrackOpen)
        {
            pauseOnMap=GroundTrackOpen;
            ((RectTransform)refs.timeControls.pauseButton.transform).anchoredPosition=
                pauseOnMap ? new Vector2(744,-138) : pausePosition;
        }
        bool tracking=cameraTracker.Mode!=CameraMode.Free &&
            ctx.PendingVelocityPlacementController?.IsManualVelocityPlacementActive!=true;
        // Training review still has a live camera. Survey and avoidance end on the report.
        bool report = ctx.IsMissionReview && ctx.UsesWorkspace;
        bool visible=tracking && !GroundTrackOpen && !report;
        bool searchable=ctx.BodyService.SatelliteCount>0;
        if (fleetLabel && visible && Time.unscaledTime>=nextFleetStatus)
        {
            nextFleetStatus=Time.unscaledTime+.2f;
            fleetLabel.text=ctx.Uplinks.AwaitingGuidance(cameraTracker.CurrentBody) ? "Fleet  [F]   /   Plan uploading" :
                !ctx.RequireUplink ? "Fleet Operations  [F]" :
                HasContact(cameraTracker.CurrentBody) ? "Fleet  [F]    /    Uplink live" : "Fleet  [F]    /    No uplink";
        }
        UIHelpers.SetActive(findMember.gameObject,visible && ctx.CanCommandFleet && !flightUI.Rendezvous.IsModeActive &&
            searchable && ctx.ManeuverNodeManager?.TrackedBurnInProgress != true);
        bool tools=visible && !flightUI.Rendezvous.IsModeActive;
        UIHelpers.SetActive(inspector.gameObject, tools);
        if (toolSurface) UIHelpers.SetActive(toolSurface.gameObject,tools && !folded);
        if (fitOrbit) UIHelpers.SetActive(fitOrbit.gameObject, tools && cameraTracker.CurrentBody && !FlightPickerOpen);
        bool encounter=flightUI.Rendezvous.IsModeActive;
        int layout=(findMember.gameObject.activeSelf?1:0) | (commsButton.gameObject.activeSelf?2:0) |
            (displayExpanded?4:0) | (editOrbitButton.gameObject.activeSelf?8:0) | (encounter?16:0) | (refs.navigation.constellationNavigationPanel.activeSelf?64:0) |
            (refs.navigation.trackedSatellites.gameObject.activeSelf?128:0) | (folded?256:0);
        if (visible && layout!=inspectorLayout)
        {
            inspectorLayout=layout;
            FlightHud.Disclosure(inspector,"Satellite tools",!folded);
            LayoutInspector();
        }
        foreach (var g in inspection)
            Reveal(g, !report && (encounter ? g.gameObject == refs.navigation.earthView.gameObject : !tracking || !folded));
        Reveal(removeAction,tools && !folded && ctx.CanPlace);
        UIHelpers.SetActive(dataMode.gameObject, tracking && !report);
        if (modeLabel.text != modes[telemetry]) modeLabel.text = modes[telemetry];
        foreach (var g in detailed) Reveal(g,!tracking);
        UIHelpers.SetActive(strip, tracking && !report && telemetry == 1);
        UIHelpers.SetActive(fullStrip, tracking && !report && telemetry == 2);
        if (!tracking || report || telemetry==0) return;
        if (displayedLevel!=telemetry)
        {
            displayedLevel=telemetry;
            values=telemetry==2 ? fullValues : compactValues;
            System.Array.Clear(previousValues,0,previousValues.Length);
        }
        int count=values.Length;
        for (int i=0;i<count;i++)
        {
            string raw=sources[i]?sources[i].text:"";
            if (raw==previousValues[i]) continue;
            previousValues[i]=raw;
            int split=raw.IndexOf("<color=",System.StringComparison.Ordinal);
            values[i].text=split>=0 ? raw.Substring(split) : "-";
        }
    }

    private void LayoutInspector()
    {
        float y=!refs.navigation.trackedSatellites.gameObject.activeSelf ? 338 : refs.navigation.constellationNavigationPanel.activeSelf ? 228 : 275;
        void Row(Button b)
        {
            if (!b || !b.gameObject.activeSelf) return;
            var rect=(RectTransform)b.transform;
            var center=hud.InverseTransformPoint(rect.position);
            center.y=y;
            rect.position=hud.TransformPoint(center);
            y-=49;
        }
        Row(findMember);
        Row(refs.navigation.earthView);
        Row(editOrbitButton);
        Row(commsButton);
        Row(displayButton);
        if (displayExpanded) foreach (var b in overlayRows) Row(b);
        if (refs.navigation.removeSatellite && refs.navigation.removeSatellite.gameObject.activeSelf)
        {
            y-=9;
            Row(refs.navigation.removeSatellite);
        }
        if (toolSurface) toolSurface.sizeDelta=new Vector2(270,427-y-15);
    }

    internal ScenarioData.Workspace CaptureWorkspace() => new() {
        folded=folded, overlays=displayExpanded, telemetry=telemetry, panel=flightUI.PanelState,
        vectors=vectorOverlayController && vectorOverlayController.showVectors,
        trajectory=ctx.LineVisibilityController.GetInitialLineState(LineVisibilityController.LineType.Prediction),
        origin=ctx.LineVisibilityController.GetInitialLineState(LineVisibilityController.LineType.Origin),
        apsides=ctx.LineVisibilityController.GetInitialLineState(LineVisibilityController.LineType.ApogeePerigee)
    };

    internal void RestoreWorkspace(ScenarioData.Workspace state)
    {
        if (state==null) return;
        folded=state.folded;
        displayExpanded=state.overlays;
        telemetry=Mathf.Clamp(state.telemetry,0,2);
        flightUI.RestorePanel(state.panel);
        var lines=ctx.LineVisibilityController;
        lines.SetLineVisibility(LineVisibilityController.LineType.Prediction,state.trajectory);
        lines.SetLineVisibility(LineVisibilityController.LineType.Origin,state.origin);
        lines.SetLineVisibility(LineVisibilityController.LineType.ApogeePerigee,state.apsides);
        if (refs.trajectory.toggleOptionsPanel)
            foreach (var toggle in refs.trajectory.toggleOptionsPanel.GetComponentsInChildren<ToggleButton>(true))
                toggle.RefreshVisibility();
        if (vectorOverlayController && state.vectors!=vectorOverlayController.showVectors) vectorUI.Toggle();
        RefreshAll();
    }
}
