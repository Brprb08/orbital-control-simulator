using System;
using System.Collections.Generic;
using System.Linq;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using static FlightControls;

internal sealed partial class FleetOperations
{
    private readonly SimContext Ctx;
    private readonly Action<NBody> locateOnMap;
    private readonly FleetForecast forecast;
    private readonly FleetMenu menu;
    private readonly FleetCommandPanel commands;
    private const string SpacecraftSearch = "Search all spacecraft by name or slot";
    internal bool ViewingNodes => commands.ViewingNodes;
    private readonly RectTransform shade, board, axis;
    private readonly TMP_Text summary, counter, hint, title, subtitle, details, speedLabel, viewLabel, filterLabel;
    private readonly Button pause,groundLog;
    private readonly FlightGlyph pauseIcon;
    private readonly Slider speed;
    private readonly TMP_InputField query;
    private readonly Button previous, next, back, forward, track, locate, toolsButton;
    private readonly TMP_Text scopeLabel;
    private bool PlanLocked => Ctx.ManeuverNodeManager && Ctx.ManeuverNodeManager.LocksTracking;
    private readonly TMP_Text[] headings = new TMP_Text[5];
    private readonly Button[] headerButtons = new Button[5];
    private readonly Row[] rows = new Row[FleetRoster.PageSize];
    private static readonly string[] Filters = { "All statuses", "In contact", "Out of contact", "Finite fuel", "Scheduled", "Pending uploads", "Missed uploads" };
    private static readonly Color32 Accent = FlightTheme.Accent, Muted = FlightTheme.Muted,
        Active = FlightTheme.Primary, Idle = FlightTheme.Control, Green = new(107,241,195,255);
    private static readonly int[] Widths = { 335, 164, 165, 174, 194 };
    private const int Left = -792;
    private const TextAlignmentOptions Align = TextAlignmentOptions.MidlineLeft;
    private float refresh;
    internal bool Visible => shade && shade.gameObject.activeSelf;

    private sealed class Row
    {
        internal Button Button, Check;
        internal Image Mark, FuelBar, FuelLevel;
        internal RectTransform Tick;
        internal readonly TMP_Text[] Cells = new TMP_Text[5];
        internal FleetTimeline Timeline;
    }

    private TMP_Text Label(string value, float left, float y, float width, float size, Transform parent = null) =>
        LeftLabel(value, left, y, width, size, parent ?? board);

    private Button ActionButton(string label, float left, float y, float width, Action click, float height=44)
    {
        var t = MakeButton(label,left+width/2,y,width,()=>click(),board);
        var b = t.GetComponentInParent<Button>();
        ((RectTransform)b.transform).sizeDelta = new Vector2(width,height);
        b.navigation = new Navigation { mode = Navigation.Mode.None };
        b.image.color=FlightTheme.Control;
        return b;
    }

    private Button Arrow(string name,int direction,float left,float y,Action action)
    {
        var b=ActionButton(name,left,y,46,action);
        b.image.color=FlightTheme.Control;
        Caption(b).gameObject.SetActive(false);
        for(int sign=-1;sign<=1;sign+=2)
            Strip(b.transform,0,sign*4,13,2,FlightTheme.Muted).transform.localRotation=
                Quaternion.Euler(0,0,-direction*sign*45);
        return b;
    }

    private Button Toolbar(string name,float left,float width,Action action)
    {
        var button=ActionButton(name,left,344,width,action,52);
        button.image.color=FlightTheme.Control;
        MarkDropdown(Caption(button));
        return button;
    }

    private Slider BuildSpeedSlider()
    {
        // One hit area spans the caption, value and rail. Keep the slider's
        // travel the same width as the drawn rail, with padding at both ends.
        var track=Box(board,"Fleet time scale",282,442,284,68);
        track.gameObject.AddComponent<Image>().color=Color.clear;
        var rail=Strip(track,0,-13,260,4,FlightTheme.Line);
        var fill=Strip(rail.transform,0,0,0,0,Accent);
        var travel=Box(track,"Travel",0,-13,260,22);
        var thumb=Strip(travel,0,0,11,0,Accent);
        var slider=track.gameObject.AddComponent<Slider>();
        slider.navigation=new Navigation { mode=Navigation.Mode.None };
        slider.targetGraphic=thumb;
        slider.fillRect=fill.rectTransform;
        slider.handleRect=thumb.rectTransform;
        slider.wholeNumbers=true;
        slider.minValue=1;
        slider.onValueChanged.AddListener(value=>{
            var clock=Ctx.TimeController;
            if (clock.IsPlanningHeld || clock.Paused) return;
            clock.OnTimeScaleChanged(TimeUI.WarpAt(value));
            RefreshClock();
        });
        return slider;
    }

    private void RefreshClock()
    {
        var clock=Ctx.TimeController;
        Caption(pause).text=clock.Paused ? "Resume" : "Pause";
        pauseIcon.SetSymbol(clock.Paused ? FlightGlyph.Symbol.Play : FlightGlyph.Symbol.Pause);
        pause.interactable=clock.CanTogglePause;
        speed.interactable=!clock.Paused && !clock.IsPlanningHeld;
        // Lower the value without triggering a warp request when the thrust limit changes.
        float ceiling=Mathf.Ceil(TimeUI.SliderPosition(clock.EffectiveMaxTimeScale));
        if (speed.value>ceiling) speed.SetValueWithoutNotify(ceiling);
        speed.maxValue=ceiling;
        speed.SetValueWithoutNotify(TimeUI.SliderPosition(clock.RequestedScale));
        speedLabel.text = clock.IsPlanningHeld ? "Clock held" : clock.Paused ? "Paused" :
            clock.Destination != null ? "Warp" : $"{clock.RequestedScale:0.#}x";
        speedLabel.color = Accent;
    }

    internal FleetOperations(SimContext context, Transform parent, ScenarioData.FleetView saved, Action<NBody> locateOnMap)
    {
        Ctx = context;
        this.locateOnMap = locateOnMap;
        roster = new FleetRoster(Ctx.BodyService, Ctx.ConstellationRegistry, Ctx.Uplinks);
        forecast = new FleetForecast(Ctx.BodyService, Ctx.Uplinks.Stations);
        Ctx.Uplinks.Stations.Changed += forecast.Stop;
        Ctx.BodyService.BodyRemoved += roster.Forget;
        shade = OperationsScreen(parent, "Fleet Operations");
        board = Box(shade,"Operations console",0,0,1640,1040);
        FlightGlyph.Add(board, FlightGlyph.Symbol.Fleet, 46, 34, Accent, 442);
        Label("Fleet Operations", Left + 49, 442, 263, 30).fontStyle = FontStyles.Bold;
        summary=Label("",-468,442,251,19);
        summary.color=Muted;
        groundLog=ActionButton("Ground log",-208,442,158,GroundLog,48);
        activityButton=ActionButton("Activity",-36,442,155,ToggleActivity,48);
        FlightTheme.Toolbar(groundLog);
        FlightTheme.Toolbar(activityButton);
        Label("Time scale",152,456,126,18).color=Muted;
        speedLabel=Label("",278,456,134,19);
        speedLabel.alignment=TextAlignmentOptions.MidlineRight;
        pause = UnityEngine.Object.Instantiate(Resources.Load<Button>("Operations pause"), board, false);
        pause.name = "Pause";
        ((RectTransform)pause.transform).anchoredPosition = new Vector2(531, 442);
        pause.onClick.AddListener(() => { Ctx.TimeController.TogglePause(); Refresh(); });
        pauseIcon = pause.GetComponentInChildren<FlightGlyph>(true);
        FlightTheme.Toolbar(ActionButton("Close   [F]",635,442,157,Close,48));
        scopeLabel=Caption(Toolbar("Fleet scope",Left,340,ChooseScope));
        var field=Box(board,"Search fleet",-226,344,410,52);
        var bg=field.gameObject.AddComponent<Image>();
        bg.color=Idle;
        var area=Box(field,"Viewport",0,0,374,46);
        area.gameObject.AddComponent<RectMask2D>();
        var input=Label("",-187,0,374,20,area);
        input.enableAutoSizing=false;
        input.fontSize=20;
        input.overflowMode=TextOverflowModes.Overflow;
        query=CreateInput(field,area,bg,input);
        query.characterLimit=128;
        query.placeholder=Label("Search by name or slot",-187,0,374,20,area);
        ((TMP_Text)query.placeholder).color=Muted;
        query.onValueChanged.AddListener(_=>{roster.FirstPage(); Changed();});
        filterLabel=Caption(Toolbar("Filter",0,240,ChooseFilter));
        viewLabel=Caption(Toolbar("View",276,300,ChooseView));
        toolsButton=Toolbar("More tools",594,198,ChooseTools);
        int x=Left;
        for(int i=0;i<headings.Length;i++)
        {
            int column=i;
            var h=ActionButton("",x,261,Widths[i]-3,()=>Sort(column),40);
            h.image.color=Color.clear;
            headerButtons[i]=h;
            headings[i]=Caption(h);
            headings[i].fontSizeMax=18;
            headings[i].rectTransform.anchoredPosition=new Vector2(i==0 ? 46 : 4,0);
            headings[i].alignment=Align;
            x+=Widths[i];
        }
        axis=Box(board,"Minutes ahead",-109,261,670,38);
        for (int i=0;i<=6;i++)
            Text(axis,i==0 ? "Now" : $"+{i*15}",Mathf.Clamp(-335+i*670f/6,-310,310),0,56,17).color=Accent;
        for(int i=0;i<rows.Length;i++)
        {
            int index=i;
            var row=rows[i]=new Row();
            float y=206-i*56;
            row.Button=ActionButton("",Left,y,1032,()=>{ roster.PickRow(index); Changed(); },55);
            Caption(row.Button).gameObject.SetActive(false);
            row.Check=ActionButton("",Left+2,y,44,()=>{ roster.ToggleRow(index); Refresh(); },44);
            row.Check.image.color=Color.clear;
            Caption(row.Check).gameObject.SetActive(false);
            var outline=Strip(row.Check.transform,0,0,20,20,new Color32(92,129,150,255));
            row.Mark=Strip(outline.transform,0,0,16,16,Idle);
            row.Tick=Box(outline.transform,"Checked",0,0,20,20);
            Strip(row.Tick,-4,-1,7,2,Color.white).transform.localRotation=Quaternion.Euler(0,0,-45);
            Strip(row.Tick,2,1,12,2,Color.white).transform.localRotation=Quaternion.Euler(0,0,49);
            x=-516;
            for(int j=0;j<5;j++)
            {
                int pad=j==0 ? 43 : 0;
                row.Cells[j]=Label("",x+8+pad,0,Widths[j]-16-pad,20,row.Button.transform);
                x+=Widths[j];
            }
            row.FuelBar=Strip(row.Button.transform,111,0,90,6,FlightTheme.Line);
            row.FuelLevel=Strip(row.FuelBar.transform,0,0,90,6,Accent);
            row.FuelLevel.rectTransform.pivot=new Vector2(0,.5f);
            row.FuelLevel.rectTransform.anchoredPosition=new Vector2(-45,0);
            row.Timeline=Box(row.Button.transform,"Contact windows",167,0,670,30).gameObject.AddComponent<FleetTimeline>();
            row.Timeline.raycastTarget=false;
        }
        back=Arrow("Previous page",-1,Left,-385,()=>{ roster.TurnPage(-1); Changed(); });
        counter=Label("",-737,-385,150,18);
        counter.alignment=TextAlignmentOptions.Center;
        counter.color=Muted;
        forward=Arrow("Next page",1,-580,-385,()=>{ roster.TurnPage(1); Changed(); });
        hint=Label("",Left,-465,1584,19);
        hint.color=Muted;

        FlightTheme.Panel(Box(board,"Inspector",534,-65,516,716));
        title=Label("",310,234,320,27);
        subtitle=Label("",310,190,448,19);
        subtitle.color=Muted;
        previous=Arrow("Previous",-1,655,229,()=>Step(-1));
        next=Arrow("Next",1,714,229,()=>Step(1));
        Strip(board,534,142,448,1,FlightTheme.Line);
        details=Label("",310,-73,448,21);
        details.rectTransform.sizeDelta=new Vector2(448,370);
        details.alignment=TextAlignmentOptions.TopLeft;
        details.richText=true;
        track=ActionButton("Track satellite",310,-357,215,Track,50);
        locate=ActionButton("Ground Track",543,-357,215,Locate,50);
        track.image.color=locate.image.color=FlightTheme.Active;
        spacingStatus=Label("",310,-214,300,20);
        reviewSpacing=ActionButton("Review",618,-214,140,ReviewSpacing);
        reviewSpacing.image.color=Active;
        speed=BuildSpeedSlider();
        BuildSelection();
        BuildActivity();
        menu = new FleetMenu(board, CloseMenu);
        commands = new FleetCommandPanel(Ctx, shade, board, menu, forecast, CommandSubmitted);
        Restore(saved);
        shade.gameObject.SetActive(false);
    }

    private bool confirmRules;
    private void SetRules()
    {
        if (Ctx.IsMission) return;
        Ctx.GroundControl=!Ctx.GroundControl;
        confirmRules=false;
        Changed();
    }

    private void CloseMenu()
    {
        EndCorrections();
        viewingGroundLog = false;
        menu.Clear();
    }

    private void OpenMenu(string caption, string note, string searchPrompt = null)
    {
        confirmRules = viewingGroundLog = false;
        menu.Show(caption, note, searchPrompt, plainRows: corrections != null);
    }

    private void OpenDropdown(Button anchor, string selected = null)
    {
        confirmRules = viewingGroundLog = false;
        menu.Dropdown(anchor, selected);
    }

    private void SelectScope(string key)
    {
        roster.SelectScope(key);
        query.SetTextWithoutNotify("");
        Changed();
    }

    private void ChooseScope()
    {
        menu.Add("All spacecraft",()=>SelectScope(null));
        var primary=new HashSet<string>(roster.All.Select(e=>e.Group));
        foreach (var pair in roster.Scopes.OrderByDescending(p=>primary.Contains(p.Key)).ThenBy(p=>p.Value))
            menu.Add(pair.Value,()=>SelectScope(pair.Key));
        OpenMenu("Fleet scope","Show every member of one constellation or plane.",menu.HasPages ? "Search constellations and planes" : null);
    }

    private void ChooseFilter()
    {
        for(int i=0;i<Filters.Length;i++)
        {
            int index=i;
            menu.Add(Filters[i], () =>
            {
                roster.SetFilter((FleetRoster.Status)index);
                if (roster.Filter == FleetRoster.Status.Missed) tab = View.Uplinks;
                Changed();
            });
        }
        OpenDropdown(filterLabel.GetComponentInParent<Button>(),Filters[(int)roster.Filter]);
    }

    private void QuickFind()
    {
        foreach (var e in roster.All.OrderBy(c=>c.Name,StringComparer.OrdinalIgnoreCase))
            menu.Add($"{e.Name}     /     {e.Slot}",()=>
            {
                if (!e.Body) { Refresh(); return; }
                roster.Reveal(e);
                query.SetTextWithoutNotify("");
                Changed();
            });
        OpenMenu("Quick find","Select to reveal the row and inspect it without moving the camera.", SpacecraftSearch);
    }

    private bool FuelEditable(NBody body) => body && body.CanEditFlightConfiguration &&
        !body.MissionEngineLocked && Ctx.ManeuverNodeManager?.PlanUses(body)!=true;

    private void ChooseFuel()
    {
        // Freeze the exact target list while the operator reviews it, even at high warp.
        var targets = roster.SelectedCount > 0 ? roster.Selected() : roster.Matches.Select(e => e.Body).ToArray();
        string scope=roster.SelectedCount>0 ? "Checked spacecraft, including hidden rows" : roster.GroupKey==null ? "All spacecraft" : roster.Scopes[roster.GroupKey];
        if (roster.SelectedCount==0 && (roster.Filter!=FleetRoster.Status.All || query.text.Trim().Length>0)) scope+="   /   filtered";
        int empty=targets.Count(b=>b && b.FuelMassKilograms==0);
        int locked=targets.Count(b=>!FuelEditable(b));
        foreach (bool unlimited in new[]{false,true})
        {
            int changes=targets.Count(b=>FuelEditable(b) && b.UnlimitedPropellant!=unlimited);
            string label=unlimited ? "Use unlimited fuel" : "Use finite fuel";
            string count=changes==1 ? "1 change" : $"{changes} changes";
            menu.Add($"{label}     /     {count}",changes==0 ? null : ()=>ApplyFuel(targets,unlimited));
        }
        OpenMenu($"Batch fuel   /   {targets.Length} matched",scope+"\n"+
            $"All matching pages. {empty} empty, {locked} locked. Fuel mass stays unchanged.");
    }

    private void ApplyFuel(NBody[] targets,bool unlimited)
    {
        var live=new HashSet<NBody>(Ctx.BodyService.Bodies);
        int changed=0, skipped=0;
        foreach(var b in targets)
        {
            if (!b || !b.isActiveAndEnabled || !live.Contains(b)) { skipped++; continue; }
            if (b.UnlimitedPropellant==unlimited) continue;
            if (FuelEditable(b) && b.TrySetUnlimitedPropellant(unlimited))
            {
                b.Onboard.Log(unlimited ? "Unlimited fuel" : "Finite fuel");
                changed++;
            }
            else skipped++;
        }
        if (changed>0)
        {
            Ctx.Changes.Modified();
            forecast.Stop();
            Ctx.TrajectoryRenderer?.RequestPredictionRefresh();
        }
        notice=$"{(unlimited ? "Unlimited" : "Finite")} fuel   /   {changed} changed, {skipped} skipped, {targets.Length-changed-skipped} already set. Fuel mass unchanged.";
        noticeUntil=Time.unscaledTime+6;
        Refresh();
    }

    private string notice;
    private float noticeUntil;

    private void ChooseView()
    {
        for(int i=0;i<Views.Length;i++)
        {
            var view = (View)i;
            menu.Add(Views[i], () => { tab = view; confirmRules = false; Changed(); });
        }
        OpenDropdown(viewLabel.GetComponentInParent<Button>(),Views[(int)tab]);
    }

    private void ChooseCommand()
    {
        var recipients = roster.SelectedCount > 0 ? roster.Selected() : new[] { roster.Current.Body };
        if (roster.HiddenCount > 0)
        {
            var visible = roster.Selected(matchesOnly: true);
            if (visible.Length>0) menu.Add($"Only visible matches ({visible.Length})",() => CommandOptions(visible));
            menu.Add($"All selected ({recipients.Length})", () => CommandOptions(recipients));
            OpenMenu("Check recipients",$"{recipients.Length-visible.Length} selected spacecraft are outside this filter.");
            return;
        }
        CommandOptions(recipients);
    }

    private void CommandOptions(NBody[] recipients)
    {
        menu.Add("Schedule maneuver", () => ChooseDirection(recipients));
        if (roster.Current?.Body && recipients.Any(b=>b!=roster.Current.Body))
        {
            menu.Add("Match reference orbit",()=>
            {
                var leader=roster.Current.Body;
                bool layout=recipients.Any(b=>b!=leader && FormationTransfer.Shared(Ctx.ConstellationRegistry,leader,b,out _));
                commands.Open(recipients, roster.Current?.Body, new FleetCommand { Reference=leader,
                    Timing=layout ? FleetTiming.Formation : FleetTiming.ReferenceAltitude });
            });
        }
        menu.Add("Set attitude", () => ChoosePointing(recipients));
        if (Ctx.CanEditEngines)
            menu.Add("Configure propulsion",()=>commands.Open(recipients, roster.Current?.Body, new FleetCommand { Action=FleetCommand.Kind.Engine }));
        menu.Add("Cancel scheduled burns",()=>commands.Open(recipients, roster.Current?.Body, new FleetCommand { Action=FleetCommand.Kind.Cancel }));
        OpenMenu($"Command   /   {recipients.Length} spacecraft","Review each spacecraft before confirming. No changes yet.");
    }

    private void ChooseDirection(NBody[] recipients)
    {
        // A 1 m/s default can be shorter than one physics step on a light craft.
        // Start a new order at the minimum duration and preview each craft's delta-v.
        bool useDuration=recipients.Any(b=>b && b.FullThrustAccelerationMetersPerSecondSquared*
            BodyRuntimeCoordinator.BaseSimulationStep>=1);
        menu.AddDirections(direction=>commands.Open(recipients, roster.Current?.Body, new FleetCommand {Direction=direction, ByDuration=useDuration}));
        OpenMenu("Maneuver direction","Each satellite uses its own orbital frame.");
    }

    private void ChoosePointing(NBody[] recipients)
    {
        foreach (AttitudeController.PointingMode mode in Enum.GetValues(typeof(AttitudeController.PointingMode)))
            if (mode!=AttitudeController.PointingMode.Manual)
                menu.Add(mode.ToDisplayName(),()=>commands.Open(recipients, roster.Current?.Body, new FleetCommand {Action=FleetCommand.Kind.Point,Pointing=mode}));
        OpenMenu("Pointing mode","Inertial uses each spacecraft's configured direction.");
    }

    private void CommandSubmitted(FleetReview review, int sent)
    {
        int skipped = review.Rows.Count(row => !row.IsLeader && !row.InSlot) - sent;
        notice = $"{sent} commands accepted. {skipped} skipped. Open Activity to check results.";
        if (Ctx.GroundControl && sent > 0)
        {
            notice = $"{sent} queued for upload. Check Ground log for delivery and Activity for execution.";
            if (!review.Order.MaintainSpacing) tab = View.Uplinks;
        }
        noticeUntil = Time.unscaledTime + 6;
        forecast.Stop();
        if (activity.gameObject.activeSelf) ShowOperation(Ctx.Journal.Records.FirstOrDefault());
        if (sent > 0) Ctx.TrajectoryRenderer?.RequestPredictionRefresh();
        Refresh();
    }

    private void ChooseTools()
    {
        menu.Add(roster.Flat ? "Group by plane" : "Show flat list",()=>{roster.ToggleGrouping(); Changed();});
        menu.Add("Quick find",QuickFind);
        if (!Ctx.IsMission)
            menu.Add(Ctx.GroundControl ? "Mode   /   Ground control" : "Mode   /   Sandbox",()=>{confirmRules=true; Refresh();});
        if (Ctx.CanEditEngines && (roster.SelectedCount>0 || roster.Matches.Count>0)) menu.Add("Batch fuel",ChooseFuel);
        if (CurrentGroup(out _))
            menu.Add("Station keeping",ChooseMaintenance);
        menu.Add("Reset view",Reset);
        OpenDropdown(toolsButton);
    }

    internal void Show(bool returning=false)
    {
        shade.gameObject.SetActive(true);
        shade.SetAsLastSibling();
        FitBoard();
        EventSystem.current?.SetSelectedGameObject(null);
        var tracked=Ctx.CameraController.CurrentBody;
        if (!returning && !activity.gameObject.activeSelf && tracked && tracked.CompareTag("Satellite"))
        {
            roster.ShowTracked(tracked);
            query.SetTextWithoutNotify("");
        }
        Refresh();
    }

    private void Close()
    {
        commands.Close();
        if (spacingGroup != null) CloseActivity();
        forecast.Stop();
        CloseMenu();
        confirmRules=false;
        EventSystem.current?.SetSelectedGameObject(null);
        shade.gameObject.SetActive(false);
        // The hidden panel can outlive an entire fleet. Rebuild from the saved
        // selection and filters when it is opened again.
        roster.ReleaseRows();
        grid.Clear();
    }

    internal void Dispose()
    {
        commands.Dispose();
        EndCorrections();
        Ctx.Uplinks.Stations.Changed -= forecast.Stop;
        Ctx.BodyService.BodyRemoved -= roster.Forget;
        forecast.Stop();
        if (shade) UnityEngine.Object.Destroy(shade.gameObject);
    }

    private void FitBoard()
    {
        // Leave a margin even on tall and ultrawide canvases.
        float scale = Mathf.Min(1.06f, Mathf.Min((shade.rect.width - 64) / board.rect.width,
            (shade.rect.height - 32) / board.rect.height));
        if (!Mathf.Approximately(board.localScale.x,scale)) board.localScale=Vector3.one*scale;
    }

    internal void Tick(bool fleetKey)
    {
        FitBoard();
        if (!Ctx.CanCommandFleet) { Close(); return; }
        if (ViewingNodes || commands.IsOpen && !menu.Visible)
        {
            commands.Tick(fleetKey);
            return;
        }
        if (menu.Visible)
        {
            if (Input.GetKeyDown(KeyCode.Escape)) CloseMenu();
            else if (Ctx.BodyService.SatelliteCount==0 || !Ctx.BodyService.CentralBody) Close();
            else if (correctionWork!=null) TickCorrections();
            else if (viewingGroundLog && Time.unscaledTime>=refresh) UpdateGroundLog();
            return;
        }
        if (activity.gameObject.activeSelf && Ctx.BodyService.SatelliteCount>0 && Ctx.BodyService.CentralBody && !fleetKey)
        {
            if (Input.GetKeyDown(KeyCode.Escape)) ToggleActivity();
            else if (Input.GetKeyDown(KeyCode.RightArrow)) StepActivity(1);
            else if (Input.GetKeyDown(KeyCode.LeftArrow)) StepActivity(-1);
            else if (Time.unscaledTime>=refresh) Refresh();
            return;
        }
        if (Ctx.BodyService.SatelliteCount==0 || !Ctx.BodyService.CentralBody ||
            (!query.isFocused && (Input.GetKeyDown(KeyCode.Escape) || fleetKey)))
        {
            Close();
            return;
        }
        if (!query.isFocused && Input.GetKeyDown(KeyCode.RightArrow)) Step(1);
        if (!query.isFocused && Input.GetKeyDown(KeyCode.LeftArrow)) Step(-1);
        if (Time.unscaledTime>=refresh) Refresh();
    }

    private void Changed()
    {
        Ctx.Changes.Modified();
        Refresh();
    }

    private void Track()
    {
        if (confirmRules) { SetRules(); return; }
        if (PlanLocked || roster.Current == null || !roster.Current.Body || Ctx.BodyRuntimeCoordinator.IsTrackedSpacecraftThrusting) return;
        var target = roster.Current.Body;
        if (!Ctx.BodyService.IsRegistered(target)) { Refresh(); return; }
        Close();
        Ctx.CameraController.TrackBodyPreservingCameraMode(target);
    }

    private void Locate()
    {
        if (confirmRules) { confirmRules=false; Refresh(); return; }
        if (roster.Current == null || !roster.Current.Body) return;
        var target = roster.Current.Body;
        if (!Ctx.BodyService.IsRegistered(target)) { Refresh(); return; }
        Close();
        locateOnMap(target);
    }
}
