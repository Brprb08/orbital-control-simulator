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
        private readonly string[] displayedSeconds=new string[2];
        private readonly TMP_Text[] locks=new TMP_Text[2], metricNames=new TMP_Text[7], metricValues=new TMP_Text[7];
        private TMP_Text nodeNote, nodeState, nodeIndex, ignitionLabel, engineInfo;
        private Button resetNode, acceptMinimum, angleToggle, priorNode, nextNode;
        private bool angles, nodeChanged, updatingControls;
        private FleetCommand nodeDraft;
        private FleetCommand.Review focusedResult;
        private ProceduralLineRenderer editedOrbit;
        private Vector3[] orbitSamples;
        private const double DelayLimit=172800, DurationLimit=3600;
        private double MinimumSeconds(int slot) => slot==0 ? Math.Min(DelayLimit,focusedResult.EarliestDelay) : .02;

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
            nodeInfo=Label("",-628,124,396,23,nodeBar);
            nodeState=Label("",-218,124,194,18,nodeBar);
            priorNode=NodeButton("Previous",-6,124,108,()=>FocusNode(-1));
            nodeIndex=Text(nodeBar,"",151,124,92,17);
            nextNode=NodeButton("Next",200,124,78,()=>FocusNode(1));
            resetNode=NodeButton("Reset batch",298,124,126,ResetFocusedBurn);
            NodeButton("Apply to review [F]",438,124,190,ApplyNodeEdits).image.color=Active;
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
            nodeNote=Label("",-628,-133,944,18,nodeBar);
            engineInfo=Label("",322,-133,306,18,nodeBar);
            engineInfo.alignment=TextAlignmentOptions.MidlineRight;
            engineInfo.color=Muted;
            acceptMinimum=NodeButton("Use 0.02 s",480,-133,148,()=>EditFocusedBurn(1,.02));
            acceptMinimum.image.color=Active;
        }

        private void BuildNodeControl(int slot,float x)
        {
            string name=slot==0 ? "Ignition delay" : "Duration";
            var label=Label(name+" (s)",x,47,156,20,nodeBar);
            if (slot==0) ignitionLabel=label;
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
            Strip(track,0,0,586,5,new Color32(36,78,102,255));
            var range=Box(track,"Travel",0,0,584,30);
            var handle=Box(range,"Handle",0,0,16,0);
            var grip=handle.gameObject.AddComponent<Image>();
            grip.color=Accent;
            var slider=nodeSliders[slot]=track.gameObject.AddComponent<Slider>();
            slider.handleRect=handle;
            slider.targetGraphic=grip;
            slider.navigation=new Navigation {mode=Navigation.Mode.None};
            slider.onValueChanged.AddListener(raw=>
            {
                if (updatingControls || !holding || !ViewingNodes || !slider.interactable) return;
                double seconds=slot==1 && !fine[slot] ? Math.Exp(raw) : raw;
                double min=MinimumSeconds(slot);
                seconds=Math.Clamp(Math.Round(seconds,4),min,slot==0 ? DelayLimit : DurationLimit);
                EditFocusedBurn(slot,seconds);
            });
        }

        private void ReadNodeInput(int slot,string raw,bool typing)
        {
            if (updatingControls || !holding || !ViewingNodes || !nodeInputs[slot].interactable) return;
            // Losing focus on a rounded display must not change a delta-v order into a duration order.
            if (!typing && raw==displayedSeconds[slot]) return;
            // Keep intermediate keystrokes quiet while the previous preview is still valid.
            if (typing && (string.IsNullOrWhiteSpace(raw) || raw=="." ||
                (raw is "0." or "0") && (slot==1 || nodeDraft.Timing!=FleetTiming.AfterReceipt))) return;
            int preserve=typing ? slot : -1;
            if (!double.TryParse(raw,NumberStyles.Float,CultureInfo.InvariantCulture,out double seconds) ||
                !double.IsFinite(seconds))
            {
                ShowNodeEditor("Enter seconds using a decimal point.",preserve);
                return;
            }
            EditFocusedBurn(slot,seconds,preserve);
        }

        private void Nudge(int slot,int sign)
        {
            if (!ViewingNodes || !holding || !nodeInputs[slot].interactable) return;
            double increment=slot==0 ? fine[0] ? .1 : 1 : .001;
            double value=slot==0 ? nodeDraft.Delay : proposedNodes[focusNode].burn?.duration ?? nodeDraft.Amount;
            double min=MinimumSeconds(slot);
            EditFocusedBurn(slot,Math.Clamp(Math.Round(value+increment*sign,4),min,slot==0 ? DelayLimit : DurationLimit));
        }

        private void EditFocusedBurn(int slot,double seconds,int preserve=-1)
        {
            if (nodeDraft.IsTransfer || slot==0 && !nodeDraft.FreeTime) return;
            var currentBurn=proposedNodes[focusNode].burn;
            if (currentBurn!=null && !focusedResult.PreviewOnly &&
                Math.Abs(seconds-(slot==0 ? nodeDraft.Delay : currentBurn.duration))<1e-8)
            { ShowNodeEditor(preserve:preserve); return; }
            var candidate=nodeDraft.NodeDraft();
            if (slot==0) candidate.Delay=seconds;
            else { candidate.ByDuration=true; candidate.Amount=seconds; }
            var result=candidate.Preview(Ctx,proposedNodes[focusNode].body,allowMinimumPreview:slot==0);
            if (!result.CanInspect) { ShowNodeEditor(result.Error,preserve); return; }
            nodeDraft=candidate;
            nodeChanged=true;
            SetFocusResult(result,preserve);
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
            // Recompute on focus. Apply to review rechecks the entire batch before confirmation.
            SetFocusResult(nodeDraft.Preview(Ctx,body,allowMinimumPreview:true),recenter:true);
        }

        private void SetFocusResult(FleetCommand.Review result,int preserve=-1,bool recenter=false)
        {
            focusedResult=result;
            proposedNodes[focusNode]=(result.Body,result.CanInspect ? result.Node : null);
            ShowNodeEditor(preserve:preserve,recenter:recenter);
            ProjectNode();
        }

        private void SyncControl(int slot,double seconds,bool editable,int preserve,bool recenter)
        {
            var input=nodeInputs[slot];
            var slider=nodeSliders[slot];
            input.interactable=slider.interactable=editable;
            displayedSeconds[slot]=seconds.ToString("0.####",CultureInfo.InvariantCulture);
            if (preserve!=slot && input.text!=displayedSeconds[slot]) input.SetTextWithoutNotify(displayedSeconds[slot]);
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
            string step=slot==0 ? fine[0] ? "0.1" : "1" : "0.001";
            Caption(decrease[slot]).text="-"+step;
            Caption(increase[slot]).text="+"+step;
            Caption(finer[slot]).text=fine[slot] ? "Full range" : "Fine";
            finer[slot].image.color=fine[slot] ? Active : Idle;
            if (slot==1 && !fine[slot])
            {
                // Cover the entire allowed burn range while retaining short-burn precision.
                slider.minValue=Mathf.Log(.02f);
                slider.maxValue=Mathf.Log((float)DurationLimit);
                slider.SetValueWithoutNotify(Mathf.Log((float)Math.Max(.02,seconds)));
                return;
            }

            // The range stays fixed during a drag. Typed values can move it to a later revolution.
            double min=MinimumSeconds(slot);
            double max=slot==0 ? DelayLimit : DurationLimit;
            double coast=focusedResult.CoastPeriod>0 ? focusedResult.CoastPeriod : 12000;
            double span=Math.Min(max-min,fine[slot] ? slot==0 ? 20 : .1 : coast);
            if (recenter || seconds<slider.minValue-.0001 || seconds>slider.maxValue+.0001)
            {
                double start=fine[slot] ? seconds-span/2 : seconds<=min+span ? min : seconds-span/2;
                start=Math.Clamp(start,min,Math.Max(min,max-span));
                slider.minValue=(float)start;
                slider.maxValue=(float)(start+span);
            }
            slider.SetValueWithoutNotify((float)seconds);
        }

        private void ShowNodeEditor(string error=null,int preserve=-1,bool recenter=false)
        {
            var (body,burn)=proposedNodes[focusNode];
            var review=focusedResult;
            bool manual=!nodeDraft.IsTransfer;
            bool free=nodeDraft.FreeTime;
            ignitionLabel.text=nodeDraft.Timing==FleetTiming.AfterReceipt ? "After receipt (s)" : "Ignition delay (s)";
            updatingControls=true;
            double ignition=(burn?.burnTime ?? proposal.Epoch)-proposal.Epoch;
            SyncControl(0,free ? nodeDraft.Delay : ignition,free,preserve,recenter);
            SyncControl(1,burn?.duration ?? (nodeDraft.ByDuration ? nodeDraft.Amount : 0),manual,preserve,recenter);
            updatingControls=false;
            resetNode.gameObject.SetActive(nodeChanged);
            acceptMinimum.gameObject.SetActive(review.BelowMinimum);
            engineInfo.gameObject.SetActive(!review.BelowMinimum);
            angleToggle.interactable=burn!=null;
            nodeNote.color=error==null && !review.PreviewOnly && burn!=null ? Muted : Coral;
            if (burn==null)
            {
                if (editedOrbit) editedOrbit.gameObject.SetActive(false);
                nodeInfo.text=body ? body.name : "Spacecraft unavailable";
                for(int i=0;i<metricNames.Length;i++) Metric(i,"","");
                engineInfo.text="";
                nodeNote.text=error ?? review.Error ?? "Blocked for this spacecraft. Adjust the batch or reset.";
                return;
            }

            nodeInfo.text=$"{body.name}    /    {(burn.usesVectorDirection ? "Transfer vector" : burn.burnType.ToDisplayName())}";
            if (nodeDraft.Timing==FleetTiming.AfterReceipt) nodeInfo.text+=$"    ~+{ignition:0.##} s";
            engineInfo.text=$"Engine    {body.EffectiveThrustNewtons:N1} N    /    {body.ThrustScale:G4}x";
            Metric(0,"Delta-v",$"{burn.predictedPropulsiveDeltaVMetersPerSecond:N3} m/s");
            Metric(1,"Fuel",$"{burn.predictedFuelUsedKg:N3} kg");
            DrawElements(burn);
            string scope=recipients.Length>1 ? $"Edits apply to all {recipients.Length} spacecraft." : "";
            nodeNote.text=error!=null ? error+"   Last valid preview retained." :
                review.PreviewOnly ? "Preview only. "+review.Error :
                !manual ? "Reference transfer timing and duration are calculated for each spacecraft." :
                Ctx.GroundControl && nodeDraft.Flexible ? "Ignition is estimated until upload. "+scope :
                free && fine[0] ? "Fine timing spans 20 seconds. "+scope :
                free && review.CoastPeriod>0 && review.CoastPeriod<=DelayLimit-review.EarliestDelay ?
                    $"One orbit spans {FleetClock(review.CoastPeriod)}. "+scope :
                free ? "Enter a delay of up to 48 hours. "+scope :
                scope;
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
            int page=reviewPage;
            ReturnToReview();
            if (!nodeChanged) return;
            proposal.ByDuration=nodeDraft.ByDuration;
            SetUnits();
            fields[0].SetTextWithoutNotify(nodeDraft.Delay.ToString("G12",CultureInfo.InvariantCulture));
            fields[1].SetTextWithoutNotify(nodeDraft.Amount.ToString("G12",CultureInfo.InvariantCulture));
            StartReview();
            reviewPage=page;
            DrawReview();
        }

        private void DrawElements(ManeuverNode burn)
        {
            var earth=Ctx.BodyService.CentralBody;
            var p=burn.predictedPostBurnPosition;
            var v=burn.predictedPostBurnVelocity;
            var o=OrbitalCalculations.CalculateOrbitalParameters(earth.TotalMassKilograms,earth.state.position,p,v);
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
                double km=SimulationUnits.KilometersPerUnit;
                string ap=closed ? $"{(o.apogeeRadius-earth.radius)*km:N1} km" : "Open";
                string period=closed ? FleetClock(o.orbitalPeriod) : "-";
                Metric(2,"Perigee",$"{(o.perigeeRadius-earth.radius)*km:N1} km");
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

        private void DrawEditedOrbit(ManeuverNode burn)
        {
            if (!editedOrbit)
            {
                var go=new GameObject("Proposed post-burn orbit");
                go.transform.SetParent(Ctx.TrajectoryRenderer ? Ctx.TrajectoryRenderer.transform : nodeLayer,false);
                editedOrbit=go.AddComponent<ProceduralLineRenderer>();
                editedOrbit.SetScreenSpaceLineWidth(2.5f);
                editedOrbit.SetLineColor("#FFB740");
            }
            var earth=Ctx.BodyService.CentralBody;
            bool bound=TrajectoryConicSampler.TrySampleBoundOrbit(burn.predictedPostBurnPosition,
                burn.predictedPostBurnVelocity,earth.state.position,earth.TotalMassKilograms,256,
                out var points,earth.radius,orbitSamples);
            editedOrbit.gameObject.SetActive(bound);
            if (bound)
            {
                orbitSamples=points;
                editedOrbit.UpdateLine(points,smoothClosedLoop:true);
                editedOrbit.SetVisibility(true);
            }
            else nodeNote.text+="   /   No closed orbit";
        }
    }
}
