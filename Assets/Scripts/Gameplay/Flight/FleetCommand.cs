using System;
using System.Linq;
using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;

// Match the flight panel in the picker, preview, uplink queue and history.
// Keep enum names and numeric IDs stable for saved scenarios.
internal static class FleetCommandLabels
{
    internal static string ToDisplayName(this FleetTiming mode, bool groundControl) => mode switch
    {
        FleetTiming.Position=>"Orbital position",
        FleetTiming.Ascending=>"Ascending node",
        FleetTiming.Descending=>"Descending node",
        FleetTiming.Apogee=>"Next apogee",
        FleetTiming.Perigee=>"Next perigee",
        FleetTiming.Formation=>"Restore slots",
        FleetTiming.Reference=>"Same path",
        FleetTiming.ReferenceAltitude=>"Heights only",
        FleetTiming.Receipt=>"Upon receipt",
        FleetTiming.AfterReceipt=>"Delay after receipt",
        FleetTiming.Coordinated=>"Simultaneous",
        _=>groundControl ? "Fixed time" : "Simultaneous"
    };

    internal static string ToDisplayName(this AttitudeController.PointingMode mode) => mode switch
    {
        AttitudeController.PointingMode.Velocity => "Prograde",
        AttitudeController.PointingMode.AntiNormal => "Anti-Normal",
        AttitudeController.PointingMode.HoldCurrent => "Lock attitude",
        _ => mode.ToString()
    };
}

// A review is a proposal, never a live flight node. The UI holds simulation time until
// dismissal and revalidates locks, membership, contact and queue identity on submission.
internal sealed class FleetCommand
{
    internal enum Kind { Burn, Point, Engine, Cancel, Guidance, AbortGuidance }
    internal Kind Action;
    internal BurnType Direction;
    internal AttitudeController.PointingMode Pointing;
    internal double Epoch, Delay, Amount, Isp, Scale;
    internal bool ByDuration, PreferEarlier, MaintainSpacing, WholePlane;
    internal FleetTiming Timing;
    internal double Degrees, Lifetime, CoordinatedDelay;
    internal string Batch;
    internal Dictionary<NBody,double> EstimatedReceipts;
    internal List<FormationTransfer.Arc> PreparedArcs;
    internal Action<Action> DispatchFormation;
    internal bool Flexible => Timing!=FleetTiming.Simultaneous && Timing!=FleetTiming.Coordinated;
    internal bool FreeTime => Timing==FleetTiming.Simultaneous || Timing==FleetTiming.AfterReceipt;
    internal bool UsesTimedIgnition => Timing is FleetTiming.Simultaneous or FleetTiming.Coordinated
        or FleetTiming.Receipt or FleetTiming.AfterReceipt;
    internal NBody Reference;
    internal bool IsTransfer => Timing==FleetTiming.Reference || Timing==FleetTiming.ReferenceAltitude || Timing==FleetTiming.Formation;

    // The preview uses its frozen epoch and schedule. The queue uses the live
    // head so a cancellation cannot arrive after ignition.
    internal double UploadDeadline(double created, ManeuverNode proposed, ManeuverNode head) => Action switch
    {
        Kind.Cancel => head.burnTime,
        Kind.Burn when Flexible => Lifetime > 0 ? created + Lifetime : GroundUplinks.Never,
        Kind.Burn => proposed.burnTime,
        _ => created + 86400
    };

    internal sealed class Review
    {
        internal NBody Body;
        internal ManeuverNode Node, Second, Head;
        internal int Count, Waiting;
        internal string Description, Error, Orbit;
        internal bool Crossing, Estimated, AwaitPass;
        internal double Fuel, Cost, SlotError;
        internal bool InSlot;
        // The coast before this ignition may start on a different orbit after queued burns.
        internal double EarliestDelay, CoastPeriod;
        internal double MinDeltaV, MaxDeltaV, MaxDuration;
        internal bool PreviewOnly, BelowMinimum, IsLeader;
        internal Review Copy() => (Review)MemberwiseClone();
        internal bool CanInspect => Node!=null && (Error==null || PreviewOnly);
    }

    internal string Blocked(SimContext ctx,NBody b,bool receiving=false)
    {
        // Single-ship planning uses the same radio for delivery and cancellation as fleet orders.
        bool manualCancel = Action == Kind.Cancel && ctx.GroundControl && ctx.CameraController?.CurrentBody == b;
        if (!b || !b.isActiveAndEnabled || b.isCentralBody || b.isReferenceOrbit || ctx.IsMissionReview ||
            (!receiving && !manualCancel && !ctx.CanCommandFleet) ||
            ctx.BodyRuntimeCoordinator.IsPendingRemoval(b)) return "Unavailable";
        var manager=ctx.ManeuverNodeManager;
        if (!receiving && ctx.Maintenance.Busy(b)) return "Station keeping onboard. Cancel it in Activity first.";
        // A fixed packet can append to a known schedule without changing the firing engine.
        bool appendDuringBurn = receiving && Action == Kind.Burn && !Flexible && b.IsExecutingScheduledBurn;
        if (!manager || (b.isThrusting && !appendDuringBurn))
            return "Flight controls busy";
        if (manager.RendezvousUses(b)) return "Rendezvous active";
        if (manager.EditingNode?.targetBody==b && !manager.EditingNode.isFinalized) return "Unconfirmed draft";
        if (!receiving && ctx.GroundControl && ctx.Uplinks.Conflict(b,Action) is string conflict) return conflict;
        if (Action==Kind.Cancel) return b.NextCommand==null ? "No scheduled burns" : null;
        if (Action==Kind.Point)
        {
            if (!b.GetComponent<AttitudeController>()) return "No attitude controller";
            if (ScheduledBurn.ControlsAttitude(b.NextCommand, Epoch)) return "Preparing for burn";
        }
        if (Action==Kind.Engine && !ctx.CanEditEngines) return "Engine settings are fixed for this mission";
        if (Action==Kind.Engine && (!b.CanEditFlightConfiguration || manager.PlanUses(b))) return "Schedule locked";
        if (Action==Kind.Burn)
        {
            if (b.Onboard.Count >= SpacecraftPlan.Capacity)
                return "Queue full or locked";
            if (!receiving && ctx.GroundControl && !Flexible && ctx.Uplinks.Pending.Any(t=>t.Body==b && t.Data.Flexible))
                return "Wait for flexible orders before fixing ignition";
            if (!b.HasUsableThrust) return "No usable thrust";
        }
        return null;
    }

    internal Review Preview(SimContext ctx,NBody b,bool allowMinimumPreview=false,bool receiving=false)
    {
        if (IsTransfer && b && b==Reference)
            return new Review {Body=b,IsLeader=true,Error="Reference spacecraft   /   No maneuver"};
        var r=new Review {Body=b,Error=Blocked(ctx,b,receiving)};
        if (r.Error!=null) return r;
        r.Head=b.NextCommand;
        r.Count=b.Onboard.Count;
        if (ctx.GroundControl && !receiving)
        {
            r.Waiting=ctx.Uplinks.WaitingBurns(b).Count();
            if (Action==Kind.Cancel && r.Head.burnTime<=Epoch+GroundUplinks.Seconds)
            { r.Error="Too late to upload cancellation"; return r; }
        }
        switch (Action)
        {
            case Kind.Cancel:
                r.Description=$"Remove {r.Count} scheduled burn(s)";
                break;
            case Kind.Point:
                r.Description=$"{b.GetComponent<AttitudeController>().mode.ToDisplayName()}  to  {Pointing.ToDisplayName()}";
                break;
            case Kind.Engine:
                if (!(Amount>=0 && Amount<=NBody.MaxThrustNewtons && Isp>=SimulationLimits.MinIspSeconds &&
                    Isp<=SimulationLimits.MaxIspSeconds && Scale>=0 && Scale<=SimulationLimits.MaxThrustScale &&
                    Amount*Scale<=NBody.MaxThrustNewtons && (float)Amount*(float)Scale<=NBody.MaxThrustNewtons))
                    r.Error="Invalid thrust, Isp or throttle";
                else r.Description=$"{b.EffectiveThrustNewtons:G6} N  to  {Amount*Scale:G6} N     /     Isp {Isp:G6} s";
                break;
            default:
                PreviewBurn(ctx,b,r,allowMinimumPreview,receiving);
                break;
        }
        if (ctx.GroundControl && !receiving && !Flexible && r.Error==null && r.Node!=null && r.Node.burnTime<=Epoch+GroundUplinks.Seconds)
        {
            r.PreviewOnly=true;
            r.Error="Allow more than 6 s for upload. Increase the start delay.";
        }
        return r;
    }

    private void PreviewBurn(SimContext ctx,NBody b,Review r,bool allowMinimumPreview,bool receiving)
    {
        bool relative=ctx.GroundControl && Flexible;
        double delay=Timing==FleetTiming.Coordinated ? CoordinatedDelay : Timing==FleetTiming.Receipt ? 0 : Delay;
        double estimated=0;
        bool forecast=ctx.GroundControl && !receiving && EstimatedReceipts!=null && EstimatedReceipts.TryGetValue(b,out estimated);
        double readyAt = Epoch + (ctx.GroundControl && !receiving ? forecast ? estimated : GroundUplinks.Seconds : 0);
        double start=Epoch+delay+(relative && !receiving ? forecast ? estimated : GroundUplinks.Seconds : 0);
        double earliestStart=start;
        if (!(delay>=0 && (relative || delay>0) && delay<=172800 && start>=Epoch && (IsTransfer || Amount>0 && double.IsFinite(Amount))))
        { r.Error="Enter a positive amount and delay up to 48 h"; return; }
        var central=ctx.BodyService.CentralBody;
        var predictor=new ManeuverBurnPredictor();
        var inputs=new ManeuverBurnPredictor.Inputs(b);
        double centralMass=central.TotalMassKilograms, centralRadius=central.radius;
        var center=central.state.position;
        double time=Epoch, mass=b.TotalMassKilograms, fuel=b.FuelMassKilograms;
        ManeuverNode previous=null;
        // Recompute from the held state, including earlier commands. Never mutate a live preview.
        bool Predict(ManeuverNode n, bool proposed = false)
        {
            if (previous!=null) ManeuverNodeManager.SeedAfter(n,previous);
            if (n.duration>3600) { r.Error="Fleet preview limited to one hour per burn"; return false; }
            if (!inputs.Unlimited && n.duration*inputs.Flow>fuel+1e-8)
            { r.Error="Insufficient remaining fuel"; return false; }
            double turnStart = proposed ? Math.Max(time, readyAt) : time;
            var result=predictor.Predict(n,inputs,centralMass,center,time,n.burnTime,n.duration,true,true,n.burnTime-turnStart);
            if (!math.all(math.isfinite(result.Position)) || !math.all(math.isfinite(result.Velocity)) ||
                !double.IsFinite(result.PropulsiveDeltaVWorld) || result.PropulsiveDeltaVWorld<=0)
            { r.Error="Prediction unavailable"; return false; }
            n.position=n.pinnedWorldPosition=result.StartPosition.ToVector3();
            n.hasPredictedPostBurnState=true;
            n.predictedBurnEndTime=time=ManeuverBurnMath.GetBurnEndTime(n);
            n.predictedPostBurnMassKg=mass=result.MassKg;
            n.predictedPostBurnFuelKg=fuel=result.FuelKg;
            n.predictedPostBurnPosition=result.Position;
            n.predictedPostBurnVelocity=result.Velocity;
            n.predictedPostBurnForward=result.Forward;
            n.ignitionErrorDegrees=result.IgnitionErrorDegrees;
            n.predictedPropulsiveDeltaVMetersPerSecond=result.PropulsiveDeltaVWorld*SimulationUnits.MetersPerUnit;
            previous=n;
            return true;
        }
        IEnumerable<ManeuverNode> orders = b.Onboard;
        if (r.Waiting>0) orders=orders.Concat(ctx.Uplinks.WaitingBurns(b));
        foreach (var existing in orders)
        {
            if (existing.burnTime<time || UsesTimedIgnition && !relative && ManeuverBurnMath.GetBurnEndTime(existing)>start)
            { r.Error="Choose a start after the current queue"; return; }
            if (!Predict(new ManeuverNode { targetBody=b, burnTime=existing.burnTime,
                duration=existing.duration,burnType=existing.burnType,
                usesVectorDirection=existing.usesVectorDirection,vectorDirectionWorld=existing.vectorDirectionWorld })) return;
        }
        if (relative) start=Math.Max(time,start);
        double Duration(double amount)
        {
            double exhaust=inputs.Isp*PhysicsConstants.StandardGravityMetersPerSecondSquared;
            return inputs.Unlimited ?
                amount*mass/inputs.Thrust :
                mass*(1-Math.Exp(-amount/exhaust))/inputs.Flow;
        }
        bool Add(double amount,BurnType direction,bool seconds=false,Vector3 vector=default)
        {
            double duration=seconds ? amount : Duration(amount);
            bool belowMinimum=allowMinimumPreview && !IsTransfer &&
                duration>=0 && duration<BodyRuntimeCoordinator.BaseSimulationStep;
            if (belowMinimum) duration=BodyRuntimeCoordinator.BaseSimulationStep;
            if (!(duration>=BodyRuntimeCoordinator.BaseSimulationStep && duration<=3600 && start+duration>start))
            { r.Error="Burn must last 0.02 to 3600 s"; return false; }
            if (r.Count+r.Waiting+(r.Node==null ? 1 : 2)>SpacecraftPlan.Capacity)
            { r.Error="Transfer needs two free burn slots"; return false; }
            var burn=new ManeuverNode { targetBody=b,burnTime=start,duration=duration,burnType=direction,
                usesVectorDirection=vector!=default,vectorDirectionWorld=vector,
                isFinalized=true,isPinned=true };
            double before=fuel;
            if (!Predict(burn, proposed: true)) return false;
            r.Fuel+=burn.predictedFuelUsedKg=before-fuel;
            r.Cost+=burn.predictedPropulsiveDeltaVMetersPerSecond;
            if (belowMinimum)
            {
                r.PreviewOnly=r.BelowMinimum=true;
                r.Error=$"Below minimum. Edit burn in 3D to preview 0.02 s ({r.Cost:N3} m/s).";
            }
            if (r.Node==null) r.Node=burn;
            else r.Second=burn;
            return true;
        }

        double3 p=previous?.predictedPostBurnPosition ?? b.state.position;
        double3 v=previous?.predictedPostBurnVelocity ?? b.state.velocity;
        if (FreeTime)
        {
            // After-receipt delays are relative to the estimated ACK, not the review epoch.
            double origin=earliestStart-delay;
            r.EarliestDelay=Math.Max(time-origin,relative ? 0 : ctx.GroundControl ? GroundUplinks.Seconds+.02 : .02);
            var coast=OrbitalCalculations.CalculateOrbitalParameters(central.TotalMassKilograms,central.state.position,p,v);
            if (coast.isValid && coast.eccentricity<1 && float.IsFinite(coast.orbitalPeriod) && coast.orbitalPeriod>0)
                r.CoastPeriod=coast.orbitalPeriod;
        }
        double mu=PhysicsConstants.GDouble*central.TotalMassKilograms;
        if (Timing==FleetTiming.Formation)
        {
            if (!FormationTransfer.Shared(ctx.ConstellationRegistry,Reference,b,out var group))
            { r.Error="Choose a reference in this constellation or change the match mode."; return; }
            if (Reference.isThrusting || ctx.ManeuverNodeManager.PlanUses(Reference) || ctx.Uplinks.WaitingBurns(Reference).Any())
            { r.Error="Wait for the reference to finish its orders."; return; }
            var transfer=new FormationTransfer(Reference,b,central,Epoch,group.Definition,MaintainSpacing);
            if (DispatchFormation==null) Solve();
            else DispatchFormation(Solve);
            void Solve()
            {
                bool MeetsSlot(double3 position,double3 velocity,double at,out double3 dp,out double3 dv)
                {
                    if (!transfer.Target(at,out var wanted,out var speed))
                    { dp=dv=default; return false; }
                    dp=wanted-position;
                    dv=speed-velocity;
                    r.SlotError=math.length(dp)*SimulationUnits.KilometersPerUnit;
                    return FormationTransfer.WithinSlot(r.SlotError*1000,math.length(dv)*SimulationUnits.MetersPerUnit);
                }
                if (MeetsSlot(p,v,time,out _,out _))
                { r.InSlot=true; r.Error="Already in slot   /   No maneuver"; return; }
                if (r.Count+r.Waiting+2>SpacecraftPlan.Capacity)
                { r.Error="Transfer needs two free burn slots"; return; }
                var initial=(time,mass,fuel,previous);
                bool VectorBurn(double center,double3 impulse)
                {
                    double amount=math.length(impulse)*SimulationUnits.MetersPerUnit;
                    double duration=Duration(amount);
                    start=center-duration*.5;
                    if (!(start>=Math.Max(time,earliestStart)) || start+duration>Epoch+172800)
                    { r.Error="Insufficient time for these burns. Increase thrust or shorten delay."; return false; }
                    return Add(amount,BurnType.Prograde,false,math.normalize(impulse).ToVector3());
                }
                string issue=null;
                foreach(var arc in PreparedArcs ?? transfer.Search(p,v,time,Math.Max(time,start),mass,fuel,PreferEarlier))
                {
                    var first=arc.First;
                    var last=arc.Last;
                    for(int iteration=0;iteration<6;iteration++)
                    {
                        (time,mass,fuel,previous)=initial;
                        r.Node=r.Second=null;
                        r.Cost=r.Fuel=0;
                        r.Error=null;
                        if (!VectorBurn(arc.Departure,first) ||
                            !transfer.Clear(previous.predictedPostBurnPosition,previous.predictedPostBurnVelocity) ||
                            !VectorBurn(arc.Arrival,last)) break;
                        var end=previous;
                        if (MeetsSlot(end.predictedPostBurnPosition,end.predictedPostBurnVelocity,time,out var dp,out var dv))
                        {
                            var elements=OrbitalCalculations.CalculateOrbitalParameters(centralMass,
                                center,end.predictedPostBurnPosition,end.predictedPostBurnVelocity);
                            if (!elements.isValid || elements.perigeeRadius<=centralRadius || elements.eccentricity>=1) break;
                            r.Orbit=$"{(elements.perigeeRadius-centralRadius)*SimulationUnits.KilometersPerUnit:N1} / {(elements.apogeeRadius-centralRadius)*SimulationUnits.KilometersPerUnit:N1} km";
                            r.Estimated=relative && !receiving;
                            r.AwaitPass=r.Estimated && EstimatedReceipts!=null && !forecast;
                            return;
                        }
                        if (!transfer.Refine(r.Node,end,dp,dv,ref first,ref last)) break;
                    }
                    issue??=r.Error;
                }
                r.Node=r.Second=null;
                r.Error=issue ?? (transfer.FuelLimited ? "Insufficient remaining fuel for the available transfers." :
                    "No slot transfer found in 48 h. Try more thrust or another start.");
            }
            return;
        }
        double targetA=0, targetFar=0;
        bool match=IsTransfer;
        bool exact=Timing==FleetTiming.Reference;
        var mode=Timing;
        double angle=Timing==FleetTiming.Position ? Degrees : 0;
        if (match)
        {
            if (!Reference || Reference==b || Reference.isThrusting || ctx.ManeuverNodeManager.PlanUses(Reference))
            { r.Error=Reference==b ? "Reference spacecraft" : "Choose a coasting reference"; return; }
            var rp=Reference.state.position;
            var rv=Reference.state.velocity;
            var normal=math.normalize(math.cross(p,v));
            var h=math.cross(rp,rv);
            if (exact && !(math.dot(normal,math.normalize(h))>0.9999996))
            { r.Error="Different orbital plane or direction. Choose Heights only."; return; }
            var eccentricity=math.cross(rv,h)/mu-math.normalize(rp);
            double e=math.length(eccentricity);
            targetA=1/(2/math.length(rp)-math.lengthsq(rv)/mu);
            if (!(e<1 && targetA*(1-e)>central.radius))
            { r.Error="Reference needs a stable bound orbit"; return; }
            var origin=FleetEvents.Origin(normal);
            // Depart on the reference apsidal line. A shared apsis needs only one burn.
            bool fromPerigee=math.length(p)<=targetA;
            var axis=fromPerigee ? eccentricity : -eccentricity;
            angle=e<5e-6 ? 0 : math.atan2(math.dot(axis,math.cross(normal,origin)),math.dot(axis,origin))*180/Math.PI;
            targetFar=targetA*(1+(fromPerigee ? e : -e));
            mode=FleetTiming.Position;
            var localE=math.cross(v,math.cross(p,v))/mu-math.normalize(p);
            if (!exact)
            {
                // Only the two radii are shared. No plane or apsidal orientation change.
                angle=0;
                if (math.length(localE)>=5e-6)
                    mode=fromPerigee ? FleetTiming.Perigee : FleetTiming.Apogee;
            }
        }
        if (!UsesTimedIgnition)
        {
            if (!double.IsFinite(angle) || Math.Abs(angle)>360)
            { r.Error="Enter an angle between -360 and 360 degrees"; return; }
            r.Error=FleetEvents.Find(b,central,mass,p,v,time,Math.Max(time,start),Epoch+172800,
                mode,angle,out start,out p,out v);
            if (r.Error!=null) return;
        }
        if (!match)
        {
            // Use the mass and fuel left after earlier orders for the editor limits.
            double DeltaV(double seconds) => inputs.Unlimited ? seconds*inputs.Thrust/mass :
                inputs.Isp*PhysicsConstants.StandardGravityMetersPerSecondSquared*Math.Log(mass/(mass-seconds*inputs.Flow));
            r.MaxDuration=inputs.Unlimited ? 3600 : Math.Min(3600,fuel/inputs.Flow);
            r.MinDeltaV=DeltaV(.02);
            r.MaxDeltaV=DeltaV(r.MaxDuration);
            if (!Add(Amount,Direction,ByDuration)) return;
        }
        else
        {
            if (Math.Abs(math.dot(math.normalize(p),v))*SimulationUnits.MetersPerUnit>0.5)
            { r.Error="Requires a circular start or aligned apsides"; return; }
            double radius=math.length(p);
            double transferA=(radius+targetFar)*.5;
            double Delta(double a) => (Math.Sqrt(mu*(2/math.length(p)-1/a))-math.length(v))*SimulationUnits.MetersPerUnit;
            bool Correct(double dv) => Add(Math.Abs(dv),dv>0 ? BurnType.Prograde : BurnType.Retrograde);
            double first=Delta(transferA);
            if (Math.Abs(first)<.01)
            { r.Error="Already close or no distinct transfer arc"; return; }

            // The event is the nominal impulse location. Center the finite burn on it.
            // If that would start too soon, find the next eligible passage.
            double firstHalf=Duration(Math.Abs(first))*.5;
            double earliest=Math.Max(earliestStart,time);
            if (start-firstHalf<earliest)
            {
                r.Error=FleetEvents.Find(b,central,mass,previous?.predictedPostBurnPosition ?? b.state.position,
                    previous?.predictedPostBurnVelocity ?? b.state.velocity,time,earliest+firstHalf,
                    Epoch+172800,mode,angle,out start,out p,out v);
                if (r.Error!=null) return;
            }
            start-=firstHalf;
            var initial=(time,mass,fuel,previous,start);
            var x=math.normalize(p);
            var y=math.normalize(math.cross(math.cross(p,v),x));
            if (!Correct(first)) return;
            if (Math.Abs(transferA-targetA)*SimulationUnits.KilometersPerUnit>.05)
            {
                r.Error=FleetEvents.Find(b,central,mass,previous.predictedPostBurnPosition,
                    previous.predictedPostBurnVelocity,time,time,Epoch+172800,
                    targetFar>radius ? FleetTiming.Apogee : FleetTiming.Perigee,0,out start,out p,out v);
                if (r.Error!=null) return;
                double second=Delta(targetA);
                start-=Duration(Math.Abs(second))*.5;
                if (start<time) { r.Error="Transfer burns overlap at this thrust"; return; }
                if (!Correct(second)) return;

                // Correct the two impulses and arrival time against the same finite-burn
                // predictor used for submission. Each trial starts after the existing queue.
                double3 Residual()
                {
                    var end=previous.predictedPostBurnPosition;
                    var speed=previous.predictedPostBurnVelocity;
                    double a=1/(2/math.length(end)-math.lengthsq(speed)/mu);
                    var e=math.cross(speed,math.cross(end,speed))/mu-math.normalize(end);
                    return new double3(a-targetA, targetA*(math.dot(e,x)-(targetFar/targetA-1)),
                        targetA*math.dot(e,y))*SimulationUnits.KilometersPerUnit;
                }
                bool Trial(double3 controls)
                {
                    (time,mass,fuel,previous,start)=initial;
                    r.Error=null;
                    r.Node=r.Second=null;
                    r.Cost=r.Fuel=0;
                    if (!Correct(controls.x)) return false;
                    start=controls.z;
                    if (!(start>=time && start<=Epoch+172800))
                    { r.Error="No viable arrival within 48 h"; return false; }
                    return Correct(controls.y);
                }
                var plan=new double3(first,second,start);
                for(int iter=0;iter<3;iter++)
                {
                    var error=Residual();
                    if (math.length(error)<.25 || !math.all(math.isfinite(error))) break;
                    var step=new double3(-Math.Sign(plan.x)*Math.Min(.1,Math.Abs(plan.x)*.01),
                        -Math.Sign(plan.y)*Math.Min(.1,Math.Abs(plan.y)*.01),.5);
                    double3x3 jacobian=default;
                    bool valid=true;
                    for(int j=0;j<3;j++)
                    {
                        var probe=plan;
                        probe[j]+=step[j];
                        if (!Trial(probe)) { valid=false; break; }
                        jacobian[j]=(Residual()-error)/step[j];
                    }
                    if (!valid || Math.Abs(math.determinant(jacobian))<1e-10)
                    { if (!Trial(plan)) return; break; }
                    var correction=math.mul(math.inverse(jacobian),error);
                    if (!math.all(math.isfinite(correction)) || Math.Abs(correction.z)>900 ||
                        Math.Abs(correction.x)>Math.Abs(plan.x)*.5 || Math.Abs(correction.y)>Math.Abs(plan.y)*.5)
                    { if (!Trial(plan)) return; break; }
                    var candidate=plan-correction;
                    if (!Trial(candidate) || !(math.length(Residual())<math.length(error)))
                    { if (!Trial(plan)) return; break; }
                    plan=candidate;
                }
            }
        }
        var node=previous;
        var orbit=OrbitalCalculations.CalculateOrbitalParameters(central.TotalMassKilograms,
            central.state.position,node.predictedPostBurnPosition,node.predictedPostBurnVelocity);
        string orbitText=orbit.isValid && orbit.eccentricity<1 ?
            $"{(orbit.perigeeRadius-central.radius)*SimulationUnits.KilometersPerUnit:N1} / {(orbit.apogeeRadius-central.radius)*SimulationUnits.KilometersPerUnit:N1} km" :
            "Open / unknown orbit";
        r.Crossing=orbit.isValid && orbit.perigeeRadius<=central.radius;
        r.Orbit=r.Crossing ? orbitText+"  /  Earth crossing" : orbitText;
        if (match && (!orbit.isValid || orbit.perigeeRadius<=central.radius ||
            Math.Max(Math.Abs(orbit.apogeeRadius-Math.Max(targetFar,2*targetA-targetFar)),
                     Math.Abs(orbit.perigeeRadius-Math.Min(targetFar,2*targetA-targetFar)))*SimulationUnits.KilometersPerUnit>1))
        { r.Error="Predicted apsides miss reference by over 1 km"; return; }
        if (exact)
        {
            var actualH=math.cross(node.predictedPostBurnPosition,node.predictedPostBurnVelocity);
            var refH=math.cross(Reference.state.position,Reference.state.velocity);
            var actualE=math.cross(node.predictedPostBurnVelocity,actualH)/mu-math.normalize(node.predictedPostBurnPosition);
            var refE=math.cross(Reference.state.velocity,refH)/mu-math.normalize(Reference.state.position);
            if (math.dot(math.normalize(actualH),math.normalize(refH))<.9999996)
            { r.Error="Predicted plane drift exceeds 0.05 degrees. Choose Heights only."; return; }
            double miss=math.length(actualE-refE)*targetA*SimulationUnits.KilometersPerUnit;
            if (miss>1)
            { r.Error=$"Ellipse alignment misses by {miss:N2} km. Choose Heights only."; return; }
        }
        r.Estimated=relative && !receiving;
        r.AwaitPass=r.Estimated && EstimatedReceipts!=null && !forecast;
    }

    // A shared draft retains the event definition. Only simultaneous burns have a free start.
    internal FleetCommand NodeDraft() => (FleetCommand)MemberwiseClone();

    internal bool CanApply(SimContext ctx,Review review)
    {
        var b=review.Body;
        if (review.PreviewOnly || review.Error!=null || ctx.BodyRuntimeCoordinator.SimulationTimeSeconds!=Epoch ||
            Blocked(ctx,b)!=null || !System.Linq.Enumerable.Contains(ctx.BodyService.Bodies,b)) return false;
        var manager=ctx.ManeuverNodeManager;
        if (b.NextCommand!=review.Head || b.Onboard.Count!=review.Count) return false;
        if (IsTransfer && (!Reference || Reference.isThrusting || manager.PlanUses(Reference))) return false;
        return !ctx.GroundControl || ctx.Uplinks.WaitingBurns(b).Count()==review.Waiting;
    }

    internal int Submit(SimContext ctx, IEnumerable<Review> reviews,
        IReadOnlyDictionary<NBody, FleetCommand> assignments = null)
    {
        Batch = Guid.NewGuid().ToString("N");
        var op = FleetOperation.Create(this, ctx.GroundControl);
        var rows=new List<FleetOperation.Result>();
        var recipients = new HashSet<NBody>();
        int sent=0;
        foreach(var review in reviews)
        {
            var b=review.Body;
            if (!b || review.IsLeader || review.InSlot || !recipients.Add(b)) continue;
            var order = assignments == null ? this : assignments[b];
            order.Batch=op.id;
            var member=b.GetComponent<ConstellationMember>();
            var row=new FleetOperation.Result {
                body=b.ScenarioId, name=b.name, group=member ? member.constellationName : null,
                reference=order.MaintainSpacing ? order.Reference.ScenarioId : null,
                plane=member ? member.planeIndex : -1, slot=member ? member.slotIndex : -1
            };
            rows.Add(row);
            if (!order.Apply(ctx,review))
            {
                row.state=FleetState.Blocked;
                row.reason=review.Error ?? "The plan changed before confirmation. Review a new command.";
                row.ended=Epoch;
                continue;
            }
            sent++;
            row.Plan(review);
            if (!op.ground) row.Accept(Action, 0, Epoch);
        }
        if (rows.Count>0)
        {
            if (op.maintainSpacing && rows.Any(r=>r.reference!=op.reference)) op.reference=null;
            op.results=rows.ToArray();
            ctx.Journal.Record(op, sent);
            ctx.Changes.Modified();
        }
        return sent;
    }

    internal bool Apply(SimContext ctx,Review review)
    {
        // Ground maintenance must be traceable to its reviewed operation on receipt.
        if (MaintainSpacing && ctx.GroundControl && Batch==null) return false;
        if (!CanApply(ctx,review)) return false;
        return ctx.GroundControl ? ctx.Uplinks.Queue(this,review) : Execute(ctx,review);
    }

    internal bool Execute(SimContext ctx,Review review)
    {
        if (ctx.IsMissionReview || (Action == Kind.Engine && !ctx.CanEditEngines)) return false;
        var manager=ctx.ManeuverNodeManager;
        var b=review.Body;
        switch (Action)
        {
            case Kind.Burn:
                review.Node.batch=Batch;
                review.Node.moreInBatch=review.Second!=null;
                if (review.Second!=null)
                {
                    review.Second.leg=1;
                    review.Second.batch=Batch;
                }
                manager.AppendFleetNode(review.Node);
                if (review.Second!=null) manager.AppendFleetNode(review.Second);
                break;
            case Kind.Engine:
                if (!b.TryConfigurePropulsion((float)Amount,(float)Isp,(float)Scale)) return false;
                b.Onboard.Log($"Engine {Amount:G5} N / {Isp:G5} s / {Scale:G4}x");
                break;
            case Kind.Point:
                b.GetComponent<AttitudeController>().SetMode(Pointing);
                b.Onboard.Log("Attitude "+Pointing.ToDisplayName());
                break;
            case Kind.Cancel:
                manager.CancelFor(b);
                break;
        }
        return true;
    }
}
