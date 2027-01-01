using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
        if (!ids.Contains(body) || burns==null || completed<0 || completed>SpacecraftPlan.Capacity || burns.Length+completed>SpacecraftPlan.Capacity) return false;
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

    // Both the radio packet and the save file carry the same encounter geometry.
    // Only a save can contain a partially executed plan.
    private static ScenarioPlan Encounter(string body, string target, RendezvousPlanner.Result plan,
        double arrival, Command[] remaining)
    {
        int offset = plan.Burns.Length - remaining.Length;
        for (int i = 0; i < remaining.Length; i++)
            remaining[i].deltaVMps = plan.BurnDeltaVs[offset + i];

        return new ScenarioPlan
        {
            body = body, target = target, arrival = arrival, burns = remaining,
            completed = plan.CompletedBeforeLoad + offset,
            mode = (int)plan.Goal.Mode, direction = (int)plan.Goal.Direction,
            distanceM = plan.Goal.DistanceMeters, contactM = plan.Goal.ContactDistanceMeters,
            flightM = plan.FlightPositionTolerance, flightMps = plan.FlightSpeedTolerance,
            arrivalM = plan.ArrivalDistanceTolerance, arrivalMps = plan.ArrivalSpeedTolerance
        };
    }

    internal static ScenarioPlan ForUpload(string body, string target, RendezvousPlanner.Result plan, double epoch)
    {
        var commands = plan.Burns.Select(b => new Command
        {
            start = epoch + b.Start, duration = b.Duration, type = (int)b.Type, marker = new float[3],
            vector = b.UsesVectorDirection ? ScenarioSnapshot.Vec(b.VectorDirectionWorld.ToVector3()) : null
        }).ToArray();
        return Encounter(body, target, plan, epoch + plan.ArrivalSeconds, commands);
    }

    internal static ScenarioPlan Capture(ManeuverNodeManager manager)
    {
        if (manager.bodyRuntimeCoordinator.AnySpacecraftThrusting)
            throw new InvalidOperationException("Finish thrusting before saving.");
        if (!manager.HasRendezvousPlan && manager.CurrentNode?.isFinalized != true) return null;

        var selected = manager.PlanBody;
        var commands = ScenarioSnapshot.CaptureOrders(selected) ?? Array.Empty<Command>();
        if (!manager.HasRendezvousPlan)
            return new ScenarioPlan { body = selected.ScenarioId, burns = commands };

        return Encounter(selected.ScenarioId, manager.RendezvousTarget.ScenarioId,
            manager.ActiveRendezvous, manager.RendezvousArrivalTime, commands);
    }

    // Rebuild from the current epoch without rerunning the optimizer.
    internal RendezvousPlanner.Result RebuildEncounter(NBody body, NBody target, BodyService bodyService, double now)
    {
        if (!TrajectoryInitialState.TryCapture(body, bodyService?.CentralBody, out var a) ||
            !TrajectoryInitialState.TryCapture(target, bodyService?.CentralBody, out var b))
            throw new InvalidDataException("Could not rebuild the rendezvous trajectory.");
        var burns=new Burn[this.burns.Length];
        var costs=new double[burns.Length];
        for (int i=0;i<burns.Length;i++)
        {
            var c=this.burns[i];
            costs[i]=c.deltaVMps;
            burns[i]=c.vector==null
                ? new Burn(c.start-now,c.duration,(BurnType)c.type,body.EffectiveThrustNewtons,
                    body.DryMassKilograms,body.FuelMassKilograms,body.SpecificImpulseSeconds,!body.UnlimitedPropellant)
                : new Burn(c.start-now,c.duration,new double3(c.vector[0],c.vector[1],c.vector[2]),body.EffectiveThrustNewtons,
                    body.DryMassKilograms,body.FuelMassKilograms,body.SpecificImpulseSeconds,!body.UnlimitedPropellant);
        }
        var timeline=TrajectoryMatchedPredictor.PredictEncounterTimeline(a,b,Math.Max(60,arrival-now),default,sequence:burns);
        if (!timeline.IsValid || !timeline.TrySample(arrival-now,out _))
            throw new InvalidDataException("Could not verify the saved rendezvous timeline.");
        return new RendezvousPlanner.Result {
            Goal=new RendezvousPlanner.ArrivalGoal((RendezvousPlanner.ArrivalMode)mode,
                (RendezvousPlanner.WaypointDirection)direction,distanceM,contactM),
            Mu=PhysicsConstants.GDouble*bodyService.CentralBody.TotalMassKilograms,
            ArrivalSeconds=arrival-now, ArrivalDistanceTolerance=arrivalM, ArrivalSpeedTolerance=arrivalMps,
            FlightPositionTolerance=flightM, FlightSpeedTolerance=flightMps,
            CompletedBeforeLoad=completed, Prediction=timeline, CoastReference=timeline, Burns=burns, BurnDeltaVs=costs
        };
    }
}
