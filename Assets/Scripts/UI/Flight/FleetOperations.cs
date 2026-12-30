using System;

using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

internal sealed partial class GroundTrackMap
{
    private FleetOperations operations;
    private ScenarioData.FleetView savedFleet;
    internal bool ViewingFleetNodes => operations?.ViewingNodes == true;
    internal bool FleetOpen => operations?.Visible == true;
    internal void OpenFleet()
    {
        if (!ctx.CanCommandFleet) return;
        CloseFlightCommunications();
        operations ??= new FleetOperations(this);
        operations.Show();
    }
    internal void TickFleet() => TickFleet(Input.GetKeyDown(KeyCode.F));
    internal void TickFleet(bool fleetKey) => operations.Tick(fleetKey);

    private sealed partial class FleetOperations
    {
        private readonly GroundTrackMap map;
        private SimContext Ctx => map.ctx;
        private readonly FleetForecast forecast;
        private readonly RectTransform shade, board, axis;
        private readonly TMP_Text summary, counter, hint, title, subtitle, details, speedLabel, viewLabel, filterLabel;
        private readonly Button pause,groundLog;
        private readonly Slider speed;
        private readonly TMP_InputField query;
        private readonly Button previous, next, back, forward, track, locate, toolsButton;
        private readonly TMP_Text scopeLabel;
        private bool PlanLocked => Ctx.ManeuverNodeManager && Ctx.ManeuverNodeManager.LocksTracking;
        private readonly TMP_Text[] headings = new TMP_Text[5];
        private readonly Button[] headerButtons = new Button[5];
        private readonly Row[] rows = new Row[10];
        private static readonly string[] Views = { "Overview", "Propulsion", "Communications", "Orbit", "Attitude", "Maneuvers", "Timeline", "Uplinks" };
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

        private TMP_Text Label(string value, float left, float y, float width, float size, Transform parent = null)
        {
            var t = Text(parent ?? board,value,left+width/2,y,width,size,Align);
            t.richText = false;
            return t;
        }

        private Button ActionButton(string label, float left, float y, float width, Action click, float height=44)
        {
            var t = map.Button(label,left+width/2,y,width,()=>click(),board);
            var b = t.GetComponentInParent<Button>();
            ((RectTransform)b.transform).sizeDelta = new Vector2(width,height);
            b.navigation = new Navigation { mode = Navigation.Mode.None };
            b.image.color=FlightTheme.Control;
            return b;
        }

        private static TMP_Text Caption(Button b) => b.GetComponentInChildren<TMP_Text>(true);

        private static Image Strip(Transform parent,float x,float y,float w,float h,Color32 color)
        {
            var image=Box(parent,"Line",x,y,w,h).gameObject.AddComponent<Image>();
            image.color=color;
            image.raycastTarget=false;
            return image;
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
            pause.interactable=clock.CanTogglePause;
            speed.interactable=!clock.Paused && !clock.IsPlanningHeld;
            // Lower the value without triggering a warp request when the thrust limit changes.
            float ceiling=Mathf.Ceil(TimeUI.SliderPosition(clock.EffectiveMaxTimeScale));
            if (speed.value>ceiling) speed.SetValueWithoutNotify(ceiling);
            speed.maxValue=ceiling;
            speed.SetValueWithoutNotify(TimeUI.SliderPosition(clock.RequestedScale));
            speedLabel.text=clock.IsPlanningHeld ? "Clock held" : $"{clock.RequestedScale:0.#}x";
            speedLabel.color=speed.interactable ? Accent : Muted;
        }

        internal FleetOperations(GroundTrackMap owner)
        {
            map = owner;
            forecast = new FleetForecast(Ctx.BodyService, Ctx.Uplinks.Stations);
            Ctx.Uplinks.Stations.Changed += forecast.Stop;
            Ctx.BodyService.BodyRemoved += ForgetSelection;
            shade = Box(map.root.parent,"Fleet Operations",0,0,0,0);
            shade.anchorMin = Vector2.zero;
            shade.anchorMax = Vector2.one;
            shade.gameObject.AddComponent<Image>().color = FlightTheme.Canvas;
            board = Box(shade,"Operations console",0,0,1640,1040);
            Label("Fleet operations",Left,442,290,34);
            summary=Label("",-491,442,267,19);
            summary.color=Muted;
            groundLog=ActionButton("Ground log",-208,442,158,GroundLog,48);
            activityButton=ActionButton("Activity",-36,442,155,ToggleActivity,48);
            activityButton.image.color=FlightTheme.Active;
            Label("Time scale",152,456,126,18).color=Muted;
            speedLabel=Label("",278,456,134,19);
            speedLabel.alignment=TextAlignmentOptions.MidlineRight;
            pause=ActionButton("Pause",445,442,172,()=>{ Ctx.TimeController.TogglePause(); Refresh(); },48);
            ActionButton("Close   [F]",635,442,157,Close,48).image.color=FlightTheme.Control;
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
            query.onValueChanged.AddListener(_=>{pageIndex=0; Changed();});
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
                row.Button=ActionButton("",Left,y,1032,()=>PickRow(index),55);
                Caption(row.Button).gameObject.SetActive(false);
                row.Check=ActionButton("",Left+2,y,44,()=>ToggleRow(index),44);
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
            back=Arrow("Previous page",-1,Left,-385,()=>TurnPage(-1));
            counter=Label("",-737,-385,150,18);
            counter.alignment=TextAlignmentOptions.Center;
            counter.color=Muted;
            forward=Arrow("Next page",1,-580,-385,()=>TurnPage(1));
            hint=Label("",Left,-465,1584,19);
            hint.color=Muted;

            Box(board,"Inspector",534,-65,516,716).gameObject.AddComponent<Image>().color=FlightTheme.Surface;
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
            BuildCommands();
            BuildMenu();
            Restore(map.savedFleet);
            shade.gameObject.SetActive(false);
        }

        private bool confirmRules;
        private void SetRules()
        {
            if (Ctx.IsMission) return;
            Ctx.RequireUplink=!Ctx.RequireUplink;
            confirmRules=false;
            Changed();
        }

        private void ChooseView()
        {
            for(int i=0;i<Views.Length;i++)
            {
                int view=i;
                options.Add((Views[i],()=>{ tab=view; confirmRules=false; Changed(); }));
            }
            OpenDropdown(viewLabel.GetComponentInParent<Button>(),Views[tab]);
        }

        private void ChooseTools()
        {
            options.Add((flat ? "Group by plane" : "Show flat list",()=>{flat=!flat; pageIndex=0; Changed();}));
            options.Add(("Quick find",QuickFind));
            if (!Ctx.IsMission)
                options.Add((Ctx.RequireUplink ? "Mode   /   Ground control" : "Mode   /   Sandbox",()=>{confirmRules=true; Refresh();}));
            if (Ctx.CanEditEngines && (chosen.Count>0 || entries.Count>0)) options.Add(("Batch fuel",ChooseFuel));
            if (CurrentGroup(out _))
                options.Add(("Station keeping",ChooseMaintenance));
            options.Add(("Reset view",Reset));
            OpenDropdown(toolsButton);
        }

        internal void Show(bool returning=false)
        {
            shade.gameObject.SetActive(true);
            shade.SetAsLastSibling();
            FitBoard();
            EventSystem.current?.SetSelectedGameObject(null);
            var tracked=Ctx.CameraTracker.CurrentBody;
            if (!returning && !activity.gameObject.activeSelf && tracked && tracked.CompareTag("Satellite"))
            {
                var member=tracked.GetComponent<ConstellationMember>();
                groupKey=member ? "g:"+member.constellationId : "solo";
                selectedId=tracked.ScenarioId;
                filter=pageIndex=0;
                query.SetTextWithoutNotify("");
                chosen.Clear();
                reveal=true;
            }
            Refresh();
        }

        private void Close()
        {
            EndCommands();
            if (spacingGroup != null) CloseActivity();
            forecast.Stop();
            CloseMenu();
            confirmRules=false;
            EventSystem.current?.SetSelectedGameObject(null);
            shade.gameObject.SetActive(false);
            // The hidden panel can outlive an entire fleet. Rebuild from the saved
            // selection and filters when it is opened again.
            cache.Clear();
            liveBodies.Clear();
            all.Clear();
            entries.Clear();
            items.Clear();
            current = null;
            matches.Clear();
            grid.Clear();
            focus = null;
            recipients = null;
            coordination = null;
            lastPreview = null;
        }

        private void ForgetSelection(NBody body) => chosen.Remove(body);

        internal void Dispose()
        {
            RestoreFlightHud();
            // The canvas may already be gone. Release the active plan without
            // navigating back through the node editor and command review.
            if (corrections != null) EndCorrections();
            else if (holding && Ctx.TimeController) Ctx.TimeController.EndPlanningHold();
            holding = false;
            Ctx.Uplinks.Stations.Changed -= forecast.Stop;
            Ctx.BodyService.BodyRemoved -= ForgetSelection;
            forecast.Stop();
            foreach (var orbit in previewOrbits)
                if (orbit.Line) UnityEngine.Object.Destroy(orbit.Line.gameObject);
            if (shade) UnityEngine.Object.Destroy(shade.gameObject);
        }

        private void FitBoard()
        {
            float scale=Mathf.Min(shade.rect.width / board.rect.width,shade.rect.height / board.rect.height);
            if (!Mathf.Approximately(board.localScale.x,scale)) board.localScale=Vector3.one*scale;
        }

        internal void Tick(bool fleetKey)
        {
            FitBoard();
            if (!Ctx.CanCommandFleet) { Close(); return; }
            if (ViewingNodes) { TickNodes(fleetKey); return; }
            if (commandPanel.gameObject.activeSelf && !menuRoot.gameObject.activeSelf)
            {
                TickCommands();
                return;
            }
            if (menuRoot.gameObject.activeSelf)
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
            Ctx.Scenarios?.Modified();
            Refresh();
        }

        private void Track()
        {
            if (confirmRules) { SetRules(); return; }
            if (PlanLocked || current == null || !current.Body || Ctx.BodyRuntimeCoordinator.IsTrackedSpacecraftThrusting) return;
            var target = current.Body;
            if (!Ctx.BodyService.IsRegistered(target)) { Refresh(); return; }
            Close();
            Ctx.CameraController.TrackBodyPreservingCameraMode(target);
        }

        private void Locate()
        {
            if (confirmRules) { confirmRules=false; Refresh(); return; }
            if (current == null || !current.Body) return;
            var target = current.Body;
            if (!Ctx.BodyService.IsRegistered(target)) { Refresh(); return; }
            Close();
            map.selected=target;
            map.scope=Scope.Single;
            map.returnToFleet=true;
            map.Toggle();
        }
    }
}
