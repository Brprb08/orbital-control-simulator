using System;
using System.Linq;
using UnityEngine;
using static FlightControls;
using Entry = FleetRoster.Entry;

internal sealed partial class FleetOperations
{
    private bool viewingGroundLog;

    private string LatestBatchProgress()
    {
        var journal = Ctx.Journal;
        if (journal.BatchSize == 0) return null;
        int waiting = 0, sending = 0;
        foreach (var ticket in Ctx.Uplinks.Pending)
        {
            if (ticket.Data.batch != journal.LastBatch) continue;
            if (Ctx.GroundControl && ticket.Data.station != 0) sending++;
            else waiting++;
        }
        int missed = Math.Max(0, journal.BatchSize - waiting - sending - journal.Delivered);
        return $"Latest batch   /   {journal.BatchSize} spacecraft     {waiting} waiting     {sending} uploading     " +
            $"{journal.Delivered} acknowledged     {journal.Completed} finished     {missed} undelivered";
    }

    private void UpdateGroundLog()
    {
        refresh=Time.unscaledTime+.25f;
        int waiting=Ctx.Uplinks.Pending.Select(t=>t.Data.body).Distinct().Count();
        int missed=roster.All.Count(e=>e.Body && Ctx.Uplinks.LastReport(e.Body.ScenarioId)?.Missed==true);
        menu.Relabel(0, $"Pending uploads ({waiting})");
        menu.Relabel(1, $"Missed uploads ({missed})");
        menu.Relabel(2, $"All spacecraft ({Ctx.BodyService.SatelliteCount})");
        if (menu.Visible) menu.Refresh();
    }

    private void GroundLog()
    {
        void ShowOrders(FleetRoster.Status status)
        {
            if (activity.gameObject.activeSelf) CloseActivity();
            confirmRules=false;
            tab = View.Uplinks;
            roster.ShowOrders(status);
            query.SetTextWithoutNotify("");
            Changed();
        }

        menu.Add("",()=>ShowOrders(FleetRoster.Status.Pending));
        menu.Add("",()=>ShowOrders(FleetRoster.Status.Missed));
        menu.Add("",()=>ShowOrders(FleetRoster.Status.All));
        if (Ctx.Journal.Records.Count>0)
            menu.Add("Fleet operation history",ChooseOperation);
        UpdateGroundLog();
        OpenMenu("Ground station log","A spacecraft cannot report an order it never received. Missed means its last upload ended without acknowledgement.");
        viewingGroundLog=true;
    }

    private string UploadState(Entry e,GroundUplinks.Ticket t)
    {
        if (!Ctx.GroundControl) return "Held";
        if (e.Upload!=t) return "In queue";
        if (t.Data.Flexible && e.Body.isThrusting) return "Burn active";
        if (t.Data.station!=0) return t.State;
        if (Ctx.Uplinks.Stations.Count==0) return "No stations";
        if (e.Link.Site==0) return Ctx.Uplinks.Channels==0 ? "Sites offline" : "No link";
        return "Channel queue";
    }

    private static string ReportState(GroundReport report) => report.state switch
    {
        FleetState.Onboard=>"Acknowledged",
        FleetState.Withdrawn=>"Withdrawn",
        FleetState.Expired=>"Expired",
        _=>"Failed"
    };

    private string[] UploadCells(Entry e)
    {
        var t=e.Upload;
        if (t==null || roster.Filter==FleetRoster.Status.Missed)
        {
            var last=Ctx.Uplinks.LastReport(e.Body.ScenarioId);
            if (last!=null) return new[]{last.command,ReportState(last),
                last.station==0 ? "-" : $"GS{last.station:00}",$"T+{last.ended:N1}s"};
            return new[]{"-","No orders","-","-"};
        }
        var p=t.Data;
        return new[]{t.Name,UploadState(e,t),p.station==0 ? e.Station : $"GS{p.station:00}   {p.progress/GroundUplinks.Seconds:P0}",
            p.deadline==GroundUplinks.Never ? "No expiry" : p.deadline<=now ? "Expired" : TimeFormatUtils.FleetClock(p.deadline-now)};
    }

    private string UploadExplanation(Entry e,GroundUplinks.Ticket t)
    {
        var p=t.Data;
        if (p.deadline-now<=GroundUplinks.Seconds-p.progress)
            return "Too little time left to finish the upload.";
        if (!Ctx.GroundControl) return "Sandbox holds uploads. Deadlines still apply.";
        if (e.Upload!=t) return "An earlier order for this satellite goes first.";
        if (p.Flexible && e.Body.isThrusting) return "Waiting for the current burn to end.";
        if (p.station!=0) return p.progress>=GroundUplinks.Seconds-1 ? $"GS{p.station:00} is waiting for acknowledgement." : $"GS{p.station:00} is sending this order.";
        if (Ctx.Uplinks.Stations.Count==0) return "Add a station in Ground Track.";
        if (e.Link.Site!=0) return $"GS{e.Link.Site:00} in range. Waiting for a channel.";
        string why=Ctx.Uplinks.Channels==0 ? "All stations are offline." :
            p.progress>0 ? $"Interrupted after {p.progress:F1} s. Progress saved." : "No station in range.";
        var strip=forecast.Get(e.Body);
        if (strip?.FirstAt is not double pass || pass<=now || now<strip.Epoch)
            return why+"\nChecking the next 24 h...";
        if (double.IsNaN(pass)) return why+"\nContact forecast unavailable.";
        if (double.IsPositiveInfinity(pass)) return why+"\nNo contact predicted in 24 h.";
        string site=$"GS{Ctx.Uplinks.Stations.Id(strip.FirstSiteIndex):00}";
        return why+$"\nNext pass ~{TimeFormatUtils.FleetClock(pass-now)} via {site}"+
            (pass+GroundUplinks.Seconds-p.progress>=p.deadline ? "\nLikely too late for this order." : "");
    }

    private static string MissReason(string reason) =>
        string.IsNullOrEmpty(reason) || reason=="expired / deadline missed" ?
            "No acknowledgement before the deadline." : reason;

    private void DrawUploads(Entry e)
    {
        var b=e.Body;
        var t=e.Upload;
        details.text=Cyan+"GROUND STATION LOG</color>\n"+
            $"Live contact<pos=49%>{e.Station}\n"+
            $"Channels busy<pos=49%>{(Ctx.GroundControl ? Ctx.Uplinks.Pending.Count(x=>x.Data.station!=0) : 0)} / {Ctx.Uplinks.Channels}\n"+
            $"Onboard plan<pos=49%>{Plan(e)}\n\n";
        if (t==null || roster.Filter==FleetRoster.Status.Missed)
        {
            var last=Ctx.Uplinks.LastReport(b.ScenarioId);
            if (last==null)
            {
                details.text+="No ground orders recorded.\nSee History for earlier events.";
                return;
            }
            string site=last.station==0 ? "-" : $"GS{last.station:00}";
            details.text+=Cyan+"LAST UPLOAD</color>\n"+
                $"Command<pos=49%>{last.command}\nResult<pos=49%>{ReportState(last)}\n"+
                $"Last station<pos=49%>{site}\nEnded<pos=49%>T+{last.ended:N1}s\n\n";
            if (last.Missed)
                details.text+="<color=#FFAE88>No acknowledgement</color>\n"+MissReason(last.reason).Replace("<","‹");
            else if (last.state==FleetState.Withdrawn) details.text+="Ground withdrew this order.";
            else details.text+="Receipt confirmed by the spacecraft.";
            return;
        }
        var p=t.Data;
        details.text+=Cyan+"OUTBOX</color>    "+Ctx.Uplinks.Pending.Count(x=>x.Body==b)+" pending\n"+
            $"{t.Name}<pos=49%>{UploadState(e,t)}\n"+
            $"Transfer<pos=49%>{p.progress:F1} / {GroundUplinks.Seconds:F0} s\n"+
            (t.Action==FleetCommand.Kind.Burn ? $"Execution<pos=49%>{((FleetTiming)p.timing).ToDisplayName(Ctx.GroundControl)}\n" : "")+
            (p.Flexible && p.delay>0 ? $"Receipt delay<pos=49%>{p.delay:G6} s\n" : "")+
            (p.deadline==GroundUplinks.Never ? "Expires<pos=49%>Never\n" : $"Time left<pos=49%>{TimeFormatUtils.FleetClock(p.deadline-now)}\n")+
            "\n"+UploadExplanation(e,t);
    }

    private void ShowOutbox(NBody b)
    {
        foreach(var t in Ctx.Uplinks.Pending.Where(x=>x.Body==b))
        {
            var p=t.Data;
            string due=p.deadline==GroundUplinks.Never ? "No expiry" : $"due T+{p.deadline:F1} s";
            string mode=t.Action==FleetCommand.Kind.Burn ? ((FleetTiming)p.timing).ToDisplayName(Ctx.GroundControl)+"   /   " : "";
            menu.Add($"{t.Name}   /   {mode}{p.progress:F1} s sent   /   {due}",()=>{
                menu.Add("Withdraw pending upload",()=>{
                    if (Ctx.Uplinks.Pending.Contains(t))
                    {
                        Ctx.Uplinks.Withdraw(t);
                        notice="Upload withdrawn. Existing onboard orders are unchanged.";
                    }
                    else notice="Upload already left the outbox. See History.";
                    noticeUntil=Time.unscaledTime+6;
                    Refresh();
                });
                menu.Add("Keep queued",()=>{});
                OpenMenu($"Withdraw {t.Name}?",t.Action==FleetCommand.Kind.Burn ?
                    "Later burns depending on this upload will also be removed." : "Only unacknowledged uploads can be withdrawn.");
            });
        }
        OpenMenu(b.name+"   /   Outbox","Choose a pending upload to review withdrawal.");
    }

    private void ShowLog(bool history)
    {
        var b=roster.Current.Body;
        if (!history && inspectOutbox) { ShowOutbox(b); return; }
        if (history)
            foreach (string line in b.Onboard.History.Reverse()) menu.Add(line,()=>{});
        else if (Ctx.ManeuverNodeManager)
            foreach (var n in b.Onboard)
                menu.Add($"{(n.usesVectorDirection ? "Vector" : n.burnType.ToDisplayName())}   /   T+{n.burnTime:F2}s   /   {n.duration:F3} s",()=>{});
        string note=history ? "Last 32 events. Uplink entries are ground station records. Only an acknowledgement confirms receipt." : $"Simulation time   T+{now:F2}s";
        OpenMenu(b.name,menu.Count==0 ? history ? "No command history" : "No scheduled burns" : note);
    }

    private void WithdrawCell()
    {
        var id=grid.Focus?.Id;
        var batch=operation?.id;
        var body=grid.Focus?.Live?.Body;
        if (Ctx.Maintenance.Has(body,batch))
        {
            menu.Add(Ctx.GroundControl ? "Queue cancellation" : "Cancel correction",()=>
            {
                Ctx.Uplinks.CancelMaintenance(body,batch);
                Refresh();
            });
            menu.Add("Keep correction",Refresh);
            OpenMenu("Cancel station keeping?",Ctx.GroundControl ?
                "Cancellation needs contact before the first burn. The spacecraft keeps planning until then." :
                "This stops onboard planning for this spacecraft.");
            return;
        }
        var ticket=Ctx.Uplinks.Pending.FirstOrDefault(t=>t.Data.batch==batch && t.Data.body==id);
        if (ticket!=null) ConfirmWithdrawal(new[]{ticket});
        else Refresh();
    }

    private void ConfirmWithdrawal(GroundUplinks.Ticket[] tickets)
    {
        var pending=Ctx.Uplinks.Pending;
        int dependent=tickets.Where(t=>t.Action==FleetCommand.Kind.Burn).Sum(t=>
            pending.SkipWhile(other=>other!=t).Skip(1).Count(other=>other.Body==t.Body && other.Action==FleetCommand.Kind.Burn));
        menu.Add($"Withdraw pending uploads ({tickets.Length})",()=>
        {
            foreach(var ticket in tickets) Ctx.Uplinks.Withdraw(ticket);
            Refresh();
        });
        menu.Add("Keep uploads",Refresh);
        OpenMenu("Withdraw from outbox?",dependent==0 ? "Orders already onboard will continue. Only pending uploads can be withdrawn." :
            $"This also removes {dependent} later burn uploads that depend on these orders. Onboard burns continue.");
    }
}
