using System;
using System.Threading;
using Unity.Mathematics;
using Burn = TrajectoryMatchedPredictor.EncounterBurn;
using Timeline = TrajectoryMatchedPredictor.EncounterTimeline;

public static partial class RendezvousPlanner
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
            ArrivalMode.Safe or ArrivalMode.Waypoint => Math.Min(configured, Math.Max(.1, Math.Min(50, Math.Min(DistanceMeters * .1, (DistanceMeters - ClearanceMeters) * .5)))),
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
            return direction * (DistanceMeters / 10000.0);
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
            }) * (DistanceMeters / 10000.0);
        }

        public bool IsSatisfied(double3 a, double3 va, double3 b, double3 vb, double mu, double distanceTolerance, double speedTolerance) => Mode != ArrivalMode.Intercept && math.distance(a, b) * 10000 > ContactDistanceMeters && math.length(a - b - Offset(b, vb)) * 10000 <= PositionTolerance(distanceTolerance) && math.length(va - vb - OffsetVelocity(b, vb, mu)) * 10000 <= speedTolerance;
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
        public bool MatchesFlight(TrajectoryMatchedPredictor.EncounterSample expected, double3 a, double3 va, double3 b, double3 vb) => math.distance(expected.A, a) * 10000 <= FlightPositionTolerance && math.distance(expected.B, b) * 10000 <= FlightPositionTolerance && math.distance(expected.VA, va) * 10000 <= FlightSpeedTolerance && math.distance(expected.VB, vb) * 10000 <= FlightSpeedTolerance;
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

    private sealed class Trial
    {
        public Burn[] Burns;
        public double[] Residual;
        public double Cost, Fuel, Dv, End;
        public double[] DeltaVs;
        public double[] Parameters;
    }
}
