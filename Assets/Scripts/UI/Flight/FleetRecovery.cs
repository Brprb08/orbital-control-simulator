using System;
using System.Linq;

internal sealed partial class GroundTrackMap
{
    private sealed partial class FleetOperations
    {
        private void WithdrawCell()
        {
            var id=focus?.Id;
            var batch=operation?.id;
            var body=focus?.Live?.Body;
            if (Ctx.Maintenance.Has(body,batch))
            {
                options.Add((Ctx.GroundControl ? "Queue cancellation" : "Cancel correction",()=>
                {
                    Ctx.Uplinks.CancelMaintenance(body,batch);
                    Refresh();
                }));
                options.Add(("Keep correction",Refresh));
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
            options.Add(($"Withdraw pending uploads ({tickets.Length})",()=>
            {
                foreach(var ticket in tickets) Ctx.Uplinks.Withdraw(ticket);
                Refresh();
            }));
            options.Add(("Keep uploads",Refresh));
            OpenMenu("Withdraw from outbox?",dependent==0 ? "Orders already onboard will continue. Only pending uploads can be withdrawn." :
                $"This also removes {dependent} later burn uploads that depend on these orders. Onboard burns continue.");
        }

        private void ActivityActions()
        {
            var active=matches.Where(c=>c.Live?.Body).ToArray();
            if (active.Length==0) return;
            if (operation!=null)
            {
                var waiting=active.Where(c=>c.Order.Pending).Select(c=>c.Id).ToHashSet();
                var pending=Ctx.Uplinks.Pending.Where(t=>t.Data.batch==operation.id && waiting.Contains(t.Data.body)).ToArray();
                var missed=active.Where(c=>Matches(c.Order,5) || c.Order.state==FleetState.Blocked).Select(c=>c.Live.Body).ToArray();
                if (missed.Length>0 && !operation.maintainSpacing && operation.kind==(int)FleetCommand.Kind.Burn && operation.ground==Ctx.GroundControl &&
                    Enum.IsDefined(typeof(FleetTiming),operation.timing) && Enum.IsDefined(typeof(BurnType),operation.direction))
                {
                    var timingMode=(FleetTiming)operation.timing;
                    bool transfer=timingMode is FleetTiming.Reference or FleetTiming.ReferenceAltitude or FleetTiming.Formation;
                    var leader=all.FirstOrDefault(e=>e.Body.ScenarioId==operation.reference);
                    if (!transfer || leader!=null)
                        options.Add(($"Review missed burns ({missed.Length})",()=>
                        {
                            recipients=missed;
                            BeginCommands(new FleetCommand {
                                Timing=timingMode, Direction=(BurnType)operation.direction,
                                Lifetime=operation.lifetime, ByDuration=operation.byDuration,
                                PreferEarlier=operation.preferEarlier, Reference=leader?.Body
                            },operation);
                        }));
                }
                if (pending.Length>0) options.Add(($"Withdraw uploads ({pending.Length})",()=>ConfirmWithdrawal(pending)));
            }
            options.Add(($"Select in fleet ({active.Length})",()=>
            {
                chosen.Clear();
                foreach(var c in active) if (c.Live.Body) chosen.Add(c.Live.Body);
                var e=active[0].Live;
                CloseActivity();
                if (active.Any(c=>!InScope(c.Live))) groupKey=null;
                filter=0;
                query.SetTextWithoutNotify("");
                selectedId=e.Body.ScenarioId;
                reveal=true;
                Changed();
            }));
            OpenMenu("Actions for matches",options.Count==1 ? "This replaces your current selection in Fleet." :
                "Review opens a new draft. Partial burns are excluded from retries.");
        }
    }
}
