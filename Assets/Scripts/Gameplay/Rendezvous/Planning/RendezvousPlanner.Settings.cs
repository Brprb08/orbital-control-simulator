using System;

public static partial class RendezvousPlanner
{
    /// <summary>Immutable worker snapshot; never reads a Unity object off-thread.</summary>
    public sealed class Settings
    {
        public readonly double MinHorizon, MaxHorizon;
        public readonly int ScalarCandidates, VectorCandidates, ExplicitVectorCandidates;
        public readonly int ScalarIterations, VectorIterations, FuelIterations;
        public readonly double BalancedWaitCost, StartSoonerWaitCost;
        public readonly double MaxBurnDeltaV, MaxVectorDeltaV, MaxBurnDuration;
        public readonly double OptimizerDistance, OptimizerSpeed, ValidationDistance, ValidationSpeed;
        public readonly ArrivalGoal Goal;
        public static Settings Default => new Settings(86400, 172800, 3, 4, 8, 14, 10, 1, 25, 100, 5000, 6000, 1800, 100, .1, 200, .2);

        public Settings(double minHorizon, double maxHorizon, int scalarCandidates, int vectorCandidates, int explicitVectorCandidates, int scalarIterations, int vectorIterations, int fuelIterations, double balancedWaitCost, double startSoonerWaitCost, double maxBurnDeltaV, double maxVectorDeltaV, double maxBurnDuration, double optimizerDistance, double optimizerSpeed, double validationDistance, double validationSpeed, ArrivalGoal goal = default)
        {
            double horizonLimit = TrajectoryMatchedPredictor.MaxEncounterHorizonSeconds - 60;
            MinHorizon = Math.Clamp(double.IsFinite(minHorizon) ? minHorizon : 86400, 3600, horizonLimit);
            MaxHorizon = Math.Clamp(double.IsFinite(maxHorizon) ? maxHorizon : horizonLimit, MinHorizon, horizonLimit);
            ScalarCandidates = Math.Clamp(scalarCandidates, 1, 16);
            VectorCandidates = Math.Clamp(vectorCandidates, 1, 16);
            ExplicitVectorCandidates = Math.Clamp(explicitVectorCandidates, 1, 24);
            ScalarIterations = Math.Clamp(scalarIterations, 1, 32);
            VectorIterations = Math.Clamp(vectorIterations, 1, 32);
            FuelIterations = Math.Clamp(fuelIterations, 0, 8);
            BalancedWaitCost = Math.Max(0, double.IsFinite(balancedWaitCost) ? balancedWaitCost : 25);
            StartSoonerWaitCost = Math.Max(0, double.IsFinite(startSoonerWaitCost) ? startSoonerWaitCost : 100);
            MaxBurnDeltaV = Math.Max(1, double.IsFinite(maxBurnDeltaV) ? maxBurnDeltaV : 5000);
            MaxVectorDeltaV = Math.Max(1, double.IsFinite(maxVectorDeltaV) ? maxVectorDeltaV : 6000);
            MaxBurnDuration = Math.Max(.02, double.IsFinite(maxBurnDuration) ? maxBurnDuration : 1800);
            OptimizerDistance = Math.Max(.01, double.IsFinite(optimizerDistance) ? optimizerDistance : 100);
            OptimizerSpeed = Math.Max(.001, double.IsFinite(optimizerSpeed) ? optimizerSpeed : .1);
            ValidationDistance = Math.Max(OptimizerDistance, double.IsFinite(validationDistance) ? validationDistance : 200);
            ValidationSpeed = Math.Max(OptimizerSpeed, double.IsFinite(validationSpeed) ? validationSpeed : .2);
            Goal = goal;
        }

        // Burn duration and thrust still bound the deliverable impulse.
        public Settings WithoutFuelBudget() => new Settings(MinHorizon, MaxHorizon, ScalarCandidates,
            VectorCandidates, ExplicitVectorCandidates, ScalarIterations, VectorIterations, FuelIterations,
            BalancedWaitCost, StartSoonerWaitCost, double.MaxValue, double.MaxValue, MaxBurnDuration,
            OptimizerDistance, OptimizerSpeed, ValidationDistance, ValidationSpeed, Goal);

        public Settings WithGoal(ArrivalGoal goal) => new Settings(MinHorizon, MaxHorizon, ScalarCandidates, VectorCandidates, ExplicitVectorCandidates, ScalarIterations, VectorIterations, FuelIterations, BalancedWaitCost, StartSoonerWaitCost, MaxBurnDeltaV, MaxVectorDeltaV, MaxBurnDuration, OptimizerDistance, OptimizerSpeed, ValidationDistance, ValidationSpeed, goal);
    }
}
