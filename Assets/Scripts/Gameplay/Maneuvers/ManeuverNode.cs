using UnityEngine;
using System.Collections.Generic;
using Unity.Mathematics;

/// <summary>
/// Represents a planned orbital maneuver for an NBody object.
/// 
/// Authoritative execution schedule:
/// - burnTime
/// - duration
///
/// Legacy/debug mirrors:
/// - burnStartStep
/// - burnStepCount
/// 
/// Runtime burn execution uses seconds so larger Unity fixed ticks can be split
/// safely around maneuver boundaries.
/// </summary>
public class ManeuverNode
{
    public Vector3 position;

    public double burnTime;

    // Net velocity change over the finite burn, including gravity (world units/s).
    // This legacy vector is not propulsive delta-v expenditure.
    public Vector3 deltaV;
    public double predictedPropulsiveDeltaVMetersPerSecond;
    internal double deliveredMps;
    internal ScheduledBurn guidance;
    internal double ignitionErrorDegrees;
    internal double3 predictionSeedForward, predictedPostBurnForward;
    // Preserve the requested duration for plan comparisons and transfer validation.
    internal double? earlyCutoff;
    internal double CompletionTime => earlyCutoff ?? ManeuverBurnMath.GetBurnEndTime(this);
    internal string batch;
    internal int leg;
    internal bool moreInBatch;
    internal void RecordCompletion()
    {
        if (!targetBody) return;
        if (batch!=null) targetBody.CompleteBatch(this);
        string label=usesVectorDirection ? "Vector" : burnType.ToDisplayName();
        string reason = targetBody.HasUsableThrust ? "" :
            targetBody.EffectiveThrustNewtons <= 0 ? " / no thrust" : " / tank empty";
        targetBody.LogCommand($"{label} ended / {deliveredMps:N3} m/s delivered" + reason, CompletionTime);
    }
    public double predictedFuelUsedKg;
    public bool insufficientPropellant;

    public GameObject marker;
    public NBody targetBody;

    public double duration;

    public bool isFinalized;
    public BurnType burnType;
    // Planner-only vector command. Manual nodes continue to use burnType.
    public bool usesVectorDirection;
    public Vector3 vectorDirectionWorld;

    // A later manual node starts from the preceding burn's predicted end state.
    public bool hasPredictionSeed;
    public double predictionSeedTime;
    public double3 predictionSeedPosition;
    public double3 predictionSeedVelocity;
    public double predictionSeedMassKg;
    public double predictionSeedFuelKg;
    public bool hasPredictedPostBurnState;
    public double predictedBurnEndTime;
    public double3 predictedPostBurnPosition;
    public double3 predictedPostBurnVelocity;
    public double predictedPostBurnMassKg;
    public double predictedPostBurnFuelKg;

    public List<Vector3> trajectorySnapshot;
    public double snapshotStartTime;
    public float snapshotDeltaTime;
    // Fixed at snapshot request time, before any asynchronous result arrives.
    public double snapshotMu;
    public double3 snapshotPosition;
    public double3 snapshotVelocity;

    public bool isPinned;
    public Vector3 pinnedWorldPosition;

    // Capped legacy debug mirrors; execution uses burnTime and duration.
    public int burnStartStep;
    public int burnStepCount;
}
