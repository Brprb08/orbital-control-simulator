using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using static FlightControls;

// Edits one fixed batch. The roster and activity grid have no access to its form or 3D draft.
internal sealed class FleetCommandPanel
{
    private readonly SimContext Ctx;
    private readonly FleetMenu menu;
    private readonly FleetForecast forecast;
    private readonly FleetNodeEditor nodeEditor;
    private readonly Action<FleetReview, int> submitted;
    private static readonly Color32 Green = new(107, 241, 195, 255);
    private Action resumePreview, endPreview;
    private NBody selectedBody;
    private float refresh;
    internal bool IsOpen => review != null;
    internal bool ViewingNodes => nodeEditor.Visible;

    internal FleetCommandPanel(SimContext ctx, RectTransform shade, RectTransform board, FleetMenu menu,
        FleetForecast forecast, Action<FleetReview, int> submitted)
    {
        Ctx = ctx;
        this.menu = menu;
        this.forecast = forecast;
        this.submitted = submitted;
        BuildPanel(board);
        nodeEditor = new FleetNodeEditor(ctx, shade, board, menu, ReturnToReview);
    }

    private TMP_Text commandTitle, commandInfo, commandSummary, commandRange;
    private Button submit, earlier, later, units, timing, expiry, priority, reviewFilter;
    private Button enginePreset;
    private TMP_Text enginePresetLabel;
    private bool customExpiry;
    private TMP_Text timingNote;
    private RectTransform commandPanel;
    private readonly TMP_InputField[] fields=new TMP_InputField[4];
    private readonly TMP_Text[] fieldNames=new TMP_Text[4];
    private readonly TMP_Text[] reviewNames=new TMP_Text[9], reviewValues=new TMP_Text[9];
    private FleetReview review;
    private FleetCommand proposal => review.Order;
    private bool blockedOnly;
    private IReadOnlyList<FleetCommand.Review> VisibleReviews => blockedOnly ? review.Blocked : review.Rows;
    private int reviewPage;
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
            burnHeaders[j]=LeftLabel(captions[j],x[j],102,x[j+1]-x[j]-8,17,card);
            burnHeaders[j].color=FlightTheme.Muted;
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
            reviewNames[i]=LeftLabel("",x[0],0,x[1]-x[0]-12,19,line);
            reviewValues[i]=LeftLabel("",x[1],0,1045,19,line);
            for(int j=1;j<captions.Length;j++)
                burnCells[i,j-1]=LeftLabel("",x[j],0,x[j+1]-x[j]-8,18,line);
        }
    }

    private string IgnitionTime(ManeuverNode node)
    {
        double seconds=Math.Round(node.burnTime-proposal.Epoch,4);
        if (proposal.MaintainSpacing) return TimeFormatUtils.FleetClock(seconds);
        if (seconds<60) return $"+{seconds:0.####} s";
        return $"+{(int)(seconds/3600):00}:{(int)(seconds/60)%60:00}:{seconds%60:00.####}";
    }

    private void DrawReviewRow(int i,FleetCommand.Review row)
    {
        reviewNames[i].text=row.Body ? row.Body.name : "Removed";
        reviewRows[i].enabled=review.Complete && row.CanInspect;
        reviewNames[i].color=reviewRows[i].enabled ? FlightTheme.Accent : FlightTheme.Muted;
        bool metrics=row.Error==null && row.Node!=null;
        reviewValues[i].gameObject.SetActive(!metrics);
        for(int j=0;j<6;j++) burnCells[i,j].gameObject.SetActive(metrics && (j!=0 || Ctx.GroundControl || proposal.MaintainSpacing));
        if (!metrics)
        {
            reviewValues[i].text=row.Error ?? row.Description;
            reviewValues[i].color=row.IsLeader || row.InSlot ? FlightTheme.Accent : row.Error==null ? Green : new Color32(255,164,135,255);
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
        burnCells[i,5].color=row.Crossing ? FlightTheme.Coral : burnCells[i,4].color;
    }

    private void NudgeCommand(int slot,int sign)
    {
        if (!IsOpen || !fields[slot].isActiveAndEnabled ||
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

    private void BuildPanel(RectTransform board)
    {
        commandPanel=Box(board,"Command review",0,0,6000,4000);
        commandPanel.gameObject.AddComponent<Image>().color=new Color32(1,9,19,233);
        var card=Box(commandPanel,"Review",0,0,1430,870);
        card.gameObject.AddComponent<Image>().color=FlightTheme.Surface;
        commandTitle=LeftLabel("",-664,375,1110,28,card);
        commandTitle.color=FlightTheme.Accent;
        commandInfo=LeftLabel("",-664,319,1328,19,card);
        Button Control(string label,float x,float y,float width,Action click)
        {
            var b=MakeButton(label,x,y,width,()=>click(),card).GetComponentInParent<Button>();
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
        reviewDirection=Control("Burn direction",-536,378,256,ChangeDirection);
        MarkDropdown(Caption(reviewDirection));
        timing=Control("Simultaneous",-469,319,390,ChooseTiming);
        expiry=Control("Expires   /   Never",375,378,250,ChooseExpiry);
        MarkDropdown(Caption(expiry));
        MarkDropdown(Caption(timing));
        enginePresetLabel=Text(card,"Engine preset",-443,257,442,17);
        enginePresetLabel.color=FlightTheme.Muted;
        enginePreset=Control(EnginePresets.Custom,-443,211,442,ChooseEnginePreset);
        MarkDropdown(Caption(enginePreset));
        timingNote=LeftLabel("",-245,319,908,18,card);
        Control("Close",596,378,136,Close);
        for(int i=0;i<4;i++)
        {
            int x=i==3 ? 400 : -664+i*287;
            fieldNames[i]=LeftLabel("",x,260,268,17,card);
            fieldNames[i].color=FlightTheme.Muted;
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
            f.onSubmit.AddListener(_=>{ if (IsOpen && f.interactable) f.ActivateInputField(); });
            f.onValueChanged.AddListener(_=>{
                // Re-enabling TMP inputs can emit changes. Spacing rows are already solved and read-only.
                if (!IsOpen || proposal.MaintainSpacing) return;
                if (proposal.Action==FleetCommand.Kind.Engine) SyncEnginePreset();
                InvalidateReview();
                pendingReview=true;
                reviewDue=Time.unscaledTime+.22f;
                commandSummary.text="Updating preview...";
            });
            f.onEndEdit.AddListener(_=>{ if (IsOpen && pendingReview) StartReview(); });
        }
        units=Control("Use seconds",307,211,206,SwitchReviewUnits);
        viewNodes=Control("Edit burn in 3D",550,211,228,()=>ViewNodes());
        viewNodes.image.color=FlightTheme.Primary;
        backToSpacing=Control("Back to preview",-536,210,256,BackToSpacing);
        commandSummary=LeftLabel("",-664,148,1328,19,card);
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
        submit.image.color=FlightTheme.Primary;
        commandPanel.gameObject.SetActive(false);
    }

    private void ChangeDirection()
    {
        if (proposal.IsTransfer) return;
        menu.AddDirections(direction =>
        {
            if (proposal.Direction == direction) return;
            proposal.Direction = direction;
            Caption(reviewDirection).text = direction.ToDisplayName();
            StartReview();
        });
        menu.Dropdown(reviewDirection, proposal.Direction.ToDisplayName());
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
        menu.Add(EnginePresets.Custom,()=>
        {
            Caption(enginePreset).text=EnginePresets.Custom;
            fields[0].ActivateInputField();
        });
        foreach (var preset in EnginePresets.Choices)
            menu.Add(preset.Name,()=>
            {
                // Update the draft as a pair. Only Confirm sends the reviewed values.
                fields[0].SetTextWithoutNotify(preset.Thrust.ToString("R",CultureInfo.InvariantCulture));
                fields[1].SetTextWithoutNotify(preset.Isp.ToString("R",CultureInfo.InvariantCulture));
                SyncEnginePreset();
                StartReview();
            });
        menu.Dropdown(enginePreset,Caption(enginePreset).text);
    }

    private FleetCommand.Review PreviewRow(NBody selected)
    {
        int start=reviewPage*reviewNames.Length;
        var preferred=selected ? selected : lastPreview ? lastPreview : selectedBody;
        FleetCommand.Review first=null;
        var rows=VisibleReviews;
        for (int i=start;i<rows.Count && i<start+reviewNames.Length;i++)
        {
            var row=rows[i];
            if (!row.CanInspect) continue;
            if (row.Body==preferred) return row;
            first??=row;
        }
        return first ?? review.Rows.FirstOrDefault(row=>row.CanInspect);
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

    internal void Open(NBody[] recipients, NBody selected, FleetCommand command, FleetOperation retry = null)
    {
        if (IsOpen || Ctx.TimeController.IsPlanningHeld || !recipients.Any(body => body)) return;
        Ctx.TimeController.BeginPlanningHold();
        selectedBody = selected;
        review = new FleetReview(command, recipients);
        if (retry == null && Ctx.GroundControl && command.Action == FleetCommand.Kind.Burn &&
            command.Timing == FleetTiming.Simultaneous)
            command.Timing = FleetTiming.Receipt;
        command.Epoch = Ctx.BodyRuntimeCoordinator.SimulationTimeSeconds;
        Show(retry);
    }

    internal void OpenCorrections(FormationCorrections corrections, FormationCorrections.Comparison comparison,
        Action back, Action finish)
    {
        if (IsOpen || !Ctx.TimeController.IsPlanningHeld) return;
        // Station keeping owns the existing hold until the preview is dismissed.
        review = new FleetReview(corrections, comparison);
        resumePreview = back;
        endPreview = finish;
        Show(null);
    }

    private void Show(FleetOperation retry)
    {
        var command = review.Order;
        bool maintenance = command.MaintainSpacing;
        backToSpacing.gameObject.SetActive(maintenance);
        commandTitle.rectTransform.anchoredPosition=new Vector2(-109,375);
        commandTitle.rectTransform.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal,1110);
        blockedOnly=false;
        lastPreview=null;
        reviewPage=0;
        priority.gameObject.SetActive(false);
        customExpiry=false;
        expiry.gameObject.SetActive(false);
        fields[3].gameObject.SetActive(false);
        fields[3].SetTextWithoutNotify("1800");
        bool burn=command.Action==FleetCommand.Kind.Burn;
        bool engine=command.Action==FleetCommand.Kind.Engine;
        string title=command.Action switch {
            FleetCommand.Kind.Burn=>command.Direction.ToDisplayName()+" burn",
            FleetCommand.Kind.Engine=>"Propulsion settings",
            FleetCommand.Kind.Point=>"Pointing   /   "+command.Pointing.ToDisplayName(),
            _=>"Cancel entire burn queues"
        };
        commandTitle.text=$"{title}     /     {review.Recipients.Count} spacecraft     /     {PlanningStatus}";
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
        commandPanel.gameObject.SetActive(true);
        if (maintenance)
        {
            SyncCommandFields();
            LoadSpacingReview();
            return;
        }
        var first = review.Recipients.First(body => body);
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

    private void ChooseTiming()
    {
        if (proposal.IsTransfer)
        {
            if (review.Recipients.Any(b=>b!=proposal.Reference && FormationTransfer.Shared(Ctx.ConstellationRegistry,proposal.Reference,b,out _)))
                menu.Add("Restore slots",()=>SetTiming(FleetTiming.Formation));
            menu.Add("Heights only",()=>SetTiming(FleetTiming.ReferenceAltitude));
            menu.Add("Same path",()=>SetTiming(FleetTiming.Reference));
            menu.Show("Match reference orbit","Restore slots keeps the plane layout and spacing. Heights only keeps each current plane. Same path requires a shared plane.");
            return;
        }
        var modes=Enum.GetValues(typeof(FleetTiming)).Cast<FleetTiming>().Where(m=>(int)m<(int)FleetTiming.Reference);
        if (Ctx.GroundControl)
            modes=new[]{FleetTiming.Receipt,FleetTiming.AfterReceipt,FleetTiming.Coordinated,FleetTiming.Simultaneous,
                FleetTiming.Apogee,FleetTiming.Perigee,FleetTiming.Position,FleetTiming.Ascending,FleetTiming.Descending};
        foreach (var mode in modes)
            menu.Add(mode.ToDisplayName(Ctx.GroundControl),()=>SetTiming(mode));
        menu.Show("Burn timing",Ctx.GroundControl ? "Simultaneous estimates coverage. Fixed time uses your deadline." :
            "Times are relative to now.");
    }


    private void ChooseExpiry()
    {
        foreach (int seconds in new[]{0,3600,21600,86400,-1})
            menu.Add(seconds<0 ? "Custom seconds" : seconds==0 ? "Never" : $"{seconds/3600} h",()=>{
                customExpiry=seconds<0;
                proposal.Lifetime=Math.Max(seconds,0);
                ConfigureTiming(proposal.Timing);
                StartReview();
            });
        menu.Show("Upload expiration","Measured from submission. Orders already onboard are unaffected.");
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
        if (!proposal.Reference) proposal.Reference=selectedBody;
        bool match=proposal.IsTransfer;
        priority.gameObject.SetActive(mode==FleetTiming.Formation);
        Caption(priority).text=proposal.PreferEarlier ? "Prefer earlier arrival" : "Prefer lower fuel use";
        Caption(timing).text=(match ? "Match   /   " : "Burn timing   /   ")+mode.ToDisplayName(Ctx.GroundControl);
        commandTitle.text=(match ? "Match reference orbit     /     " : "")+$"{review.Recipients.Count} spacecraft     /     {PlanningStatus}";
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
            var target=FleetRoster.Orbit(proposal.Reference, Ctx.BodyService);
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
        review.Invalidate();
        if (blockedOnly) reviewPage = 0;
        blockedOnly = false;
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
            if (proposal.Timing==FleetTiming.Coordinated)
            {
                if (proposal.Delay<=0 || proposal.Delay>86400)
                { commandSummary.text="Enter a positive safety margin of up to 24 hours."; return; }
                if (Ctx.Uplinks.Stations.Count==0)
                { commandSummary.text="Add a station in Ground Track to predict a common burn time."; return; }
            }
        }
        review.Begin(Ctx);
        Tick(false);
    }

    internal void Tick(bool fleetKey)
    {
        if (ViewingNodes) { nodeEditor.Tick(fleetKey); return; }
        if (!IsOpen) return;
        if (Input.GetKeyDown(KeyCode.Escape)) { Close(); return; }
        if (pendingReview && Time.unscaledTime>=reviewDue) { StartReview(); return; }
        if (!review.Computing)
        {
            if (review.Complete && !proposal.MaintainSpacing && Ctx.GroundControl && Time.unscaledTime>=refresh)
            {
                refresh=Time.unscaledTime+.3f;
                forecast.Update(VisibleReviews.Skip(reviewPage*reviewNames.Length).Take(reviewNames.Length).Select(r=>r.Body),proposal.Epoch);
                DrawReview();
            }
            return;
        }
        double deadline = Time.realtimeSinceStartupAsDouble + .006;
        do review.Step(Ctx);
        while (review.Computing && Time.realtimeSinceStartupAsDouble < deadline);

        if (review.Coverage is { } coverage)
        {
            commandSummary.text = $"Checking station coverage   /   {coverage.Missing} left   /   +{TimeFormatUtils.FleetClock(coverage.Completion)}";
            return;
        }
        if (!review.Computing && !review.Complete && review.Missing > 0)
        {
            commandSummary.text = $"No common plan. {review.Missing} lack predicted delivery within 24 h. Add stations or use Fixed time for best effort.";
            return;
        }
        DrawReview();
    }

    private void DrawReview()
    {
        var rows = VisibleReviews;
        bool spacing = proposal.MaintainSpacing;
        bool burn = proposal.Action == FleetCommand.Kind.Burn;
        reviewFilter.gameObject.SetActive(review.Complete && !spacing && review.Blocked.Count > 0);
        Caption(reviewFilter).text = blockedOnly ? $"Show all ({review.Rows.Count})" : $"Show blocked ({review.Blocked.Count})";

        int start = reviewPage * reviewNames.Length;
        for (int i = 0; i < reviewNames.Length; i++)
        {
            bool visible = start + i < rows.Count;
            reviewNames[i].transform.parent.gameObject.SetActive(visible);
            if (!visible) continue;

            var row = rows[start + i];
            DrawReviewRow(i, row);
            if (spacing)
            {
                burnCells[i, 0].text = review.Corrections[start + i].Command.Reference.name;
                burnCells[i, 0].color = FlightTheme.Muted;
            }
            else if (review.Complete && Ctx.GroundControl && row.Error == null)
                DrawContact(i, row);
        }

        burnHeaders[1].text = spacing ? "Reference" : "Contact";
        burnHeaders[3].text = spacing ? "Burn time" : "Duration";
        for (int j = 0; j < burnHeaders.Length; j++)
            burnHeaders[j].gameObject.SetActive(burn && (j != 1 || Ctx.GroundControl || spacing));

        bool pages = rows.Count > reviewNames.Length;
        earlier.gameObject.SetActive(pages);
        later.gameObject.SetActive(pages);
        commandRange.gameObject.SetActive(pages);
        earlier.interactable = start > 0;
        later.interactable = start + reviewNames.Length < rows.Count;
        commandRange.text = rows.Count <= start ? "" :
            $"{start + 1}-{Math.Min(start + reviewNames.Length, rows.Count)} of {rows.Count}";

        // The spacing preview supplies its own summary and confirmation text.
        if (spacing) return;
        viewNodes.interactable = review.Complete && review.Rows.Any(r => r.CanInspect);
        submit.interactable = review.CanSubmit;
        Caption(submit).text = Ctx.GroundControl ? $"Queue {review.Ready} for upload" :
            $"Confirm for {review.Ready} ready spacecraft";
        commandSummary.text = ReviewSummary();
    }

    private string FuelSummary()
    {
        int finite = review.Rows.Count(r => r.Error == null && r.Body && !r.Body.UnlimitedPropellant);
        if (finite == 0) return "Unlimited fuel";
        return $"{review.Fuel:N3} kg" + (finite == review.Ready ? " total" : " from finite tanks");
    }

    private string ReviewSummary()
    {
        if (review.Computing) return $"Predicting {review.Rows.Count} / {review.Recipients.Count}";
        if (!review.Complete) return "Updating preview...";

        int ready = review.Ready;
        bool burn = proposal.Action == FleetCommand.Kind.Burn;
        string fuel = burn ? FuelSummary() : "";
        string summary = Ctx.GroundControl ? UploadSummary(fuel) :
            $"{ready} ready     /     {review.Blocked.Count} blocked" +
            (review.Rows.Any(row => row.IsLeader) ? "     /     1 reference" : "") +
            (burn && ready > 0 ? $"     /     {fuel}" : "");

        if (proposal.Timing != FleetTiming.Formation) return summary;
        int aligned = review.Rows.Count(row => row.InSlot);
        if (aligned > 0) summary += $"   /   {aligned} in slot";
        if (ready == 0 || Ctx.GroundControl) return summary;

        var plans = review.Rows.Where(r => r.Error == null);
        double finish = plans.Max(r => r.Second.predictedBurnEndTime) - proposal.Epoch;
        double error = Math.Ceiling(plans.Max(r => r.SlotError) * 1000);
        return summary + $"   /   {ready * 2} burns   /   Finish +{TimeFormatUtils.FleetClock(finish)}   /   Max arrival error {error:0} m";
    }

    private string UploadSummary(string fuel)
    {
        var radio = Ctx.Uplinks;
        int ready = review.Ready;
        if (proposal.Timing == FleetTiming.Coordinated)
            return $"{ready} ready   /   Last upload ~+{TimeFormatUtils.FleetClock(review.LastReceipt)}   /   " +
                $"Burn +{TimeFormatUtils.FleetClock(proposal.CoordinatedDelay)}   /   " +
                (ready == review.Recipients.Count ? "Coast estimate only. Channels are not reserved." :
                    "Resolve blocked rows or change selection.");

        int offline = review.Rows.Count(r => r.Error == null && radio.Contact(r.Body).Site == 0);
        string counts = $"{ready} eligible   /   {offline} offline   /   {review.Blocked.Count} blocked";
        bool burn = proposal.Action == FleetCommand.Kind.Burn;
        if (burn && proposal.Flexible)
            return counts + "   /   " + (radio.Stations.Count == 0 ?
                "Add a station in Ground Track to deliver these orders." : $"{fuel}   /   90 min upload forecast");
        if (ready > 0 && radio.Stations.Count == 0)
            return $"{ready} eligible   /   No stations. Add a station in Ground Track before the upload deadlines.";
        if (burn && ready > 0)
        {
            double latest = review.Rows.Where(r => r.Error == null).Max(r => r.Node.burnTime);
            double slots = radio.MaximumUploadsBefore(latest - proposal.Epoch);
            if (slots < ready)
                return counts + $"   /   At most {slots:0} can upload before ignition. Increase the delay or add stations.";
            counts += $"   /   {fuel}";
        }
        return counts + $"   /   {GroundUplinks.Seconds:0} s per upload. Offline commands wait for contact.";
    }

    private void DrawContact(int index, FleetCommand.Review row)
    {
        var radio = Ctx.Uplinks;
        int site = radio.Contact(row.Body).Site;
        string state = site == 0 ? "Offline" : $"GS{site:00}";
        bool late = false;
        // A channel-aware receipt estimate takes precedence over a rounded pass window.
        if (proposal.Flexible && proposal.EstimatedReceipts != null &&
            proposal.EstimatedReceipts.TryGetValue(row.Body, out double eta))
        {
            late = proposal.Lifetime > 0 && eta >= proposal.Lifetime;
            if (late) state = "Upload too late";
            else if (site == 0) state = $"Upload ~{TimeFormatUtils.FleetClock(eta)}";
        }
        else if (site == 0 && radio.Stations.Count > 0 && forecast.Get(row.Body) is ContactStrip strip)
        {
            double pass = strip.NextWindow(proposal.Epoch);
            double deadline = proposal.UploadDeadline(proposal.Epoch, row.Node, row.Head);
            if (!double.IsFinite(pass)) state = "No pass in 90m";
            else if (pass + GroundUplinks.Seconds >= deadline) state = "Pass too late";
            else state = $"Pass ~{TimeFormatUtils.FleetClock(pass - proposal.Epoch)}";
        }
        var contact = row.Node != null ? burnCells[index, 0] : reviewValues[index];
        contact.text = row.Node != null ? state : state + "   /   " + row.Description;
        contact.color = site == 0 || late ? new Color32(255, 196, 111, 255) : Green;
    }

    private void ViewNodes(NBody selected = null)
    {
        if (IsOpen && review.Complete)
            nodeEditor.Open(review, PreviewRow(selected));
    }

    // Even an edited preview has to go back through the full review before approval.
    private void ReturnToReview(NBody selected, FleetCommand edits)
    {
        lastPreview = selected;
        int index = review.IndexOf(lastPreview, blockedOnly);
        if (index<0 && blockedOnly)
        {
            blockedOnly=false;
            index = review.IndexOf(lastPreview, false);
        }
        if (index>=0) reviewPage=index/reviewNames.Length;
        if (edits == null)
        {
            DrawReview();
            return;
        }
        proposal.Direction=edits.Direction;
        Caption(reviewDirection).text=proposal.Direction.ToDisplayName();
        proposal.ByDuration=edits.ByDuration;
        SetUnits();
        fields[0].SetTextWithoutNotify(edits.Delay.ToString("G12",CultureInfo.InvariantCulture));
        fields[1].SetTextWithoutNotify(edits.Amount.ToString("G12",CultureInfo.InvariantCulture));
        StartReview();
    }


    private void LoadSpacingReview()
    {
        var spacingRows = review.Corrections;
        var reviews = review.Rows;
        int ready = review.Ready;
        reviewPage = 0;
        pendingReview = false;
        viewNodes.interactable = submit.interactable = true;
        int planes = spacingRows.Select(r => r.Plane).Distinct().Count();
        string scope = planes > 1 ? $"{planes} planes" : $"Plane {spacingRows[0].Plane + 1}";
        commandTitle.text = $"Station keeping     /     {scope}     /     Clock held";
        commandInfo.text = Ctx.GroundControl
            ? "Each satellite plans after upload and retries unsafe paths." +
              (review.Recipients.Any(b => !b.UnlimitedPropellant) ? " Finite fuel limit per satellite is 105% of the estimate." : "")
            : "Only the listed spacecraft will burn. Each reference stays on its current orbit.";
        double finish = reviews.Max(r => r.Second.predictedBurnEndTime) - proposal.Epoch;
        string fuel = FuelSummary();
        commandSummary.text = $"{ready} {(ready == 1 ? "satellite" : "satellites")}     /     {ready * 2} burns     /     {reviews.Sum(r => r.Cost):N2} m/s total" +
            $"     /     {fuel}     /     {(Ctx.GroundControl ? "Estimated finish" : "Finish")} in {TimeFormatUtils.FleetClock(finish)}";
        Caption(submit).text = Ctx.GroundControl ? $"Queue {ready} for upload" :
            ready == 1 ? "Confirm 1 correction" : $"Confirm {ready} corrections";
        DrawReview();
    }

    private void Submit()
    {
        if (!IsOpen || !review.CanSubmit) return;
        var approved = review;
        int sent = approved.Submit(Ctx);
        if (proposal.MaintainSpacing && sent == 0)
        {
            commandSummary.text = "Formation changed. Close and preview again.";
            submit.interactable = false;
            return;
        }
        Close();
        submitted(approved, sent);
    }

    private void BackToSpacing()
    {
        var resume = resumePreview;
        endPreview = null;
        Close();
        resume?.Invoke();
    }

    internal void Close()
    {
        if (!IsOpen) return;
        // Clear the active review before losing focus can fire an input's end-edit callback.
        bool maintenance = proposal.MaintainSpacing;
        review = null;
        selectedBody = lastPreview = null;
        pendingReview = false;
        nodeEditor.EndReview();
        commandPanel.gameObject.SetActive(false);
        EventSystem.current?.SetSelectedGameObject(null);
        if (!maintenance) Ctx.TimeController.EndPlanningHold();
        endPreview?.Invoke();
        resumePreview = endPreview = null;
    }

    internal void Dispose()
    {
        // The canvas may already be gone. Station keeping releases its own hold.
        nodeEditor.Dispose();
        if (IsOpen && !proposal.MaintainSpacing && Ctx.TimeController) Ctx.TimeController.EndPlanningHold();
        review = null;
    }
}
