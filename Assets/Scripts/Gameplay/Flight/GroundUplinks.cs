using System;
using System.Collections.Generic;
using System.Linq;
using Unity.Mathematics;
using UnityEngine;
using Upload=ScenarioData.Upload;
using GroundReport=ScenarioData.GroundReport;
using Command=ScenarioPlan.Command;
using Kind=FleetCommand.Kind;

// Ground packets are separate from executable nodes. Only a completed acknowledgement
// can transfer a packet to the flight computer. All times use the physics clock.
internal sealed class GroundUplinks
{
    private static readonly Unity.Profiling.ProfilerMarker ChannelsMarker = new("Orbit.Radio.Assign");
    private static readonly Unity.Profiling.ProfilerMarker SortMarker = new("Orbit.Radio.Priority");
    private static readonly Unity.Profiling.ProfilerMarker DeliveryMarker = new("Orbit.Radio.Deliver");
    internal const double Seconds=6; // Five seconds of data plus a one-second acknowledgement.
    internal const double Never=1e15; // finite for JSON and legacy deadline comparisons
    internal readonly FleetJournal Journal=new();
    internal string LastBatch;
    internal int BatchSize, Delivered, Completed;
    internal void StartBatch(string id,int count)
    {
        LastBatch=id;
        BatchSize=count;
        Delivered=Completed=0;
    }
    internal void Complete(string id)
    {
        if (id!=null && id==LastBatch && Completed<Delivered) Completed++;
    }
    internal string Progress()
    {
        if (BatchSize==0) return null;
        int waiting=0,sending=0;
        foreach(var t in pending)
            if (t.Data.batch==LastBatch)
            {
                if (ctx.GroundControl && t.Data.station!=0) sending++;
                else waiting++;
            }
        int missed=BatchSize-waiting-sending-Delivered;
        return $"Latest batch   /   {BatchSize} spacecraft     {waiting} waiting     {sending} uploading     {Delivered} acknowledged     {Completed} finished     {Math.Max(0,missed)} undelivered";
    }

    internal const int MaxPending=4;
    internal GroundStations Stations { get; }

    internal sealed class Ticket
    {
        internal NBody Body;
        internal Upload Data;
        internal string Failure;
        internal GroundReport Result;
        internal Kind Action => (Kind)Data.kind;

        // Observers sample the integrated states just before Finish records
        // the acknowledgement. Channel reservations are half-open intervals.
        internal bool ReservesChannel(double at, double elapsed) =>
            Data.station != 0 && at < Data.deadline - 1e-7 && Data.progress + elapsed < Seconds - 1e-7;
        internal string Name => Action switch {
            Kind.Burn=>Data.maintainSpacing ? "Station keeping" : Data.burns.Length==2 ? "Transfer" : ((BurnType)Data.burns[0].type).ToDisplayName(),
            Kind.Point=>"Point "+((AttitudeController.PointingMode)Data.pointing).ToDisplayName(), Kind.Engine=>"Engine", Kind.Guidance=>"Rendezvous",
            Kind.Cancel when Data.cancelMaintenance!=null=>"Cancel correction", _=>"Cancel plan"
        };
        internal string State => Data.deferUntil > 0 ? "Deferred" : Data.station==0 ? Data.progress>0 ? "Interrupted" : "Queued" :
            Data.progress>=Seconds-1 ? "Awaiting ACK" : "Uploading";
    }

    private readonly SimContext ctx;
    private readonly List<Ticket> pending=new();
    // Ground-side receipts include single orders (e.g. manual maneuvers) without a fleet batch.
    private readonly Dictionary<string,GroundReport> reports=new();
    internal bool HasReports => reports.Count!=0;
    internal GroundReport LastReport(string body) => reports.TryGetValue(body,out var report) ? report : null;
    internal GroundReport[] CaptureReports() => reports.Values.Select(r=>r.Snapshot()).ToArray();

    private void Report(Ticket t,FleetState state,string reason=null)
    {
        var p=t.Data;
        Journal.Transfer(t,state,Now,reason);
        if (!t.Body) return;
        reports[p.body]=t.Result=new GroundReport {
            body=p.body, command=t.Name, ended=Now, state=state, reason=reason,
            station=p.station!=0 ? p.station : p.lastStation
        };
    }

    private readonly List<(Ticket ticket, int order)> candidates=new();
    private readonly HashSet<NBody> seen=new();
    private GroundStations.ChannelPool pool;
    internal StationRule Rule(int index) => Stations.Rule(index,Now);
    internal int Channels => Enumerable.Range(0,Stations.Count).Sum(i=>Rule(i).Online() ? Rule(i).Capacity : 0);
    private double Now => ctx.BodyRuntimeCoordinator.SimulationTimeSeconds;
    internal GroundUplinks(SimContext context)
    {
        ctx = context;
        Stations = new GroundStations(ReleaseStation, context.Mission?.AllowNetworkEdit ?? true);
        context.Mission?.InitializeNetwork(Stations);
        Stations.Changed += () => { pool = null; StationRevision++; };
    }
    internal bool Active => ctx.GroundControl && pending.Count>0;
    internal int StationRevision { get; private set; }
    internal bool AwaitingGuidance(NBody body) =>
        ctx.GroundControl && body && First(body)?.Action == Kind.Guidance;

    internal IReadOnlyList<Ticket> Pending => pending;
    internal Ticket First(NBody b)
    {
        foreach(var t in pending) if (t.Body==b) return t;
        return null;
    }
    internal bool CanDefer(Ticket t) => t != null && t.Body && t.Action == Kind.Burn &&
        First(t.Body) == t && t.Data.progress == 0 && t.Data.station == 0 && t.Data.deferUntil <= Now;

    // Only a waiting head of queue may yield its place. Its original ignition
    // deadline and every dependent order remain in force.
    internal bool Defer(Ticket t, double until)
    {
        if (!CanDefer(t) || !double.IsFinite(until) || until <= Now) return false;
        t.Data.deferUntil = Math.Min(until, t.Data.deadline);
        Log(t, "deferred for an avoidance upload");
        return true;
    }

    internal IEnumerable<ManeuverNode> WaitingBurns(NBody b)
    {
        double earliest=Now;
        foreach(var t in pending)
        {
            if (t.Body!=b || t.Action!=Kind.Burn) continue;
            var p=t.Data;
            // Offline estimates may already be in the past. Do not seed a new preview
            // with an elapsed ignition. Actual event times are solved on delivery.
            double shift=p.Flexible ? Math.Max(0,Math.Max(earliest,Now+Seconds-p.progress+p.delay)-p.burns[0].start) : 0;
            foreach(var c in p.burns)
            {
                var n=ScenarioPlan.ManualNode(b,c);
                n.burnTime+=shift;
                earliest=ManeuverBurnMath.GetBurnEndTime(n);
                yield return n;
            }
        }
    }

    private static double3 EarthFixedPosition(NBody body,NBody earth) =>
        (Quaternion.Inverse(earth.transform.rotation)*(body.state.position-earth.state.position).ToVector3()).ToDouble3();

    internal StationContact Contact(NBody b,int required=0)
    {
        var earth=ctx.BodyService.CentralBody;
        if (!b || !earth || Stations.Count==0) return default;
        var p=EarthFixedPosition(b,earth);
        StationContact best=default;
        for(int i=0;i<Stations.Count;i++)
        {
            int id=Stations.Id(i);
            var rule=Rule(i);
            if ((required!=0 && required!=id) || !rule.Online()) continue;
            var up=Stations.Direction(i).ToDouble3();
            var site=Wgs84.Surface(up,earth.radius);
            if (!rule.Mask.Linked(p,up,site)) continue;
            var line=p-site;
            double range=math.length(line);
            double angle=math.degrees(math.asin(math.clamp(math.dot(line,up)/range,-1,1)));
            if (best.Site==0 || angle>best.Elevation)
                best=new StationContact(id,angle,range*SimulationUnits.KilometersPerUnit);
        }
        return best;
    }

    internal static bool Valid(Upload p,HashSet<string> ids,double now)
    {
        if (p==null || !Guid.TryParseExact(p.id,"N",out _) || !ids.Contains(p.body) ||
            !Enum.IsDefined(typeof(Kind),p.kind) || !(p.created>=0 && p.created<=now &&
            p.deadline>p.created && double.IsFinite(p.deadline) && p.progress>=0 && p.progress<Seconds)) return false;
        if (!(p.deferUntil >= 0 && p.deferUntil <= p.deadline) ||
            p.deferUntil > 0 && (p.progress != 0 || p.station != 0 || (Kind)p.kind != Kind.Burn)) return false;
        bool Plan(ScenarioPlan.Command[] burns) =>
            new ScenarioPlan {body=p.body,burns=burns}.Valid(ids,p.created);
        if (p.prior!=null && !Plan(p.prior)) return false;
        if (!Enum.IsDefined(typeof(FleetTiming),p.timing) || p.timing!=0 && (Kind)p.kind!=Kind.Burn) return false;
        if (p.wholePlane && !p.maintainSpacing || p.maintainSpacing &&
            (p.timing!=(int)FleetTiming.Formation || p.burns?.Length!=2 || p.prior!=null ||
             !Guid.TryParseExact(p.batch,"N",out _))) return false;
        if (p.Flexible)
        {
            bool match=(FleetTiming)p.timing is FleetTiming.Reference or FleetTiming.ReferenceAltitude or FleetTiming.Formation;
            if (!(p.delay>=0 && p.delay<=172800 && Math.Abs(p.angle)<=360) ||
                (match ? !ids.Contains(p.partner) || p.partner==p.body : !(p.amount>0 && double.IsFinite(p.amount)))) return false;
        }
        if (p.cancelMaintenance!=null) return (Kind)p.kind==Kind.Cancel && p.prior==null &&
            p.batch==null && Guid.TryParseExact(p.cancelMaintenance,"N",out _);
        if ((Kind)p.kind==Kind.Cancel) return p.prior!=null && p.deadline==p.prior[0].start;
        if (p.maintainSpacing && !(p.fuelLimit>=0 && double.IsFinite(p.fuelLimit))) return false;
        if ((Kind)p.kind is Kind.Guidance or Kind.AbortGuidance)
        {
            if (!ids.Contains(p.partner) || p.body==p.partner || !(p.replacesArrival>=0 && double.IsFinite(p.replacesArrival))) return false;
            if ((Kind)p.kind==Kind.AbortGuidance) return p.replacesArrival>0 && p.deadline<=p.replacesArrival;
            if (p.guided==null || p.guided.body!=p.body || p.guided.target!=p.partner ||
                !p.guided.Valid(ids,p.created) || p.guided.burns.Length==0 || p.guided.burns[0].start-5!=p.deadline ||
                p.departure?.Length!=12 || !p.departure.All(double.IsFinite)) return false;
        }
        if ((Kind)p.kind==Kind.Point) return Enum.IsDefined(typeof(AttitudeController.PointingMode),p.pointing);
        if (!(p.thrust>=0 && p.thrust<=NBody.MaxThrustNewtons && p.isp>=SimulationLimits.MinIspSeconds &&
            p.isp<=SimulationLimits.MaxIspSeconds && p.scale>=0 && p.scale<=SimulationLimits.MaxThrustScale &&
            p.thrust*p.scale<=NBody.MaxThrustNewtons)) return false;
        return (Kind)p.kind is Kind.Engine or Kind.Guidance || (p.burns?.Length is 1 or 2 && Plan(p.burns) &&
            (p.Flexible || p.deadline==p.burns[0].start) && (p.prior?.Length ?? 0)+p.burns.Length<=4);
    }

    internal Upload[] Capture() => pending.Where(t=>t.Body).Select(t=>t.Data.Snapshot()).ToArray();

    internal void Restore(Upload[] data,Dictionary<string,NBody> bodies,GroundReport[] saved=null)
    {
        pending.Clear();
        reports.Clear();
        if (saved!=null)
            foreach(var report in saved)
                if (bodies.ContainsKey(report.body)) reports[report.body]=report.Snapshot();
        if (data==null) return;
        foreach(var packet in data)
            if (bodies.TryGetValue(packet.body,out var b))
                pending.Add(new Ticket {Body=b,Data=packet.Snapshot()});
    }

    // Older saves have no per-spacecraft ground record. Recover only explicit
    // outcomes in the fleet journal, never infer delivery from a current orbit or plan.
    internal void RecoverReports(Dictionary<string,NBody> bodies)
    {
        foreach (var op in Journal.Records)
        {
            if (!op.ground) continue;
            foreach (var row in op.results)
            {
                if (!bodies.ContainsKey(row.body)) continue;
                bool confirmed=row.acknowledged>0;
                if (!confirmed && row.state is not (FleetState.Failed or FleetState.Expired or FleetState.Withdrawn)) continue;
                double ended=confirmed ? row.acknowledged : row.ended;
                if (LastReport(row.body)?.ended>=ended) continue;
                reports[row.body]=new GroundReport {
                    body=row.body, command=op.title, ended=ended, station=row.station,
                    state=confirmed ? FleetState.Onboard : row.state, reason=confirmed ? null : row.reason
                };
            }
        }
    }

    internal string Conflict(NBody b,Kind action)
    {
        if (ctx.Maintenance.Busy(b)) return "Station keeping onboard. Cancel it in Activity first.";
        int count=0;
        foreach(var t in pending)
        {
            if (t.Body!=b) continue;
            if (t.Data.maintainSpacing) return "Wait for or withdraw the station keeping upload";
            if (++count>=MaxPending) return "Outbox full for this spacecraft";
            if (action==Kind.Cancel || t.Action is Kind.Cancel or Kind.Guidance or Kind.AbortGuidance || action==Kind.Engine || t.Action==Kind.Engine)
                return "Wait for or withdraw pending uploads";
        }
        return null;
    }

    internal bool QueueGuidance(NBody body,NBody target,RendezvousPlanner.Result plan,double epoch,
        double replaces,double deadline=0)
    {
        if (!ctx.GroundControl || !body || !target || First(body)!=null || First(target)!=null ||
            ctx.Maintenance.Busy(body) || ctx.Maintenance.Busy(target)) return false;
        bool cancel=plan==null;
        var data=new Upload {id=Guid.NewGuid().ToString("N"),body=body.ScenarioId,partner=target.ScenarioId,
            kind=(int)(cancel ? Kind.AbortGuidance : Kind.Guidance),created=Now,replacesArrival=replaces,
            deadline=cancel ? deadline : epoch+plan.Burns[0].Start-5,
            thrust=body.EngineThrustNewtons,isp=body.SpecificImpulseSeconds,scale=body.ThrustScale,
            unlimited=body.UnlimitedPropellant};
        if (!(data.deadline>Now+Seconds)) return false;
        if (!cancel)
        {
            if (!plan.CoastReference.TrySample(plan.Burns[0].Start,out var s)) return false;
            data.departure=new[]{s.A.x,s.A.y,s.A.z,s.B.x,s.B.y,s.B.z,s.VA.x,s.VA.y,s.VA.z,s.VB.x,s.VB.y,s.VB.z};
            data.guided=new ScenarioPlan {body=data.body,target=data.partner,arrival=epoch+plan.ArrivalSeconds,
                contactM=plan.Goal.ContactDistanceMeters,distanceM=plan.Goal.DistanceMeters,
                mode=(int)plan.Goal.Mode,direction=(int)plan.Goal.Direction,
                flightM=plan.FlightPositionTolerance,flightMps=plan.FlightSpeedTolerance,
                arrivalM=plan.ArrivalDistanceTolerance,arrivalMps=plan.ArrivalSpeedTolerance,
                burns=plan.Burns.Select((b,i)=>new ScenarioPlan.Command {start=epoch+b.Start,duration=b.Duration,
                    type=(int)b.Type,deltaVMps=plan.BurnDeltaVs[i],marker=new float[3],
                    vector=b.UsesVectorDirection ? ScenarioSnapshot.Vec(b.VectorDirectionWorld.ToVector3()) : null}).ToArray()};
        }
        var ticket=new Ticket {Body=body,Data=data};
        pending.Add(ticket);
        Log(ticket,"queued");
        return true;
    }

    internal bool Queue(FleetCommand command,FleetCommand.Review review)
    {
        var b=review.Body;
        if (!ctx.GroundControl || ctx.IsMissionReview || Conflict(b,command.Action)!=null) return false;
        if (command.Action==Kind.Burn && !command.Flexible && pending.Any(t=>t.Body==b && t.Data.Flexible)) return false;
        var prior=ctx.ManeuverNodeManager.OrdersFor(b).Concat(WaitingBurns(b)).ToArray();
        var packet=new Upload {
            id=Guid.NewGuid().ToString("N"),body=b.ScenarioId,kind=(int)command.Action,batch=command.Batch,
            created=Now,deadline=Now+86400,pointing=(int)command.Pointing,
            thrust=b.EngineThrustNewtons,isp=b.SpecificImpulseSeconds,scale=b.ThrustScale,unlimited=b.UnlimitedPropellant
        };
        if (command.Action==Kind.Burn || command.Action==Kind.Cancel)
        {
            if (prior.Length>0) packet.prior=prior.Select(Command.FromManeuver).ToArray();
            if (command.Action==Kind.Burn)
            {
                var node=review.Node;
                if (node==null || node.usesVectorDirection && !command.IsTransfer || prior.Length+(review.Second==null ? 1 : 2)>4 ||
                    prior.Length>0 && ManeuverBurnMath.GetBurnEndTime(prior.Last())>node.burnTime) return false;
                packet.burns=review.Second==null ? new[]{Command.FromManeuver(node)} : new[]{Command.FromManeuver(node),Command.FromManeuver(review.Second)};
                packet.timing=(int)command.Timing;
                packet.deadline=node.burnTime;
                if (command.Flexible)
                {
                    packet.amount=command.Amount;
                    packet.delay=command.Timing==FleetTiming.Receipt ? 0 : command.Delay;
                    packet.angle=command.Timing==FleetTiming.Position ? command.Degrees : 0;
                    packet.byDuration=command.ByDuration;
                    packet.preferEarlier=command.PreferEarlier;
                    packet.maintainSpacing=command.MaintainSpacing;
                    packet.wholePlane=command.WholePlane;
                    if (command.MaintainSpacing && !b.UnlimitedPropellant)
                        packet.fuelLimit=review.Fuel*OnboardMaintenance.FuelMargin;
                    packet.partner=command.IsTransfer ? command.Reference.ScenarioId : null;
                    packet.deadline=command.Lifetime>0 ? Now+command.Lifetime : Never;
                }
            }
            else
            {
                if (prior.Length==0) return false;
                packet.deadline=prior[0].burnTime;
            }
        }
        if (command.Action==Kind.Engine)
        {
            packet.thrust=(float)command.Amount;
            packet.isp=(float)command.Isp;
            packet.scale=(float)command.Scale;
        }
        if (!(packet.deadline>Now+Seconds)) return false;
        var ticket=new Ticket {Body=b,Data=packet};
        pending.Add(ticket);
        Log(ticket,"queued");
        return true;
    }

    internal bool CancelMaintenance(NBody body,string batch)
    {
        if (!body || !ctx.Maintenance.Has(body,batch)) return false;
        if (!ctx.GroundControl) return ctx.Maintenance.Cancel(body,batch);
        if (First(body)!=null) return false;
        var ticket=new Ticket {Body=body,Data=new Upload {
            id=Guid.NewGuid().ToString("N"),body=body.ScenarioId,kind=(int)Kind.Cancel,
            cancelMaintenance=batch,created=Now,deadline=Never
        }};
        pending.Add(ticket);
        Log(ticket,"queued");
        return true;
    }

    private void Log(Ticket ticket,string message)
    {
        if (ticket.Body) ticket.Body.LogCommand($"Uplink {ticket.Data.id.Substring(0,6)} {ticket.Name} / {message}",Now);
        ctx.Scenarios?.Modified();
    }

    internal void Withdraw(Ticket t)
    {
        if (pending.Contains(t)) Fail(t,"withdrawn",FleetState.Withdrawn);
    }

    internal bool UsesOrbit(HashSet<string> ids) =>
        pending.Any(t => ids.Contains(t.Data.body) || ids.Contains(t.Data.partner));

    internal void WithdrawForOrbitEdit(HashSet<string> ids)
    {
        // Walk backwards so dependent burns are withdrawn before their predecessors.
        for (int i = pending.Count - 1; i >= 0; i--)
        {
            var t = pending[i];
            var p = t.Data;
            if (ids.Contains(p.body) || ids.Contains(p.partner) ||
                (p.cancelMaintenance != null && ctx.Maintenance.UsesReference(t.Body, p.cancelMaintenance, ids)))
                Fail(t, "Orbit edited. Upload withdrawn.", FleetState.Withdrawn);
        }
    }

    internal void RemoveBody(NBody b)
    {
        if (!b) return;
        reports.Remove(b.ScenarioId);
        if (Journal.Records.Count>0) Journal.Lost(b.ScenarioId,Now);
        ctx.Maintenance.RemoveBody(b);
        pending.RemoveAll(t=>t.Body==b);
        for(int i=pending.Count-1;i>=0;i--)
            if (pending[i].Data.partner==b.ScenarioId) Fail(pending[i],"failed / target lost");
            else ExpireCancellation(pending[i]);
    }

    private bool ExpireCancellation(Ticket ticket)
    {
        var batch = ticket.Data.cancelMaintenance;
        if (batch == null || ctx.Maintenance.CanCancel(ticket.Body, batch)) return false;
        Fail(ticket, "Correction already started or ended.", FleetState.Expired);
        return true;
    }

    private void Fail(Ticket t,string reason,FleetState state=FleetState.Failed)
    {
        int index=pending.IndexOf(t);
        if (index<0) return;
        pending.RemoveAt(index);
        Report(t,state,reason);
        Log(t,state==FleetState.Expired ? "expired / deadline missed / "+reason : reason);
        if (t.Action!=Kind.Burn) return;
        for(int i=pending.Count-1;i>=index;i--)
            if (pending[i].Body==t.Body && pending[i].Action==Kind.Burn)
            {
                Report(pending[i],FleetState.Failed,"An earlier upload was removed. Review the remaining plan.");
                Log(pending[i],"failed / earlier upload removed");
                pending.RemoveAt(i);
            }
    }

    private void ReleaseStation(int id)
    {
        foreach(var t in pending)
            if (t.Data.station!=0 && (id==0 || id==t.Data.station))
            {
                Journal.Transfer(t,FleetState.Interrupted,Now,"station changed");
                Log(t,"interrupted / station changed");
                t.Data.station=0;
            }
    }

    private bool Deliver(Ticket t)
    {
        var b=t.Body;
        var p=t.Data;
        var manager=ctx.ManeuverNodeManager;
        // A restored or retransmitted packet must not repeat a completed delivery.
        if (Journal.Find(p.batch, p.body) is { Pending: false })
        {
            t.Failure = "Order already processed.";
            return false;
        }
        if (p.cancelMaintenance!=null)
            return ctx.Maintenance.Cancel(b,p.cancelMaintenance);
        if (t.Action is Kind.Guidance or Kind.AbortGuidance)
        {
            var target=ctx.BodyService.Bodies.FirstOrDefault(x=>x && x.ScenarioId==p.partner);
            if (!target || !manager || b.isThrusting || ctx.BodyRuntimeCoordinator.IsTrackedBurnInProgress) return false;
            if (p.replacesArrival!=0 && (!manager.RendezvousUses(b) ||
                Math.Abs(manager.RendezvousArrivalTime-p.replacesArrival)>.001)) return false;
            if (t.Action==Kind.AbortGuidance)
            {
                if (!manager.RendezvousUses(target)) return false;
                manager.ClearNode();
                return true;
            }
            if (ctx.CameraTracker.CurrentBody!=b || target.isThrusting || target.Onboard.Count>0 ||
                (p.replacesArrival==0 && (manager.HasNode || manager.HasRendezvousPlan)) ||
                b.EngineThrustNewtons!=p.thrust || b.SpecificImpulseSeconds!=p.isp ||
                b.ThrustScale!=p.scale || b.UnlimitedPropellant!=p.unlimited) return false;
            return manager.ReceiveGuidance(p, b, target, out var reason) || Reject(reason);
        }
        var cmd=new FleetCommand {Action=t.Action,Epoch=Now,Timing=(FleetTiming)p.timing,Pointing=(AttitudeController.PointingMode)p.pointing,
            Amount=p.thrust,Isp=p.isp,Scale=p.scale};
        bool Reject(string reason) { t.Failure=reason; return false; }
        string blocked=cmd.Blocked(ctx,b,receiving:true);
        if (blocked!=null) return Reject(blocked);
        if (t.Action==Kind.Point || t.Action==Kind.Engine)
        {
            var check=cmd.Preview(ctx,b,receiving:true);
            return check.Error==null && cmd.Execute(ctx,check);
        }
        var live=manager.OrdersFor(b).ToArray();
        var expected=(p.prior ?? Array.Empty<ScenarioPlan.Command>()).Where(c=>c.start+c.duration>Now).ToArray();
        if (live.Length!=expected.Length) return Reject("The onboard burn queue changed before delivery.");
        for(int i=0;i<live.Length;i++)
            if (live[i].burnTime!=expected[i].start || live[i].duration!=expected[i].duration ||
                (int)live[i].burnType!=expected[i].type) return Reject("The scheduled burn changed before delivery.");
        if (t.Action==Kind.Cancel) { manager.CancelFor(b); return true; }
        if ((!p.Flexible && live.Length+p.burns.Length>ManeuverNodeManager.MaxManualNodes) ||
            b.EngineThrustNewtons!=p.thrust || b.SpecificImpulseSeconds!=p.isp ||
            b.ThrustScale!=p.scale || b.UnlimitedPropellant!=p.unlimited) return Reject("Propulsion settings or available burn slots changed.");
        if (p.maintainSpacing)
            return ctx.Maintenance.Accept(t) || Reject("The station keeping objective is no longer valid.");
        if (p.Flexible)
        {
            // The stored burns are estimates. Rebuild using actual orbit, fuel and clock on receipt.
            cmd.Direction=(BurnType)p.burns[0].type;
            cmd.Amount=p.amount;
            cmd.ByDuration=p.byDuration;
            cmd.PreferEarlier=p.preferEarlier;
            cmd.Delay=p.delay;
            cmd.Degrees=p.angle;
            if (cmd.IsTransfer)
                cmd.Reference=ctx.BodyService.Bodies.FirstOrDefault(x=>x && x.ScenarioId==p.partner);
            var review=cmd.Preview(ctx,b,receiving:true);
            if (review.Error!=null || review.Node==null) return Reject(review.Error ?? "No valid burn at receipt.");
            cmd.Batch=p.batch;
            StoreFlexible(t,cmd,review);
            return true;
        }
        double end=live.Length>0 ? ManeuverBurnMath.GetBurnEndTime(live.Last()) : Now;
        foreach(var burn in p.burns)
        {
            if (burn.start<end) return Reject("The ignition time has passed or overlaps an earlier burn.");
            end=burn.start+burn.duration;
        }
        if (!b.UnlimitedPropellant)
        {
            // Fuel already spent by the current burn is absent from the live tank.
            double remaining = live.Sum(n => ManeuverBurnMath.GetBurnEndTime(n) - Math.Max(Now, n.burnTime));
            if ((remaining + p.burns.Sum(n => n.duration)) * b.FuelFlowKilogramsPerSecond > b.FuelMassKilograms + 1e-8)
                return Reject("Insufficient fuel for the remaining plan.");
        }
        foreach(var burn in p.burns)
        {
            var node=ScenarioPlan.ManualNode(b,burn);
            node.batch=p.batch;
            node.leg=burn==p.burns[0] ? 0 : 1;
            node.moreInBatch=burn!=p.burns.Last();
            manager.AppendFleetNode(node);
        }
        return true;
    }

    private void StoreFlexible(Ticket t,FleetCommand cmd,FleetCommand.Review review)
    {
        Journal.Find(t.Data.batch,t.Data.body)?.Plan(review);
        cmd.Execute(ctx,review);
        // Only the immediate successor depends directly on this new schedule.
        var later=pending.FirstOrDefault(x=>x!=t && x.Body==t.Body && x.Action==Kind.Burn);
        if (later!=null) later.Data.prior=ctx.ManeuverNodeManager.OrdersFor(t.Body).Select(Command.FromManeuver).ToArray();
    }

    // A read-only replay of the radio queue. Coast ephemerides remain estimates.
    internal sealed class Coordination
    {
        private sealed class Radio
        {
            internal readonly NBody Body;
            internal CoastPath Path;
            internal Packet Head, Tail;
            private double epoch = -1;
            private double3 position;
            private bool valid;

            internal Radio(NBody body, CoastPath path) { Body = body; Path = path; }

            internal bool At(double mu, double time, out double3 p)
            {
                if (epoch != time)
                {
                    epoch = time;
                    valid = Path.At(mu, time, out var point);
                    if (valid)
                    {
                        double a = math.radians(BodyPhysicsStepper.EarthRotationRate * time);
                        double c = Math.Cos(a), s = Math.Sin(a);
                        position = new double3(c * point.x + s * point.z, point.y, -s * point.x + c * point.z);
                    }
                }
                p = position;
                return valid;
            }
        }

        private sealed class Packet
        {
            internal Radio Radio;
            internal Packet Next;
            internal int Station;
            internal double Left, Deadline, Wait;
            internal Ticket Order;
            internal bool Target, Burn, Expired;
        }

        internal readonly Dictionary<NBody,double> Receipts = new();
        private readonly List<Packet> packets = new();
        private readonly List<Packet> transmitting = new();
        private readonly GroundStations.ChannelPool pool;
        private readonly double mu;
        private double elapsed;
        internal int Missing { get; private set; }
        internal double Completion => elapsed;

        private Radio watch;
        internal Ticket Competing { get; private set; }
        internal double ContactStart { get; private set; } = -1;
        internal double ContactEnd { get; private set; } = -1;
        private double lastLinked;

        internal Coordination(GroundUplinks network, NBody[] members, double lifetime = 0,
            NBody inspect = null, Ticket defer = null, double deferSeconds = 0)
        {
            var earth = network.ctx.BodyService.CentralBody;
            var local = Quaternion.Inverse(earth.transform.rotation);
            mu = PhysicsConstants.GDouble * earth.TotalMassKilograms;
            double epoch = network.Now;
            pool = new GroundStations.ChannelPool(network.Stations, epoch, earth.radius);
            var radios = new Dictionary<NBody,Radio>();
            void Add(NBody body, double deadline, Ticket ticket = null)
            {
                if (!radios.TryGetValue(body, out var radio))
                {
                    var path = CoastPath.ForGroundForecast(body, earth, local);
                    radios.Add(body, radio = new Radio(body, path));
                }
                var packet = new Packet {
                    Radio = radio, Deadline = deadline, Station = ticket?.Data.station ?? 0, Order = ticket,
                    Wait = ticket == null ? 0 : ticket == defer ? deferSeconds : ticket.Data.deferUntil - epoch,
                    Left = Seconds - (ticket?.Data.progress ?? 0), Target = ticket == null,
                    Burn = ticket == null || ticket.Action == Kind.Burn
                };
                if (radio.Tail == null) radio.Head = packet;
                else radio.Tail.Next = packet;
                radio.Tail = packet;
                packets.Add(packet);
            }
            foreach (var ticket in network.pending) Add(ticket.Body, ticket.Data.deadline - epoch, ticket);
            foreach (var body in members.Distinct())
            {
                Add(body, lifetime > 0 ? lifetime : Never - epoch);
                Missing++;
            }
            if (inspect) radios.TryGetValue(inspect, out watch);
            // Stable ties match submission order. Only each radio's head is eligible.
            packets = packets.OrderBy(p => p.Deadline).ToList();
        }

        private void Allocate(Packet p, bool retain)
        {
            var radio = p.Radio;
            if (!radio.At(mu, elapsed, out var point)) { p.Station = 0; return; }
            p.Station = pool.Claim(point, retain ? p.Station : 0);
            if (p.Station != 0) transmitting.Add(p);
        }

        internal bool Step()
        {
            if (pool.Count == 0 || Missing == 0 || elapsed >= 86400) return false;
            double dt = pool.Begin(elapsed, Math.Min(1, 86400 - elapsed));
            transmitting.Clear();
            foreach (var p in packets)
            {
                if (p.Deadline <= elapsed + 1e-7 && !p.Expired)
                {
                    p.Expired = true;
                    if (p.Burn)
                        for (var later = p.Next; later != null; later = later.Next)
                            if (later.Burn) later.Expired = true;
                }
                if (!p.Expired) dt = Math.Min(dt, p.Deadline - elapsed);
            }
            foreach (var p in packets)
            {
                var radio = p.Radio;
                while (radio.Head?.Expired == true) radio.Head = radio.Head.Next;
                if (radio.Head == p && p.Station != 0) Allocate(p, true);
            }
            bool targetsLeft = false;
            foreach (var p in packets)
            {
                if (p.Expired) continue;
                targetsLeft |= p.Target;
                if (p.Wait > elapsed) { dt = Math.Min(dt, p.Wait - elapsed); continue; }
                if (pool.Available > 0 && p.Radio.Head == p && p.Station == 0) Allocate(p, false);
            }
            if (!targetsLeft) return false;
            if (watch != null && watch.At(mu, elapsed, out var current))
            {
                if (pool.Linked(current, elapsed))
                {
                    if (ContactStart < 0) ContactStart = elapsed;
                    lastLinked = elapsed;
                    if (watch.Head?.Station == 0 && Competing == null)
                        foreach (var busy in transmitting)
                            if (busy.Order != null && busy.Radio != watch && busy.Order.Data.progress == 0 &&
                                busy.Order.Data.station == 0 && busy.Order.Action == Kind.Burn &&
                                pool.Visible(current, busy.Station)) { Competing = busy.Order; break; }
                }
                else if (ContactStart >= 0 && ContactEnd < 0) ContactEnd = lastLinked;
            }
            foreach (var p in transmitting) dt = Math.Min(dt, p.Left);
            elapsed += dt;
            foreach (var p in transmitting)
            {
                if (!p.Radio.At(mu, elapsed, out var end) || !pool.Visible(end, p.Station))
                {
                    p.Station = 0;
                    continue;
                }
                p.Left -= dt;
                if (p.Left > 1e-7 || p.Deadline <= elapsed + 1e-7) continue;
                p.Radio.Head = p.Next;
                if (p.Target) { Receipts[p.Radio.Body] = elapsed; Missing--; }
            }
            packets.RemoveAll(p => p.Expired || (p.Left <= 1e-7 && p.Radio.Head != p));
            return Missing > 0 && elapsed < 86400;
        }
    }

    internal float Begin(float limit)
    {
        using var sample = ChannelsMarker.Auto();
        Expire();
        if (pending.Count==0) return limit;
        var earth=ctx.BodyService.CentralBody;
        pool ??= new GroundStations.ChannelPool(Stations,0,earth.radius);
        var local=Quaternion.Inverse(earth.transform.rotation);
        double3 Position(NBody body) => (local*(body.state.position-earth.state.position).ToVector3()).ToDouble3();
        double now=Now;
        bool hasStations = Stations.Count != 0;
        bool needsSort = false;
        double dt=hasStations ? pool.Begin(now,Math.Min(limit,1d)) : limit;
        foreach(var t in pending)
        {
            var p=t.Data;
            dt=Math.Min(dt,p.deadline-now);
            if (!seen.Add(t.Body)) { p.station=0; continue; }
            if (p.deferUntil > now) { dt = Math.Min(dt, p.deferUntil - now); continue; }
            p.deferUntil = 0;
            if (PauseForBurn(t)) continue;
            if (p.station!=0 && pool.Claim(Position(t.Body),p.station)==0)
            {
                p.station=0;
                Journal.Transfer(t,FleetState.Interrupted,Now,"waiting for contact");
                Log(t,"interrupted / waiting for contact");
            }
            if (hasStations && p.station==0)
            {
                int order = candidates.Count;
                if (order > 0 && candidates[order - 1].ticket.Data.deadline > p.deadline) needsSort = true;
                candidates.Add((t, order));
            }
        }
        seen.Clear();
        // Most batches already share a deadline. Keep submission order for ties.
        if (needsSort) using (SortMarker.Auto()) candidates.Sort(static (a, b) =>
        {
            int priority = a.ticket.Data.deadline.CompareTo(b.ticket.Data.deadline);
            return priority != 0 ? priority : a.order.CompareTo(b.order);
        });
        foreach(var (t, _) in candidates)
        {
            if (pool.Available==0) break;
            int id=pool.Claim(Position(t.Body));
            if (id==0) continue;
            t.Data.lastStation=t.Data.station=id;
            Journal.Transfer(t,FleetState.Uploading,Now);
            Log(t,$"transmitting via GS{id:00}");
        }
        candidates.Clear();
        foreach(var t in pending)
            if (t.Data.station!=0) dt=Math.Min(dt,Seconds-t.Data.progress);
        return Math.Min(limit,(float)Math.Max(.000001,dt));
    }

    // A flexible upload is replanned against a coasting state. Ignition can occur
    // between Begin and Finish, even on the last slice before acknowledgement.
    private bool PauseForBurn(Ticket ticket)
    {
        var packet=ticket.Data;
        if (!packet.Flexible || !ticket.Body.isThrusting) return false;
        if (packet.station!=0)
        {
            Journal.Transfer(ticket,FleetState.Interrupted,Now,"waiting for burn cutoff");
            Log(ticket,"interrupted / waiting for burn cutoff");
            packet.station=0;
        }
        return true;
    }

    // Report what the network can verify. Visibility at expiry says nothing about earlier passes.
    private string DeadlineMiss(Ticket t)
    {
        var p=t.Data;
        if (p.progress>0)
        {
            int station=p.station!=0 ? p.station : p.lastStation;
            string site=station>0 ? $" Last station GS{station:00}." : "";
            return $"{p.progress:F1} of {Seconds:0} s sent.{site}";
        }
        if (!ctx.GroundControl) return "Uploads were on hold in Sandbox.";
        if (First(t.Body)!=t) return "An earlier order was still queued.";
        if (p.Flexible && t.Body.isThrusting) return "Waiting for the burn to end.";
        if (Stations.Count==0) return "No ground stations were configured.";
        if (Channels==0) return "All stations were offline at expiry.";
        int visible=Contact(t.Body).Site;
        if (visible==0) return "No station in range at expiry.";
        int used=pending.Count(other=>other.Data.station==visible);
        return used>=Rule(Stations.IndexOf(visible)).Capacity ?
            $"GS{visible:00} had no free channel at expiry." : $"GS{visible:00} in range at expiry. No data sent.";
    }

    internal void Expire()
    {
        double now=Now;
        for(int i=0;i<pending.Count;)
        {
            var t=pending[i];
            if (!t.Body || ctx.BodyRuntimeCoordinator.IsPendingRemoval(t.Body)) Fail(t,"failed / spacecraft lost");
            else if (now>=t.Data.deadline-1e-7) Fail(t,DeadlineMiss(t),FleetState.Expired);
            else if (!ExpireCancellation(t)) i++;
        }
    }

    // Begin reserved an online channel and split at the next outage. The mask
    // must still cover the spacecraft at the far end of the elapsed interval.
    // An outage starting at that instant only affects the next interval.
    private bool VisibleAtSliceEnd(Ticket ticket, out bool online)
    {
        online=false;
        int index=Stations.IndexOf(ticket.Data.station);
        var earth=ctx.BodyService.CentralBody;
        if (index<0 || !earth) return false;
        var rule=Rule(index);
        online=rule.Online();
        var up=Stations.Direction(index).ToDouble3();
        return rule.Mask.Linked(EarthFixedPosition(ticket.Body,earth),up,Wgs84.Surface(up,earth.radius));
    }

    // Manual control needs the updated contact after Earth rotation and delivery,
    // before applying the same input for the rest of this physics tick.
    internal event Action BeforeNextSlice;
    internal void Finish(float seconds, bool moreSlices)
    {
        using var sample = DeliveryMarker.Auto();
        Expire();
        for(int i=0;i<pending.Count;)
        {
            var t=pending[i];
            var p=t.Data;
            if (p.station==0 || PauseForBurn(t)) { i++; continue; }
            bool visible=VisibleAtSliceEnd(t,out bool online);
            if (visible) p.progress+=seconds;
            if (visible && p.progress>=Seconds-1e-7)
            {
                if (!Deliver(t)) { Fail(t,"failed / "+(t.Failure ?? "spacecraft or plan changed")); continue; }
                pending.RemoveAt(i);
                Acknowledge(t);
                continue;
            }
            if (!visible || !online)
            {
                p.station=0;
                Journal.Transfer(t,FleetState.Interrupted,Now,"signal lost");
                Log(t,"interrupted / signal lost");
            }
            i++;
        }
        if (moreSlices) BeforeNextSlice?.Invoke();
    }

    private void Acknowledge(Ticket t)
    {
        var p=t.Data;
        Report(t,FleetState.Onboard);
        if (p.batch!=null && p.batch==LastBatch) Delivered++;
        Log(t,$"acknowledged GS{p.station:00} / "+(p.maintainSpacing ? "objective onboard" :
            t.Action is Kind.Burn or Kind.Guidance ? "stored onboard" : "completed"));
    }
}
