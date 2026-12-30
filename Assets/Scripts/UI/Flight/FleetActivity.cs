using System;
using System.Collections.Generic;
using System.Linq;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using Result=FleetOperation.Result;

internal sealed partial class GroundTrackMap
{
    private sealed partial class FleetOperations
    {
        private RectTransform activity;
        private readonly Image[] progressSegments=new Image[5];
        private Button attention, pageGrid, activityButton, sourceButton, metricButton, issueButton, groupAction, nextMatch, inspectCell, withdrawCell, slotDetails;
        private TMP_Text activityName, activitySummary, activityHint, cellName, cellLocation, cellState, cellNote, cellNumbers, cellExtra;
        private readonly Button[] matrix=new Button[50];
        private readonly Outline[] outlines=new Outline[50];
        private readonly TMP_Text[] planeNames=new TMP_Text[5];
        private readonly List<MatrixRow> grid=new();
        private readonly List<Cell> matches=new();
        private FleetOperation operation;
        private Cell focus;
        private string focusId;
        private int metric, issue;
        private static readonly string[] Metrics={"Outcome","Fuel","Contact","Engine","Altitude (km)","Next burn"};
        private static readonly string[] Issues={"All recipients","Needs attention","Waiting for upload","Onboard or firing","Verified or applied","Missed uploads","Partial burns","Canceled or withdrawn"};
        private static readonly Color32 Amber=FlightTheme.Amber, Coral=FlightTheme.Coral;

        private sealed class MatrixRow
        {
            internal string Group;
            internal int Plane, Offset;
            internal readonly Cell[] Slots=new Cell[10];
        }

        private sealed class Cell
        {
            internal Entry Live;
            internal Result Order;
            internal (string name, int plane, int slot)? Vacancy;
            internal string Id => Vacancy is { } v ? VacancyId(v.plane, v.slot) : Order?.body ?? Live.Body.ScenarioId;
            internal string Group => Vacancy?.name ?? (Order!=null ? Order.group : Live.Member ? Live.Member.constellationName : null);
            internal int Plane => Vacancy?.plane ?? Order?.plane ?? (Live.Member ? Live.Member.planeIndex : -1);
            internal int Slot => Vacancy?.slot ?? Order?.slot ?? (Live.Member ? Live.Member.slotIndex : -1);
            internal int Row;
        }

        private void BuildActivity()
        {
            var layer=Box(board,"Activity",0,-55,1640,930);
            layer.gameObject.AddComponent<Image>().color=FlightTheme.Canvas;
            activity=Box(layer,"Fleet matrix",0,55,1640,1040);
            Button Make(string name,float x,float y,float w,Action onClick)
            {
                var button=map.Button(name,x+w/2,y,w,()=>onClick(),activity).GetComponentInParent<Button>();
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
                issue=issue!=0 ? 0 : operation.results.Any(r=>r.Issue) ? 1 : 2;
                focusId=null;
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
                int slot=i;
                float y=83-i/10*81;
                if (i%10==0)
                {
                    var label=planeNames[i/10]=Label("",Left,y,132,19,activity);
                    label.color=Muted;
                    label.rectTransform.sizeDelta=new Vector2(132,64);
                }
                var b=matrix[i]=Make("Slot "+i,-643+i%10*86,y,78,()=>FocusCell(slot));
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
                int end=((focus?.Row ?? 0)/5+1)*5;
                var next=matches.FirstOrDefault(c=>c.Row>=end) ?? matches.FirstOrDefault();
                focusId=next?.Id;
                DrawActivity();
            });
            Box(activity,"Spacecraft details",534,-42,516,854).gameObject.AddComponent<Image>().color=FlightTheme.Shelf;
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
            operation=null;
            focus=null;
            matches.Clear();
            grid.Clear();
        }

        private void ToggleActivity()
        {
            if (activity.gameObject.activeSelf) CloseActivity();
            else OpenActivity(Ctx.Uplinks.Journal.Records.FirstOrDefault());
            Refresh();
        }

        private void OpenActivity(FleetOperation op)
        {
            confirmRules=false;
            activity.parent.gameObject.SetActive(true);
            activity.gameObject.SetActive(true);
            Caption(activityButton).text="Back to fleet";
            ShowOperation(op);
        }

        internal void OpenTransfer(FleetOperation op,string focusBody)
        {
            OpenActivity(op);
            if (focusBody!=null) focusId=focusBody;
            Refresh();
        }

        private void ShowOperation(FleetOperation op)
        {
            spacingGroup=null;
            operation=op;
            metric=op==null ? 1 : 0;
            issue=0;
            focusId=op?.results.FirstOrDefault(r=>r.Issue)?.body ?? op?.results.FirstOrDefault(r=>r.Pending)?.body ?? selectedId;
        }

        private void ChooseOperation()
        {
            options.Add(("Live fleet",()=>{ OpenActivity(null); Refresh(); }));
            foreach(var op in Ctx.Uplinks.Journal.Records)
            {
                int problems=op.results.Count(r=>r.Issue);
                int pending=op.results.Count(r=>r.Pending);
                int missed=op.ground ? op.results.Count(r=>Matches(r,5)) : 0;
                string status=(pending>0 ? $"   /   {pending} pending" : "")+
                    (missed>0 ? $"   /   {missed} missed" : "")+
                    (problems>missed ? $"   /   {problems-missed} issues" : "");
                options.Add(($"{op.title}   /   T+{op.created:N1}s   /   {op.results.Length} craft"+status,
                    ()=>{ OpenActivity(op); Refresh(); }));
            }
            OpenMenu("Recent operations","Operations include all recipients. Live fleet follows your fleet filters.");
        }

        private void ChooseMetric()
        {
            for(int i=operation==null ? 1 : 0;i<Metrics.Length;i++)
            {
                int v=i;
                options.Add((Metrics[i],()=>{ metric=v; Refresh(); }));
            }
            OpenMenu("Matrix view","Outcome follows the command. The other views show live readings.");
        }

        private string IssueLabel(int filter) => filter==4 && operation?.maintainSpacing==true ? "Completed" : Issues[filter];

        private static bool Matches(Result r,int filter) => filter switch
        {
            1=>r.Issue,
            2=>r.Pending,
            3=>r.Planning || r.state is FleetState.Onboard or FleetState.Executing,
            4=>r.Successful,
            5=>(r.state is FleetState.Expired or FleetState.Failed) && r.actual==0 && r.completed==0 && r.acknowledged==0,
            6=>r.state==FleetState.Partial,
            7=>r.state is FleetState.Canceled or FleetState.Withdrawn,
            _=>true
        };

        private void ChooseIssue()
        {
            for(int i=0;i<Issues.Length;i++)
            {
                int v=i, count=operation.results.Count(r=>Matches(r,i));
                if (count>0 || issue==v || i==1) options.Add(($"{IssueLabel(i)} ({count})",()=>{ issue=v; focusId=null; Refresh(); }));
            }
            OpenMenu("Filter recipients","Dimmed cells keep their place in the plane. Actions use highlighted matches only.");
        }

        private void RebuildGrid()
        {
            grid.Clear();
            matches.Clear();
            var cells=new List<Cell>();
            if (spacingGroup!=null)
            {
                CollectSlots(cells);
            }
            else if (operation==null)
                foreach(var e in entries) cells.Add(new Cell {Live=e});
            else
            {
                var byId=all.ToDictionary(e=>e.Body.ScenarioId);
                foreach(var r in operation.results)
                {
                    byId.TryGetValue(r.body,out var live);
                    cells.Add(new Cell {Live=live,Order=r});
                }
            }
            MatrixRow line=null;
            int solo=0;
            foreach(var c in cells.OrderBy(c=>c.Group).ThenBy(c=>c.Plane).ThenBy(c=>c.Slot))
            {
                int index=c.Slot<0 ? solo++ : c.Slot;
                int offset=index/10*10;
                if (line==null || line.Group!=c.Group || line.Plane!=c.Plane || line.Offset!=offset || line.Slots[index%10]!=null)
                {
                    line=new MatrixRow { Group=c.Group,Plane=c.Plane,Offset=offset };
                    grid.Add(line);
                }
                line.Slots[index%10]=c;
                c.Row=grid.Count-1;
                if (Matches(c.Order,issue)) matches.Add(c);
            }
            focus=matches.FirstOrDefault(c=>c.Id==focusId) ?? matches.FirstOrDefault();
            focusId=focus?.Id;
        }

        private void FocusCell(int index)
        {
            var cell=grid[(focus?.Row ?? 0)/5*5+index/10].Slots[index%10];
            if (cell==null) return;
            focusId=cell.Id;
            DrawActivity();
        }

        private void StepActivity(int direction)
        {
            if (matches.Count==0) return;
            focusId=matches[(matches.IndexOf(focus)+direction+matches.Count)%matches.Count].Id;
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
                    return $"{AltitudeKm(e):0}";
                default:
                    return e.Node==null ? "-" : e.Node.burnTime<=now ? "Active" : $"{Math.Ceiling((e.Node.burnTime-now)/60):0}m";
            }
        }

        // Keep the slot numbers aligned with their columns. Short planes
        // have room for the actual spacecraft names alongside their readings.
        private readonly TMP_Text[] slotNumbers = new TMP_Text[10];
        private int shownColumns = -1;
        private float columnWidth;

        private void LayoutMatrix(int first)
        {
            int count = 0;
            for (int row = first; row < Math.Min(grid.Count, first + 5); row++)
                for (int col = count; col < slotNumbers.Length; col++)
                    if (grid[row].Slots[col] != null) count = col + 1;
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
            if (operation!=null && !Ctx.Uplinks.Journal.Records.Contains(operation)) ShowOperation(null);
            RebuildGrid();
            sourceButton.gameObject.SetActive(spacingGroup==null);
            metricButton.gameObject.SetActive(spacingGroup==null);
            Caption(sourceButton).text=operation==null ? "Live fleet   /   History" : "Operation history";
            Caption(metricButton).text="View   /   "+Metrics[metric];
            issueButton.gameObject.SetActive(operation!=null);
            Caption(issueButton).text=IssueLabel(issue);
            if (operation==null)
            {
                attention.gameObject.SetActive(false);
                foreach(var segment in progressSegments) segment.gameObject.SetActive(false);
                activityName.text=groupKey!=null && scopes.TryGetValue(groupKey,out var group) ? group : "Live fleet";
                activitySummary.text=$"{matches.Count} spacecraft match your fleet filters.";
            }
            else
            {
                var r=operation.results;
                int waiting=r.Count(x=>x.Pending), active=r.Count(x=>x.Active), problems=r.Count(x=>x.Issue);
                int done=r.Count(x=>Matches(x,4)), canceled=r.Length-active-problems-done;
                string timingText=operation.kind!=(int)FleetCommand.Kind.Burn ? "" : (FleetTiming)operation.timing switch
                {
                    FleetTiming.Simultaneous=>operation.ground ? "Fixed time" : "Simultaneous",
                    FleetTiming.Reference or FleetTiming.ReferenceAltitude or FleetTiming.Formation=>"",
                    _=>TimingLabel((FleetTiming)operation.timing)
                };
                activityName.text=operation.title+(timingText.Length>0 ? "   /   "+timingText : "")+$"   /   T+{operation.created:N1}s";
                attention.gameObject.SetActive(problems>0 || issue!=0 || waiting>0);
                Caption(attention).text=issue!=0 ? $"Show all {r.Length}" : problems>0 ?
                    $"Review {problems} issue"+(problems==1 ? "" : "s") : $"Review {waiting} pending";
                attention.image.color=issue!=0 ? Idle : problems>0 ? new Color32(126,64,52,255) : Active;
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
                    (problems>0 && issue!=0 ? $"      {problems} need attention" : "")+(canceled>0 ? $"      {canceled} stopped" : "");
            }
            int start=(focus?.Row ?? 0)/5*5;
            LayoutMatrix(start);
            for(int i=0;i<matrix.Length;i++)
            {
                int row=start+i/10;
                var line=row<grid.Count ? grid[row] : null;
                if (i%10==0) planeNames[i/10].text=line==null ? "" :
                    (line.Plane<0 ? "Independent" : $"{line.Group}\nP{line.Plane+1:00}")+
                    (line.Offset>0 ? $"   +{line.Offset}" : "");
                var c=line?.Slots[i%10];
                var b=matrix[i];
                b.gameObject.SetActive(c!=null);
                if (c==null) continue;
                bool hit=Matches(c.Order,issue);
                b.interactable=hit;
                outlines[i].enabled=c==focus;
                var label=Caption(b);
                string reading = Reading(c, out var ink);
                label.text = spacingGroup != null && columnWidth >= 140 && c.Live != null &&
                    c.Live.Name.Length <= (columnWidth - 20) / 13
                    ? c.Live.Name + "\n" + reading : reading;
                label.color=hit ? ink : new Color32(86,113,131,255);
                b.image.color=!hit ? Idle : ink.Equals(Coral) ? new Color32(109,48,45,255) :
                    ink.Equals(Amber) ? new Color32(91,73,40,255) : ink.Equals(Green) ? new Color32(12,81,79,255) : Idle;
            }
            activityHint.text=focus==null ? "No matches. Change the filter to see other spacecraft." :
                metric==0 ? "Select a slot for details. Use the arrow keys to move between matches." :
                metric==1 ? "Fuel left as a share of starting fuel. Amber below 25%, red below 10%." :
                metric==5 ? "Time until the next onboard burn, rounded up to the nearest minute." :
                "Select a slot to inspect the spacecraft. Use the arrow keys to move between matches.";
            if (operation?.ground==true && metric==0 && focus!=null)
            {
                var rows=operation.results;
                activityHint.text=$"Ground stations     /     {rows.Count(r=>r.acknowledged>0)} acknowledged     {rows.Count(r=>r.Pending)} pending     "+
                    $"{rows.Count(r=>Matches(r,5))} missed     {rows.Count(r=>r.state is FleetState.Blocked or FleetState.Withdrawn)} skipped or withdrawn";
            }
            nextMatch.interactable=matches.Count>1;
            Caption(nextMatch).text=$"Next   ({matches.IndexOf(focus)+1} of {matches.Count})";
            int available=matches.Count(c=>c.Live!=null);
            groupAction.interactable=available>0;
            Caption(groupAction).text=$"Actions for {available} craft";
            var next=matches.FirstOrDefault(c=>c.Row>=start+5) ?? matches.FirstOrDefault();
            pageGrid.gameObject.SetActive(next!=null && next.Row/5!=start/5);
            Caption(pageGrid).text=$"Next page   ({start/5+1}/{(grid.Count+4)/5})";
            DrawCell();
            if (spacingGroup!=null) DrawSpacingActivity();
        }

        private void DrawCell()
        {
            var e=focus?.Live;
            var r=focus?.Order;
            cellName.text=e?.Name ?? r?.name ?? "No spacecraft selected";
            cellLocation.text=e?.Slot ?? (r==null ? "" : "No longer in the fleet");
            cellState.text=cellNote.text=cellNumbers.text=cellExtra.text="";
            inspectCell.gameObject.SetActive(e!=null);
            slotDetails.gameObject.SetActive(operation?.maintainSpacing==true && r!=null && !r.Active &&
                (r.arrivalRecorded || r.state==FleetState.Verified && e!=null));
            withdrawCell.gameObject.SetActive(e!=null && (r?.Pending==true || r?.Planning==true && Ctx.Uplinks.First(e.Body)==null));
            Caption(withdrawCell).text=r?.Planning==true ? "Cancel correction" : "Withdraw";
            slotAction.gameObject.SetActive(spacingGroup != null && !Ctx.IsMission && focus != null);
            if (focus==null || focus.Vacancy.HasValue) return;
            cellState.color=Accent;
            if (r==null)
            {
                cellState.text=e.Station;
                cellNote.text=$"Fuel     {e.FuelDetail}\nReserve     {e.Reserve}\nEngine     {e.Engine}";
                cellNumbers.text=$"Pointing     {e.Mode}\nNext burn     {NextBurn(e)}";
                cellExtra.text=Ctx.Uplinks.Journal.Records.Count==0 ?
                    "After you send a command, its progress and results will appear here." :
                    "Open History to review an earlier operation.";
                return;
            }
            cellState.text=r.Pending && !Ctx.GroundControl ? "Held in Sandbox" : r.state.ToString();
            cellState.color=r.Issue ? Coral : r.Pending ? Amber : r.Active ? Accent : Matches(r,4) ? Green : Muted;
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
                var leader=all.FirstOrDefault(entry=>entry.Body.ScenarioId==(r.reference ?? operation.reference))?.Body;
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
                    delivered+=Ctx.ManeuverNodeManager.OrdersFor(e.Body).Where(n=>n.batch==operation.id).Sum(n=>n.deliveredMps);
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
                        "No upload deadline." : $"Time left     {FleetClock(p.deadline-now)}");
                }
            }
            else
            {
                if (operation.ground && Matches(r,5))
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
            var e=focus?.Live;
            if (e==null || !e.Body) return;
            CloseActivity();
            if (!InScope(e)) groupKey=e.Group;
            filter=0;
            query.SetTextWithoutNotify("");
            selectedId=e.Body.ScenarioId;
            reveal=true;
            Changed();
        }
    }
}
