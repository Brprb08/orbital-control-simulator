using System;
using System.Linq;
using UnityEngine;

internal sealed partial class GroundTrackMap
{
    private sealed partial class FleetOperations
    {
        private bool viewingGroundLog;
        private void UpdateGroundLog()
        {
            refresh=Time.unscaledTime+.25f;
            int waiting=Ctx.Uplinks.Pending.Select(t=>t.Data.body).Distinct().Count();
            int missed=all.Count(e=>e.Body && Ctx.Uplinks.LastReport(e.Body.ScenarioId)?.Missed==true);
            options[0]=($"Pending uploads ({waiting})",options[0].action);
            options[1]=($"Missed uploads ({missed})",options[1].action);
            options[2]=($"All spacecraft ({Ctx.BodyService.SatelliteCount})",options[2].action);
            if (viewingGroundLog) DrawMenu();
        }

        private void GroundLog()
        {
            void ShowOrders(int status)
            {
                if (activity.gameObject.activeSelf) CloseActivity();
                confirmRules=false;
                tab=7;
                flat=true;
                groupKey=null;
                query.SetTextWithoutNotify("");
                filter=status;
                selectedId=null;
                sort=pageIndex=0;
                descending=false;
                Changed();
            }

            options.Add(("",()=>ShowOrders(5)));
            options.Add(("",()=>ShowOrders(6)));
            options.Add(("",()=>ShowOrders(0)));
            if (Ctx.Uplinks.Journal.Records.Count>0)
                options.Add(("Fleet operation history",ChooseOperation));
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
            if (map.Stations.Count==0) return "No stations";
            if (e.Link.Site==0) return Ctx.Uplinks.Channels==0 ? "Sites offline" : "No link";
            return "Channel queue";
        }

        private static string ReportState(ScenarioData.GroundReport report) => report.state switch
        {
            FleetState.Onboard=>"Acknowledged",
            FleetState.Withdrawn=>"Withdrawn",
            FleetState.Expired=>"Expired",
            _=>"Failed"
        };

        private string[] UploadCells(Entry e)
        {
            var t=e.Upload;
            if (t==null || filter==6)
            {
                var last=Ctx.Uplinks.LastReport(e.Body.ScenarioId);
                if (last!=null) return new[]{last.command,ReportState(last),
                    last.station==0 ? "-" : $"GS{last.station:00}",$"T+{last.ended:N1}s"};
                return new[]{"-","No orders","-","-"};
            }
            var p=t.Data;
            return new[]{t.Name,UploadState(e,t),p.station==0 ? e.Station : $"GS{p.station:00}   {p.progress/GroundUplinks.Seconds:P0}",
                p.deadline==GroundUplinks.Never ? "No expiry" : p.deadline<=now ? "Expired" : FleetClock(p.deadline-now)};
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
            if (map.Stations.Count==0) return "Add a station in Ground Track.";
            if (e.Link.Site!=0) return $"GS{e.Link.Site:00} in range. Waiting for a channel.";
            string why=Ctx.Uplinks.Channels==0 ? "All stations are offline." :
                p.progress>0 ? $"Interrupted after {p.progress:F1} s. Progress saved." : "No station in range.";
            var strip=forecast.Get(e.Body);
            if (strip?.FirstAt is not double pass || pass<=now || now<strip.Epoch)
                return why+"\nChecking the next 24 h...";
            if (double.IsNaN(pass)) return why+"\nContact forecast unavailable.";
            if (double.IsPositiveInfinity(pass)) return why+"\nNo contact predicted in 24 h.";
            string site=$"GS{Ctx.Uplinks.Stations.Id(strip.FirstSiteIndex):00}";
            return why+$"\nNext pass ~{FleetClock(pass-now)} via {site}"+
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
            if (t==null || filter==6)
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
                (t.Action==FleetCommand.Kind.Burn ? $"Execution<pos=49%>{TimingLabel((FleetTiming)p.timing)}\n" : "")+
                (p.Flexible && p.delay>0 ? $"Receipt delay<pos=49%>{p.delay:G6} s\n" : "")+
                (p.deadline==GroundUplinks.Never ? "Expires<pos=49%>Never\n" : $"Time left<pos=49%>{FleetClock(p.deadline-now)}\n")+
                "\n"+UploadExplanation(e,t);
        }

        private void ShowOutbox(NBody b)
        {
            foreach(var t in Ctx.Uplinks.Pending.Where(x=>x.Body==b))
            {
                var p=t.Data;
                string due=p.deadline==GroundUplinks.Never ? "No expiry" : $"due T+{p.deadline:F1} s";
                string mode=t.Action==FleetCommand.Kind.Burn ? TimingLabel((FleetTiming)p.timing)+"   /   " : "";
                options.Add(($"{t.Name}   /   {mode}{p.progress:F1} s sent   /   {due}",()=>{
                    options.Add(("Withdraw pending upload",()=>{
                        if (Ctx.Uplinks.Pending.Contains(t))
                        {
                            Ctx.Uplinks.Withdraw(t);
                            notice="Upload withdrawn. Existing onboard orders are unchanged.";
                        }
                        else notice="Upload already left the outbox. See History.";
                        noticeUntil=Time.unscaledTime+6;
                        Refresh();
                    }));
                    options.Add(("Keep queued",()=>{}));
                    OpenMenu($"Withdraw {t.Name}?",t.Action==FleetCommand.Kind.Burn ?
                        "Later burns depending on this upload will also be removed." : "Only unacknowledged uploads can be withdrawn.");
                }));
            }
            OpenMenu(b.name+"   /   Outbox","Choose a pending upload to review withdrawal.");
        }
    }
}
