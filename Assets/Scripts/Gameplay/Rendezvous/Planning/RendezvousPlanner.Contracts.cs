using System;
using System.Threading;
using Unity.Mathematics;
using Burn = TrajectoryMatchedPredictor.EncounterBurn;
using Timeline = TrajectoryMatchedPredictor.EncounterTimeline;

public sealed partial class RendezvousPlanner
{
    public enum TimingPreference
    {
        SaveFuel,
        Balanced,
        StartSooner,
        FastestArrival
    }

    public enum ArrivalMode
    {
        Center,
        Safe,
        Waypoint,
        Intercept
    }

    public enum WaypointDirection
    {
        Prograde,
        Retrograde,
        RadialOut,
        RadialIn,
        Normal,
        AntiNormal
    }

    public readonly struct ArrivalGoal
    {
        public readonly ArrivalMode Mode;
        public readonly WaypointDirection Direction;
        public readonly double DistanceMeters, ContactDistanceMeters;
        public ArrivalGoal(ArrivalMode mode, WaypointDirection direction, double distanceMeters, double contactDistanceMeters)
        {
            if (!double.IsFinite(distanceMeters))
                throw new ArgumentOutOfRangeException(nameof(distanceMeters), "Arrival distance must be finite.");
            if (!double.IsFinite(contactDistanceMeters))
                throw new ArgumentOutOfRangeException(nameof(contactDistanceMeters), "Contact distance must be finite.");
            Mode = mode;
            Direction = direction;
            DistanceMeters = Math.Max(0, distanceMeters);
            ContactDistanceMeters = Math.Max(0, contactDistanceMeters);
        }

        public double ClearanceMeters => Mode switch
        {
            ArrivalMode.Center => ContactDistanceMeters + .1,
            ArrivalMode.Safe => ContactDistanceMeters + 10,
            ArrivalMode.Waypoint => ContactDistanceMeters + Math.Min(10, Math.Max(0, DistanceMeters - ContactDistanceMeters) * .5),
            _ => 0
        };

        public double PositionTolerance(double configured) => Mode switch
        {
            ArrivalMode.Intercept => Math.Min(configured, ContactDistanceMeters),
            ArrivalMode.Safe or ArrivalMode.Waypoint => Math.Min(configured,
                Math.Clamp(Math.Min(DistanceMeters * .1, (DistanceMeters - ClearanceMeters) * .5), .1, 50)),
            _ => configured
        };
        public double3 Offset(double3 targetPosition, double3 targetVelocity)
        {
            if (Mode != ArrivalMode.Safe && Mode != ArrivalMode.Waypoint)
                return double3.zero;
            double3 radial = math.normalizesafe(targetPosition);
            double3 normal = math.normalizesafe(math.cross(targetPosition, targetVelocity));
            double3 prograde = math.normalizesafe(targetVelocity);
            double3 direction = Direction switch
            {
                WaypointDirection.Retrograde => -prograde,
                WaypointDirection.RadialOut => radial,
                WaypointDirection.RadialIn => -radial,
                // Simulator Normal uses the opposite sign to r cross v.
                WaypointDirection.Normal => -normal,
                WaypointDirection.AntiNormal => normal,
                _ => prograde
            };
            return direction * (DistanceMeters / SimulationUnits.MetersPerUnit);
        }

        public double3 OffsetVelocity(double3 position, double3 velocity, double mu)
        {
            if (Mode != ArrivalMode.Safe && Mode != ArrivalMode.Waypoint)
                return double3.zero;
            double radius = math.length(position), speed = math.length(velocity);
            if (!(radius > 0) || !(speed > 0))
                return double3.zero;
            double3 radial = position / radius, prograde = velocity / speed;
            double3 acceleration = -mu * position / (radius * radius * radius);
            // Differentiate the unit directions so the waypoint moves with its orbital frame.
            double3 radialRate = (velocity - radial * math.dot(radial, velocity)) / radius;
            double3 progradeRate = (acceleration - prograde * math.dot(prograde, acceleration)) / speed;
            return (Direction switch
            {
                WaypointDirection.RadialOut => radialRate,
                WaypointDirection.RadialIn => -radialRate,
                WaypointDirection.Prograde => progradeRate,
                WaypointDirection.Retrograde => -progradeRate,
                _ => double3.zero
            }) * (DistanceMeters / SimulationUnits.MetersPerUnit);
        }

        public bool IsSatisfied(double3 a, double3 va, double3 b, double3 vb, double mu,
            double distanceTolerance, double speedTolerance) =>
            Mode != ArrivalMode.Intercept &&
            math.distance(a, b) * SimulationUnits.MetersPerUnit > ContactDistanceMeters &&
            math.length(a - b - Offset(b, vb)) * SimulationUnits.MetersPerUnit <= PositionTolerance(distanceTolerance) &&
            math.length(va - vb - OffsetVelocity(b, vb, mu)) * SimulationUnits.MetersPerUnit <= speedTolerance;
    }

    /// <summary>Small thread-safe progress snapshot; never invokes UI from the worker.</summary>
    public sealed class Progress
    {
        private int evaluations, seed, iteration;
        private string stage = "Searching";
        public string Stage => Volatile.Read(ref stage);
        public int Evaluations => Volatile.Read(ref evaluations);
        public int Seed => Volatile.Read(ref seed);
        public int Iteration => Volatile.Read(ref iteration);

        internal void BeginEvaluation() => Interlocked.Increment(ref evaluations);
        internal void SetStage(string value) => Volatile.Write(ref stage, value);
        internal void SetIteration(int seedNumber, int iterationNumber)
        {
            Volatile.Write(ref seed, seedNumber);
            Volatile.Write(ref iteration, iterationNumber);
        }
    }

    public sealed class Result
    {
        public string Message;
        // The first choice is this result; alternatives are independently validated.
        public Result[] Choices;
        // Complete validated pool, retained when the UI changes preference.
        public Result[] Candidates;
        public Burn[] Burns;
        public double[] BurnDeltaVs;
        internal int CompletedBeforeLoad;
        internal bool Phasing;
        public Timeline Prediction, CoastReference;
        public double ArrivalSeconds, SeparationMeters, RelativeSpeed, DeltaV, FuelKg;
        public ArrivalGoal Goal;
        public double Mu, ArrivalDistanceTolerance, ArrivalSpeedTolerance;
        public double FlightPositionTolerance, FlightSpeedTolerance;
        public bool MatchesFlight(TrajectoryMatchedPredictor.EncounterSample expected,
            double3 a, double3 va, double3 b, double3 vb) =>
            math.distance(expected.A, a) * SimulationUnits.MetersPerUnit <= FlightPositionTolerance &&
            math.distance(expected.B, b) * SimulationUnits.MetersPerUnit <= FlightPositionTolerance &&
            math.distance(expected.VA, va) * SimulationUnits.MetersPerUnit <= FlightSpeedTolerance &&
            math.distance(expected.VB, vb) * SimulationUnits.MetersPerUnit <= FlightSpeedTolerance;
        // Ideal impulsive orbit-change reference, not a timed rendezvous solution.
        public double HohmannOrbitChangeDeltaV = double.NaN;
        public bool Success => Burns != null;
    }

    public readonly struct Propulsion
    {
        public readonly float Thrust;
        public readonly double DryMass, FuelMass, Isp;
        public readonly bool Finite;
        public Propulsion(float thrust, double dry, double fuel, double isp, bool finite)
        {
            Thrust = thrust;
            DryMass = dry;
            FuelMass = fuel;
            Isp = isp;
            Finite = finite;
        }
    }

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
        public static Settings Default { get; } = new Settings(
            86400, 172800, 3, 4, 8, 14, 10, 1, 25, 100, 5000, 6000, 1800, 100, .1, 200, .2);

        public Settings(double minHorizon, double maxHorizon,
            int scalarCandidates, int vectorCandidates, int explicitVectorCandidates,
            int scalarIterations, int vectorIterations, int fuelIterations,
            double balancedWaitCost, double startSoonerWaitCost,
            double maxBurnDeltaV, double maxVectorDeltaV, double maxBurnDuration,
            double optimizerDistance, double optimizerSpeed, double validationDistance, double validationSpeed,
            ArrivalGoal goal = default)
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

        public Settings WithGoal(ArrivalGoal goal) => new Settings(MinHorizon, MaxHorizon, ScalarCandidates,
            VectorCandidates, ExplicitVectorCandidates, ScalarIterations, VectorIterations, FuelIterations,
            BalancedWaitCost, StartSoonerWaitCost, MaxBurnDeltaV, MaxVectorDeltaV, MaxBurnDuration,
            OptimizerDistance, OptimizerSpeed, ValidationDistance, ValidationSpeed, goal);
    }
}
