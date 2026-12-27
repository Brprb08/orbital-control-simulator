using System;
using System.Globalization;
using TMPro;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.UI;

internal sealed partial class GroundTrackMap
{
    private sealed partial class FleetOperations
    {
        private readonly Slider[] nodeSliders=new Slider[2];
        private readonly TMP_InputField[] nodeInputs=new TMP_InputField[2];
        private readonly Button[] finer=new Button[2], decrease=new Button[2], increase=new Button[2];
        private readonly bool[] fine=new bool[2];
        private readonly string[] displayedValues=new string[2];
        private readonly TMP_Text[] locks=new TMP_Text[2], metricNames=new TMP_Text[7], metricValues=new TMP_Text[7];
        private TMP_Text nodeNote, nodeState, nodeIndex, ignitionLabel, nodeScope, fixedAmount;
        private Button nodeDirection, nodeUnits, orbitToggle, altitudeButton;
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
            var caption=map.Button(text,left+width/2,y,width,()=>click(),nodeBar);
            var b=caption.GetComponentInParent<Button>();
            ((RectTransform)b.transform).sizeDelta=new Vector2(width,44);
            b.navigation=new Navigation {mode=Navigation.Mode.None};
            b.image.color=new Color32(30,78,104,255);
            caption.fontSizeMax=18;
            caption.rectTransform.sizeDelta=new Vector2(width-10,40);
            return b;
        }

        private void BuildNodeEditor()
        {
            nodeDirection=NodeButton("Direction",-628,124,175,()=>ChangeDirection(nodeDirection));
            MarkDropdown(Caption(nodeDirection));
            nodeScope=Label("",-436,124,176,19,nodeBar);
            nodeScope.color=Accent;
            priorNode=NodeButton("Previous",-247,124,100,()=>FocusNode(-1));
            nodeInfo=Text(nodeBar,"",-10,137,250,21);
            nodeInfo.richText=false;
            nodeIndex=Text(nodeBar,"",-10,110,250,16);
            nodeIndex.color=Muted;
            nextNode=NodeButton("Next",128,124,82,()=>FocusNode(1));
            orbitToggle=NodeButton("Show all orbits",226,124,196,ToggleOrbitPreviews);
            returnFromNodes=NodeButton("Back to review [F]",438,124,190,ApplyNodeEdits);
            returnFromNodes.image.color=Active;
            var divider=new Color32(36,66,85,255);
            Strip(nodeBar,0,86,1256,1,divider);
            Strip(nodeBar,0,29,1,80,divider);
            Strip(nodeBar,0,-27,1256,1,divider);
            for(int i=0;i<2;i++) BuildNodeControl(i,i==0 ? -628 : 26);

            Label("After burn",-628,-72,111,19,nodeBar).color=Muted;
            Strip(nodeBar,-522,-72,1,48,divider);
            int[] edges={-502,-363,-242,-81,80,212,351,477};
            for(int i=0;i<7;i++)
            {
                float width=edges[i+1]-edges[i]-12;
                metricNames[i]=Label("",edges[i],-56,width,17,nodeBar);
                metricNames[i].color=Muted;
                metricValues[i]=Label("",edges[i],-86,width,20,nodeBar);
                if (i<2) metricValues[i].color=Accent;
            }
            angleToggle=NodeButton("Show angles",480,-72,148,()=>
            {
                angles=!angles;
                if (proposedNodes[focusNode].burn!=null) DrawElements(proposedNodes[focusNode].burn);
            });
            nodeState=Label("",-628,-133,170,17,nodeBar);
            nodeNote=Label("",-448,-133,688,18,nodeBar);
            resetNode=NodeButton("Reset edits",478,-133,150,ResetFocusedBurn);
            altitudeButton=NodeButton("Target altitude",264,-133,198,OpenAltitude);
            acceptMinimum=NodeButton("Use 0.02 s",78,-133,170,()=>SetAmount(true,.02));
            acceptMinimum.image.color=Active;
            BuildAltitudeCard();
        }

        private void BuildNodeControl(int slot,float x)
        {
            string name=slot==0 ? "Ignition delay" : "Duration";
            if (slot==0) ignitionLabel=Label(name+" (s)",x,47,151,19,nodeBar);
            else
            {
                fixedAmount=Label("Duration (s)",x,47,148,19,nodeBar);
                nodeUnits=NodeButton("Delta-v (m/s)",x,47,148,ChooseNodeUnits);
                MarkDropdown(Caption(nodeUnits));
            }
            var field=Box(nodeBar,name+" input",x+316,47,144,46);
            var bg=field.gameObject.AddComponent<Image>();
            bg.color=new Color32(20,60,82,255);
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
                if (ViewingNodes && holding && input.interactable) input.ActivateInputField();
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
            locks[slot]=Label("",x,0,602,18,nodeBar);
            locks[slot].color=Muted;

            var track=Box(nodeBar,name+" slider",x+301,0,602,38);
            track.gameObject.AddComponent<Image>().color=Color.clear;
            var rail=Strip(track,0,0,584,6,new Color32(36,78,102,255)).rectTransform;
            var fill=Strip(rail,0,0,0,0,new Color32(29,159,187,255)).rectTransform;
            var range=Box(track,"Travel",0,0,584,30);
            var handle=Box(range,"Handle",0,0,16,0);
            var grip=handle.gameObject.AddComponent<Image>();
            grip.color=Accent;
            var slider=nodeSliders[slot]=track.gameObject.AddComponent<Slider>();
            slider.handleRect=handle;
            slider.fillRect=fill;
            slider.targetGraphic=grip;
            slider.navigation=new Navigation {mode=Navigation.Mode.None};
            slider.onValueChanged.AddListener(raw=>
            {
                if (updatingControls || !holding || !ViewingNodes || !slider.interactable) return;
                double value=slot==1 && !fine[slot] ? Math.Exp(raw) : raw;
                int digits=slot==1 && UseDeltaV ? value<.01 ? 7 : 3 : 4;
                EditFocusedBurn(slot,Math.Clamp(Math.Round(value,digits),Minimum(slot),Maximum(slot)));
            });
        }

        private void ReadNodeInput(int slot,string raw,bool typing)
        {
            if (updatingControls || !holding || !ViewingNodes || !nodeInputs[slot].interactable) return;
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
            if (!ViewingNodes || !holding || !nodeInputs[slot].interactable) return;
            double value=slot==0 ? nodeDraft.Delay : nodeDraft.Amount;
            EditFocusedBurn(slot,Math.Clamp(Math.Round(value+Increment(slot)*sign,7),Minimum(slot),Maximum(slot)));
        }

        private void ChooseNodeUnits()
        {
            var burn=focusedResult.Node;
            if (burn==null || nodeDraft.IsTransfer) return;
            options.Add(("Delta-v (m/s)",()=>{ if (!UseDeltaV) SetAmount(false,burn.predictedPropulsiveDeltaVMetersPerSecond); }));
            options.Add(("Duration (s)",()=>{ if (UseDeltaV) SetAmount(true,burn.duration); }));
            OpenDropdown(nodeUnits,Caption(nodeUnits).text);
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
            nodeDraft=proposal.NodeDraft();
            nodeChanged=false;
            RefreshFocus();
        }

        private void RefreshFocus()
        {
            var body=proposedNodes[focusNode].body;
            if (nodeDraft.IsTransfer)
            {
                focusedResult=reviews.Find(r=>r.Body==body);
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
                    "Ignition locked to "+TimingLabel(nodeDraft.Timing).ToLowerInvariant()+".";
                return;
            }
            string step=Increment(slot).ToString("0.###",CultureInfo.InvariantCulture);
            Caption(decrease[slot]).text="-"+step;
            Caption(increase[slot]).text="+"+step;
            Caption(finer[slot]).text=fine[slot] ? "Full range" : "Fine";
            finer[slot].image.color=fine[slot] ? Active : Idle;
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
            nodeScope.text=manual ? recipients.Length>1 ? $"Editing all {recipients.Length}" : "Edit burn" : "Preview only";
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
            double ignition=(burn?.burnTime ?? proposal.Epoch)-proposal.Epoch;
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
            nodeNote.color=error==null && !review.PreviewOnly && burn!=null ? Muted : Coral;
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
                Ctx.GroundControl && nodeDraft.Flexible ? $"Estimated ignition in {FleetClock(ignition)}. Updated on upload." :
                !manual ? "Timing and duration are calculated for each spacecraft." :
                free && fine[0] ? "Fine timing spans 20 seconds." :
                free && review.CoastPeriod>0 && review.CoastPeriod<=DelayLimit-review.EarliestDelay ?
                    $"One orbit takes {FleetClock(review.CoastPeriod)}." :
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
            if (!ViewingNodes) return;
            // Finish a typed edit before hiding the panel, even when F precedes UI deselection.
            foreach (var field in nodeInputs)
                if (field.isFocused) field.DeactivateInputField();
            ReturnToReview();
            if (!nodeChanged) return;
            proposal.Direction=nodeDraft.Direction;
            Caption(reviewDirection).text=proposal.Direction.ToDisplayName();
            proposal.ByDuration=nodeDraft.ByDuration;
            SetUnits();
            fields[0].SetTextWithoutNotify(nodeDraft.Delay.ToString("G12",CultureInfo.InvariantCulture));
            fields[1].SetTextWithoutNotify(nodeDraft.Amount.ToString("G12",CultureInfo.InvariantCulture));
            StartReview();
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
                string period=closed ? FleetClock(o.orbitalPeriod) : "-";
                Metric(2,"Perigee",$"{OrbitalCalculations.RadialAltitudeKm(o.perigeeRadius,earth.radius):N1} km");
                Metric(3,"Apogee",ap);
                Metric(4,"Inclination",$"{o.inclination:F3}°");
                Metric(5,"Eccentricity",$"{o.eccentricity:F6}");
                Metric(6,"Period",period);
                return;
            }
            var r=p-earth.state.position;
            var h=math.normalizesafe(math.cross(r,v));
            bool inclined=math.lengthsq(h.xz)>1e-12;
            string raan=inclined ? $"{o.RAAN:F3}°" : "-";
            string arg="-", anomaly="-";
            if (closed && !o.isCircular)
            {
                double nu=o.trueAnomaly*180/Math.PI;
                anomaly=$"{nu:F3}°";
                if (inclined)
                {
                    var n=FleetEvents.Origin(h);
                    double latitude=Math.Atan2(math.dot(r,math.cross(h,n)),math.dot(r,n))*180/Math.PI;
                    arg=$"{(latitude-nu+720)%360:F3}°";
                }
            }
            Metric(2,"RAAN",raan);
            Metric(3,"Argument of perigee",arg);
            Metric(4,"True anomaly",anomaly);
            Metric(5,"Inclination",$"{o.inclination:F3}°");
            Metric(6,"Semi-major axis",closed ? $"{o.semiMajorAxis*SimulationUnits.KilometersPerUnit:N1} km" : "-");
        }

    }
}
