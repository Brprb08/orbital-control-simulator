using UnityEngine;
using System.Collections.Generic;
using Unity.Mathematics;

public partial class ManeuverNodeManager
{
    private readonly Queue<ManeuverNode> rendezvousQueue = new();
    public bool HasRendezvousPlan { get; private set; }
    private RendezvousPlanner.Result rendezvousPlan;
    private double rendezvousEpoch;
    private NBody rendezvousBody;
    private NBody rendezvousTarget;

    internal bool PlanUses(NBody body) => body && (body.Onboard.Count>0 || EditingNode?.targetBody == body ||
        CurrentNode?.targetBody == body || (HasRendezvousPlan && (rendezvousBody == body || rendezvousTarget == body)));
    public enum RendezvousOutcome { Succeeded, Failed, Canceled }
    public event System.Action<RendezvousOutcome, string> RendezvousEnded;

    public bool TryGetActiveInterceptPath(NBody body, out TrajectoryMatchedPredictor.EncounterTimeline timeline,
        out double start, out double end)
    {
        timeline = null;
        start = end = 0;
        if (!HasRendezvousPlan || body != rendezvousBody ||
            rendezvousPlan.Goal.Mode != RendezvousPlanner.ArrivalMode.Intercept)
            return false;
        timeline = rendezvousPlan.Prediction;
        end = rendezvousPlan.ArrivalSeconds;
        start = System.Math.Clamp(bodyRuntimeCoordinator.SimulationTimeSeconds - rendezvousEpoch, 0, end);
        return true;
    }

    private void FinishRendezvous(RendezvousOutcome outcome, string message)
    {
        if (!HasRendezvousPlan)
            return;
        if (rendezvousBody) rendezvousBody.LogCommand("Rendezvous "+outcome);
        // Suppress ClearNode's cancellation notification when reporting an actual outcome.
        HasRendezvousPlan = false;
        ClearNode();
        RendezvousEnded?.Invoke(outcome, message);
    }

    private void OnSatelliteCollision(NBody a, NBody b, double3 position)
    {
        if (!HasRendezvousPlan)
            return;
        bool isPlannedPair = (a == rendezvousBody && b == rendezvousTarget) ||
                             (b == rendezvousBody && a == rendezvousTarget);
        if (isPlannedPair && rendezvousPlan.Goal.Mode == RendezvousPlanner.ArrivalMode.Intercept)
            FinishRendezvous(RendezvousOutcome.Succeeded, "Impact confirmed. Target cleared.");
        else if (a == rendezvousBody || b == rendezvousBody || a == rendezvousTarget || b == rendezvousTarget)
            FinishRendezvous(RendezvousOutcome.Failed, "Rendezvous failed: a satellite was lost in a collision.");
    }

    // Called on the physics clock, including powered flight and the final coast.
    internal void ValidateRendezvousFlight(double time, List<NBody> bodies,
        double3[] positions, double3[] velocities)
    {
        if (!HasRendezvousPlan)
            return;

        int controlledIndex = bodies.IndexOf(rendezvousBody);
        int targetIndex = bodies.IndexOf(rendezvousTarget);
        if (rendezvousBody == null || rendezvousTarget == null || controlledIndex < 0 || targetIndex < 0 ||
            bodyRuntimeCoordinator.IsPendingRemoval(rendezvousBody) ||
            bodyRuntimeCoordinator.IsPendingRemoval(rendezvousTarget))
        {
            FinishRendezvous(RendezvousOutcome.Failed, "Rendezvous failed: a satellite is no longer available.");
            return;
        }

        double age = time - rendezvousEpoch;
        var plan = rendezvousPlan;
        double contactDistanceMeters = (System.Math.Max(0, rendezvousBody.radius) +
                                       System.Math.Max(0, rendezvousTarget.radius)) * SimulationUnits.MetersPerUnit;
        if (System.Math.Abs(contactDistanceMeters - plan.Goal.ContactDistanceMeters) > 1e-5 ||
            bodyService?.CentralBody == null ||
            PhysicsConstants.GDouble * bodyService.CentralBody.TotalMassKilograms != plan.Mu)
        {
            FinishRendezvous(RendezvousOutcome.Failed, "Flight configuration changed; rebuild the rendezvous plan.");
            return;
        }

        if (age >= plan.ArrivalSeconds)
        {
            bool arrived = plan.Goal.IsSatisfied(
                positions[controlledIndex], velocities[controlledIndex], positions[targetIndex], velocities[targetIndex],
                plan.Mu, plan.ArrivalDistanceTolerance, plan.ArrivalSpeedTolerance);
            FinishRendezvous(arrived ? RendezvousOutcome.Succeeded : RendezvousOutcome.Failed,
                arrived ? "Rendezvous arrival verified. Target cleared." : "Rendezvous failed: arrival requirements were not met.");
            return;
        }
        if (!plan.Prediction.TrySample(age, out var expected) ||
            !plan.MatchesFlight(expected,
                positions[controlledIndex], velocities[controlledIndex], positions[targetIndex], velocities[targetIndex]))
            FinishRendezvous(RendezvousOutcome.Failed,
                "Flight diverged from the validated approach; remaining burns canceled. Build a fresh plan.");
    }

    internal double RendezvousArrivalTime => HasRendezvousPlan
        ? rendezvousEpoch + rendezvousPlan.ArrivalSeconds
        : double.PositiveInfinity;
    public int RendezvousBurnsRemaining => HasRendezvousPlan ? rendezvousQueue.Count + (HasNode ? 1 : 0) : 0;

    public ManeuverNode[] GetRendezvousSchedule()
    {
        if (!HasRendezvousPlan || CurrentNode == null)
            return System.Array.Empty<ManeuverNode>();
        var nodes = new List<ManeuverNode> { CurrentNode };
        nodes.AddRange(rendezvousQueue);
        return nodes.ToArray();
    }

    public bool TryScheduleRendezvousPlan(NBody body, NBody target, RendezvousPlanner.Result plan, double epoch)
    {
        bool replacingPlan = HasRendezvousPlan && bodyRuntimeCoordinator != null &&
            !bodyRuntimeCoordinator.IsNodeBurnInProgress;
        if ((HasNode && !replacingPlan) || body == null || bodyRuntimeCoordinator == null ||
            trajectoryRenderer == null || trajectoryRenderer.trackedBody != body)
            return false;
        if (target == null || target == body || plan == null || !plan.Success ||
            body.Onboard.Count!=0 || target.Onboard.Count!=0)
            return false;

        int minimumBurnCount = plan.Goal.Mode == RendezvousPlanner.ArrivalMode.Intercept ? 1 : 2;
        if (plan.Burns.Length < minimumBurnCount || plan.Burns.Length > 4 || body.isThrusting ||
            epoch + plan.Burns[0].Start <= bodyRuntimeCoordinator.SimulationTimeSeconds + 5)
            return false;
        if (!plan.CoastReference.TrySample(bodyRuntimeCoordinator.SimulationTimeSeconds - epoch, out var current) ||
            !plan.MatchesFlight(current, body.state.position, body.state.velocity, target.state.position, target.state.velocity))
            return false;

        if (UsesGroundQueue)
            return context.Uplinks.QueueGuidance(body,target,plan,epoch,replacingPlan ? RendezvousArrivalTime : 0);
        return InstallSchedule(body,target,plan,epoch,replacingPlan);
    }

    private bool InstallSchedule(NBody body,NBody target,RendezvousPlanner.Result plan,double epoch,bool replacingPlan)
    {
        var nodes = new List<ManeuverNode>();
        foreach (var burn in plan.Burns)
        {
            if (!plan.Prediction.TrySample(burn.Start, out var sample))
                return false;
            nodes.Add(new ManeuverNode
            {
                targetBody = body,
                burnTime = epoch + burn.Start,
                duration = burn.Duration,
                burnType = burn.Type,
                isFinalized = true,
                position = sample.A.ToVector3(),
                usesVectorDirection = burn.UsesVectorDirection,
                vectorDirectionWorld = burn.VectorDirectionWorld.ToVector3(),
                pinnedWorldPosition = sample.A.ToVector3(),
                isPinned = true,
                trajectorySnapshot = new List<Vector3>()
            });
        }
        // Keep the old queue intact until the replacement has been completely
        // validated and converted to executable nodes.
        if (replacingPlan)
            ClearNode();
        thrustController?.StopForwardThrust();
        context.Scenarios?.Modified();
        HasRendezvousPlan = true;
        body.LogCommand($"Rendezvous scheduled / {nodes.Count} burns");
        rendezvousPlan = plan;
        rendezvousEpoch = epoch;
        rendezvousBody = body;
        rendezvousTarget = target;
        rendezvousBody.FlightConfigurationChanged += OnRendezvousConfigurationChanged;
        rendezvousTarget.FlightConfigurationChanged += OnRendezvousConfigurationChanged;
        foreach (var node in nodes)
            rendezvousQueue.Enqueue(node);
        AdvanceRendezvousPlan();
        return true;
    }

    private void AdvanceRendezvousPlan()
    {
        if (CurrentNode != null)
            visualController?.DestroyVisual(CurrentNode);
        CurrentNode = rendezvousQueue.Count > 0 ? rendezvousQueue.Dequeue() : null;
        if (CurrentNode == null)
        {
            // The live orbit now covers the final coast. Keep arrival validation active.
            trajectoryRenderer?.ClearPlannedManeuver();
            uiController?.ClearManeuverFeedback();
            RefreshSetupNodeButtonState();
            return;
        }
        // The next burn's preview starts at that burn. The completed transfer coast
        // is now represented by the actual orbit and must not remain as a duplicate.
        trajectoryRenderer?.ClearPreview();
        previewController?.Clear();
        trajectoryRenderer?.ShowRendezvousPlan(rendezvousPlan.Prediction,
            (double)CurrentNode.burnTime - rendezvousEpoch, rendezvousPlan.ArrivalSeconds);
        visualController?.SetupNodeVisuals(CurrentNode, isPreview: false, manager: this);
        uiController?.SetEditingEnabled(false);
        RefreshSetupNodeButtonState();
        // Rendezvous owns the queued burns and reports their state in its plan readout.
        // The ordinary single-node instruction is misleading for this sequence.
        uiController?.ClearManeuverFeedback();
        uiRoot?.RefreshFlightUi();
    }

    private void OnRendezvousConfigurationChanged(NBody body) =>
        FinishRendezvous(RendezvousOutcome.Failed, "Flight configuration changed; rebuild the rendezvous plan.");

}
