using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

internal sealed partial class GroundTrackMap
{
    private sealed partial class FleetOperations
    {
        private readonly HashSet<NBody> chosen=new();
        private readonly HashSet<NBody> liveBodies=new();
        private TMP_Text selectedCount, commandTitle, commandInfo, commandSummary, commandRange;
        private Button commandButton, clearSelection, matchSelection, historyButton, ordersButton;
        private Button submit, earlier, later, units, timing, expiry, priority, reviewFilter;
        private Button enginePreset;
        private TMP_Text enginePresetLabel;
        private GroundUplinks.Coordination coordination;
        private bool customExpiry;
        private double forecastEnd;
        private TMP_Text timingNote;
        private RectTransform commandPanel;
        private readonly TMP_InputField[] fields=new TMP_InputField[4];
        private readonly TMP_Text[] fieldNames=new TMP_Text[4];
        private readonly TMP_Text[] reviewNames=new TMP_Text[9], reviewValues=new TMP_Text[9];
        private readonly List<FleetCommand.Review> reviews=new();
        // Filtering only changes the table. Approval always uses the full reviewed set.
        private readonly List<FleetCommand.Review> exceptions=new();
        private bool blockedOnly;
        private List<FleetCommand.Review> VisibleReviews => blockedOnly ? exceptions : reviews;
        private FleetCommand proposal;
        private NBody[] recipients;
        private int reviewPage, ready;
        private bool holding, computing, reviewed, inspectOutbox;
        private double totalFuel;
        private Button viewNodes, backToSpacing, reviewDirection;
        private NBody lastPreview;
        private readonly Button[] reviewRows=new Button[9];
        private bool pendingReview;
        private float reviewDue;

        private readonly TMP_Text[,] burnCells=new TMP_Text[9,6];
        private readonly TMP_Text[] burnHeaders=new TMP_Text[7];
        private readonly Button[] lowerValue=new Button[3], raiseValue=new Button[3];

        private void BuildReviewTable(RectTransform card)
        {
            string[] captions={"Spacecraft","Contact","Ignition from now","Duration","Delta-v","Fuel","Perigee / apogee"};
            int[] x={-648,-401,-231,0,125,255,379,660};
            for(int j=0;j<captions.Length;j++)
            {
                burnHeaders[j]=Label(captions[j],x[j],102,x[j+1]-x[j]-8,17,card);
                burnHeaders[j].color=Muted;
            }
            for(int i=0;i<reviewNames.Length;i++)
            {
                var line=Box(card,"Review row",0,63-i*42,1328,40);
                line.gameObject.AddComponent<Image>().color=i%2==0 ? FlightTheme.Shelf : FlightTheme.Surface;
                int row=i;
                var button=reviewRows[i]=line.gameObject.AddComponent<Button>();
                button.targetGraphic=line.GetComponent<Image>();
                var colors=button.colors;
                colors.colorMultiplier=1.5f;
                colors.normalColor=colors.selectedColor=new Color(.67f,.67f,.67f);
                colors.highlightedColor=Color.white;
                button.colors=colors;
                button.navigation=new Navigation {mode=Navigation.Mode.None};
                button.onClick.AddListener(()=>ViewNodes(VisibleReviews[reviewPage*reviewNames.Length+row].Body));
                reviewNames[i]=Label("",x[0],0,x[1]-x[0]-12,19,line);
                reviewValues[i]=Label("",x[1],0,1045,19,line);
                for(int j=1;j<captions.Length;j++)
                    burnCells[i,j-1]=Label("",x[j],0,x[j+1]-x[j]-8,18,line);
            }
        }

        private string IgnitionTime(ManeuverNode node)
        {
            double seconds=Math.Round(node.burnTime-proposal.Epoch,4);
            if (proposal.MaintainSpacing) return FleetClock(seconds);
            if (seconds<60) return $"+{seconds:0.####} s";
            return $"+{(int)(seconds/3600):00}:{(int)(seconds/60)%60:00}:{seconds%60:00.####}";
        }

        private void DrawReviewRow(int i,FleetCommand.Review row)
        {
            reviewNames[i].text=row.Body ? row.Body.name : "Removed";
            reviewRows[i].enabled=reviewed && row.CanInspect;
            reviewNames[i].color=reviewRows[i].enabled ? Accent : Muted;
            bool metrics=row.Error==null && row.Node!=null;
            reviewValues[i].gameObject.SetActive(!metrics);
            for(int j=0;j<6;j++) burnCells[i,j].gameObject.SetActive(metrics && (j!=0 || Ctx.GroundControl || proposal.MaintainSpacing));
            if (!metrics)
            {
                reviewValues[i].text=row.Error ?? row.Description;
                reviewValues[i].color=row.IsLeader || row.InSlot ? Accent : row.Error==null ? Green : new Color32(255,164,135,255);
                return;
            }
            if (Ctx.GroundControl) burnCells[i,0].text="";
            burnCells[i,1].text=row.AwaitPass ? "Await pass" :
                (row.Estimated ? "~" : "")+IgnitionTime(row.Node)+(row.Second!=null ? " & "+IgnitionTime(row.Second) : "");
            double error = Math.Max(row.Node.ignitionErrorDegrees, row.Second?.ignitionErrorDegrees ?? 0);
            if (error >= .05 && !row.AwaitPass)
                burnCells[i,1].text = $"<color=#FFC166>{IgnitionTime(row.Node)}  /  {error:0.#}° off</color>";
            burnCells[i,2].text=$"{row.Node.duration+(row.Second?.duration ?? 0):0.0###} s";
            burnCells[i,3].text=$"{row.Cost:N3} m/s";
            burnCells[i,4].text=row.Body && row.Body.UnlimitedPropellant ? "Unlimited" : $"{row.Fuel:N3} kg";
            burnCells[i,5].text=row.Orbit;
            burnCells[i,5].color=row.Crossing ? Coral : burnCells[i,4].color;
        }

        private void NudgeCommand(int slot,int sign)
        {
            if (!holding || !fields[slot].isActiveAndEnabled ||
                !double.TryParse(fields[slot].text,NumberStyles.Float,CultureInfo.InvariantCulture,out var value) ||
                !double.IsFinite(value)) return;
            bool engine=proposal.Action==FleetCommand.Kind.Engine;
            double step=engine ? slot==2 ? .01 : slot==0 && value<1 ? .001 : 1 :
                slot==1 ? proposal.ByDuration ? .001 : .1 : slot==2 ? .1 : 1;
            double min=slot==2 && !engine ? -360 : slot==1 && !engine && proposal.ByDuration ? .02 : 0;
            fields[slot].text=Math.Max(min,Math.Round(value+sign*step,9)).ToString("0.#########",CultureInfo.InvariantCulture);
        }

        private void PositionCommandField(int slot,float x)
        {
            var rect=(RectTransform)fields[slot].transform;
            rect.anchoredPosition=new Vector2(x,211);
            fieldNames[slot].rectTransform.anchoredPosition=new Vector2(x,257);
            lowerValue[slot].GetComponent<RectTransform>().anchoredPosition=new Vector2(x-108,211);
            raiseValue[slot].GetComponent<RectTransform>().anchoredPosition=new Vector2(x+108,211);
        }

        private void SyncCommandFields()
        {
            for(int i=0;i<3;i++)
            {
                bool show=fields[i].gameObject.activeSelf;
                lowerValue[i].gameObject.SetActive(show);
                raiseValue[i].gameObject.SetActive(show);
            }
            bool angle=proposal.Timing==FleetTiming.Position;
            bool receipt=proposal.Timing==FleetTiming.Receipt;
            bool engine=proposal.Action==FleetCommand.Kind.Engine;
            enginePreset.gameObject.SetActive(engine);
            enginePresetLabel.gameObject.SetActive(engine);
            if (engine) SyncEnginePreset();
            PositionCommandField(0,engine ? -42 : -532);
            PositionCommandField(1,engine ? 245 : receipt ? -532 : -245);
            PositionCommandField(2,engine ? 532 : 42);
            ((RectTransform)units.transform).anchoredPosition=new Vector2(angle ? 307 : receipt ? -274 : 13,211);
        }

        private void BuildCommands()
        {
            matchSelection=ActionButton("Select matches",-293,-385,232,()=> {
                foreach (var e in entries) chosen.Add(e.Body);
                Refresh();
            },50);
            matchSelection.image.color=FlightTheme.Active;
            clearSelection=ActionButton("Clear",-424,-385,110,()=>{ chosen.Clear(); Refresh(); },50);
            selectedCount=Label("",Left,-457,1032,19);
            selectedCount.color=Accent;
            commandButton=ActionButton("Command",-42,-385,282,ChooseCommand,50);
            commandButton.image.color=Active;
            ordersButton=ActionButton("Flight plan",310,-289,215,()=>ShowLog(false),48);
            historyButton=ActionButton("History",543,-289,215,()=>ShowLog(true),48);
            ordersButton.image.color=historyButton.image.color=FlightTheme.Control;

            BuildActivity();
            commandPanel=Box(board,"Command review",0,0,6000,4000);
            commandPanel.gameObject.AddComponent<Image>().color=new Color32(1,9,19,233);
            var card=Box(commandPanel,"Review",0,0,1430,870);
            card.gameObject.AddComponent<Image>().color=FlightTheme.Surface;
            commandTitle=Label("",-664,375,1110,28,card);
            commandTitle.color=Accent;
            commandInfo=Label("",-664,319,1328,19,card);
            Button Control(string label,float x,float y,float width,Action click)
            {
                var b=map.Button(label,x,y,width,()=>click(),card).GetComponentInParent<Button>();
                b.navigation=new Navigation {mode=Navigation.Mode.None};
                b.image.color=FlightTheme.Control;
                return b;
            }
            priority=Control("",-170,211,388,()=>
            {
                proposal.PreferEarlier=!proposal.PreferEarlier;
                ConfigureTiming(proposal.Timing);
                StartReview();
            });
            priority.gameObject.SetActive(false);
            reviewDirection=Control("Burn direction",-536,378,256,()=>ChangeDirection(reviewDirection));
            MarkDropdown(Caption(reviewDirection));
            timing=Control("Simultaneous",-469,319,390,ChooseTiming);
            expiry=Control("Expires   /   Never",375,378,250,ChooseExpiry);
            MarkDropdown(Caption(expiry));
            MarkDropdown(Caption(timing));
            MarkDropdown(Caption(commandButton));
            enginePresetLabel=Text(card,"Engine preset",-443,257,442,17);
            enginePresetLabel.color=Muted;
            enginePreset=Control(EnginePresets.Custom,-443,211,442,ChooseEnginePreset);
            MarkDropdown(Caption(enginePreset));
            timingNote=Label("",-245,319,908,18,card);
            Control("Close",596,378,136,()=>EndCommands());
            for(int i=0;i<4;i++)
            {
                int x=i==3 ? 400 : -664+i*287;
                fieldNames[i]=Label("",x,260,268,17,card);
                fieldNames[i].color=Muted;
                fieldNames[i].alignment=TextAlignmentOptions.Center;
                float width=i==3 ? 264 : 150;
                var field=Box(card,"Command input "+i,x+132,211, width,52);
                if(i<3)
                {
                    int slot=i;
                    Button Step(int sign)
                    {
                        var button=Control(sign<0 ? "-" : "+",0,211,48,()=>{});
                        button.name=(sign<0 ? "Decrease" : "Increase")+" command "+slot;
                        button.gameObject.AddComponent<HoldRepeatButton>().Configure(()=>NudgeCommand(slot,sign));
                        return button;
                    }
                    lowerValue[i]=Step(-1);
                    raiseValue[i]=Step(1);
                }
                if (i==3)
                {
                    field.anchoredPosition=new Vector2(532,319);
                    fieldNames[i].gameObject.SetActive(false);
                    field.gameObject.SetActive(false);
                }
                var bg=field.gameObject.AddComponent<Image>();
                bg.color=FlightTheme.Field;
                var area=Box(field,"Viewport",0,0,width-12,48);
                area.gameObject.AddComponent<RectMask2D>();
                var input=Text(area,"",0,0,width-12,21);
                input.enableAutoSizing=false;
                input.fontSize=21;
                input.overflowMode=TextOverflowModes.Overflow;
                var f=fields[i]=CreateInput(field,area,bg,input);
                if (i<3) PositionCommandField(i,x+132);
                f.characterLimit=16;
                f.onFocusSelectAll=true;
                f.onSubmit.AddListener(_=>{ if (holding && f.interactable) f.ActivateInputField(); });
                f.onValueChanged.AddListener(_=>{
                    if (!holding) return;
                    if (proposal.Action==FleetCommand.Kind.Engine) SyncEnginePreset();
                    InvalidateReview();
                    pendingReview=true;
                    reviewDue=Time.unscaledTime+.22f;
                    commandSummary.text="Updating preview...";
                });
                f.onEndEdit.AddListener(_=>{ if (holding && pendingReview) StartReview(); });
            }
            units=Control("Use seconds",307,211,206,SwitchReviewUnits);
            viewNodes=Control("Edit burn in 3D",550,211,228,()=>ViewNodes());
            viewNodes.image.color=Active;
            backToSpacing=Control("Back to preview",-536,210,256,BackToSpacing);
            BuildNodeView();
            commandSummary=Label("",-664,148,1328,19,card);
            Strip(card,0,126,1328,1,FlightTheme.Line);
            BuildReviewTable(card);
            earlier=Control("Previous page",-563,-363,202,()=>{reviewPage--;DrawReview();});
            later=Control("Next page",-154,-363,182,()=>{reviewPage++;DrawReview();});
            commandRange=Text(card,"",-353,-363,194,18);
            reviewFilter=Control("Show blocked",78,-363,246,()=>
            {
                blockedOnly=!blockedOnly;
                reviewPage=0;
                DrawReview();
            });
            submit=Control("Confirm",444,-363,440,Submit);
            submit.image.color=Active;
            commandPanel.gameObject.SetActive(false);
        }

        private IEnumerable<Entry> Members(Item item) => entries.Where(e=>e.Group==item.Key ||
            e.Member && e.Plane==item.Key);

        private void ToggleRow(int index)
        {
            int where=pageIndex*rows.Length+index;
            if (where>=items.Count) return;
            var item=items[where];
            if (item.Craft!=null)
            {
                var b=item.Craft.Body;
                if (!chosen.Remove(b)) chosen.Add(b);
            }
            else
            {
                bool remove=Members(item).All(e=>chosen.Contains(e.Body));
                foreach (var e in Members(item))
                    if (remove) chosen.Remove(e.Body); else chosen.Add(e.Body);
            }
            Refresh();
        }

        private void DrawSelection(Row row,Item item)
        {
            int count=item.Craft!=null ? chosen.Contains(item.Craft.Body) ? 1 : 0 :
                Members(item).Count(e=>chosen.Contains(e.Body));
            row.Tick.gameObject.SetActive(count>0 && count>=item.Total);
            row.Mark.color=count==0 ? FlightTheme.Surface : count<item.Total ? Muted : Active;
        }

        private void UpdateSelection()
        {
            liveBodies.Clear();
            foreach(var e in all) liveBodies.Add(e.Body);
            chosen.RemoveWhere(b=>!liveBodies.Contains(b));
            int hidden=chosen.Count-entries.Count(e=>chosen.Contains(e.Body));
            selectedCount.text=hidden>0 ? $"{hidden} selected outside this filter. Check recipients before sending." : "";
            selectedCount.gameObject.SetActive(hidden>0 && Time.unscaledTime>=noticeUntil);
            Caption(matchSelection).text=groupKey!=null && filter==0 && query.text.Trim().Length==0 && current?.Member &&
                current.Group==groupKey ? "Select constellation" : "Select matches";
            matchSelection.interactable=entries.Count>0;
            clearSelection.gameObject.SetActive(chosen.Count>0);
            commandButton.interactable=(chosen.Count>0 || current!=null) && !confirmRules;
            Caption(commandButton).text=chosen.Count>0 ? $"Choose command ({chosen.Count})" : "Choose command";
            bool inspected=current!=null && !confirmRules;
            bool hasUpload=inspected && Ctx.Uplinks.First(current.Body)!=null;
            inspectOutbox=tab==7 || tab==0 && inspected && hasUpload && current.Node==null;
            bool showOrders=inspected && (inspectOutbox ? hasUpload : current.Node!=null || tab==5);
            bool showHistory=inspected && (current.Body.CommandHistory.Count>0 || tab is 5 or 7);
            historyButton.gameObject.SetActive(showHistory);
            ordersButton.gameObject.SetActive(showOrders);
            Caption(ordersButton).text=inspectOutbox ? "Outbox" : "Flight plan";
            if (showOrders || showHistory)
            {
                bool both=showOrders && showHistory;
                foreach(var button in new[]{ordersButton,historyButton})
                {
                    var rect=(RectTransform)button.transform;
                    rect.sizeDelta=new Vector2(both ? 215 : 448,48);
                    rect.anchoredPosition=new Vector2(!both ? 534 : button==ordersButton ? 417.5f : 650.5f,-289);
                }
            }
        }

        private void ShowLog(bool history)
        {
            var b=current.Body;
            if (!history && inspectOutbox) { ShowOutbox(b); return; }
            if (history)
                foreach (string line in b.CommandHistory.Reverse()) options.Add((line,()=>{}));
            else if (Ctx.ManeuverNodeManager)
                foreach (var n in Ctx.ManeuverNodeManager.OrdersFor(b))
                    options.Add(($"{(n.usesVectorDirection ? "Vector" : n.burnType.ToDisplayName())}   /   T+{n.burnTime:F2}s   /   {n.duration:F3} s",()=>{}));
            string note=history ? "Last 32 events. Uplink entries are ground station records. Only an acknowledgement confirms receipt." : $"Simulation time   T+{now:F2}s";
            OpenMenu(b.name,options.Count==0 ? history ? "No command history" : "No scheduled burns" : note);
        }

        private void ChooseCommand()
        {
            recipients=chosen.Count>0 ? all.Where(e=>chosen.Contains(e.Body)).Select(e=>e.Body).ToArray() :
                new[]{current.Body};
            if (chosen.Count>0 && recipients.Length>entries.Count(e=>chosen.Contains(e.Body)))
            {
                var visible=entries.Where(e=>chosen.Contains(e.Body)).Select(e=>e.Body).ToArray();
                if (visible.Length>0) options.Add(($"Only visible matches ({visible.Length})",()=>{ recipients=visible; CommandOptions(); }));
                options.Add(($"All selected ({recipients.Length})",CommandOptions));
                OpenMenu("Check recipients",$"{recipients.Length-visible.Length} selected spacecraft are outside this filter.");
                return;
            }
            CommandOptions();
        }

        private void CommandOptions()
        {
            options.Add(("Schedule maneuver",ChooseDirection));
            if (current?.Body && recipients.Any(b=>b!=current.Body))
            {
                options.Add(("Match reference orbit",()=>
                {
                    var leader=current.Body;
                    bool layout=recipients.Any(b=>b!=leader && FormationTransfer.Shared(Ctx,leader,b,out _));
                    BeginCommands(new FleetCommand { Reference=leader,
                        Timing=layout ? FleetTiming.Formation : FleetTiming.ReferenceAltitude });
                }));
            }
            options.Add(("Set attitude",ChoosePointing));
            if (Ctx.CanEditEngines)
                options.Add(("Configure propulsion",()=>BeginCommands(new FleetCommand { Action=FleetCommand.Kind.Engine })));
            options.Add(("Cancel scheduled burns",()=>BeginCommands(new FleetCommand { Action=FleetCommand.Kind.Cancel })));
            OpenMenu($"Command   /   {recipients.Length} spacecraft","Review each spacecraft before confirming. No changes yet.");
        }

        private void DirectionOptions(Action<BurnType> select)
        {
            foreach (BurnType direction in Enum.GetValues(typeof(BurnType)))
                options.Add((direction.ToDisplayName(),()=>select(direction)));
        }

        private void ChooseDirection()
        {
            // A 1 m/s default can be shorter than one physics step on a light craft.
            // Start a new order at the minimum duration and preview each craft's delta-v.
            bool useDuration=recipients.Any(b=>b && b.FullThrustAccelerationMetersPerSecondSquared*
                BodyRuntimeCoordinator.BaseSimulationStep>=1);
            DirectionOptions(direction=>BeginCommands(new FleetCommand {Direction=direction, ByDuration=useDuration}));
            OpenMenu("Maneuver direction","Each satellite uses its own orbital frame.");
        }

        private void ChangeDirection(Button anchor)
        {
            var draft=ViewingNodes ? nodeDraft : proposal;
            if (draft.IsTransfer) return;
            DirectionOptions(direction=>
            {
                if (draft.Direction==direction) return;
                draft.Direction=direction;
                if (ViewingNodes)
                {
                    nodeChanged=true;
                    RefreshFocus();
                }
                else
                {
                    Caption(reviewDirection).text=direction.ToDisplayName();
                    StartReview();
                }
            });
            OpenDropdown(anchor,draft.Direction.ToDisplayName());
        }

        private void ChoosePointing()
        {
            foreach (AttitudeController.PointingMode mode in Enum.GetValues(typeof(AttitudeController.PointingMode)))
                if (mode!=AttitudeController.PointingMode.Manual)
                    options.Add((mode.ToDisplayName(),()=>BeginCommands(new FleetCommand {Action=FleetCommand.Kind.Point,Pointing=mode})));
            OpenMenu("Pointing mode","Inertial uses each spacecraft's configured direction.");
        }

        private void SyncEnginePreset()
        {
            bool Read(int i,out float value)=>float.TryParse(fields[i].text,NumberStyles.Float,
                CultureInfo.InvariantCulture,out value);
            int index=Read(0,out var thrust) && Read(1,out var isp) ? EnginePresets.SelectedIndex(thrust,isp) : 0;
            Caption(enginePreset).text=index==0 ? EnginePresets.Custom : EnginePresets.Choices[index-1].Name;
        }

        private void ChooseEnginePreset()
        {
            options.Add((EnginePresets.Custom,()=>
            {
                Caption(enginePreset).text=EnginePresets.Custom;
                fields[0].ActivateInputField();
            }));
            foreach (var preset in EnginePresets.Choices)
                options.Add((preset.Name,()=>
                {
                    // Update the draft as a pair. Only Confirm sends the reviewed values.
                    fields[0].SetTextWithoutNotify(preset.Thrust.ToString("R",CultureInfo.InvariantCulture));
                    fields[1].SetTextWithoutNotify(preset.Isp.ToString("R",CultureInfo.InvariantCulture));
                    SyncEnginePreset();
                    StartReview();
                }));
            OpenDropdown(enginePreset,Caption(enginePreset).text);
        }

        private FleetCommand.Review PreviewRow(NBody selected)
        {
            int start=reviewPage*reviewNames.Length;
            var preferred=selected ? selected : lastPreview ? lastPreview : current?.Body;
            FleetCommand.Review first=null;
            var rows=VisibleReviews;
            for (int i=start;i<rows.Count && i<start+reviewNames.Length;i++)
            {
                var row=rows[i];
                if (!row.CanInspect) continue;
                if (row.Body==preferred) return row;
                first??=row;
            }
            return first ?? reviews.Find(row=>row.CanInspect);
        }

        private void SwitchReviewUnits()
        {
            // Match the same spacecraft that Edit burn in 3D would open.
            var node=PreviewRow(null)?.Node;
            proposal.ByDuration=!proposal.ByDuration;
            if (node!=null)
            {
                double amount=proposal.ByDuration ? node.duration : node.predictedPropulsiveDeltaVMetersPerSecond;
                fields[1].SetTextWithoutNotify(amount.ToString("G12",CultureInfo.InvariantCulture));
            }
            SetUnits();
            StartReview();
        }

        private void SetUnits()
        {
            fieldNames[1].text=proposal.ByDuration ? "Burn duration (s)" : "Delta-v (m/s)";
            Caption(units).text=proposal.ByDuration ? "Use delta-v" : "Use seconds";
        }

        private void BeginCommands(FleetCommand command,FleetOperation retry=null)
        {
            bool maintenance=command.MaintainSpacing;
            if (Ctx.TimeController.IsPlanningHeld!=maintenance || recipients.Length==0) return;
            var first=recipients.FirstOrDefault(b=>b);
            if (!first) return;
            if (!maintenance) Ctx.TimeController.BeginPlanningHold();
            backToSpacing.gameObject.SetActive(maintenance);
            holding=true;
            commandTitle.rectTransform.anchoredPosition=new Vector2(-109,375);
            commandTitle.rectTransform.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal,1110);
            blockedOnly=false;
            exceptions.Clear();
            proposal=command;
            lastPreview=null;
            reviewPage=0;
            compareOrbits=false;
            priority.gameObject.SetActive(false);
            customExpiry=false;
            coordination=null;
            expiry.gameObject.SetActive(false);
            fields[3].gameObject.SetActive(false);
            fields[3].SetTextWithoutNotify("1800");
            if (retry==null && Ctx.GroundControl && command.Action==FleetCommand.Kind.Burn && command.Timing==FleetTiming.Simultaneous)
                command.Timing=FleetTiming.Receipt;
            proposal.Epoch=Ctx.BodyRuntimeCoordinator.SimulationTimeSeconds;
            commandPanel.gameObject.SetActive(true);
            bool burn=command.Action==FleetCommand.Kind.Burn;
            bool engine=command.Action==FleetCommand.Kind.Engine;
            string title=command.Action switch {
                FleetCommand.Kind.Burn=>command.Direction.ToDisplayName()+" burn",
                FleetCommand.Kind.Engine=>"Propulsion settings",
                FleetCommand.Kind.Point=>"Pointing   /   "+command.Pointing.ToDisplayName(),
                _=>"Cancel entire burn queues"
            };
            commandTitle.text=$"{title}     /     {recipients.Length} spacecraft     /     {PlanningStatus}";
            commandInfo.text=burn ? "Start after the last queued burn. Results show duration, delta-v, fuel used and predicted perigee / apogee." :
                engine ? "Start from the first spacecraft or choose a preset. Confirm to copy all three values to every ready spacecraft." :
                "Only ready spacecraft will receive the command. Blocked spacecraft keep their current settings and schedules.";
            for(int i=0;i<3;i++)
            {
                bool show=engine || burn && !maintenance && i<2;
                fields[i].gameObject.SetActive(show);
                fieldNames[i].gameObject.SetActive(show);
            }
            reviewDirection.gameObject.SetActive(burn && !command.IsTransfer);
            Caption(reviewDirection).text=command.Direction.ToDisplayName();
            viewNodes.gameObject.SetActive(burn);
            Caption(viewNodes).text=command.IsTransfer ? "Preview in 3D" : "Edit burn in 3D";
            timing.gameObject.SetActive(burn && !maintenance);
            timingNote.gameObject.SetActive(burn && !maintenance);
            commandInfo.gameObject.SetActive(!burn || maintenance);
            units.gameObject.SetActive(burn && !maintenance);
            if (maintenance)
            {
                SyncCommandFields();
                LoadSpacingReview();
                return;
            }
            fieldNames[0].text=burn ? "Delay from now (s)" : "Thrust (N)";
            if (burn) SetUnits();
            else fieldNames[1].text="Specific impulse (s)";
            fieldNames[2].text="Thrust multiplier";
            fields[0].SetTextWithoutNotify(burn ? "60" : first.EngineThrustNewtons.ToString("R",CultureInfo.InvariantCulture));
            fields[1].SetTextWithoutNotify(burn
                ? (command.ByDuration ? BodyRuntimeCoordinator.BaseSimulationStep.ToString(CultureInfo.InvariantCulture) : "1")
                : first.SpecificImpulseSeconds.ToString("R",CultureInfo.InvariantCulture));
            fields[2].SetTextWithoutNotify(burn ? "0" : first.ThrustScale.ToString("R",CultureInfo.InvariantCulture));
            if (burn && Ctx.GroundControl && command.Flexible) fields[0].SetTextWithoutNotify("0");
            if (retry!=null)
            {
                fields[0].SetTextWithoutNotify(retry.delay.ToString("R",CultureInfo.InvariantCulture));
                fields[1].SetTextWithoutNotify(retry.amount.ToString("R",CultureInfo.InvariantCulture));
                fields[2].SetTextWithoutNotify(retry.degrees.ToString("R",CultureInfo.InvariantCulture));
                if (command.Flexible && retry.lifetime>0)
                {
                    customExpiry=true;
                    fields[3].SetTextWithoutNotify(retry.lifetime.ToString("R",CultureInfo.InvariantCulture));
                }
            }
            if (burn) SetTiming(command.Timing);
            else { SyncCommandFields(); StartReview(); }
        }

        private string TimingLabel(FleetTiming mode) => mode switch
        {
            FleetTiming.Position=>"Orbital position",
            FleetTiming.Ascending=>"Ascending node",
            FleetTiming.Descending=>"Descending node",
            FleetTiming.Apogee=>"Next apogee",
            FleetTiming.Perigee=>"Next perigee",
            FleetTiming.Formation=>"Restore slots",
            FleetTiming.Reference=>"Same path",
            FleetTiming.ReferenceAltitude=>"Heights only",
            FleetTiming.Receipt=>"Upon receipt",
            FleetTiming.AfterReceipt=>"Delay after receipt",
            FleetTiming.Coordinated=>"Simultaneous",
            _=>Ctx.GroundControl ? "Fixed time" : "Simultaneous"
        };

        private void ChooseTiming()
        {
            if (proposal.IsTransfer)
            {
                if (recipients.Any(b=>b!=proposal.Reference && FormationTransfer.Shared(Ctx,proposal.Reference,b,out _)))
                    options.Add(("Restore slots",()=>SetTiming(FleetTiming.Formation)));
                options.Add(("Heights only",()=>SetTiming(FleetTiming.ReferenceAltitude)));
                options.Add(("Same path",()=>SetTiming(FleetTiming.Reference)));
                OpenMenu("Match reference orbit","Restore slots keeps the plane layout and spacing. Heights only keeps each current plane. Same path requires a shared plane.");
                return;
            }
            var modes=Enum.GetValues(typeof(FleetTiming)).Cast<FleetTiming>().Where(m=>(int)m<(int)FleetTiming.Reference);
            if (Ctx.GroundControl)
                modes=new[]{FleetTiming.Receipt,FleetTiming.AfterReceipt,FleetTiming.Coordinated,FleetTiming.Simultaneous,
                    FleetTiming.Apogee,FleetTiming.Perigee,FleetTiming.Position,FleetTiming.Ascending,FleetTiming.Descending};
            foreach (var mode in modes)
                options.Add((TimingLabel(mode),()=>SetTiming(mode)));
            OpenMenu("Burn timing",Ctx.GroundControl ? "Simultaneous estimates coverage. Fixed time uses your deadline." :
                "Times are relative to now.");
        }


        private void ChooseExpiry()
        {
            foreach (int seconds in new[]{0,3600,21600,86400,-1})
                options.Add((seconds<0 ? "Custom seconds" : seconds==0 ? "Never" : $"{seconds/3600} h",()=>{
                    customExpiry=seconds<0;
                    proposal.Lifetime=Math.Max(seconds,0);
                    ConfigureTiming(proposal.Timing);
                    StartReview();
                }));
            OpenMenu("Upload expiration","Measured from submission. Orders already onboard are unaffected.");
        }

        private void SetTiming(FleetTiming mode)
        {
            if (Ctx.GroundControl && mode!=proposal.Timing)
                fields[0].SetTextWithoutNotify(mode==FleetTiming.Coordinated ? "300" :
                    mode is FleetTiming.Simultaneous or FleetTiming.AfterReceipt ? "60" : "0");
            ConfigureTiming(mode);
            StartReview();
        }

        private void ConfigureTiming(FleetTiming mode)
        {
            if (proposal.Timing!=mode) proposal.EstimatedReceipts=null;
            proposal.Timing=mode;
            bool flexible=Ctx.GroundControl && proposal.Flexible;
            bool custom=flexible && customExpiry;
            expiry.gameObject.SetActive(flexible);
            Caption(expiry).text=custom ? "Expires in seconds" : proposal.Lifetime==0 ? "Expires   /   Never" : $"Expires   /   {proposal.Lifetime/3600:0} h";
            fields[3].gameObject.SetActive(custom);
            timingNote.rectTransform.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal,custom ? 620 : 908);
            timingNote.rectTransform.anchoredPosition=new Vector2(custom ? 65 : 209,319);
            float titleLeft=proposal.IsTransfer ? -664 : -380;
            float titleRight=flexible ? 236 : 446;
            commandTitle.rectTransform.anchoredPosition=new Vector2((titleLeft+titleRight)/2,378);
            commandTitle.rectTransform.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal,titleRight-titleLeft);
            fields[0].gameObject.SetActive(mode!=FleetTiming.Receipt);
            fieldNames[0].gameObject.SetActive(mode!=FleetTiming.Receipt);
            if (!proposal.Reference) proposal.Reference=current?.Body;
            bool match=proposal.IsTransfer;
            priority.gameObject.SetActive(mode==FleetTiming.Formation);
            Caption(priority).text=proposal.PreferEarlier ? "Prefer earlier arrival" : "Prefer lower fuel use";
            Caption(timing).text=(match ? "Match   /   " : "Burn timing   /   ")+TimingLabel(mode);
            commandTitle.text=(match ? "Match reference orbit     /     " : "")+$"{recipients.Length} spacecraft     /     {PlanningStatus}";
            timingNote.text=mode switch
            {
                FleetTiming.Receipt=>"Each spacecraft burns after its own upload and any earlier orders.",
                FleetTiming.AfterReceipt=>"Each delay starts when that spacecraft acknowledges its upload.",
                FleetTiming.Coordinated=>"Estimate the last upload, then add a margin. Missed uploads will not burn.",
                FleetTiming.Simultaneous when Ctx.GroundControl=>"Same ignition for all. Only spacecraft that receive orders in time will burn.",
                FleetTiming.Simultaneous=>"All spacecraft ignite together after the delay.",
                FleetTiming.Position=>"Angle from ascending node along flight direction. Equatorial orbits start at +X.",
                FleetTiming.Formation or FleetTiming.Reference or FleetTiming.ReferenceAltitude=>"Choose a coasting reference.",
                _=>"Each satellite starts at its first eligible crossing after the delay and queued burns."
            };
            if (match && proposal.Reference)
            {
                var target=Orbit(all.First(e=>e.Body==proposal.Reference));
                timingNote.text=$"{proposal.Reference.name}    /    Pe {target[1]}    /    Ap {target[0]}    /    "+
                    (mode==FleetTiming.Formation ? "Preserve planes and spacing" : mode==FleetTiming.Reference ? "Same plane and ellipse" : "Keep each plane");
            }
            fieldNames[0].text=mode==FleetTiming.Coordinated ? "Safety margin (s)" :
                flexible ? "Delay after receipt (s)" : mode==FleetTiming.Simultaneous ? "Delay from now (s)" : "Earliest start (s from now)";
            if (flexible && mode!=FleetTiming.AfterReceipt && mode!=FleetTiming.Receipt)
                timingNote.text+=" Recalculated on receipt.";
            units.gameObject.SetActive(!match);
            fields[1].gameObject.SetActive(!match);
            fieldNames[1].gameObject.SetActive(!match);
            fields[2].gameObject.SetActive(mode==FleetTiming.Position);
            fieldNames[2].gameObject.SetActive(mode==FleetTiming.Position);
            fieldNames[2].text="Orbital angle (degrees)";
            SyncCommandFields();
        }

        private string PlanningStatus => Ctx.TimeController.Paused ? "Clock held   /   Stays paused on close" :
            $"Clock held   /   Resumes at {Ctx.TimeController.RequestedScale:0.##}× on close";

        private void InvalidateReview()
        {
            coordination=null;
            reviews.Clear();
            if (blockedOnly) reviewPage=0;
            blockedOnly=false;
            exceptions.Clear();
            totalFuel=ready=0;
            reviewed=computing=false;
            DrawReview();
        }

        private void StartReview()
        {
            pendingReview=false;
            InvalidateReview();
            bool Value(int i,out double d) => double.TryParse(fields[i].text,NumberStyles.Float,
                CultureInfo.InvariantCulture,out d) && double.IsFinite(d);
            if (proposal.Action==FleetCommand.Kind.Burn &&
                (!Value(0,out proposal.Delay) || !proposal.IsTransfer && !Value(1,out proposal.Amount) ||
                 proposal.Timing==FleetTiming.Position && !Value(2,out proposal.Degrees)) ||
                proposal.Action==FleetCommand.Kind.Engine &&
                (!Value(0,out proposal.Amount) || !Value(1,out proposal.Isp) || !Value(2,out proposal.Scale)))
            {
                commandSummary.text="Enter numeric values using a decimal point.";
                return;
            }
            if (Ctx.GroundControl && proposal.Action==FleetCommand.Kind.Burn)
            {
                if (proposal.Timing==FleetTiming.Receipt) proposal.Delay=0;
                if (proposal.Flexible && customExpiry && (!Value(3,out proposal.Lifetime) || proposal.Lifetime<=GroundUplinks.Seconds || proposal.Lifetime>31536000))
                { commandSummary.text="Enter an upload lifetime over 6 seconds and at most one year."; return; }
                if (proposal.Flexible && proposal.EstimatedReceipts==null)
                    coordination=new GroundUplinks.Coordination(Ctx.Uplinks,recipients.Where(b=>proposal.Blocked(Ctx,b)==null && (!proposal.IsTransfer || b!=proposal.Reference)).ToArray(), proposal.Lifetime);
                if (proposal.Timing == FleetTiming.Simultaneous && proposal.Delay > GroundUplinks.Seconds)
                    coordination = new GroundUplinks.Coordination(Ctx.Uplinks,
                        recipients.Where(b => proposal.Blocked(Ctx, b) == null).ToArray(), proposal.Delay);
                if (proposal.Timing==FleetTiming.Coordinated)
                {
                    if (proposal.Delay<=0 || proposal.Delay>86400)
                    { commandSummary.text="Enter a positive safety margin of up to 24 hours."; return; }
                    if (map.Stations.Count==0)
                    { commandSummary.text="Add a station in Ground Track to predict a common burn time."; return; }
                    coordination=new GroundUplinks.Coordination(Ctx.Uplinks,recipients.Where(b=>proposal.Blocked(Ctx,b)==null).ToArray());
                }
            }
            computing=true;
            TickCommands();
        }

        private void TickCommands()
        {
            if (Input.GetKeyDown(KeyCode.Escape)) { EndCommands(); return; }
            if (pendingReview && Time.unscaledTime>=reviewDue) { StartReview(); return; }
            if (!computing)
            {
                if (reviewed && !proposal.MaintainSpacing && Ctx.GroundControl && Time.unscaledTime>=refresh)
                {
                    refresh=Time.unscaledTime+.3f;
                    forecast.Update(VisibleReviews.Skip(reviewPage*reviewNames.Length).Take(reviewNames.Length).Select(r=>r.Body),proposal.Epoch);
                    DrawReview();
                }
                return;
            }
            double deadline=Time.realtimeSinceStartupAsDouble+.006;
            if (coordination!=null)
            {
                bool common = proposal.Timing == FleetTiming.Coordinated;
                while ((common || coordination.Completion < 5400) && coordination.Step())
                    if (Time.realtimeSinceStartupAsDouble>=deadline)
                    {
                        commandSummary.text=$"Checking station coverage   /   {coordination.Missing} left   /   +{FleetClock(coordination.Completion)}";
                        return;
                    }
                int missing=coordination.Missing;
                forecastEnd=coordination.Completion;
                proposal.EstimatedReceipts=coordination.Receipts;
                coordination=null;
                if (common && missing>0)
                {
                    computing=false;
                    commandSummary.text=$"No common plan. {missing} lack predicted delivery within 24 h. Add stations or use Fixed time for best effort.";
                    return;
                }
                if (common) proposal.CoordinatedDelay=forecastEnd+proposal.Delay;
            }
            do
            {
                var result=proposal.Preview(Ctx,recipients[reviews.Count],allowMinimumPreview:true);
                reviews.Add(result);
                if (result.Error!=null && !result.IsLeader && !result.InSlot) exceptions.Add(result);
                if (result.Error==null) {ready++; totalFuel+=result.Fuel;}
            } while (reviews.Count<recipients.Length && Time.realtimeSinceStartupAsDouble<deadline);
            reviewed=reviews.Count==recipients.Length;
            computing=!reviewed;
            DrawReview();
        }

        private void DrawReview()
        {
            var rows=VisibleReviews;
            reviewFilter.gameObject.SetActive(reviewed && !proposal.MaintainSpacing && exceptions.Count>0);
            Caption(reviewFilter).text=blockedOnly ? $"Show all ({reviews.Count})" : $"Show blocked ({exceptions.Count})";
            int start=reviewPage*reviewNames.Length;
            for(int i=0;i<reviewNames.Length;i++)
            {
                bool visible=start+i<rows.Count;
                reviewNames[i].transform.parent.gameObject.SetActive(visible);
                if (!visible) continue;
                DrawReviewRow(i,rows[start+i]);
            }
            bool burn=proposal.Action==FleetCommand.Kind.Burn;
            burnHeaders[1].text=proposal.MaintainSpacing ? "Reference" : "Contact";
            burnHeaders[3].text=proposal.MaintainSpacing ? "Burn time" : "Duration";
            for(int j=0;j<burnHeaders.Length;j++)
                burnHeaders[j].gameObject.SetActive(burn && (j!=1 || Ctx.GroundControl || proposal.MaintainSpacing));
            bool pages=rows.Count>reviewNames.Length;
            earlier.gameObject.SetActive(pages);
            later.gameObject.SetActive(pages);
            commandRange.gameObject.SetActive(pages);
            earlier.interactable=start>0;
            later.interactable=start+reviewNames.Length<rows.Count;
            commandRange.text=rows.Count<=start ? "" : $"{start+1}-{Math.Min(start+reviewNames.Length,rows.Count)} of {rows.Count}";
            if (proposal.MaintainSpacing)
            {
                for (int i=0;i<reviewNames.Length && start+i<ready;i++)
                {
                    burnCells[i,0].text=spacingRows[start+i].Command.Reference.name;
                    burnCells[i,0].color=Muted;
                }
                return;
            }
            int leaders=reviews.Count(row=>row.IsLeader);
            int aligned=reviews.Count(row=>row.InSlot);
            int finite=burn && reviewed ? reviews.Count(r=>r.Error==null && r.Body && !r.Body.UnlimitedPropellant) : 0;
            string fuel=finite==0 ? "Unlimited fuel" : $"{totalFuel:N3} kg"+(finite==ready ? " total" : " from finite tanks");
            commandSummary.text=computing ? $"Predicting {reviews.Count} / {recipients.Length}" : !reviewed ?
                "Updating preview..." : $"{ready} ready     /     {reviews.Count-ready-leaders-aligned} blocked"+
                (leaders>0 ? "     /     1 reference" : "")+
                (burn && ready>0 ? $"     /     {fuel}" : "");
            viewNodes.interactable=reviewed && reviews.Any(r=>r.CanInspect);
            submit.interactable=reviewed && ready>0;
            if (Ctx.GroundControl && reviewed)
            {
                int offline=reviews.Count(r=>r.Error==null && map.Contact(r.Body).Site==0);
                string usage=burn && ready>0 ? $"   /   {fuel}" : "";
                commandSummary.text=$"{ready} eligible   /   {offline} offline   /   {reviews.Count-ready-leaders-aligned} blocked{usage}   /   6 s per upload. Offline commands wait for contact.";
                if (proposal.Action==FleetCommand.Kind.Burn && proposal.Flexible)
                    commandSummary.text=$"{ready} eligible   /   {offline} offline   /   {reviews.Count-ready-leaders-aligned} blocked   /   "+
                        (map.Stations.Count==0 ? "Add a station in Ground Track to deliver these orders." :
                        $"{fuel}   /   90 min upload forecast");
                else if (proposal.Timing==FleetTiming.Coordinated)
                {
                    commandSummary.text=$"{ready} ready   /   Last upload ~+{FleetClock(forecastEnd)}   /   Burn +{FleetClock(proposal.CoordinatedDelay)}   /   "+
                        (ready==recipients.Length ? "Coast estimate only. Channels are not reserved." : "Resolve blocked rows or change selection.");
                    submit.interactable=ready>0 && ready==recipients.Length;
                }
                else if (ready>0 && map.Stations.Count==0)
                    commandSummary.text=$"{ready} eligible   /   No stations. Add a station in Ground Track before the upload deadlines.";
                else if (ready>0 && proposal.Action==FleetCommand.Kind.Burn)
                {
                    double latest=reviews.Where(r=>r.Error==null).Max(r=>r.Node.burnTime)-proposal.Epoch;
                    double slots=(System.Math.Ceiling(latest/GroundUplinks.Seconds)-1)*Enumerable.Range(0,map.Stations.Count).Sum(i=>map.StationRuleAt(i).Capacity);
                    if (slots<ready)
                        commandSummary.text=$"{ready} eligible   /   {offline} offline   /   {reviews.Count-ready-leaders-aligned} blocked   /   At most {slots:0} can upload before ignition. Increase the delay or add stations.";
                }
                for(int i=0;i<reviewValues.Length && start+i<reviews.Count;i++)
                {
                    var r=reviews[start+i];
                    if (r.Error!=null) continue;
                    var link=map.Contact(r.Body);
                    string state=link.Site==0 ? "Offline" : $"GS{link.Site:00}";
                    if (link.Site==0 && map.Stations.Count>0 && forecast.Get(r.Body) is ContactStrip strip)
                    {
                        double pass=strip.NextWindow(proposal.Epoch);
                        double deadline=proposal.Flexible ? proposal.Lifetime>0 ? proposal.Epoch+proposal.Lifetime : GroundUplinks.Never :
                            r.Node?.burnTime ?? (proposal.Action==FleetCommand.Kind.Cancel ?
                            r.Head.burnTime : proposal.Epoch+86400);
                        state=double.IsFinite(pass) ? pass+GroundUplinks.Seconds>=deadline ?
                            "Pass too late" : $"Pass ~{FleetClock(pass-proposal.Epoch)}" : "No pass in 90m";
                    }
                    // The coarse pass strip can round first contact past ignition. Use the
                    // channel-aware receipt forecast that actually seeded this burn.
                    if (proposal.Flexible && proposal.EstimatedReceipts!=null &&
                        proposal.EstimatedReceipts.TryGetValue(r.Body,out double eta))
                    {
                        if (proposal.Lifetime>0 && eta>=proposal.Lifetime) state="Upload too late";
                        else if (link.Site==0) state=$"Upload ~{FleetClock(eta)}";
                    }
                    var contact=r.Node!=null ? burnCells[i,0] : reviewValues[i];
                    contact.text=r.Node!=null ? state : state+"   /   "+r.Description;
                    contact.color=link.Site==0 || state=="Upload too late" ? new Color32(255,196,111,255) : Green;
                }
            }
            if (reviewed && proposal.Timing==FleetTiming.Formation)
            {
                if (aligned>0) commandSummary.text+=$"   /   {aligned} in slot";
                if (ready>0 && !Ctx.GroundControl)
                {
                    var plans=reviews.Where(r=>r.Error==null);
                    double finish=plans.Max(r=>r.Second.predictedBurnEndTime)-proposal.Epoch;
                    commandSummary.text+=$"   /   {ready*2} burns   /   Finish +{FleetClock(finish)}   /   Max arrival error {Math.Ceiling(plans.Max(r=>r.SlotError)*1000):0} m";
                }
            }
            Caption(submit).text=Ctx.GroundControl ? $"Queue {ready} for upload" : $"Confirm for {ready} ready spacecraft";
        }

        // Preview edits replace review copies only. Submit owns the onboard queue change.
        private RectTransform nodeLayer, nodeBar;
        private TMP_Text nodeInfo;
        private readonly List<(NBody body,ManeuverNode burn)> proposedNodes=new();
        private RectTransform nodeMarker;
        private int focusNode;
        internal bool ViewingNodes => nodeLayer && nodeLayer.gameObject.activeSelf;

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
            Ctx.CameraMovement?.EndBurnView();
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

        private void BuildNodeView()
        {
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

        private void ViewNodes(NBody selected=null)
        {
            if (!holding || !reviewed) return;
            proposedNodes.Clear();
            nodeDraft=proposal.NodeDraft();
            var preferred=PreviewRow(selected);
            nodeChanged=false;
            fine[0]=fine[1]=false;
            focusNode=0;
            for(int i=0;i<reviews.Count;i++)
            {
                var row=reviews[i];
                if (!row.CanInspect) continue;
                if (row==preferred) focusNode=proposedNodes.Count;
                proposedNodes.Add((row.Body,row.Node));
                if (row.Second!=null) proposedNodes.Add((row.Body,row.Second));
            }
            if (proposedNodes.Count==0) return;
            BuildOrbitList();
            EventSystem.current?.SetSelectedGameObject(null);
            var backdrop=shade.GetComponent<Image>();
            backdrop.color=Color.clear;
            backdrop.raycastTarget=false;
            board.gameObject.SetActive(false);
            HideFlightHud();
            nodeLayer.gameObject.SetActive(true);
            FocusNode(0);
            TickNodes();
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

        private void TickNodes(bool fleetKey=false)
        {
            if (menuRoot.gameObject.activeSelf)
            {
                if (fleetKey || Input.GetKeyDown(KeyCode.Escape)) ClearMenu();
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
            nodeState.color=visible ? FlightTheme.Ink : Amber;
        }

        private void ReturnToReview()
        {
            if (!ViewingNodes) return;
            EventSystem.current?.SetSelectedGameObject(null);
            if (menuRoot.gameObject.activeSelf) ClearMenu();
            CloseAltitude();
            HidePreviewOrbits();
            comparisonRows.Clear();
            lastPreview=proposedNodes[focusNode].body;
            int index=VisibleReviews.FindIndex(r=>r.Body==lastPreview);
            if (index<0 && blockedOnly)
            {
                blockedOnly=false;
                index=reviews.FindIndex(r=>r.Body==lastPreview);
            }
            if (index>=0) reviewPage=index/reviewNames.Length;
            nodeLayer.gameObject.SetActive(false);
            RestoreFlightHud();
            var backdrop=shade.GetComponent<Image>();
            backdrop.color=FlightTheme.Canvas;
            backdrop.raycastTarget=true;
            board.gameObject.SetActive(true);
            proposedNodes.Clear();
            DrawReview();
        }

        private void Submit()
        {
            if (!reviewed || ready==0) return;
            if (Ctx.GroundControl && proposal.Action==FleetCommand.Kind.Burn)
            {
                if (proposal.Timing==FleetTiming.Coordinated && ready!=recipients.Length) return;
            }
            int sent=proposal.MaintainSpacing ? corrections.Approve(spacingRows,comparison) :
                Ctx.Uplinks.Journal.Submit(Ctx,proposal,reviews);
            if (proposal.MaintainSpacing && sent==0)
            {
                commandSummary.text="Formation changed. Close and preview again.";
                submit.interactable=false;
                return;
            }
            notice=$"{sent} commands accepted. {reviews.Count(r=>!r.IsLeader && !r.InSlot)-sent} skipped. Open Activity to check results.";
            if (Ctx.GroundControl && sent>0)
            {
                if (proposal.Action==FleetCommand.Kind.Burn) Ctx.Uplinks.StartBatch(proposal.Batch,sent);
                notice=$"{sent} queued for upload. Check Ground log for delivery and Activity for execution.";
                if (!proposal.MaintainSpacing) tab=7;
            }
            noticeUntil=Time.unscaledTime+6;
            forecast.Stop();
            EndCommands();
            if (activity.gameObject.activeSelf) ShowOperation(Ctx.Uplinks.Journal.Records.FirstOrDefault());
            if (sent>0) Ctx.TrajectoryRenderer?.RequestPredictionRefresh();
            Refresh();
        }

        private void EndCommands(bool keepPreview=false)
        {
            if (!holding) return;
            holding=computing=reviewed=pendingReview=false;
            ReturnToReview();
            reviews.Clear();
            commandPanel.gameObject.SetActive(false);
            EventSystem.current?.SetSelectedGameObject(null);
            if (proposal.MaintainSpacing)
            {
                spacingRows=null;
                if (!keepPreview) EndCorrections();
            }
            else Ctx.TimeController.EndPlanningHold();
        }
    }
}
