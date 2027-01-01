using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using TMPro;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using static FlightControls;

// Edit a copy of one reviewed order. Only the fleet console can submit the batch.
internal sealed partial class FleetNodeEditor
{
    private readonly SimContext Ctx;
    private readonly FleetMenu menu;
    private readonly RectTransform shade, board, nodeLayer, nodeBar, nodeMarker;
    private readonly Action<NBody, FleetCommand> returnToReview;
    private readonly List<(NBody body, ManeuverNode burn)> proposedNodes = new();
    private IReadOnlyList<FleetCommand.Review> rows;
    private FleetCommand original;
    private TMP_Text nodeInfo;
    private int focusNode;
    internal bool Visible => rows != null && nodeLayer && nodeLayer.gameObject.activeSelf;

    internal FleetNodeEditor(SimContext context, RectTransform shade, RectTransform board,
        FleetMenu menu, Action<NBody, FleetCommand> returnToReview)
    {
        Ctx = context;
        this.menu = menu;
        this.shade = shade;
        this.board = board;
        this.returnToReview = returnToReview;
        nodeLayer=Box(shade,"Proposed ignitions",0,0,0,0);
        nodeLayer.anchorMin=Vector2.zero;
        nodeLayer.anchorMax=Vector2.one;
        nodeMarker=Box(nodeLayer,"Proposed burn",0,0,17,17);
        nodeMarker.localRotation=Quaternion.Euler(0,0,45);
        var symbol=nodeMarker.gameObject.AddComponent<Image>();
        symbol.raycastTarget=false;
        symbol.color=new Color32(255,185,64,255);
        nodeBar=Box(nodeLayer,"Preview controls",0,0,1320,336);
        nodeBar.anchorMin=nodeBar.anchorMax=new Vector2(.5f,0);
        nodeBar.gameObject.AddComponent<Image>().color=FlightTheme.Surface;
        BuildNodeEditor();
        nodeLayer.gameObject.SetActive(false);
    }

    internal void Open(FleetReview source, FleetCommand.Review preferred)
    {
        if (Visible || !source.Complete || preferred == null) return;
        rows = source.Rows;
        original = source.Order.NodeDraft();
        nodeDraft = original.NodeDraft();
        nodeChanged=false;
        fine[0]=fine[1]=false;
        focusNode=0;
        for(int i=0;i<rows.Count;i++)
        {
            var row=rows[i];
            if (!row.CanInspect) continue;
            if (row==preferred) focusNode=proposedNodes.Count;
            proposedNodes.Add((row.Body,row.Node));
            if (row.Second!=null) proposedNodes.Add((row.Body,row.Second));
        }
        if (proposedNodes.Count == 0)
        {
            rows = null;
            original = nodeDraft = null;
            return;
        }
        BuildOrbitList();
        EventSystem.current?.SetSelectedGameObject(null);
        var backdrop=shade.GetComponent<Image>();
        backdrop.color=Color.clear;
        backdrop.raycastTarget=false;
        board.gameObject.SetActive(false);
        HideFlightHud();
        nodeLayer.gameObject.SetActive(true);
        FocusNode(0);
        Tick(false);
    }

    private void FocusNode(int step)
    {
        focusNode=(focusNode+step+proposedNodes.Count)%proposedNodes.Count;
        bool multiple=proposedNodes.Count>1;
        priorNode.gameObject.SetActive(multiple);
        nextNode.gameObject.SetActive(multiple);
        nodeIndex.text=multiple ? $"{focusNode+1} of {proposedNodes.Count}" : "";
        RefreshFocus();
        FrameNode();
    }

    private void FrameNode()
    {
        Ctx.CameraMovement?.FrameProposedBurn(proposedNodes[focusNode].burn);
        ProjectNode();
    }

    internal void Tick(bool fleetKey)
    {
        if (menu.Visible)
        {
            if (fleetKey || Input.GetKeyDown(KeyCode.Escape)) menu.Clear();
            return;
        }
        if (altitudeCard.gameObject.activeSelf)
        {
            if (fleetKey || Input.GetKeyDown(KeyCode.Escape)) CloseAltitude();
            else TickAltitude();
            return;
        }
        if (fleetKey || Input.GetKeyDown(KeyCode.Escape))
        { ApplyNodeEdits(); return; }
        float scale=Mathf.Min(1,nodeLayer.rect.width/1352f,nodeLayer.rect.height/710f);
        nodeBar.localScale=Vector3.one*scale;
        nodeBar.anchoredPosition=new Vector2(0,180*scale);
        ProjectNode();
        TickOrbitPreviews();
    }

    private void ProjectNode()
    {
        // Only the inspected ignition belongs on the focused trajectory.
        var burn=proposedNodes[focusNode].burn;
        var canvas=nodeLayer.GetComponentInParent<Canvas>().rootCanvas;
        var camera=canvas.renderMode==RenderMode.ScreenSpaceCamera && canvas.worldCamera
            ? canvas.worldCamera : Camera.main;
        Vector3 uv=camera && burn!=null ? camera.WorldToViewportPoint(burn.position) : Vector3.zero;
        bool visible=uv.z>0 && uv.x>=0 && uv.x<=1 && uv.y>=0 && uv.y<=1;
        UIHelpers.SetActive(nodeMarker.gameObject,visible);
        if (visible) nodeMarker.anchorMin=nodeMarker.anchorMax=new Vector2(uv.x,uv.y);
        fitBurn.interactable=burn!=null;
        nodeState.text=burn==null ? "Blocked" : visible ? "Fit burn" : "Find burn";
        nodeState.color=visible ? FlightTheme.Ink : FlightTheme.Amber;
    }

    private void Hide()
    {
        // Deactivation can fire text-field callbacks. Finish any requested edits first.
        rows = null;
        EventSystem.current?.SetSelectedGameObject(null);
        if (menu.Visible) menu.Clear();
        CloseAltitude();
        HidePreviewOrbits();
        comparisonRows.Clear();
        nodeLayer.gameObject.SetActive(false);
        RestoreFlightHud();
        var backdrop=shade.GetComponent<Image>();
        backdrop.color=FlightTheme.Canvas;
        backdrop.raycastTarget=true;
        board.gameObject.SetActive(true);
        proposedNodes.Clear();
        original = nodeDraft = null;
        focusedResult = null;
    }

    internal void EndReview()
    {
        if (Visible) Hide();
        compareOrbits = false;
    }

    internal void Dispose()
    {
        // The owning canvas can be gone already. Lines live outside it, on the orbit renderer.
        if (rows != null)
        {
            rows = null;
            RestoreFlightHud();
        }
        foreach (var orbit in previewOrbits)
            if (orbit.Line) UnityEngine.Object.Destroy(orbit.Line.gameObject);
    }

    private readonly List<(CanvasGroup group, float alpha, bool interactive, bool raycasts)> hiddenHud=new();

    private void HideFlightHud()
    {
        // Keep the HUD hierarchy alive so selection, open panels and draft values survive.
        foreach (Transform item in shade.parent)
        {
            if (item==shade || !item.gameObject.activeSelf || !(item is RectTransform)) continue;
            if (!item.TryGetComponent(out CanvasGroup group)) group=item.gameObject.AddComponent<CanvasGroup>();
            hiddenHud.Add((group,group.alpha,group.interactable,group.blocksRaycasts));
            group.alpha=0;
            group.interactable=group.blocksRaycasts=false;
        }
    }

    private void RestoreFlightHud()
    {
        if (Ctx.CameraMovement) Ctx.CameraMovement.EndBurnView();
        foreach (var item in hiddenHud)
        {
            var group=item.group;
            if (!group) continue;
            group.alpha=item.alpha;
            group.interactable=item.interactive;
            group.blocksRaycasts=item.raycasts;
        }
        hiddenHud.Clear();
    }

    private readonly Slider[] nodeSliders=new Slider[2];
    private readonly TMP_InputField[] nodeInputs=new TMP_InputField[2];
    private readonly Button[] finer=new Button[2], decrease=new Button[2], increase=new Button[2];
    private readonly bool[] fine=new bool[2];
    private readonly string[] displayedValues=new string[2];
    private readonly TMP_Text[] locks=new TMP_Text[2], metricNames=new TMP_Text[7], metricValues=new TMP_Text[7];
    private TMP_Text nodeNote, nodeState, nodeIndex, ignitionLabel, nodeScope, fixedAmount;
    private Button nodeDirection, nodeUnits, orbitToggle, altitudeButton, fitBurn;
    private Button resetNode, acceptMinimum, angleToggle, priorNode, nextNode, returnFromNodes;
    private bool angles, nodeChanged, updatingControls;
    private FleetCommand nodeDraft;
    private FleetCommand.Review focusedResult;
    private const double DelayLimit=172800;
    private bool UseDeltaV => !nodeDraft.IsTransfer && !nodeDraft.ByDuration;
    private double Minimum(int slot) => slot==0 ? Math.Min(DelayLimit,focusedResult.EarliestDelay) :
        UseDeltaV ? Math.Max(1e-10,focusedResult.MinDeltaV) : .02;
    private double Maximum(int slot) => slot==0 ? DelayLimit : Math.Max(Minimum(slot),
        UseDeltaV ? focusedResult.MaxDeltaV : focusedResult.MaxDuration);
    private double Increment(int slot) => slot==0 ? fine[0] ? .1 : 1 : fine[1] ? .001 : .1;

    private Button NodeButton(string text,float left,float y,float width,Action click)
    {
        var caption=MakeButton(text,left+width/2,y,width,()=>click(),nodeBar);
        var b=caption.GetComponentInParent<Button>();
        ((RectTransform)b.transform).sizeDelta=new Vector2(width,44);
        b.navigation=new Navigation {mode=Navigation.Mode.None};
        b.image.color=FlightTheme.Control;
        caption.fontSizeMax=18;
        caption.rectTransform.sizeDelta=new Vector2(width-10,40);
        return b;
    }

    private void BuildNodeEditor()
    {
        nodeDirection=NodeButton("Direction",-628,124,175,ChooseNodeDirection);
        MarkDropdown(Caption(nodeDirection));
        nodeScope=LeftLabel("",-436,124,176,19,nodeBar);
        nodeScope.color=FlightTheme.Accent;
        priorNode=NodeButton("Previous",-247,124,100,()=>FocusNode(-1));
        nodeInfo=Text(nodeBar,"",-10,137,250,21);
        nodeInfo.richText=false;
        nodeIndex=Text(nodeBar,"",-10,110,250,16);
        nodeIndex.color=FlightTheme.Muted;
        nextNode=NodeButton("Next",128,124,82,()=>FocusNode(1));
        orbitToggle=NodeButton("Show all orbits",226,124,196,ToggleOrbitPreviews);
        returnFromNodes=NodeButton("Back to review [F]",438,124,190,ApplyNodeEdits);
        returnFromNodes.image.color=FlightTheme.Primary;
        var divider=FlightTheme.Line;
        Strip(nodeBar,0,86,1256,1,divider);
        Strip(nodeBar,0,29,1,80,divider);
        Strip(nodeBar,0,-27,1256,1,divider);
        for(int i=0;i<2;i++) BuildNodeControl(i,i==0 ? -628 : 26);

        LeftLabel("After burn",-628,-72,111,19,nodeBar).color=FlightTheme.Muted;
        Strip(nodeBar,-522,-72,1,48,divider);
        int[] edges={-502,-363,-242,-81,80,212,351,477};
        for(int i=0;i<7;i++)
        {
            float width=edges[i+1]-edges[i]-12;
            metricNames[i]=LeftLabel("",edges[i],-56,width,17,nodeBar);
            metricNames[i].color=FlightTheme.Muted;
            metricValues[i]=LeftLabel("",edges[i],-86,width,20,nodeBar);
            if (i<2) metricValues[i].color=FlightTheme.Accent;
        }
        angleToggle=NodeButton("Show angles",480,-72,148,()=>
        {
            angles=!angles;
            if (proposedNodes[focusNode].burn!=null) DrawElements(proposedNodes[focusNode].burn);
        });
        fitBurn=NodeButton("Fit burn",-628,-133,160,FrameNode);
        nodeState=Caption(fitBurn);
        nodeNote=LeftLabel("",-448,-133,688,18,nodeBar);
        resetNode=NodeButton("Reset edits",478,-133,150,ResetFocusedBurn);
        altitudeButton=NodeButton("Target altitude",264,-133,198,OpenAltitude);
        acceptMinimum=NodeButton("Use 0.02 s",78,-133,170,()=>SetAmount(true,.02));
        acceptMinimum.image.color=FlightTheme.Primary;
        BuildAltitudeCard();
    }

    private void BuildNodeControl(int slot,float x)
    {
        string name=slot==0 ? "Ignition delay" : "Duration";
        if (slot==0) ignitionLabel=LeftLabel(name+" (s)",x,47,151,19,nodeBar);
        else
        {
            fixedAmount=LeftLabel("Duration (s)",x,47,148,19,nodeBar);
            nodeUnits=NodeButton("Delta-v (m/s)",x,47,148,ChooseNodeUnits);
            MarkDropdown(Caption(nodeUnits));
        }
        var field=Box(nodeBar,name+" input",x+316,47,144,46);
        var bg=field.gameObject.AddComponent<Image>();
        bg.color=FlightTheme.Field;
        var area=Box(field,"Viewport",0,0,130,42);
        area.gameObject.AddComponent<RectMask2D>();
        var value=Text(area,"",0,0,130,21);
        value.rectTransform.sizeDelta=new Vector2(130,40);
        var input=nodeInputs[slot]=CreateInput(field,area,bg,value);
        input.characterLimit=16;
        input.onFocusSelectAll=true;
        input.onValueChanged.AddListener(raw=>ReadNodeInput(slot,raw,true));
        input.onEndEdit.AddListener(raw=>ReadNodeInput(slot,raw,false));
        input.onSubmit.AddListener(_=>{
            if (Visible && input.interactable) input.ActivateInputField();
        });

        Button Stepper(float left,int sign)
        {
            var b=NodeButton(sign<0 ? "Decrease "+name : "Increase "+name,left,47,76,()=>{});
            // HoldRepeatButton handles both the single click and press-and-hold.
            b.gameObject.AddComponent<HoldRepeatButton>().Configure(()=>Nudge(slot,sign));
            return b;
        }
        decrease[slot]=Stepper(x+158,-1);
        increase[slot]=Stepper(x+398,1);
        finer[slot]=NodeButton("Fine",x+494,47,108,()=>
        {
            fine[slot]=!fine[slot];
            ShowNodeEditor(recenter:true);
        });
        finer[slot].name=name+" precision";
        locks[slot]=LeftLabel("",x,0,602,18,nodeBar);
        locks[slot].color=FlightTheme.Muted;

        var track=Box(nodeBar,name+" slider",x+301,0,602,38);
        track.gameObject.AddComponent<Image>().color=Color.clear;
        var rail=Strip(track,0,0,584,6,FlightTheme.Control).rectTransform;
        var fill=Strip(rail,0,0,0,0,new Color32(29,159,187,255)).rectTransform;
        var range=Box(track,"Travel",0,0,584,30);
        var handle=Box(range,"Handle",0,0,16,0);
        var grip=handle.gameObject.AddComponent<Image>();
        grip.color=FlightTheme.Accent;
        var slider=nodeSliders[slot]=track.gameObject.AddComponent<Slider>();
        slider.handleRect=handle;
        slider.fillRect=fill;
        slider.targetGraphic=grip;
        slider.navigation=new Navigation {mode=Navigation.Mode.None};
        slider.onValueChanged.AddListener(raw=>
        {
            if (updatingControls || !Visible || !slider.interactable) return;
            double value=slot==1 && !fine[slot] ? Math.Exp(raw) : raw;
            int digits=slot==1 && UseDeltaV ? value<.01 ? 7 : 3 : 4;
            EditFocusedBurn(slot,Math.Clamp(Math.Round(value,digits),Minimum(slot),Maximum(slot)));
        });
    }

    private void ReadNodeInput(int slot,string raw,bool typing)
    {
        if (updatingControls || !Visible || !nodeInputs[slot].interactable) return;
        // Do not round the underlying command when an unchanged field loses focus.
        if (!typing && raw==displayedValues[slot]) return;
        // Keep intermediate keystrokes quiet while the previous preview is still valid.
        if (typing && (string.IsNullOrWhiteSpace(raw) || raw=="." ||
            (raw is "0." or "0") && (slot==1 || nodeDraft.Timing!=FleetTiming.AfterReceipt))) return;
        int preserve=typing ? slot : -1;
        if (!double.TryParse(raw,NumberStyles.Float,CultureInfo.InvariantCulture,out double value) ||
            !double.IsFinite(value))
        {
            ShowNodeEditor("Enter a number using a decimal point.",preserve);
            return;
        }
        EditFocusedBurn(slot,value,preserve);
    }

    private void Nudge(int slot,int sign)
    {
        if (!Visible || !nodeInputs[slot].interactable) return;
        double value=slot==0 ? nodeDraft.Delay : nodeDraft.Amount;
        EditFocusedBurn(slot,Math.Clamp(Math.Round(value+Increment(slot)*sign,7),Minimum(slot),Maximum(slot)));
    }

    private void ChooseNodeDirection()
    {
        if (nodeDraft.IsTransfer) return;
        menu.AddDirections(direction =>
        {
            if (nodeDraft.Direction == direction) return;
            nodeDraft.Direction = direction;
            nodeChanged = true;
            RefreshFocus();
        });
        menu.Dropdown(nodeDirection, nodeDraft.Direction.ToDisplayName(), nodeBar);
    }

    private void ChooseNodeUnits()
    {
        var burn=focusedResult.Node;
        if (burn==null || nodeDraft.IsTransfer) return;
        menu.Add("Delta-v (m/s)",()=>{ if (!UseDeltaV) SetAmount(false,burn.predictedPropulsiveDeltaVMetersPerSecond); });
        menu.Add("Duration (s)",()=>{ if (UseDeltaV) SetAmount(true,burn.duration); });
        menu.Dropdown(nodeUnits, Caption(nodeUnits).text, nodeBar);
    }

    private void EditFocusedBurn(int slot,double value,int preserve=-1)
    {
        if (nodeDraft.IsTransfer || slot==0 && !nodeDraft.FreeTime) return;
        if (value==(slot==0 ? nodeDraft.Delay : nodeDraft.Amount) && !focusedResult.PreviewOnly)
        { ShowNodeEditor(preserve:preserve); return; }
        if (slot==1) { SetAmount(nodeDraft.ByDuration,value,preserve); return; }
        var candidate=nodeDraft.NodeDraft();
        candidate.Delay=value;
        TryDraft(candidate,preserve);
    }

    private void SetAmount(bool byDuration,double value,int preserve=-1)
    {
        var candidate=nodeDraft.NodeDraft();
        candidate.ByDuration=byDuration;
        candidate.Amount=value;
        TryDraft(candidate,preserve);
    }

    private void TryDraft(FleetCommand candidate,int preserve)
    {
        var result=candidate.Preview(Ctx,proposedNodes[focusNode].body,allowMinimumPreview:true);
        if (!result.CanInspect) { ShowNodeEditor(result.Error,preserve); return; }
        bool unitsChanged=nodeDraft.ByDuration!=candidate.ByDuration;
        if (unitsChanged) fine[1]=false;
        nodeDraft=candidate;
        nodeChanged=true;
        SetFocusResult(result,preserve,unitsChanged);
    }

    private void ResetFocusedBurn()
    {
        nodeDraft = original.NodeDraft();
        nodeChanged=false;
        RefreshFocus();
    }

    private void RefreshFocus()
    {
        var body=proposedNodes[focusNode].body;
        if (nodeDraft.IsTransfer)
        {
            focusedResult=rows.FirstOrDefault(r=>r.Body==body);
            ShowNodeEditor(recenter:true);
            return;
        }
        // Recompute on focus. Returning to review rechecks the batch before confirmation.
        SetFocusResult(nodeDraft.Preview(Ctx,body,allowMinimumPreview:true),recenter:true);
    }

    private void SetFocusResult(FleetCommand.Review result,int preserve=-1,bool recenter=false)
    {
        focusedResult=result;
        proposedNodes[focusNode]=(result.Body,result.CanInspect ? result.Node : null);
        ShowNodeEditor(preserve:preserve,recenter:recenter);
        ProjectNode();
    }

    private void SyncControl(int slot,double value,bool editable,int preserve,bool recenter)
    {
        var input=nodeInputs[slot];
        var slider=nodeSliders[slot];
        input.interactable=slider.interactable=editable;
        displayedValues[slot]=value.ToString(slot==1 && UseDeltaV ? "0.#######" : "0.####",CultureInfo.InvariantCulture);
        if (preserve!=slot && input.text!=displayedValues[slot]) input.SetTextWithoutNotify(displayedValues[slot]);
        increase[slot].gameObject.SetActive(editable);
        decrease[slot].gameObject.SetActive(editable);
        finer[slot].gameObject.SetActive(editable);
        slider.gameObject.SetActive(editable);
        locks[slot].gameObject.SetActive(!editable);
        if (!editable)
        {
            locks[slot].text=nodeDraft.IsTransfer ? "Calculated by the transfer plan." :
                nodeDraft.Timing==FleetTiming.Receipt ? "Ignition follows receipt and earlier orders." :
                nodeDraft.Timing==FleetTiming.Coordinated ? "Ignition follows the common upload schedule." :
                "Ignition locked to "+nodeDraft.Timing.ToDisplayName(Ctx.GroundControl).ToLowerInvariant()+".";
            return;
        }
        string step=Increment(slot).ToString("0.###",CultureInfo.InvariantCulture);
        Caption(decrease[slot]).text="-"+step;
        Caption(increase[slot]).text="+"+step;
        Caption(finer[slot]).text=fine[slot] ? "Full range" : "Fine";
        finer[slot].image.color=fine[slot] ? FlightTheme.Primary : FlightTheme.Control;
        double min=Minimum(slot);
        double max=Maximum(slot);
        if (slot==1 && !fine[slot])
        {
            slider.minValue=(float)Math.Log(min);
            slider.maxValue=(float)Math.Log(max);
            slider.SetValueWithoutNotify((float)Math.Log(Math.Max(min,value)));
            return;
        }

        // Keep the range stable during a drag. Typed values can move it to a later revolution.
        double coast=focusedResult.CoastPeriod>0 ? focusedResult.CoastPeriod : 12000;
        double span=Math.Min(max-min,fine[slot] ? slot==0 ? 20 : .1 : coast);
        if (recenter || value<slider.minValue-.0001 || value>slider.maxValue+.0001)
        {
            double start=fine[slot] ? value-span/2 : value<=min+span ? min : value-span/2;
            start=Math.Clamp(start,min,Math.Max(min,max-span));
            slider.minValue=(float)start;
            slider.maxValue=(float)(start+span);
        }
        slider.SetValueWithoutNotify((float)value);
    }

    private void ShowNodeEditor(string error=null,int preserve=-1,bool recenter=false)
    {
        var (body,burn)=proposedNodes[focusNode];
        var review=focusedResult;
        bool manual=!nodeDraft.IsTransfer;
        bool free=nodeDraft.FreeTime;
        nodeScope.text=manual ? rows.Count>1 ? $"Editing all {rows.Count}" : "Edit burn" : "Preview only";
        nodeDirection.interactable=manual;
        Caption(nodeDirection).text=manual ? nodeDraft.Direction.ToDisplayName() :
            burn!=null && !burn.usesVectorDirection ? burn.burnType.ToDisplayName() : "Transfer";
        foreach (Transform child in nodeDirection.transform)
            if (child.name=="Dropdown") child.gameObject.SetActive(manual);
        Caption(returnFromNodes).text=nodeChanged ? "Review edits [F]" : "Back to review [F]";
        nodeUnits.gameObject.SetActive(manual);
        nodeUnits.interactable=burn!=null;
        fixedAmount.gameObject.SetActive(!manual);
        Caption(nodeUnits).text=UseDeltaV ? "Delta-v (m/s)" : "Duration (s)";
        ignitionLabel.text=nodeDraft.Timing==FleetTiming.AfterReceipt ? "After receipt (s)" : "Ignition delay (s)";
        updatingControls=true;
        double ignition=(burn?.burnTime ?? original.Epoch)-original.Epoch;
        SyncControl(0,free ? nodeDraft.Delay : ignition,free,preserve,recenter);
        SyncControl(1,manual ? nodeDraft.Amount : burn?.duration ?? 0,manual,preserve,recenter);
        updatingControls=false;
        resetNode.gameObject.SetActive(nodeChanged);
        acceptMinimum.gameObject.SetActive(review.BelowMinimum);
        nodeNote.rectTransform.sizeDelta=new Vector2(review.BelowMinimum ? 510 : 688,nodeNote.rectTransform.sizeDelta.y);
        nodeNote.rectTransform.anchoredPosition=new Vector2(review.BelowMinimum ? -193 : -104,-133);
        altitudeButton.gameObject.SetActive(manual && burn!=null &&
            nodeDraft.Direction is BurnType.Prograde or BurnType.Retrograde);
        angleToggle.interactable=burn!=null;
        nodeNote.color=error==null && !review.PreviewOnly && burn!=null ? FlightTheme.Muted : FlightTheme.Coral;
        nodeInfo.text=body ? body.name : "Spacecraft unavailable";
        if (burn==null)
        {
            HidePreviewOrbits();
            for(int i=0;i<metricNames.Length;i++) Metric(i,"","");
            nodeNote.text=error ?? review.Error ?? "Blocked for this spacecraft. Adjust the burn or reset.";
            return;
        }

        if (UseDeltaV) Metric(0,"Duration",$"{burn.duration:0.0###} s");
        else Metric(0,"Delta-v",$"{burn.predictedPropulsiveDeltaVMetersPerSecond:N3} m/s");
        Metric(1,"Fuel",body.UnlimitedPropellant ? "Unlimited" : $"{burn.predictedFuelUsedKg:N3} kg");
        DrawElements(burn);
        nodeNote.text=error!=null ? error+"   Last valid preview retained." :
            review.BelowMinimum ? "Preview only. Minimum burn is 0.02 s." :
            review.PreviewOnly ? "Preview only. "+review.Error :
            burn.ignitionErrorDegrees >= .05 ? ManeuverNodeUIController.TurnWarning(burn) :
            Ctx.GroundControl && nodeDraft.Flexible ? $"Estimated ignition in {TimeFormatUtils.FleetClock(ignition)}. Updated on upload." :
            !manual ? "Timing and duration are calculated for each spacecraft." :
            free && fine[0] ? "Fine timing spans 20 seconds." :
            free && review.CoastPeriod>0 && review.CoastPeriod<=DelayLimit-review.EarliestDelay ?
                $"One orbit takes {TimeFormatUtils.FleetClock(review.CoastPeriod)}." :
            $"Engine   {body.EffectiveThrustNewtons:G6} N   /   {body.ThrustScale:G4}x";
        DrawEditedOrbit(burn);
    }

    private void Metric(int i,string label,string value)
    {
        metricNames[i].text=label;
        metricValues[i].text=value;
    }

    private void ApplyNodeEdits()
    {
        if (!Visible) return;
        // Finish a typed edit before hiding the panel, even when F precedes UI deselection.
        foreach (var field in nodeInputs)
            if (field.isFocused) field.DeactivateInputField();
        var selected = proposedNodes[focusNode].body;
        var edits = nodeChanged ? nodeDraft : null;
        Hide();
        returnToReview(selected, edits);
    }

    private OrbitalParameters PostBurnOrbit(ManeuverNode burn)
    {
        var earth=Ctx.BodyService.CentralBody;
        return OrbitalCalculations.CalculateOrbitalParameters(earth.TotalMassKilograms,earth.state.position,
            burn.predictedPostBurnPosition,burn.predictedPostBurnVelocity);
    }

    private void DrawElements(ManeuverNode burn)
    {
        var earth=Ctx.BodyService.CentralBody;
        var p=burn.predictedPostBurnPosition;
        var v=burn.predictedPostBurnVelocity;
        var o=PostBurnOrbit(burn);
        Caption(angleToggle).text=angles ? "Show orbit" : "Show angles";
        if (!o.isValid)
        {
            for(int i=2;i<7;i++) Metric(i,"","");
            Metric(2,"Orbit","Unavailable");
            return;
        }
        bool closed=o.eccentricity<1 && o.apogeeRadius>0;
        if (!angles)
        {
            string ap=closed ? $"{OrbitalCalculations.RadialAltitudeKm(o.apogeeRadius,earth.radius):N1} km" : "Open";
            string period=closed ? TimeFormatUtils.FleetClock(o.orbitalPeriod) : "-";
            Metric(2,"Perigee",$"{OrbitalCalculations.RadialAltitudeKm(o.perigeeRadius,earth.radius):N1} km");
            Metric(3,"Apogee",ap);
            Metric(4,"Inclination",$"{o.inclination:F3}°");
            Metric(5,"Eccentricity",$"{o.eccentricity:F6}");
            Metric(6,"Period",period);
            return;
        }
        var r=p-earth.state.position;
        bool inclined=OrbitalCalculations.HasAscendingNode(o.inclination);
        string raan=inclined ? $"{o.RAAN:F3}°" : "-";
        string arg="-", anomaly="-";
        if (closed && !o.isCircular)
        {
            double nu=o.trueAnomaly*180/Math.PI;
            anomaly=$"{nu:F3}°";
            if (inclined)
            {
                arg=$"{OrbitalCalculations.ArgumentOfPerigeeDegrees(o,r,v):F3}°";
            }
        }
        Metric(2,"RAAN",raan);
        Metric(3,"Argument of perigee",arg);
        Metric(4,"True anomaly",anomaly);
        Metric(5,"Inclination",$"{o.inclination:F3}°");
        Metric(6,"Semi-major axis",closed ? $"{o.semiMajorAxis*SimulationUnits.KilometersPerUnit:N1} km" : "-");
    }

}
