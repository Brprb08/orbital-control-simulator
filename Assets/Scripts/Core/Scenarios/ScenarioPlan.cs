using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using Unity.Mathematics;
using Burn = TrajectoryMatchedPredictor.EncounterBurn;

public sealed class ScenarioPlan
{
    public string body, target;
    public Command[] burns;
    public double arrival, distanceM, contactM, arrivalM, arrivalMps, flightM, flightMps;
    public int mode, direction, completed;

    public sealed class Command
    {
        public double start, duration, deltaVMps;
        public int type;
        public string batch;
        public int leg;
        public bool moreInBatch;
        public double deliveredMps;
        public float[] marker, vector;

        // Uploads describe future intent. Only an onboard save resumes execution history.
        internal static Command FromManeuver(ManeuverNode node) => new()
        {
            start = node.burnTime, duration = node.duration, type = (int)node.burnType,
            marker = ScenarioSnapshot.Vec(node.pinnedWorldPosition),
            vector = node.usesVectorDirection ? ScenarioSnapshot.Vec(node.vectorDirectionWorld) : null,
            deltaVMps = node.predictedPropulsiveDeltaVMetersPerSecond
        };

        internal static Command FromOnboard(ManeuverNode node)
        {
            var saved = FromManeuver(node);
            saved.batch = node.batch;
            saved.leg = node.leg;
            saved.moreInBatch = node.moreInBatch;
            saved.deliveredMps = node.deliveredMps;
            return saved;
        }
    }

    internal static ManeuverNode ManualNode(NBody body,Command b) => new() {
        targetBody=body, batch=b.batch, leg=b.leg, moreInBatch=b.moreInBatch,
        deliveredMps=double.IsFinite(b.deliveredMps) && b.deliveredMps>0 ? b.deliveredMps : 0, isFinalized=true, burnTime=b.start, duration=b.duration,
        usesVectorDirection=b.vector!=null, vectorDirectionWorld=b.vector==null ? default : ScenarioSnapshot.Vec(b.vector),
        burnType=(BurnType)b.type, isPinned=true, position=ScenarioSnapshot.Vec(b.marker),
        predictedPropulsiveDeltaVMetersPerSecond=b.deltaVMps,
        pinnedWorldPosition=ScenarioSnapshot.Vec(b.marker)
    };

    internal bool Valid(HashSet<string> ids,double now)
    {
        static bool Positive(double x) => x>0 && double.IsFinite(x);
        static bool Triple(float[] a) => a?.Length==3 && float.IsFinite(ScenarioSnapshot.Vec(a).sqrMagnitude);
        if (!ids.Contains(body) || burns==null || completed<0 || completed>4 || burns.Length+completed>4) return false;
        if (target==null && burns.Length==0) return false;
        double end=now;
        foreach (var b in burns)
        {
            if (b==null || !Triple(b.marker) || !Enum.IsDefined(typeof(BurnType),b.type) ||
                !(b.start>=end) || !Positive(b.duration) || b.duration>172800 ||
                !double.IsFinite(b.start+b.duration) || !(b.deltaVMps>=0 && b.deltaVMps<1e10)) return false;
            if (b.vector!=null && (!Triple(b.vector) ||
                Math.Abs(ScenarioSnapshot.Vec(b.vector).sqrMagnitude-1)>.001)) return false;
            end=b.start+b.duration;
        }
        if (target==null) return true;
        return ids.Contains(target) && body!=target && arrival>now && arrival+1e-6>=end &&
            arrival-now<=TrajectoryMatchedPredictor.MaxEncounterHorizonSeconds &&
            Enum.IsDefined(typeof(RendezvousPlanner.ArrivalMode),mode) &&
            Enum.IsDefined(typeof(RendezvousPlanner.WaypointDirection),direction) &&
            distanceM>=0 && distanceM<=100000 && contactM>=0 && double.IsFinite(contactM) &&
            Positive(arrivalM) && Positive(arrivalMps) && Positive(flightM) && Positive(flightMps);
    }
}

public partial class ManeuverNodeManager
{
    internal ScenarioPlan CapturePlan()
    {
        if (bodyRuntimeCoordinator.AnySpacecraftThrusting)
            throw new InvalidOperationException("Finish thrusting before saving.");
        if (!HasRendezvousPlan && CurrentNode?.isFinalized!=true) return null;
        var p=new ScenarioPlan { body=planBody.ScenarioId,
            burns=planBody.CaptureOnboard() ?? Array.Empty<ScenarioPlan.Command>() };
        if (HasRendezvousPlan)
        {
            p.target=rendezvousTarget.ScenarioId;
            p.arrival=RendezvousArrivalTime;
            var r=rendezvousPlan;
            int offset=r.Burns.Length-p.burns.Length;
            p.completed=r.CompletedBeforeLoad+offset;
            for(int i=0;i<p.burns.Length;i++) p.burns[i].deltaVMps=r.BurnDeltaVs[offset+i];
            p.mode=(int)r.Goal.Mode;
            p.direction=(int)r.Goal.Direction;
            p.distanceM=r.Goal.DistanceMeters;
            p.contactM=r.Goal.ContactDistanceMeters;
            p.arrivalM=r.ArrivalDistanceTolerance;
            p.arrivalMps=r.ArrivalSpeedTolerance;
            p.flightM=r.FlightPositionTolerance;
            p.flightMps=r.FlightSpeedTolerance;
        }
        return p;
    }

    internal void RestorePlan(ScenarioPlan p, Dictionary<string,NBody> bodies)
    {
        var body=bodies[p.body];
        if (context.CameraTracker.CurrentBody!=body) context.CameraController.TrackBody(body);
        if (p.target!=null)
        {
            RestoreEncounter(p,body,bodies[p.target]);
            return;
        }
        foreach (var b in p.burns) body.ScheduleCommand(ScenarioPlan.ManualNode(body,b));
        AttachSchedule(body);
    }

    // Rebuild the prediction from the restored epoch. Never run the optimizer again.
    internal bool ReceiveGuidance(ScenarioData.Upload packet, NBody body, NBody target, out string failure)
    {
        failure = null;
        try
        {
            RestoreEncounter(packet.guided,body,target,packet);
            return true;
        }
        catch (InvalidDataException error) { failure = error.Message; return false; }
    }

    private void RestoreEncounter(ScenarioPlan p,NBody body,NBody target,ScenarioData.Upload packet=null)
    {
        double now=bodyRuntimeCoordinator.SimulationTimeSeconds;
        var request=new TrajectoryPredictionRequest(1,.02f,(float)now,5,true,TrajectoryPredictionBackend.NativeMatched,2);
        if (!TrajectoryMatchedPredictor.TryBuildWorkItem(body,bodyService,request,out var a) ||
            !TrajectoryMatchedPredictor.TryBuildWorkItem(target,bodyService,request,out var b))
            throw new InvalidDataException("Could not rebuild the rendezvous trajectory.");
        var burns=new Burn[p.burns.Length];
        var costs=new double[burns.Length];
        for (int i=0;i<burns.Length;i++)
        {
            var c=p.burns[i];
            costs[i]=c.deltaVMps;
            burns[i]=c.vector==null
                ? new Burn(c.start-now,c.duration,(BurnType)c.type,body.EffectiveThrustNewtons,
                    body.DryMassKilograms,body.FuelMassKilograms,body.SpecificImpulseSeconds,!body.UnlimitedPropellant)
                : new Burn(c.start-now,c.duration,new double3(c.vector[0],c.vector[1],c.vector[2]),body.EffectiveThrustNewtons,
                    body.DryMassKilograms,body.FuelMassKilograms,body.SpecificImpulseSeconds,!body.UnlimitedPropellant);
        }
        var timeline=TrajectoryMatchedPredictor.PredictEncounterTimeline(a,b,Math.Max(60,p.arrival-now),default,sequence:burns);
        if (!timeline.IsValid || !timeline.TrySample(p.arrival-now,out _))
            throw new InvalidDataException("Could not verify the saved rendezvous timeline.");
        var result=new RendezvousPlanner.Result {
            Goal=new RendezvousPlanner.ArrivalGoal((RendezvousPlanner.ArrivalMode)p.mode,
                (RendezvousPlanner.WaypointDirection)p.direction,p.distanceM,p.contactM),
            Mu=PhysicsConstants.GDouble*bodyService.CentralBody.TotalMassKilograms,
            ArrivalSeconds=p.arrival-now, ArrivalDistanceTolerance=p.arrivalM, ArrivalSpeedTolerance=p.arrivalMps,
            FlightPositionTolerance=p.flightM, FlightSpeedTolerance=p.flightMps,
            CompletedBeforeLoad=p.completed, Prediction=timeline, CoastReference=timeline, Burns=burns, BurnDeltaVs=costs
        };
        if (packet!=null)
        {
            if (!DepartureOpen(body, result, 0))
                throw new InvalidDataException("Not enough time to point for the departure burn. Plan a later transfer.");
            var d=packet.departure;
            double3 At(int i)=>new double3(d[i],d[i+1],d[i+2]);
            if (!timeline.TrySample(burns[0].Start,out var actual) ||
                !result.MatchesFlight(actual,At(0),At(6),At(3),At(9)))
                throw new InvalidDataException("Departure state changed during upload.");
        }
        var panel=uiRoot.FlightUI.Rendezvous;
        panel.RestoreFlight(target,result,now);
        if (!InstallSchedule(body,target,result,now,packet?.replacesArrival>0))
            throw new InvalidDataException("Could not restore the scheduled rendezvous burns.");
    }
}
