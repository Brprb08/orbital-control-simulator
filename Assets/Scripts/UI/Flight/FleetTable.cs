using System;
using System.Linq;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using static FlightControls;
using Entry = FleetRoster.Entry;
using Item = FleetRoster.Item;

internal sealed partial class FleetOperations
{
    private readonly FleetRoster roster;
    // Saved scenarios persist these numeric values.
    private enum View
    {
        Overview = 0, Propulsion = 1, Communications = 2, Orbit = 3,
        Attitude = 4, Maneuvers = 5, Timeline = 6, Uplinks = 7
    }
    private static readonly string[] Views = Enum.GetNames(typeof(View));
    private View tab;
    private double now;
    private static readonly string[][] Headers = {
        new[]{"Spacecraft","Contact","Fuel","","Next burn"},
        new[]{"Spacecraft","Fuel","Delta-v","Thrust","Engine"},
        new[]{"Spacecraft","Best station","Elevation","Slant range","Next change"},
        new[]{"Spacecraft","Apogee","Perigee","Inclination","Period"},
        new[]{"Spacecraft","Pointing","Response","Slew limit","Roll hold"},
        new[]{"Spacecraft","Plan","Next burn","Duration","Direction"},
        new[]{"Spacecraft","Now      +15"," +30"," +45"," +60        +75      +90"},
        new[]{"Spacecraft","Command","Delivery","Station","Time left / end"}
    };

    internal ScenarioData.FleetView Capture() => roster.Capture((int)tab, query.text);

    internal void Restore(ScenarioData.FleetView state)
    {
        CloseActivity();
        roster.Restore(state);
        query.SetTextWithoutNotify(state?.search?.Length <= 128 ? state.search : "");
        tab = (View)Math.Clamp(state?.tab ?? 0, 0, Views.Length - 1);
    }

    private void Reset()
    {
        roster.Reset();
        query.SetTextWithoutNotify("");
        Changed();
    }

    private int ColumnKey(int column) => (tab, column) switch
    {
        (_, 0) => 0,
        (View.Overview or View.Communications, 1) => 1,
        (View.Overview, 2) or (View.Propulsion, 1) => 2,
        (View.Propulsion, 2) => 3,
        _ => -1
    };

    private void Sort(int col)
    {
        int key=ColumnKey(col);
        if (key<0) return;
        roster.SortBy(key);
        Changed();
    }

    private void Step(int offset)
    {
        if (roster.Matches.Count < 2) return;
        roster.Step(offset);
        Changed();
    }

    private void RefreshRoster()
    {
        if (roster.Refresh(query.text, overview: tab == View.Overview))
        {
            notice = "The selected group is no longer available. Showing all spacecraft.";
            noticeUntil = Time.unscaledTime + 6;
        }
        scopeLabel.text = roster.GroupKey == null ? "All spacecraft" : roster.Scopes[roster.GroupKey];
        string contact = Ctx.Uplinks.Stations.Count == 0 ? "No stations" : $"{roster.Online} linked";
        string control = Ctx.GroundControl ? "Ground control" : Ctx.IsMission ? "Direct control" : "Sandbox";
        bool alert = Ctx.UIRoot?.ApproachPending == true;
        summary.color = alert ? FlightTheme.Amber : Muted;
        summary.text = $"{roster.Total} spacecraft     /     {contact}\n" +
            (alert ? "Close approach   [F]" : control +
                (roster.Empty > 0 ? $"     /     {roster.Empty} empty" : "") +
                (roster.Firing > 0 ? $"     /     {roster.Firing} firing" : ""));
    }

    private string Transition(Entry e) => Ctx.Uplinks.Stations.Count==0 ? "No stations" :
        FleetForecast.FormatContactTransition(forecast.Get(e.Body),now,e.Link.Site>0);
    private string NextBurn(Entry e) => e.Node==null ? "-" : e.Node.burnTime<=now ? "Active" : TimeFormatUtils.FleetClock(e.Node.burnTime-now);
    private string Plan(Entry e) => e.Node==null ? "-" :
        Ctx.ManeuverNodeManager.HasRendezvousPlan && Ctx.ManeuverNodeManager.CurrentNode==e.Node ?
        $"Rendezvous ({Ctx.ManeuverNodeManager.RendezvousBurnsRemaining})" :
        $"Queued ({e.Body.Onboard.Count})";

    private string OverviewBurn(Entry e)
    {
        if (e.Node!=null) return NextBurn(e);
        if (Ctx.Maintenance.Busy(e.Body)) return "Planning";
        return Ctx.Uplinks.Pending.Any(t=>t.Body==e.Body && t.Action==FleetCommand.Kind.Burn) ? "In outbox" : "-";
    }

    private string[] Values(Entry e)
    {
        var b=e.Body;
        var a=e.Attitude;
        return tab switch
        {
            View.Uplinks => UploadCells(e),
            View.Propulsion => new[]{e.Fuel,e.Reserve,$"{b.EffectiveThrustNewtons:G6} N",e.Engine},
            View.Communications => new[]{e.Station,e.Link.Site>0 ? $"{e.Link.Elevation:F1}°" : "-",
                e.Link.Site>0 ? $"{e.Link.Range:N1} km" : "-",Transition(e)},
            View.Orbit => FleetRoster.Orbit(e.Body, Ctx.BodyService),
            View.Attitude => new[]{e.Mode,!a ? "-" : a.snapAttitude ? "Instant" : "Slew",
                a ? $"{a.maxSlewRateDegPerSec:F1}°/s" : "-",a ? $"{a.rollHold:P0}" : "-"},
            View.Maneuvers => new[]{Plan(e),NextBurn(e),e.Node==null ? "-" : $"{e.Node.duration:F2} s",
                e.Node==null ? "-" : e.Node.usesVectorDirection ? "Vector" : e.Node.burnType.ToString()},
            _=>new[]{roster.ShowAltitude ? $"{roster.AltitudeKm(e):N1} km" : e.Link.Site>0 ? $"GS{e.Link.Site:00}" : "Offline",
                b.UnlimitedPropellant ? "Unlimited" : $"{e.Fraction*100:0}%", "",OverviewBurn(e)}
        };
    }

    private void RenderRow(Row row, Item item, int index)
    {
        row.Button.gameObject.SetActive(item!=null);
        row.Check.gameObject.SetActive(item!=null);
        if (item==null) return;
        DrawSelection(row,item);
        var e=item.Craft;
        bool graph=e!=null && tab == View.Timeline;
        row.Timeline.gameObject.SetActive(graph);
        bool gauge=tab == View.Overview && (e!=null ? !e.Body.UnlimitedPropellant : item.Finite>0);
        row.FuelBar.gameObject.SetActive(gauge);
        if (gauge)
        {
            // The group gauge covers only spacecraft with finite tanks.
            float fill=Mathf.Clamp01((float)(e!=null ? e.Fraction : item.Reference>0 ? item.Fuel/item.Reference : 0));
            row.FuelLevel.rectTransform.sizeDelta=new Vector2(90*fill,6);
            row.FuelLevel.color=fill<.1f ? Coral : fill<.25f ? Amber : new Color32(87,167,194,255);
        }
        row.Button.image.color=e==null ? Idle : e==roster.Current ? FlightTheme.Active :
            FlightTheme.Surface;
        string indent=new string(' ',item.Depth*4);
        row.Cells[0].color=e==null ? Accent : e.Body.RecentImpulse ? new Color32(255,184,72,255) : Color.white;
        row.Cells[0].text=indent+(e!=null ? e.Name :
            $"{(item.Expanded ? "- " : "+ ")} {item.Name}  ({item.Total})");
        string[] values=graph ? null : e!=null ? Values(e) : new[]{
            $"{item.Online}/{item.Total} linked",
            item.Finite==0 ? "Unlimited" : $"{(item.Reference>0 ? item.Fuel/item.Reference : 0):P0}   {item.Fuel:N1} kg",
            item.Finite==0 ? "" : $"{item.Finite} finite", item.Total==item.Finite ? "" : $"{item.Total-item.Finite} unlimited"};
        if (tab == View.Overview && e==null)
        {
            if (roster.ShowAltitude) values[0]="";
            values[1]=!gauge ? "Unlimited" : $"{(item.Reference>0 ? item.Fuel/item.Reference*100 : 0):0}%";
            if (item.Finite>0 && item.Finite!=item.Total) values[1]="Mixed";
            values[3]=item.Scheduled>0 ? $"{item.Scheduled} scheduled" : "-";
        }
        for (int j=1;j<5;j++)
        {
            var t=row.Cells[j];
            bool show=!graph && (tab != View.Overview || j!=3);
            t.gameObject.SetActive(show);
            if (!show) continue;
            t.text=values[j-1];
            t.color=e==null ? Muted : tab == View.Uplinks && j==2 ? DeliveryColor(e) : j==1 && (tab is View.Overview or View.Communications) ?
                Ctx.Uplinks.Stations.Count==0 ? Muted : e.Link.Site>0 ? Green : new Color32(255,132,132,255) :
                j==ColumnFuel && !e.Body.UnlimitedPropellant && e.Body.FuelMassKilograms<=0 ?
                new Color32(255,168,106,255) : tab == View.Overview && (j==2 && !gauge || j==4 && e.Node==null) ? Muted : FlightTheme.Ink;
        }
        if (graph)
        {
            var t=Ctx.GroundControl ? e.Upload : null;
            var strip=forecast.Get(e.Body);
            double window=t==null ? -1 : e.Link.Site>0 ? 0 : (strip?.NextWindow(now) ?? double.PositiveInfinity)-now;
            row.Timeline.Set(strip,now,e.Node==null ? -1 : e.Node.burnTime-now,
                t==null ? -1 : t.Data.deadline-now,t?.Data.station>0,window);
        }
    }

    private Color DeliveryColor(Entry e)
    {
        if (roster.Filter!=FleetRoster.Status.Missed && e.Upload!=null) return Amber;
        var last=Ctx.Uplinks.LastReport(e.Body.ScenarioId);
        return last?.Missed==true ? Coral : last?.state==FleetState.Onboard ? Green : Muted;
    }

    private int ColumnFuel => tab == View.Overview ? 2 : tab == View.Propulsion ? 1 : -1;

    private TMP_Text selectedCount;
    private Button commandButton, clearSelection, matchSelection, historyButton, ordersButton;
    private bool inspectOutbox;

    private void BuildSelection()
    {
        matchSelection=ActionButton("Select matches",-293,-385,232,()=> {
            roster.SelectMatches();
            Refresh();
        },50);
        matchSelection.image.color=FlightTheme.Active;
        clearSelection=ActionButton("Clear",-424,-385,110,()=>{ roster.ClearSelection(); Refresh(); },50);
        selectedCount=Label("",Left,-457,1032,19);
        selectedCount.color=Accent;
        commandButton=ActionButton("Command",-42,-385,282,ChooseCommand,50);
        commandButton.image.color=Active;
        ordersButton=ActionButton("Flight plan",310,-289,215,()=>ShowLog(false),48);
        historyButton=ActionButton("History",543,-289,215,()=>ShowLog(true),48);
        ordersButton.image.color=historyButton.image.color=FlightTheme.Control;
        MarkDropdown(Caption(commandButton));
    }

    private void DrawSelection(Row row,Item item)
    {
        int count = item.Checked;
        row.Tick.gameObject.SetActive(count>0 && count>=item.Total);
        row.Mark.color=count==0 ? FlightTheme.Surface : count<item.Total ? Muted : Active;
    }

    private void UpdateSelection()
    {
        int hidden = roster.HiddenCount;
        selectedCount.text=hidden>0 ? $"{hidden} selected outside this filter. Check recipients before sending." : "";
        selectedCount.gameObject.SetActive(hidden>0 && Time.unscaledTime>=noticeUntil);
        Caption(matchSelection).text=roster.GroupKey!=null && roster.Filter==FleetRoster.Status.All && query.text.Trim().Length==0 && roster.Current?.Member &&
            roster.Current.Group==roster.GroupKey ? "Select constellation" : "Select matches";
        matchSelection.interactable=roster.Matches.Count>0;
        clearSelection.gameObject.SetActive(roster.SelectedCount>0);
        commandButton.interactable=(roster.SelectedCount>0 || roster.Current!=null) && !confirmRules;
        Caption(commandButton).text=roster.SelectedCount>0 ? $"Choose command ({roster.SelectedCount})" : "Choose command";
        bool inspected=roster.Current!=null && !confirmRules;
        bool hasUpload=inspected && Ctx.Uplinks.First(roster.Current.Body)!=null;
        inspectOutbox=tab == View.Uplinks || tab == View.Overview && inspected && hasUpload && roster.Current.Node==null;
        bool showOrders=inspected && (inspectOutbox ? hasUpload : roster.Current.Node!=null || tab == View.Maneuvers);
        bool showHistory=inspected && (roster.Current.Body.Onboard.History.Count>0 || tab is View.Maneuvers or View.Uplinks);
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

    private static readonly Unity.Profiling.ProfilerMarker RefreshMarker = new("Orbit.Fleet.Refresh");
    private void Refresh()
    {
        using var sample = RefreshMarker.Auto();
        refresh=Time.unscaledTime+.25f;
        now=Ctx.BodyRuntimeCoordinator.SimulationTimeSeconds;
        RefreshRoster();
        groundLog.gameObject.SetActive(Ctx.GroundControl || Ctx.Uplinks.Pending.Count>0 || Ctx.Uplinks.HasReports || tab == View.Uplinks);
        if (!activity.gameObject.activeSelf)
            forecast.Update(roster.VisibleBodies(),now,tab == View.Uplinks && roster.Filter!=FleetRoster.Status.Missed && roster.Current!=null &&
                roster.Current.Link.Site==0 && roster.Current.Upload!=null ? roster.Current.Body.ScenarioId : null);
        RefreshClock();
        if (activity.gameObject.activeSelf)
        {
            DrawActivity();
            return;
        }
        filterLabel.text=Filters[(int)roster.Filter];
        filterLabel.color=roster.Filter==FleetRoster.Status.All ? FlightTheme.Ink : Accent;
        viewLabel.text="View   /   "+Views[(int)tab];
        for(int i=0;i<5;i++)
        {
            int key=ColumnKey(i);
            bool sorted=key>=0 && roster.Flat && roster.SortKey==key;
            string name=roster.ShowAltitude && i==1 ? "Altitude" : Headers[(int)tab][i];
            headings[i].text=name+(sorted ? roster.Descending ? "   (desc)" : "   (asc)" : "");
            headings[i].color=sorted ? Accent : Muted;
            var header=headerButtons[i];
            header.gameObject.SetActive((tab != View.Timeline || i==0) && (tab != View.Overview || i!=3));
            header.interactable=key>=0;
        }
        axis.gameObject.SetActive(tab == View.Timeline);
        int start=roster.Page*rows.Length;
        for(int i=0;i<rows.Length;i++)
            RenderRow(rows[i],start+i<roster.Items.Count ? roster.Items[start+i] : null,i);
        back.gameObject.SetActive(roster.Items.Count>rows.Length);
        forward.gameObject.SetActive(roster.Items.Count>rows.Length);
        back.interactable=start>0;
        forward.interactable=start+rows.Length<roster.Items.Count;
        counter.gameObject.SetActive(roster.Items.Count==0 || roster.Items.Count>rows.Length);
        counter.text=roster.Items.Count==0 ? "No matches" :
            $"{start+1}-{Math.Min(start+rows.Length,roster.Items.Count)} of {roster.Items.Count}";
        hint.text=tab == View.Timeline ? "Green shows contact. Amber marks the next burn. The 90-minute forecast assumes no further burns." :
            tab == View.Communications ? "AOS means contact begins. LOS means contact ends. Forecasts assume no further burns." : "";
        if (tab == View.Propulsion) hint.text="Fuel shows how much of the starting load remains. More tools > Batch fuel switches between finite and unlimited.";
        if (tab == View.Uplinks) hint.text=roster.Filter==FleetRoster.Status.Missed ? "Last result per spacecraft. Ground recorded no acknowledgement. Open History for earlier orders." :
            roster.Filter==FleetRoster.Status.Pending ? "Pending orders can still arrive. Pass times assume no further burns. Check Ground log for missed uploads." :
            LatestBatchProgress() ?? "Ground log shows the first pending order or last result. Passes are coast estimates. Only an acknowledgement confirms delivery.";
        if (tab == View.Timeline && Ctx.Uplinks.Active) hint.text="Green contact   /   Blue upload (pale = possible pass)   /   Pink deadline   /   Amber onboard burn   /   90 min coast estimate";
        if (tab == View.Maneuvers) hint.text="Click a satellite to see its full burn queue. Choose command to schedule another maneuver.";
        if (Time.unscaledTime<noticeUntil) hint.text=notice;
        RenderInspector();
        DrawSpacingStatus();
        UpdateSelection();
        hint.gameObject.SetActive(!selectedCount.gameObject.activeSelf && hint.text.Length>0);
    }

    private void RenderInspector()
    {
        var e=roster.Current;
        bool showArrows=!confirmRules && roster.Matches.Count>1;
        previous.gameObject.SetActive(showArrows);
        next.gameObject.SetActive(showArrows);
        title.rectTransform.sizeDelta=new Vector2(showArrows ? 320 : 448,70);
        title.rectTransform.anchoredPosition=new Vector2(showArrows ? 470 : 534,234);

        track.gameObject.SetActive(confirmRules || e!=null);
        locate.gameObject.SetActive(confirmRules || e!=null);
        track.interactable=confirmRules || !PlanLocked && e!=null && !Ctx.BodyRuntimeCoordinator.IsTrackedSpacecraftThrusting;
        locate.interactable=confirmRules || e!=null;
        Caption(track).text=confirmRules ? "Apply preset" : PlanLocked ? "Tracking locked by plan" : "Track satellite";
        Caption(locate).text=confirmRules ? "Cancel" : "Ground Track";
        details.lineSpacing=confirmRules ? 12 : tab is View.Maneuvers or View.Uplinks ? 4 : tab == View.Overview ? 98 : 20;
        details.textWrappingMode=confirmRules || tab == View.Uplinks ? TMPro.TextWrappingModes.Normal : TMPro.TextWrappingModes.NoWrap;
        if (confirmRules)
        {
            title.text=Ctx.GroundControl ? "Switch to Sandbox?" : "Switch to Ground control?";
            subtitle.text="Scenario-wide command rules";
            details.text=Ctx.GroundControl ?
                "Sandbox applies new commands immediately.\n\nPending uploads stay in the outbox. Their deadlines still apply, and onboard burns continue." :
                "Fleet commands need six seconds of station contact to upload. Manual thrust needs a live link.\n\nFlexible burns can wait for delivery. Fixed burns expire at ignition. Once onboard, burns run even if contact drops.\n\nOpen Activity to check delivery and execution.";
            return;
        }
        title.text=e?.Name ?? "No matching spacecraft";
        subtitle.text=e==null ? "Adjust the filters or reset the view" : e.Member ?
            $"{e.Member.constellationName}     /     Plane {e.Member.planeIndex+1}     /     Slot {e.Member.slotIndex+1}" : "Independent spacecraft";
        if (e==null)
        {
            details.text="";
            if (tab == View.Uplinks && roster.Filter is FleetRoster.Status.Pending or FleetRoster.Status.Missed)
            {
                title.text=roster.Filter==FleetRoster.Status.Pending ? "No pending uploads" : "No missed uploads";
                subtitle.text="Within the current fleet filters";
                details.text=roster.Filter==FleetRoster.Status.Pending ? "Open Ground log to check for missed uploads." : "Open Ground log to check pending orders.";
            }
            return;
        }
        if (tab == View.Uplinks) { DrawUploads(e); return; }
        if (tab == View.Maneuvers)
        {
            details.text=Cyan+"BURN QUEUE</color>    "+Plan(e)+"\n";
            int index=0;
            if (Ctx.ManeuverNodeManager)
                foreach (var burn in e.Body.Onboard)
                {
                    if (index==4) { details.text+="\nSee Flight plan for remaining burns."; break; }
                    string direction=burn.usesVectorDirection ? "Vector" : burn.burnType.ToDisplayName();
                    string countdown=burn.burnTime<=now ? "Active" : "In "+TimeFormatUtils.FleetClock(burn.burnTime-now);
                    details.text+=$"\n{++index}.  {direction}<pos=49%>{Cyan}{countdown}</color>\nT+{burn.burnTime:F2} s<pos=49%>{burn.duration:F3} s duration\n";
                }
            if (index==0) details.text+="\nNo scheduled burns.";
            return;
        }
        string Section(string name) => Cyan+name+"</color>\n";
        string Line(string key,string value) => key+"<pos=45%>"+value+"\n";
        var b=e.Body;
        string network=Section("CONTACT")+Line("Station",e.Station)+Line("Next change",Transition(e));
        string plan=Section("FLIGHT PLAN")+Line("Schedule",Plan(e))+Line("Next burn",NextBurn(e));
        if (tab == View.Orbit)
        {
            var orbit=FleetRoster.Orbit(e.Body, Ctx.BodyService);
            details.text=Section("ORBIT")+Line("Apogee",orbit[0])+Line("Perigee",orbit[1])+
                Line("Inclination",orbit[2])+Line("Period",orbit[3])+"\n"+plan;
        }
        else if (tab == View.Propulsion)
            details.text=Section("PROPELLANT")+Line("Fuel left",e.FuelDetail)+
                Line("Starting fuel",b.UnlimitedPropellant ? "Unlimited" : $"{b.FuelReferenceKg:N2} kg")+Line("Delta-v",e.Reserve)+
                "\n"+Section("ENGINE")+Line("State",e.Engine)+Line("Thrust",$"{b.EffectiveThrustNewtons:G6} N")+
                Line("Specific impulse",$"{b.SpecificImpulseSeconds:N1} s")+Line("Multiplier",$"{b.ThrustScale:G4}x");
        else if (tab == View.Attitude)
        {
            var attitude=Values(e);
            details.text=Section("ATTITUDE")+Line("Pointing",e.Mode)+Line("Response",attitude[1])+
                Line("Slew limit",attitude[2])+Line("Roll hold",attitude[3])+"\n"+plan;
        }
        else if (tab is View.Communications or View.Timeline)
            details.text=network+Line("Elevation",e.Link.Site>0 ? $"{e.Link.Elevation:F1}°" : "-")+
                Line("Slant range",e.Link.Site>0 ? $"{e.Link.Range:N1} km" : "-")+"\n"+
                Section("COMMANDS")+Line("Delivery",UploadCells(e)[1])+Line("Next burn",NextBurn(e));
        else
        {
            string change=Transition(e);
            if (change.StartsWith("LOS  ") || change.StartsWith("AOS  ")) change=change.Substring(5);
            details.text=Line("Contact",Ctx.Uplinks.Stations.Count==0 ? "No stations" : e.Station)+
                (Ctx.Uplinks.Stations.Count==0 ? "" : Line(e.Link.Site>0 ? "Link ends in" : "Next pass in",change))+
                Line("Propellant",b.UnlimitedPropellant ? "Unlimited" : $"{b.FuelMassKilograms:N1} kg")+
                (b.UnlimitedPropellant ? "" : Line("Delta-v",e.Reserve))+Line("Pointing",e.Mode)+Line("Next burn",OverviewBurn(e));
        }
    }
}
