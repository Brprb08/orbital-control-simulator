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
        public float[] marker, vector;
    }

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
            if (b.vector!=null && (target==null || !Triple(b.vector) ||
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
        if (bodyRuntimeCoordinator.IsNodeBurnInProgress || thrustController.IsThrusting || thrustController.IsNodeBurnActive)
            throw new InvalidOperationException("Finish thrusting before saving.");
        if (!HasRendezvousPlan && CurrentNode?.isFinalized!=true) return null;
        var nodes=new List<ManeuverNode>();
        var p=new ScenarioPlan();
        if (HasRendezvousPlan)
        {
            nodes.AddRange(GetRendezvousSchedule());
            p.body=rendezvousBody.ScenarioId;
            p.target=rendezvousTarget.ScenarioId;
            p.arrival=RendezvousArrivalTime;
            var r=rendezvousPlan;
            p.completed=r.CompletedBeforeLoad+r.Burns.Length-nodes.Count;
            p.mode=(int)r.Goal.Mode;
            p.direction=(int)r.Goal.Direction;
            p.distanceM=r.Goal.DistanceMeters;
            p.contactM=r.Goal.ContactDistanceMeters;
            p.arrivalM=r.ArrivalDistanceTolerance;
            p.arrivalMps=r.ArrivalSpeedTolerance;
            p.flightM=r.FlightPositionTolerance;
            p.flightMps=r.FlightSpeedTolerance;
        }
        else
        {
            p.body=CurrentNode.targetBody.ScenarioId;
            nodes.Add(CurrentNode);
            nodes.AddRange(manualQueue);
        }
        p.burns=new ScenarioPlan.Command[nodes.Count];
        for (int i=0;i<nodes.Count;i++)
        {
            var n=nodes[i];
            p.burns[i]=new ScenarioPlan.Command {
                start=n.burnTime, duration=n.duration, type=(int)n.burnType,
                marker=ScenarioSnapshot.Vec(n.pinnedWorldPosition),
                vector=n.usesVectorDirection ? ScenarioSnapshot.Vec(n.vectorDirectionWorld) : null,
                deltaVMps=HasRendezvousPlan ? rendezvousPlan.BurnDeltaVs[rendezvousPlan.Burns.Length-nodes.Count+i] : 0
            };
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
        ManeuverNode previous=null;
        foreach (var b in p.burns)
        {
            var node=new ManeuverNode {
                targetBody=body, isFinalized=true, burnTime=b.start, duration=b.duration,
                burnType=(BurnType)b.type, isPinned=true, position=ScenarioSnapshot.Vec(b.marker),
                pinnedWorldPosition=ScenarioSnapshot.Vec(b.marker), trajectorySnapshot=new List<Vector3>()
            };
            if (previous==null) CurrentNode=node;
            else
            {
                node.hasPredictionSeed=previous.hasPredictedPostBurnState;
                node.predictionSeedTime=previous.predictedBurnEndTime;
                node.predictionSeedPosition=previous.predictedPostBurnPosition;
                node.predictionSeedVelocity=previous.predictedPostBurnVelocity;
                node.predictionSeedMassKg=previous.predictedPostBurnMassKg;
                node.predictionSeedFuelKg=previous.predictedPostBurnFuelKg;
                manualQueue.Enqueue(node);
            }
            visualController.SetupNodeVisuals(node,false,this);
            if (b == p.burns[p.burns.Length-1]) previewController.RestoreScheduledPreview(node);
            else previewController.RequestReadoutRefresh(node,true);
            previous=node;
        }
        uiController.SetEditingEnabled(false);
        RefreshSetupNodeButtonState();
        uiRoot.RefreshFlightUi();
    }

    // Rebuild the prediction from the restored epoch. Never run the optimizer again.
    private void RestoreEncounter(ScenarioPlan p,NBody body,NBody target)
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
        var panel=uiRoot.FlightUI.Rendezvous;
        panel.RestoreFlight(target,result,now);
        if (!InstallSchedule(body,target,result,now,false))
            throw new InvalidDataException("Could not restore the scheduled rendezvous burns.");
    }
}
