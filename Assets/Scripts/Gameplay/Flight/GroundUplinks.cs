using System;
using System.Collections.Generic;
using System.Linq;
using Unity.Mathematics;
using UnityEngine;
using Upload=ScenarioData.Upload;
using Kind=FleetCommand.Kind;

// Ground packets are separate from executable nodes. Only a completed acknowledgement
// can transfer a packet to the flight computer. All times use the physics clock.
internal sealed class GroundUplinks
{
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
    internal readonly List<Vector3> Stations=new();
    internal readonly List<int> StationIds=new();
    internal CoverageMask Mask=new(180,0);

    internal sealed class Ticket
    {
        internal NBody Body;
        internal Upload Data;
        internal string Failure;
        internal Kind Action => (Kind)Data.kind;
        internal string Name => Action switch {
            Kind.Burn=>Data.maintainSpacing ? "Station keeping" : Data.burns.Length==2 ? "Transfer" : ((BurnType)Data.burns[0].type).ToDisplayName(),
            Kind.Point=>"Attitude", Kind.Engine=>"Engine", Kind.Guidance=>"Rendezvous",
            Kind.Cancel when Data.cancelMaintenance!=null=>"Cancel correction", _=>"Cancel plan"
        };
        internal string State => Data.station==0 ? Data.progress>0 ? "Interrupted" : "Queued" :
            Data.progress>=Seconds-1 ? "Awaiting ACK" : "Uploading";
    }

    private readonly SimContext ctx;
    private readonly List<Ticket> pending=new();
    private readonly List<Ticket> candidates=new();
    private readonly HashSet<NBody> seen=new();
    internal readonly Dictionary<int,ScenarioData.Site> Settings=new();
    internal int Budget;
    private readonly Dictionary<int,int> reserved=new();
    internal StationRule Rule(int index) => new(Settings.TryGetValue(StationIds[index],out var s) ? s : null,Mask,Now);
    internal int Channels => Enumerable.Range(0,StationIds.Count).Sum(i=>Rule(i).Online() ? Rule(i).Capacity : 0);
    private bool Reserve(int id)
    {
        int index=StationIds.IndexOf(id);
        if (index<0) return false;
        reserved.TryGetValue(id,out int n);
        if (n>=Rule(index).Capacity) return false;
        reserved[id]=n+1;
        return true;
    }
    private double Now => ctx.BodyRuntimeCoordinator.SimulationTimeSeconds;
    internal GroundUplinks(SimContext context) => ctx=context;
    internal bool Active => ctx.GroundControl && pending.Count>0;
    internal IReadOnlyList<Ticket> Pending => pending;
    internal Ticket First(NBody b)
    {
        foreach(var t in pending) if (t.Body==b) return t;
        return null;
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

    internal GroundTrackMap.Link Contact(NBody b,int required=0,bool free=false)
    {
        var earth=ctx.BodyService.CentralBody;
        if (!b || !earth || Stations.Count==0) return default;
        var p=(Quaternion.Inverse(earth.transform.rotation)*(b.state.position-earth.state.position).ToVector3()).ToDouble3();
        GroundTrackMap.Link best=default;
        for(int i=0;i<Stations.Count;i++)
        {
            int id=StationIds[i];
            var rule=Rule(i);
            if ((required!=0 && required!=id) || !rule.Online() ||
                (free && reserved.TryGetValue(id,out int used) && used>=rule.Capacity)) continue;
            var up=Stations[i].ToDouble3();
            var site=Wgs84.Surface(up,earth.radius);
            if (!rule.Mask.Linked(p,up,site)) continue;
            var line=p-site;
            double range=math.length(line);
            double angle=math.degrees(math.asin(math.clamp(math.dot(line,up)/range,-1,1)));
            if (best.Site==0 || angle>best.Elevation)
                best=new GroundTrackMap.Link(id,angle,range*SimulationUnits.KilometersPerUnit);
        }
        return best;
    }

    internal static bool Valid(Upload p,HashSet<string> ids,double now)
    {
        if (p==null || !Guid.TryParseExact(p.id,"N",out _) || !ids.Contains(p.body) ||
            !Enum.IsDefined(typeof(Kind),p.kind) || !(p.created>=0 && p.created<=now &&
            p.deadline>p.created && double.IsFinite(p.deadline) && p.progress>=0 && p.progress<Seconds)) return false;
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

    internal void Restore(Upload[] data,Dictionary<string,NBody> bodies)
    {
        pending.Clear();
        if (data==null) return;
        foreach(var packet in data)
            if (bodies.TryGetValue(packet.body,out var b))
                pending.Add(new Ticket {Body=b,Data=packet.Snapshot()});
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

    private static ScenarioPlan.Command Encode(ManeuverNode n) => new() {
        start=n.burnTime,duration=n.duration,type=(int)n.burnType,marker=ScenarioSnapshot.Vec(n.pinnedWorldPosition),
        vector=n.usesVectorDirection ? ScenarioSnapshot.Vec(n.vectorDirectionWorld) : null,
        deltaVMps=n.predictedPropulsiveDeltaVMetersPerSecond
    };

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
        if (!ctx.GroundControl || Conflict(b,command.Action)!=null) return false;
        if (command.Action==Kind.Burn && !command.Flexible && pending.Any(t=>t.Body==b && t.Data.Flexible)) return false;
        var prior=ctx.ManeuverNodeManager.OrdersFor(b).Concat(WaitingBurns(b)).ToArray();
        var packet=new Upload {
            id=Guid.NewGuid().ToString("N"),body=b.ScenarioId,kind=(int)command.Action,batch=command.Batch,
            created=Now,deadline=Now+86400,pointing=(int)command.Pointing,
            thrust=b.EngineThrustNewtons,isp=b.SpecificImpulseSeconds,scale=b.ThrustScale,unlimited=b.UnlimitedPropellant
        };
        if (command.Action==Kind.Burn || command.Action==Kind.Cancel)
        {
            if (prior.Length>0) packet.prior=prior.Select(Encode).ToArray();
            if (command.Action==Kind.Burn)
            {
                var node=review.Node;
                if (node==null || node.usesVectorDirection && !command.IsTransfer || prior.Length+(review.Second==null ? 1 : 2)>4 ||
                    prior.Length>0 && ManeuverBurnMath.GetBurnEndTime(prior.Last())>node.burnTime) return false;
                packet.burns=review.Second==null ? new[]{Encode(node)} : new[]{Encode(node),Encode(review.Second)};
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

    internal void RemoveBody(NBody b)
    {
        if (!b) return;
        if (Journal.Records.Count>0) Journal.Lost(b.ScenarioId,Now);
        ctx.Maintenance.RemoveBody(b);
        pending.RemoveAll(t=>t.Body==b);
        for(int i=pending.Count-1;i>=0;i--)
            if (pending[i].Data.partner==b.ScenarioId) Fail(pending[i],"failed / target lost");
    }

    private void Fail(Ticket t,string reason,FleetState state=FleetState.Failed)
    {
        int index=pending.IndexOf(t);
        if (index<0) return;
        pending.RemoveAt(index);
        Journal.Transfer(t,state,Now,reason);
        Log(t,reason);
        if (t.Action!=Kind.Burn) return;
        for(int i=pending.Count-1;i>=index;i--)
            if (pending[i].Body==t.Body && pending[i].Action==Kind.Burn)
            {
                Journal.Transfer(pending[i],FleetState.Failed,Now,"An earlier upload was removed. Review the remaining plan.");
                Log(pending[i],"failed / earlier upload removed");
                pending.RemoveAt(i);
            }
    }

    internal void ReleaseStation(int id)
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
        if (p.cancelMaintenance!=null)
            return ctx.Maintenance.Cancel(b,p.cancelMaintenance);
        if (t.Action is Kind.Guidance or Kind.AbortGuidance)
        {
            var target=ctx.BodyService.Bodies.FirstOrDefault(x=>x && x.ScenarioId==p.partner);
            if (!target || !manager || b.isThrusting || ctx.BodyRuntimeCoordinator.IsNodeBurnInProgress) return false;
            if (p.replacesArrival!=0 && (!manager.HasRendezvousPlan || !manager.PlanUses(b) ||
                Math.Abs(manager.RendezvousArrivalTime-p.replacesArrival)>.001)) return false;
            if (t.Action==Kind.AbortGuidance)
            {
                if (!manager.PlanUses(target)) return false;
                manager.ClearNode();
                return true;
            }
            if (ctx.CameraTracker.CurrentBody!=b || target.isThrusting || target.Onboard.Count>0 ||
                (p.replacesArrival==0 && (manager.HasNode || manager.HasRendezvousPlan)) ||
                b.EngineThrustNewtons!=p.thrust || b.SpecificImpulseSeconds!=p.isp ||
                b.ThrustScale!=p.scale || b.UnlimitedPropellant!=p.unlimited) return false;
            return manager.ReceiveGuidance(p,b,target);
        }
        var cmd=new FleetCommand {Action=t.Action,Epoch=Now,Pointing=(AttitudeController.PointingMode)p.pointing,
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
        if ((!p.Flexible && live.Length+p.burns.Length>4) || b.EngineThrustNewtons!=p.thrust || b.SpecificImpulseSeconds!=p.isp ||
            b.ThrustScale!=p.scale || b.UnlimitedPropellant!=p.unlimited) return Reject("Propulsion settings or available burn slots changed.");
        if (p.maintainSpacing)
            return ctx.Maintenance.Accept(t) || Reject("The station keeping objective is no longer valid.");
        if (p.Flexible)
        {
            // The stored burns are estimates. Rebuild using actual orbit, fuel and clock on receipt.
            cmd.Timing=(FleetTiming)p.timing;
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
        if (!b.UnlimitedPropellant && (live.Sum(n=>n.duration)+p.burns.Sum(n=>n.duration))*
            b.FuelFlowKilogramsPerSecond>b.FuelMassKilograms+1e-8) return Reject("Insufficient fuel for the remaining plan.");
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
        if (later!=null) later.Data.prior=ctx.ManeuverNodeManager.OrdersFor(t.Body).Select(Encode).ToArray();
    }

    // Per-site capacity and one radio per craft. Keep live reservations, then
    // allocate free channels by earliest deadline, preserving submission order on ties.
    // Simulate whole six-second slots, without reserving a live channel. Advance
    // incrementally during the planning hold so long ground tracks do not block input.
    internal sealed class Coordination
    {
        private readonly GroundUplinks network;
        private readonly CoastPath[] paths;
        private readonly NBody[] bodies;
        internal readonly Dictionary<NBody,double> Receipts=new();
        private readonly int[] remaining;
        private readonly int[] occupied;
        private readonly StationRule[] rules;
        private readonly double3[] normals, surfaces;
        private readonly double mu;
        private double elapsed;
        internal int Missing { get; private set; }
        internal double Completion => elapsed;

        internal Coordination(GroundUplinks network,NBody[] members)
        {
            this.network=network;
            var earth=network.ctx.BodyService.CentralBody;
            var local=Quaternion.Inverse(earth.transform.rotation);
            mu=PhysicsConstants.GDouble*earth.TotalMassKilograms;
            normals=network.Stations.Select(n=>n.ToDouble3()).ToArray();
            surfaces=normals.Select(n=>Wgs84.Surface(n,earth.radius)).ToArray();
            occupied=new int[normals.Length];
            rules=Enumerable.Range(0,normals.Length).Select(network.Rule).ToArray();
            var work=network.pending.OrderBy(t=>t.Data.deadline).Select(t=>t.Body).Concat(members).ToArray();
            bodies=work.Distinct().ToArray();
            var targets=new HashSet<NBody>(members);
            Missing=targets.Count;
            paths=new CoastPath[bodies.Length];
            remaining=new int[bodies.Length];
            for(int i=0;i<bodies.Length;i++)
            {
                var b=bodies[i];
                paths[i]=new CoastPath((local*(b.state.position-earth.state.position).ToVector3()).ToDouble3(),
                    (local*(b.state.velocity-earth.state.velocity).ToVector3()).ToDouble3(),b);
                int count=work.Count(x=>x==b);
                remaining[i]=targets.Contains(b) ? count : -count;
            }
        }

        private static double3 Rotate(double3 p,double seconds)
        {
            double a=math.radians(BodyPhysicsStepper.EarthRotationRate*seconds);
            double c=Math.Cos(a),s=Math.Sin(a);
            return new double3(c*p.x+s*p.z,p.y,-s*p.x+c*p.z);
        }

        internal bool Step()
        {
            if (occupied.Length==0 || Missing==0 || elapsed>=86400) return false;
            Array.Clear(occupied,0,occupied.Length);
            int free=0;
            for(int j=0;j<rules.Length;j++) free+=rules[j].Capacity;
            for(int i=0;i<paths.Length && free>0;i++)
            {
                if (remaining[i]==0 || !paths[i].At(mu,elapsed,out var a) ||
                    !paths[i].At(mu,elapsed+Seconds,out var b)) continue;
                a=Rotate(a,elapsed);
                b=Rotate(b,elapsed+Seconds);
                int best=-1;
                double elevation=-2;
                for(int j=0;j<occupied.Length;j++)
                {
                    if (occupied[j]>=rules[j].Capacity || !rules[j].Available(elapsed,Seconds) || !rules[j].Mask.Linked(a,normals[j],surfaces[j]) ||
                        !rules[j].Linked(b,normals[j],surfaces[j],elapsed+Seconds)) continue;
                    double score=math.dot(math.normalize(a-surfaces[j]),normals[j]);
                    if (score>elevation) { elevation=score; best=j; }
                }
                if (best<0) continue;
                occupied[best]++;
                free--;
                if (remaining[i]<0) remaining[i]++;
                else if (--remaining[i]==0)
                {
                    Receipts[bodies[i]]=elapsed+Seconds;
                    Missing--;
                }
            }
            elapsed+=Seconds;
            return Missing>0 && elapsed<86400;
        }
    }

    internal float Begin(float limit)
    {
        Expire();
        if (pending.Count==0) return limit;
        seen.Clear();
        reserved.Clear();
        candidates.Clear();
        double now=Now;
        double dt=Stations.Count==0 ? limit : Math.Min(limit,1d);
        foreach(var cfg in Settings.Values)
        {
            if (cfg.offlineFrom>now) dt=Math.Min(dt,cfg.offlineFrom-now);
            if (cfg.offlineUntil>now) dt=Math.Min(dt,cfg.offlineUntil-now);
        }
        foreach(var t in pending)
        {
            var p=t.Data;
            dt=Math.Min(dt,p.deadline-now);
            if (!seen.Add(t.Body)) { p.station=0; continue; }
            if (PauseForBurn(t)) continue;
            if (p.station!=0 && (Contact(t.Body,p.station).Site==0 || !Reserve(p.station)))
            {
                p.station=0;
                Journal.Transfer(t,FleetState.Interrupted,Now,"waiting for contact");
                Log(t,"interrupted / waiting for contact");
            }
            if (p.station==0)
            {
                int j=candidates.Count;
                while(j>0 && candidates[j-1].Data.deadline>p.deadline) j--;
                candidates.Insert(j,t);
            }
        }
        foreach(var t in candidates)
        {
            if (Stations.Count==0) break;
            int id=Contact(t.Body,free:true).Site;
            if (id==0) continue;
            if (!Reserve(id)) continue;
            t.Data.station=id;
            Journal.Transfer(t,FleetState.Uploading,Now);
            Log(t,$"transmitting via GS{id:00}");
        }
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

    private void Expire()
    {
        double now=Now;
        for(int i=0;i<pending.Count;)
        {
            var t=pending[i];
            if (!t.Body || ctx.BodyRuntimeCoordinator.IsImpactHeld(t.Body)) Fail(t,"failed / spacecraft lost");
            else if (now>=t.Data.deadline-1e-7) Fail(t,"expired / deadline missed",FleetState.Expired);
            else i++;
        }
    }

    internal void Finish(float seconds)
    {
        Expire();
        for(int i=0;i<pending.Count;)
        {
            var t=pending[i];
            var p=t.Data;
            if (p.station==0 || PauseForBurn(t)) { i++; continue; }
            // Require visibility at both ends of the slice. Never credit a lost link.
            if (Contact(t.Body,p.station).Site==0)
            {
                p.station=0;
                Journal.Transfer(t,FleetState.Interrupted,Now,"signal lost");
                Log(t,"interrupted / signal lost");
                i++;
                continue;
            }
            p.progress+=seconds;
            if (p.progress<Seconds-1e-7) { i++; continue; }
            if (!Deliver(t)) { Fail(t,"failed / "+(t.Failure ?? "spacecraft or plan changed")); continue; }
            pending.RemoveAt(i);
            Acknowledge(t);
        }
    }

    private void Acknowledge(Ticket t)
    {
        var p=t.Data;
        Journal.Transfer(t,FleetState.Onboard,Now);
        if (p.batch!=null && p.batch==LastBatch) Delivered++;
        Log(t,$"acknowledged GS{p.station:00} / "+(p.maintainSpacing ? "objective onboard" :
            t.Action is Kind.Burn or Kind.Guidance ? "stored onboard" : "completed"));
    }
}
