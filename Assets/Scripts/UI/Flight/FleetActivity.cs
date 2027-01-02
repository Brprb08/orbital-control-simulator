using System;
using System.Linq;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using static FlightControls;
using Cell = FleetActivityGrid.Cell;
using ActivityFilter = FleetActivityGrid.Status;

internal sealed partial class FleetOperations
{
    private RectTransform activity;
    private readonly Image[] progressSegments=new Image[5];
    private Button attention, pageGrid, activityButton, sourceButton, metricButton, issueButton, groupAction, nextMatch, inspectCell, withdrawCell, slotDetails;
    private TMP_Text activityName, activitySummary, activityHint, cellName, cellLocation, cellState, cellNote, cellNumbers, cellExtra;
    private readonly Button[] matrix=new Button[FleetActivityGrid.Columns * FleetActivityGrid.RowsPerPage];
    private readonly Outline[] outlines=new Outline[FleetActivityGrid.Columns * FleetActivityGrid.RowsPerPage];
    private readonly TMP_Text[] planeNames=new TMP_Text[FleetActivityGrid.RowsPerPage];
    private readonly FleetActivityGrid grid = new();
    private FleetOperation operation;
    private int metric;
    private static readonly string[] Metrics={"Outcome","Fuel","Contact","Engine","Altitude (km)","Next burn"};
    private static readonly string[] Issues={"All recipients","Needs attention","Waiting for upload","Onboard or firing","Verified or applied","Missed uploads","Partial burns","Canceled or withdrawn"};
    private static readonly Color32 Amber=FlightTheme.Amber, Coral=FlightTheme.Coral;

    private void BuildActivity()
    {
        var layer = OperationsLayer(board, "Activity", -55, 1640, 930);
        activity=Box(layer,"Fleet matrix",0,55,1640,1040);
        Button Make(string name,float x,float y,float w,Action onClick)
        {
            var button=MakeButton(name,x+w/2,y,w,()=>onClick(),activity).GetComponentInParent<Button>();
            button.image.color=FlightTheme.Control;
            button.navigation=new Navigation { mode=Navigation.Mode.None };
            return button;
        }
        TMP_Text Paragraph(float top,float height)
        {
            var t=Label("",312,top-height/2,448,21,activity);
            t.rectTransform.sizeDelta=new Vector2(448,height);
            t.alignment=TextAlignmentOptions.TopLeft;
            t.textWrappingMode=TextWrappingModes.Normal;
            t.lineSpacing=9;
            return t;
        }
        sourceButton=Make("Operations",Left,356,354,ChooseOperation);
        metricButton=Make("View",-418,356,316,ChooseMetric);
        issueButton=Make("Filter",-82,356,336,ChooseIssue);
        MarkDropdown(Caption(sourceButton));
        MarkDropdown(Caption(metricButton));
        MarkDropdown(Caption(issueButton));
        attention=Make("Needs attention",-13,249,267,()=>
        {
            grid.SetFilter(grid.Filter != ActivityFilter.All ? ActivityFilter.All :
                operation.results.Any(r => r.Issue) ? ActivityFilter.Attention : ActivityFilter.Waiting);
            Refresh();
        });
        attention.image.color=new Color32(126,64,52,255);
        var colors=new[]{Green,Accent,Amber,Coral,Muted};
        for(int i=0;i<colors.Length;i++)
        {
            var segment=progressSegments[i]=Box(activity,"Progress",0,177,0,6).gameObject.AddComponent<Image>();
            segment.color=colors[i];
            segment.raycastTarget=false;
        }
        activityName=Label("",Left,268,755,29,activity);
        activityName.color=Accent;
        activitySummary=Label("",Left,218,755,21,activity);
        Label("PLANE",Left,145,139,17,activity).color=Muted;
        for (int i = 0; i < slotNumbers.Length; i++)
        {
            var heading = slotNumbers[i] = Text(activity, $"{i + 1:00}", -604 + i * 86, 145, 78, 18);
            heading.color = Muted;
        }
        for(int i=0;i<matrix.Length;i++)
        {
            int slot = i;
            int row = i / FleetActivityGrid.Columns, column = i % FleetActivityGrid.Columns;
            float y = 83 - row * 81;
            if (column == 0)
            {
                var label = planeNames[row] = Label("", Left, y, 132, 19, activity);
                label.color = Muted;
                label.rectTransform.sizeDelta = new Vector2(132, 64);
            }
            var b = matrix[i] = Make("Slot " + i, -643 + column * 86, y, 78, () => FocusCell(slot));
            ((RectTransform)b.transform).sizeDelta=new Vector2(78,65);
            var edge=outlines[i]=b.gameObject.AddComponent<Outline>();
            edge.effectColor=Color.white;
            edge.effectDistance=new Vector2(2,-2);
            Caption(b).richText = false;
        }
        activityHint=Label("",Left,-325,1040,19,activity);
        activityHint.color=Muted;
        nextMatch=Make("Next match",Left,-415,228,()=>StepActivity(1));
        groupAction=Make("Actions",-540,-415,336,()=>
        {
            if (spacingGroup!=null) StartCorrections(spacingGroup);
            else ActivityActions();
        });
        groupAction.image.color=Active;
        pageGrid=Make("Next page",-180,-415,260,()=>
        {
            grid.FocusId = grid.NextPage?.Id;
            DrawActivity();
        });
        FlightTheme.Panel(Box(activity, "Spacecraft details", 534, -42, 516, 854));
        cellName=Label("",312,325,448,28,activity);
        cellLocation=Label("",312,279,448,19,activity);
        cellLocation.color=Muted;
        cellState=Label("",312,199,448,25,activity);
        cellNote=Paragraph(150,137);
        cellNumbers=Paragraph(-10,155);
        cellExtra=Paragraph(-188,105);
        cellExtra.color=Muted;
        inspectCell=Make("Inspect in fleet",312,-391,216,InspectCell);
        withdrawCell=Make("Withdraw",544,-391,216,WithdrawCell);
        slotDetails=Make("Slot details",544,-391,216,ShowSlotDetails);
        slotAction=Make("Slot assignment",544,-391,216,ChooseSlotAction);
        CloseActivity();
    }

    private void CloseActivity()
    {
        spacingGroup=null;
        activity.parent.gameObject.SetActive(false);
        activity.gameObject.SetActive(false);
        Caption(activityButton).text="Activity";
        FlightHud.SetToolbarActive(activityButton, false);
        operation=null;
        grid.Clear();
    }

    private void ToggleActivity()
    {
        if (activity.gameObject.activeSelf) CloseActivity();
        else OpenActivity(Ctx.Journal.Records.FirstOrDefault());
        Refresh();
    }

    private void OpenActivity(FleetOperation op)
    {
        confirmRules=false;
        activity.parent.gameObject.SetActive(true);
        activity.gameObject.SetActive(true);
        Caption(activityButton).text="Back to fleet";
        FlightHud.SetToolbarActive(activityButton, true);
        ShowOperation(op);
    }

    internal void OpenTransfer(FleetOperation op,string focusBody)
    {
        OpenActivity(op);
        if (focusBody!=null) grid.FocusId=focusBody;
        Refresh();
    }

    private void ShowOperation(FleetOperation op)
    {
        spacingGroup=null;
        operation=op;
        metric=op==null ? 1 : 0;
        grid.SetFilter(ActivityFilter.All);
        grid.FocusId=op?.results.FirstOrDefault(r=>r.Issue)?.body ?? op?.results.FirstOrDefault(r=>r.Pending)?.body ?? roster.SelectedId;
    }

    private void ChooseOperation()
    {
        menu.Add("Live fleet",()=>{ OpenActivity(null); Refresh(); });
        foreach(var op in Ctx.Journal.Records)
        {
            int problems=op.results.Count(r=>r.Issue);
            int pending=op.results.Count(r=>r.Pending);
            int missed=op.ground ? op.results.Count(r=>r.MissedUpload) : 0;
            string status=(pending>0 ? $"   /   {pending} pending" : "")+
                (missed>0 ? $"   /   {missed} missed" : "")+
                (problems>missed ? $"   /   {problems-missed} issues" : "");
            menu.Add($"{op.title}   /   T+{op.created:N1}s   /   {op.results.Length} craft"+status,
                ()=>{ OpenActivity(op); Refresh(); });
        }
        OpenMenu("Recent operations","Operations include all recipients. Live fleet follows your fleet filters.");
    }

    private void ChooseMetric()
    {
        for(int i=operation==null ? 1 : 0;i<Metrics.Length;i++)
        {
            int v=i;
            menu.Add(Metrics[i],()=>{ metric=v; Refresh(); });
        }
        OpenMenu("Matrix view","Outcome follows the command. The other views show live readings.");
    }

    private string IssueLabel(ActivityFilter filter) =>
        filter == ActivityFilter.Successful && operation?.maintainSpacing == true ? "Completed" : Issues[(int)filter];

    private void ChooseIssue()
    {
        for (int i = 0; i < Issues.Length; i++)
        {
            var filter = (ActivityFilter)i;
            int count = operation.results.Count(r => FleetActivityGrid.Includes(r, filter));
            if (count > 0 || grid.Filter == filter || filter == ActivityFilter.Attention)
                menu.Add($"{IssueLabel(filter)} ({count})", () => { grid.SetFilter(filter); Refresh(); });
        }
        OpenMenu("Filter recipients","Dimmed cells keep their place in the plane. Actions use highlighted matches only.");
    }

    private void FocusCell(int index)
    {
        grid.Select(index);
        DrawActivity();
    }

    private void StepActivity(int direction)
    {
        grid.Step(direction);
        DrawActivity();
    }

    private string Reading(Cell c,out Color32 ink)
    {
        if (c.Vacancy.HasValue) { ink=Accent; return "Open"; }
        if (spacingGroup!=null) return SpacingLabel(c.Live.Member.Spacing,out ink);
        ink=Accent;
        if (metric==0)
        {
            var r=c.Order;
            ink=r.Issue ? Coral : r.Pending ? Amber : !r.Active ? r.state is FleetState.Verified or FleetState.Applied ? Green : Muted : Accent;
            return r.state switch {
                FleetState.Verified when r.ArrivalMissed=>"Miss",
                FleetState.Verified=>operation.maintainSpacing ? "Done" : "OK",
                FleetState.Applied=>"Set", FleetState.Waiting=>"Wait",
                FleetState.Uploading=>"Send", FleetState.Interrupted=>"Retry", FleetState.Executing=>"Burn",
                FleetState.Onboard=>r.completed>0 ? "Coast" : "Ready", FleetState.Canceled=>"Stop", FleetState.Withdrawn=>"Pulled",
                FleetState.Planning=>"Plan", FleetState.Deferred=>"Retry",
                FleetState.Unverified=>"Check", _=>r.state.ToString()
            };
        }
        var e=c.Live;
        if (e==null) { ink=Muted; return "-"; }
        switch(metric)
        {
            case 1:
                if (e.Body.UnlimitedPropellant) return "Unlim.";
                ink=e.Fraction<.1 ? Coral : e.Fraction<.25 ? Amber : Green;
                return $"{e.Fraction*100:0}%";
            case 2:
                ink=e.Link.Site>0 ? Green : Muted;
                return e.Link.Site>0 ? $"GS{e.Link.Site:00}" : "Off";
            case 3:
                ink=e.Body.HasUsableThrust ? e.Body.isThrusting ? Amber : Green : Coral;
                return e.Body.HasUsableThrust ? e.Engine : "Off";
            case 4:
                return $"{roster.AltitudeKm(e):0}";
            default:
                return e.Node==null ? "-" : e.Node.burnTime<=now ? "Active" : $"{Math.Ceiling((e.Node.burnTime-now)/60):0}m";
        }
    }

    // Keep the slot numbers aligned with their columns. Short planes
    // have room for the actual spacecraft names alongside their readings.
    private readonly TMP_Text[] slotNumbers = new TMP_Text[FleetActivityGrid.Columns];
    private int shownColumns = -1;
    private float columnWidth;

    private void LayoutMatrix(int first)
    {
        int count = 0;
        for (int row = first; row < Math.Min(grid.Rows.Count, first + FleetActivityGrid.RowsPerPage); row++)
            for (int col = count; col < slotNumbers.Length; col++)
                if (grid.Rows[row].Slots[col] != null) count = col + 1;
        if (count == shownColumns) return;
        shownColumns = count;
        columnWidth = Math.Min(286, 860f / Math.Max(1, count));
        for (int col = 0; col < slotNumbers.Length; col++)
        {
            slotNumbers[col].gameObject.SetActive(col < count);
            if (col >= count) continue;
            float x = -647 + (col + .5f) * columnWidth;
            slotNumbers[col].rectTransform.anchoredPosition = new Vector2(x, 145);
            for (int i = col; i < matrix.Length; i += slotNumbers.Length)
            {
                var button = (RectTransform)matrix[i].transform;
                button.anchoredPosition = new Vector2(x, button.anchoredPosition.y);
                button.sizeDelta = new Vector2(columnWidth - 8, 65);
                var caption = Caption(matrix[i]);
                caption.rectTransform.sizeDelta = new Vector2(columnWidth - 20, 55);
                caption.fontSizeMax = columnWidth >= 140 ? 21 : 18;
            }
        }
    }

    private void DrawActivity()
    {
        if (spacingGroup != null && (!Ctx.ConstellationRegistry ||
            !Ctx.ConstellationRegistry.TryGetConstellation(spacingGroup.Id, out var live) || live != spacingGroup))
            ShowOperation(null);
        if (operation!=null && !Ctx.Journal.Records.Contains(operation)) ShowOperation(null);
        grid.Rebuild(roster, operation, spacingGroup);
        sourceButton.gameObject.SetActive(spacingGroup==null);
        metricButton.gameObject.SetActive(spacingGroup==null);
        Caption(sourceButton).text=operation==null ? "Live fleet   /   History" : "Operation history";
        Caption(metricButton).text="View   /   "+Metrics[metric];
        issueButton.gameObject.SetActive(operation!=null);
        Caption(issueButton).text=IssueLabel(grid.Filter);
        if (operation==null)
        {
            attention.gameObject.SetActive(false);
            foreach(var segment in progressSegments) segment.gameObject.SetActive(false);
            activityName.text=roster.GroupKey!=null && roster.Scopes.TryGetValue(roster.GroupKey,out var group) ? group : "Live fleet";
            activitySummary.text=$"{grid.Matches.Count} spacecraft match your fleet filters.";
        }
        else
        {
            var r=operation.results;
            int waiting=r.Count(x=>x.Pending), active=r.Count(x=>x.Active), problems=r.Count(x=>x.Issue);
            int done=r.Count(x=>x.Successful), canceled=r.Length-active-problems-done;
            string timingText=operation.kind!=(int)FleetCommand.Kind.Burn ? "" : (FleetTiming)operation.timing switch
            {
                FleetTiming.Simultaneous=>operation.ground ? "Fixed time" : "Simultaneous",
                FleetTiming.Reference or FleetTiming.ReferenceAltitude or FleetTiming.Formation=>"",
                _=>((FleetTiming)operation.timing).ToDisplayName(Ctx.GroundControl)
            };
            activityName.text=operation.title+(timingText.Length>0 ? "   /   "+timingText : "")+$"   /   T+{operation.created:N1}s";
            attention.gameObject.SetActive(problems>0 || grid.Filter != ActivityFilter.All || waiting>0);
            Caption(attention).text=grid.Filter != ActivityFilter.All ? $"Show all {r.Length}" : problems>0 ?
                $"Review {problems} issue"+(problems==1 ? "" : "s") : $"Review {waiting} pending";
            attention.image.color=grid.Filter != ActivityFilter.All ? Idle : problems>0 ? new Color32(126,64,52,255) : Active;
            var counts=new[]{done,active-waiting,waiting,problems,canceled};
            float left=Left;
            for(int i=0;i<counts.Length;i++)
            {
                float w=1046f*counts[i]/r.Length;
                var segment=progressSegments[i];
                segment.gameObject.SetActive(w>0);
                segment.rectTransform.sizeDelta=new Vector2(w,6);
                segment.rectTransform.anchoredPosition=new Vector2(left+w/2,177);
                left+=w;
            }
            activitySummary.text=$"{done} of {r.Length} {(operation.maintainSpacing ? "complete" : operation.kind==0 ? "verified" : "applied")}"+
                (waiting>0 ? $"      {waiting} in outbox" : "")+(active>waiting ? $"      {active-waiting} onboard" : "")+
                (problems>0 && grid.Filter != ActivityFilter.All ? $"      {problems} need attention" : "")+(canceled>0 ? $"      {canceled} stopped" : "");
        }
        int start = grid.FirstRow;
        LayoutMatrix(start);
        for(int i=0;i<matrix.Length;i++)
        {
            int row = i / FleetActivityGrid.Columns, column = i % FleetActivityGrid.Columns;
            var line = start + row < grid.Rows.Count ? grid.Rows[start + row] : null;
            if (column == 0) planeNames[row].text = line == null ? "" :
                (line.Plane < 0 ? "Independent" : $"{line.Group}\nP{line.Plane + 1:00}") +
                (line.Offset > 0 ? $"   +{line.Offset}" : "");
            var c = line?.Slots[column];
            var b=matrix[i];
            b.gameObject.SetActive(c!=null);
            if (c==null) continue;
            bool hit = c.Highlighted;
            b.interactable=hit;
            outlines[i].enabled=c==grid.Focus;
            var label=Caption(b);
            string reading = Reading(c, out var ink);
            label.text = spacingGroup != null && columnWidth >= 140 && c.Live != null &&
                c.Live.Name.Length <= (columnWidth - 20) / 13
                ? c.Live.Name + "\n" + reading : reading;
            label.color=hit ? ink : new Color32(86,113,131,255);
            b.image.color=!hit ? Idle : ink.Equals(Coral) ? new Color32(109,48,45,255) :
                ink.Equals(Amber) ? new Color32(91,73,40,255) : ink.Equals(Green) ? new Color32(12,81,79,255) : Idle;
        }
        activityHint.text=grid.Focus==null ? "No matches. Change the filter to see other spacecraft." :
            metric==0 ? "Select a slot for details. Use the arrow keys to move between matches." :
            metric==1 ? "Fuel left as a share of starting fuel. Amber below 25%, red below 10%." :
            metric==5 ? "Time until the next onboard burn, rounded up to the nearest minute." :
            "Select a slot to inspect the spacecraft. Use the arrow keys to move between matches.";
        if (operation?.ground==true && metric==0 && grid.Focus!=null)
        {
            var rows=operation.results;
            activityHint.text=$"Ground stations     /     {rows.Count(r=>r.acknowledged>0)} acknowledged     {rows.Count(r=>r.Pending)} pending     "+
                $"{rows.Count(r=>r.MissedUpload)} missed     {rows.Count(r=>r.state is FleetState.Blocked or FleetState.Withdrawn)} skipped or withdrawn";
        }
        nextMatch.interactable=grid.Matches.Count>1;
        Caption(nextMatch).text=$"Next   ({grid.FocusIndex+1} of {grid.Matches.Count})";
        int available=grid.Matches.Count(c=>c.Live!=null);
        groupAction.interactable=available>0;
        Caption(groupAction).text=$"Actions for {available} craft";
        pageGrid.gameObject.SetActive(grid.NextPage is { } next && next.Row / FleetActivityGrid.RowsPerPage != grid.Page);
        Caption(pageGrid).text = $"Next page   ({grid.Page + 1}/{grid.PageCount})";
        DrawCell();
        if (spacingGroup!=null) DrawSpacingActivity();
    }

    private void DrawCell()
    {
        var e=grid.Focus?.Live;
        var r=grid.Focus?.Order;
        cellName.text=e?.Name ?? r?.name ?? "No spacecraft selected";
        cellLocation.text=e?.Slot ?? (r==null ? "" : "No longer in the fleet");
        cellState.text=cellNote.text=cellNumbers.text=cellExtra.text="";
        inspectCell.gameObject.SetActive(e!=null);
        slotDetails.gameObject.SetActive(operation?.maintainSpacing==true && r!=null && !r.Active &&
            (r.arrivalRecorded || r.state==FleetState.Verified && e!=null));
        withdrawCell.gameObject.SetActive(e!=null && (r?.Pending==true || r?.Planning==true && Ctx.Uplinks.First(e.Body)==null));
        Caption(withdrawCell).text=r?.Planning==true ? "Cancel correction" : "Withdraw";
        slotAction.gameObject.SetActive(spacingGroup != null && !Ctx.IsMission && grid.Focus != null);
        if (grid.Focus==null || grid.Focus.Vacancy.HasValue) return;
        cellState.color=Accent;
        if (r==null)
        {
            cellState.text=e.Station;
            cellNote.text=$"Fuel     {e.FuelDetail}\nReserve     {e.Reserve}\nEngine     {e.Engine}";
            cellNumbers.text=$"Pointing     {e.Mode}\nNext burn     {NextBurn(e)}";
            cellExtra.text=Ctx.Journal.Records.Count==0 ?
                "After you send a command, its progress and results will appear here." :
                "Open History to review an earlier operation.";
            return;
        }
        cellState.text=r.Pending && !Ctx.GroundControl ? "Held in Sandbox" : r.state.ToString();
        cellState.color=r.Issue ? Coral : r.Pending ? Amber : r.Active ? Accent : r.Successful ? Green : Muted;
        cellNote.text=r.state switch {
            FleetState.Waiting or FleetState.Interrupted or FleetState.Uploading=>"Awaiting ground confirmation.",
            FleetState.Planning=>"Checking timing and clearance onboard. No further contact is needed.",
            FleetState.Deferred=>"Will retry onboard. "+r.reason,
            FleetState.Onboard=>r.completed>0 ? "The first burn ended. The second is scheduled onboard." :
                "The flight computer will execute the plan even if contact is lost.",
            FleetState.Executing=>"The engine is firing. Delivered impulse is checked when the burn ends.",
            FleetState.Verified=>"Delivered delta-v matched the plan. Check the Orbit tab for the resulting orbit.",
            FleetState.Applied=>r.reason ?? "The spacecraft applied the command.",
            FleetState.Expired=>MissReason(r.reason),
            FleetState.Withdrawn=>"This order was withdrawn before acknowledgement.",
            FleetState.Canceled=>"The onboard schedule was canceled.",
            _=>r.reason ?? "Review this spacecraft before sending another order."
        };
        if (!operation.maintainSpacing && operation.timing==(int)FleetTiming.Formation && r.state==FleetState.Verified)
        {
            var leader=roster.All.FirstOrDefault(entry=>entry.Body.ScenarioId==(r.reference ?? operation.reference))?.Body;
            bool measured=TransferProgress.MeasureSlot(Ctx,leader,e?.Body,out var meters,out var speed);
            bool aligned=measured && FormationTransfer.WithinSlot(meters,speed);
            cellState.text=!measured ? "Slot unavailable" : aligned ? "In position" : "Outside slot";
            cellState.color=aligned ? Green : Amber;
            cellNote.text=measured ? $"Burns verified. Current slot error\n{meters:N1} m    /    {speed:N3} m/s\nTarget under {SlotLimits}." :
                "Burns verified. The reference or assigned slot is no longer available.";
        }
        if (operation.maintainSpacing && r.state is FleetState.Verified or FleetState.Applied)
            DrawMaintenanceOutcome(r,e);
        else if (operation.kind==(int)FleetCommand.Kind.Burn && r.Expected>0)
        {
            double delivered=r.actual;
            if (r.Active && !r.Pending && e!=null)
                delivered+=e.Body.Onboard.Where(n=>n.batch==operation.id).Sum(n=>n.deliveredMps);
            cellNumbers.text=$"{(operation.maintainSpacing && (r.Pending || r.Planning) ? "Estimate" : "Planned")}     {r.Expected:N3} m/s\nDelivered     {delivered:N3} m/s";
            if (r.second>0) cellNumbers.text+=$"\nBurns completed     {r.completed} of 2";
        }
        if (r.Pending)
        {
            var ticket=Ctx.Uplinks.Pending.FirstOrDefault(t=>t.Data.batch==operation.id && t.Data.body==r.body);
            if (ticket!=null && e!=null)
            {
                if (e.Link.Site==0) forecast.Update(new[]{e.Body},now,e.Body.ScenarioId);
                var p=ticket.Data;
                cellState.text="Ground   /   "+UploadState(e,ticket);
                cellNote.text=UploadExplanation(e,ticket);
                if (cellNumbers.text.Length>0) cellNumbers.text+="\n";
                cellNumbers.text+=$"Upload     {p.progress:F1} of {GroundUplinks.Seconds:0} s";
                cellExtra.text="No acknowledgement yet.\n"+(p.deadline>=GroundUplinks.Never ?
                    "No upload deadline." : $"Time left     {TimeFormatUtils.FleetClock(p.deadline-now)}");
            }
        }
        else
        {
            if (operation.ground && r.MissedUpload)
            {
                cellState.text=r.state==FleetState.Expired ? "Ground   /   Expired" : "Ground   /   Failed";
                cellExtra.text="No acknowledgement recorded.\n";
                if (r.station>0) cellExtra.text+=$"Last station     GS{r.station:00}\n";
            }
            if (operation.ground && r.acknowledged>0) cellExtra.text=$"Acknowledged     T+{r.acknowledged:N1}s   GS{r.station:00}\n";
            if (r.ended>0) cellExtra.text+=$"Ended     T+{r.ended:N1}s";
            else if (r.scheduled>0) cellExtra.text+=$"First ignition     T+{r.scheduled:N1}s";
        }
    }

    private void InspectCell()
    {
        var e=grid.Focus?.Live;
        if (e==null || !e.Body) return;
        CloseActivity();
        roster.Reveal(e);
        query.SetTextWithoutNotify("");
        Changed();
    }

    private void ActivityActions()
    {
        var active=grid.Matches.Where(c=>c.Live?.Body).ToArray();
        if (active.Length==0) return;
        if (operation!=null)
        {
            var waiting=active.Where(c=>c.Order.Pending).Select(c=>c.Id).ToHashSet();
            var pending=Ctx.Uplinks.Pending.Where(t=>t.Data.batch==operation.id && waiting.Contains(t.Data.body)).ToArray();
            var missed=active.Where(c=>c.Order.MissedUpload || c.Order.state==FleetState.Blocked).Select(c=>c.Live.Body).ToArray();
            if (missed.Length>0 && !operation.maintainSpacing && operation.kind==(int)FleetCommand.Kind.Burn && operation.ground==Ctx.GroundControl &&
                Enum.IsDefined(typeof(FleetTiming),operation.timing) && Enum.IsDefined(typeof(BurnType),operation.direction))
            {
                var timingMode=(FleetTiming)operation.timing;
                bool transfer=timingMode is FleetTiming.Reference or FleetTiming.ReferenceAltitude or FleetTiming.Formation;
                var leader=roster.All.FirstOrDefault(e=>e.Body.ScenarioId==operation.reference);
                if (!transfer || leader!=null)
                    menu.Add($"Review missed burns ({missed.Length})",()=>
                    {
                        commands.Open(missed, roster.Current?.Body, new FleetCommand {
                            Timing=timingMode, Direction=(BurnType)operation.direction,
                            Lifetime=operation.lifetime, ByDuration=operation.byDuration,
                            PreferEarlier=operation.preferEarlier, Reference=leader?.Body
                        },operation);
                    });
            }
            if (pending.Length>0) menu.Add($"Withdraw uploads ({pending.Length})",()=>ConfirmWithdrawal(pending));
        }
        menu.Add($"Select in fleet ({active.Length})",()=>
        {
            roster.Select(active.Select(c => c.Live));
            CloseActivity();
            query.SetTextWithoutNotify("");
            Changed();
        });
        OpenMenu("Actions for matches",menu.Count==1 ? "This replaces your current selection in Fleet." :
            "Review opens a new draft. Partial burns are excluded from retries.");
    }
}
