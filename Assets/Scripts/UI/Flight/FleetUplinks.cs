using System;
using System.Linq;
using UnityEngine;

internal sealed partial class GroundTrackMap
{
    private sealed partial class FleetOperations
    {
        private string[] UploadCells(Entry e)
        {
            var t=Ctx.Uplinks.First(e.Body);
            if (t==null) return new[]{e.Node==null ? "-" : Plan(e),e.Node==null ? "Idle" : e.Body.isThrusting ? "Executing" : "Onboard",e.Station,NextBurn(e)};
            var p=t.Data;
            string state=!Ctx.GroundControl ? "Held" : p.station!=0 ? t.State :
                e.Link.Site==0 ? "Awaiting pass" : "Channel queue";
            return new[]{t.Name,state,p.station==0 ? e.Station : $"GS{p.station:00}   {p.progress/GroundUplinks.Seconds:P0}",
                p.deadline==GroundUplinks.Never ? "No expiry" : p.deadline<=now ? "Expired" : FleetClock(p.deadline-now)};
        }

        private void DrawUploads(Entry e)
        {
            var b=e.Body;
            var t=Ctx.Uplinks.First(b);
            details.text=Cyan+"GROUND NETWORK</color>\n"+
                $"Contact<pos=49%>{e.Station}\nNext change<pos=49%>{Transition(e)}\n"+
                $"Channels busy<pos=49%>{(Ctx.GroundControl ? Ctx.Uplinks.Pending.Count(x=>x.Data.station!=0) : 0)} / {Ctx.Uplinks.Channels}\n"+
                $"Onboard<pos=49%>{Plan(e)}\n";
            if (t==null)
            {
                details.text+="\n"+Cyan+"OUTBOX</color>\nNo pending uploads.\n\n"+
                    (Ctx.GroundControl ? "Commands wait for a free station channel.\nSee History for acknowledgements." :
                    "Sandbox applies commands immediately.\nSwitch modes to use the ground network.");
                return;
            }
            var p=t.Data;
            details.text+="\n"+Cyan+"OUTBOX</color>    "+Ctx.Uplinks.Pending.Count(x=>x.Body==b)+" pending\n"+
                $"{t.Name}<pos=49%>{UploadCells(e)[1]}\n"+
                $"Transfer<pos=49%>{p.progress:F1} / {GroundUplinks.Seconds:F0} s\n"+
                (t.Action==FleetCommand.Kind.Burn ? $"Execution<pos=49%>{TimingLabel((FleetTiming)p.timing)}\n" : "")+
                (p.Flexible && p.delay>0 ? $"Receipt delay<pos=49%>{p.delay:G6} s\n" : "")+
                (p.deadline==GroundUplinks.Never ? "Expires<pos=49%>Never\n" : $"Time left<pos=49%>{FleetClock(p.deadline-now)}\n");
            if (!Ctx.GroundControl) details.text+="\nUploads held. Deadlines still apply.";
            else if (p.deadline-now<=GroundUplinks.Seconds-p.progress) details.text+="\nToo late to finish before deadline.";
            else if (e.Link.Site==0 && map.Stations.Count==0) details.text+="\nAdd a station on Ground Track.";
            else if (p.station!=0) details.text+=$"\nGS{p.station:00} reserved until ACK or link loss.";
            else if (e.Link.Site==0)
            {
                double pass=forecast.Get(b)?.NextWindow(now) ?? double.PositiveInfinity;
                details.text+=double.IsFinite(pass) && pass+GroundUplinks.Seconds-p.progress>=p.deadline ?
                    "\nNext estimated pass is too late." : "\nWaiting for a visible station.";
            }
            else details.text+="\nWaiting for a free channel.";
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
