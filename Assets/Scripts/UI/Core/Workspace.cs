using TMPro;
using UnityEngine;
using UnityEngine.UI;

public partial class UIRoot
{
    private RectTransform hud;
    [SerializeField] private Button inspector, dataMode;
    private TMP_Text modeLabel;
    private Button fitOrbit;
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

    private Vector2 pausePosition;
    private readonly System.Collections.Generic.Dictionary<Button,Vector2> inspectorOffsets=new();

    private static void Reveal(CanvasGroup g,bool visible)
    {
        if (!g || g.alpha==(visible ? 1 : 0)) return;
        g.alpha=visible ? 1 : 0;
        g.interactable=g.blocksRaycasts=visible;
    }

    private void BindWorkspace()
    {
        hud=(RectTransform)mapButton.GetComponentInParent<Canvas>().rootCanvas.transform;
        modeLabel=dataMode.GetComponentInChildren<TMP_Text>(true);
        pausePosition=((RectTransform)refs.timeControls.pauseButton.transform).anchoredPosition;
        simulationButton.gameObject.SetActive(!ctx.IsMission);
        if (ctx.IsMission)
        {
            inspector.gameObject.SetActive(false);
            dataMode.gameObject.SetActive(false);
            strip.SetActive(false);
            fullStrip.SetActive(false);
            foreach (var g in detailed) Reveal(g,true);
            return;
        }
        fitOrbit=Instantiate(dataMode,dataMode.transform.parent);
        fitOrbit.name="Fit selected orbit";
        var fitRect=(RectTransform)fitOrbit.transform;
        fitRect.anchoredPosition+=Vector2.right*(fitRect.rect.width+10);
        fitOrbit.GetComponentInChildren<TMP_Text>(true).text="Fit orbit";
        buttons.Bind(fitOrbit,()=>ctx.CameraMovement.FitSelectedOrbit());
        buttons.Bind(inspector,()=>{folded=!folded; ctx.Scenarios?.Modified();UpdateWorkspace();});
        buttons.Bind(dataMode,()=>{telemetry=(telemetry+1)%3;ctx.Scenarios?.Modified();UpdateWorkspace();});
        TelemetryTooltip.Bind(strip, compactValues);
        TelemetryTooltip.Bind(fullStrip, fullValues);
        var orbit=refs.trajectory;
        sources=new TMP_Text[]{ctx.CameraInfoUIController.Height,ctx.CameraInfoUIController.Speed,
            orbit.perigeeText,orbit.apogeeText,orbit.inclinationText,orbit.orbitalPeriodText,
            orbit.timeToPerigeeText,orbit.timeToApogeeText,orbit.semiMajorAxisText,orbit.eccentricityText,
            orbit.raanText,orbit.meanAnomalyText};

        // Preserve each authored row's horizontal position and offset when other rows appear.
        void Remember(Button b,float y)
        {
            if (b) inspectorOffsets[b]=(Vector2)hud.InverseTransformPoint(b.transform.position)-new Vector2(0,y);
        }
        Remember(findMember,240);
        Remember(refs.navigation.earthView,275);
        Remember(editOrbitButton,226);
        Remember(commsButton,177);
        Remember(displayButton,128);
        Remember(refs.navigation.removeSatellite,70);
        for (int i=0;i<overlayRows.Length;i++) Remember(overlayRows[i],-66-i*47);
    }

    private void UpdateWorkspace()
    {
        if (!dataMode || ctx.IsMission) return;
        if (pauseOnMap!=GroundTrackOpen)
        {
            pauseOnMap=GroundTrackOpen;
            var pause=(RectTransform)refs.timeControls.pauseButton.transform;
            // Center Pause below the UTC readout, above the map's top edge.
            if (pauseOnMap) pause.position=hud.TransformPoint(new Vector3(760,380,0));
            else pause.anchoredPosition=pausePosition;
        }
        bool tracking=cameraTracker.Mode!=CameraMode.Free &&
            ctx.PendingVelocityPlacementController?.IsManualVelocityPlacementActive!=true;
        bool visible=tracking && !GroundTrackOpen;
        bool searchable=ctx.BodyService.SatelliteCount>0;
        if (fleetLabel && visible && Time.unscaledTime>=nextFleetStatus)
        {
            nextFleetStatus=Time.unscaledTime+.2f;
            fleetLabel.text=ctx.Uplinks.AwaitingGuidance(cameraTracker.CurrentBody) ? "Fleet  [F]   /   Plan uploading" :
                !ctx.RequireUplink ? "Fleet Operations  [F]" :
                HasContact(cameraTracker.CurrentBody) ? "Fleet  [F]    /    Uplink live" : "Fleet  [F]    /    No uplink";
        }
        UIHelpers.SetActive(findMember.gameObject,visible && !flightUI.Rendezvous.IsModeActive &&
            searchable && ctx.ManeuverNodeManager?.TrackedBurnInProgress != true);
        bool tools=visible && !flightUI.Rendezvous.IsModeActive;
        inspector.gameObject.SetActive(tools);
        if (fitOrbit) fitOrbit.gameObject.SetActive(tools && cameraTracker.CurrentBody && !FlightPickerOpen);
        FlightHud.Disclosure(inspector,"Satellite tools",!folded);
        bool encounter=flightUI.Rendezvous.IsModeActive;
        int layout=(findMember.gameObject.activeSelf?1:0) | (commsButton.gameObject.activeSelf?2:0) |
            (displayExpanded?4:0) | (editOrbitButton.gameObject.activeSelf?8:0) | (encounter?16:0) | (gameplayVisible?32:0) | (refs.navigation.constellationNavigationPanel.activeSelf?64:0);
        if (visible && layout!=inspectorLayout)
        {
            inspectorLayout=layout;
            LayoutInspector();
        }
        foreach (var g in inspection)
            Reveal(g,encounter ? g.gameObject==refs.navigation.earthView.gameObject : !tracking || !folded);
        Reveal(removeAction,tools && !folded);
        dataMode.gameObject.SetActive(tracking);
        modeLabel.text=modes[telemetry];
        foreach (var g in detailed) Reveal(g,!tracking);
        strip.SetActive(tracking && telemetry==1);
        fullStrip.SetActive(tracking && telemetry==2);
        if (!tracking || telemetry==0) return;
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
        float y=!gameplayVisible ? 338 : refs.navigation.constellationNavigationPanel.activeSelf ? 228 : 275;
        void Row(Button b)
        {
            if (!b || !b.gameObject.activeSelf) return;
            var rect=(RectTransform)b.transform;
            rect.position=hud.TransformPoint(inspectorOffsets[b]+Vector2.up*y);
            y-=49;
        }
        Row(findMember);
        Row(refs.navigation.earthView);
        Row(editOrbitButton);
        Row(commsButton);
        Row(displayButton);
        if (displayExpanded) foreach (var b in overlayRows) Row(b);
        y-=9;
        Row(refs.navigation.removeSatellite);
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
