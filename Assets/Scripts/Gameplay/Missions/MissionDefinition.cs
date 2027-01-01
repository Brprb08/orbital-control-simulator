using System;
using Unity.Mathematics;

/// <summary>Mission rules and starting conditions. Distances are altitudes in km, speeds in m/s.</summary>
public sealed class MissionDefinition
{
    public enum Difficulty { Easy, Normal, Hard }
    public const int Goal = 1000, Floor = 250, DryMass = 600, Thrust = 10000, Isp = 350;
    // Flight numbers appear in guides and saved progress. Append new tasks here,
    // then choose their teaching order in the mission picker.
    public enum Objective
    {
        Apogee, Circularize, Descend, Trim, Reshape, Widen, Climb, Period, Tilt, TimedOrbit,
        Realign, Transfer, Shape, Switchback, Phase, Pursuit, DropIn, Crossing, FillTheGaps,
        DeadAir, CloseCall, KnockOnEffect, LastWindow, Recovery, LongExposure, InclinedArrival
    }
    public enum Measurement { Altitude, Period, Inclination, Eccentricity, Rendezvous, Coverage, Separation }
    public bool IsCoverage => Measure == Measurement.Coverage;
    public bool IsEncounter => Measure == Measurement.Separation;
    public Measurement Measure => Task switch
    {
        Objective.Period or Objective.TimedOrbit or Objective.LongExposure => Measurement.Period,
        Objective.Tilt => Measurement.Inclination,
        Objective.Phase or Objective.Pursuit or Objective.DropIn or Objective.Crossing or Objective.InclinedArrival => Measurement.Rendezvous,
        Objective.Shape => Measurement.Eccentricity,
        Objective.FillTheGaps or Objective.DeadAir => Measurement.Coverage,
        Objective.CloseCall or Objective.KnockOnEffect or Objective.LastWindow => Measurement.Separation,
        _ => Measurement.Altitude
    };
    public static readonly int Count = Enum.GetValues(typeof(Objective)).Length;
    public readonly Objective Task;
    internal readonly MissionRules Rules;
    public int Number => (int)Task + 1;
    public int Target => Task switch
    {
        Objective.Recovery => 1100,
        Objective.Realign => 800,
        Objective.Switchback => 1600,
        Objective.Phase or Objective.DropIn or Objective.InclinedArrival => 700,
        Objective.Pursuit => (int)ByLevel(800, 1000, 1200),
        Objective.Crossing => (int)ByLevel(1000, 1100, 1200),
        Objective.Transfer => 1200,
        Objective.Descend => 400,
        Objective.Trim => 700,
        Objective.FillTheGaps or Objective.DeadAir => FillTheGaps.Target(Level),
        Objective.CloseCall or Objective.KnockOnEffect or Objective.LastWindow => (int)ByLevel(500, 1000, 1800),
        Objective.Reshape => 800,
        _ => Goal
    };
    internal int CoverageTarget => Task == Objective.KnockOnEffect ? (int)ByLevel(96, 98, 100) : FillTheGaps.Target(Level);
    // Total delivered delta-v on the threatened spacecraft, across all command paths.
    internal int AvoidanceBudget => (int)ByLevel(8, 4, 2);

    public int LowTarget => Task switch
    {
        Objective.Recovery => 500,
        Objective.Realign => 600,
        Objective.Switchback => 400,
        Objective.Transfer => 800,
        Objective.Trim => 400,
        Objective.Reshape => 600,
        Objective.Widen => 300,
        _ => Target
    };
    public bool Elliptical => LowTarget != Target;
    public bool AltitudeGoal => Measure == Measurement.Altitude;
    public bool CheckPerigee => AltitudeGoal && Task != Objective.Apogee;
    public string Unit => Measure switch
    {
        Measurement.Period => "s",
        Measurement.Inclination => "°",
        Measurement.Eccentricity => "",
        Measurement.Coverage => "%",
        Measurement.Separation => "m",
        _ => "km"
    };
    public double MetricTarget => Task switch
    {
        Objective.Period => 6000,
        Objective.TimedOrbit => 5700,
        Objective.LongExposure => 6300,
        Objective.Tilt => 3,
        Objective.Shape => .05,
        _ => Target
    };
    public double Metric(OrbitalParameters orbit) => Measure switch
    {
        Measurement.Period => orbit.orbitalPeriod,
        Measurement.Inclination => orbit.inclination,
        Measurement.Eccentricity => orbit.eccentricity,
        _ => throw new InvalidOperationException("Altitude goals use both apsides.")
    };
    public string Title => Task switch
    {
        Objective.Circularize => "Round It Out",
        Objective.Descend => "Coming Down",
        Objective.Trim => "Clip the Peak",
        Objective.Reshape => "Split the Difference",
        Objective.Widen => "Stretch the Orbit",
        Objective.Climb => "All the Way Up",
        Objective.Period => "Like Clockwork",
        Objective.Tilt => "Change of Plane",
        Objective.TimedOrbit => "On Schedule",
        Objective.Realign => "Equator Express",
        Objective.Switchback => "Switchback",
        Objective.Phase => "Close Company",
        Objective.Pursuit => "Up to Speed",
        Objective.DropIn => "Drop In",
        Objective.Crossing => "Crossing Paths",
        Objective.Transfer => "Beyond the Rings",
        Objective.Shape => "Shape by Ratio",
        Objective.FillTheGaps => "Fill the Gaps",
        Objective.DeadAir => "Dead Air",
        Objective.CloseCall => "Close Call",
        Objective.KnockOnEffect => "Knock-on Effect",
        Objective.LastWindow => "Last Window",
        Objective.Recovery => "One Chance",
        Objective.LongExposure => "Long Exposure",
        Objective.InclinedArrival => "Inclined Arrival",
        _ => "A Little Higher"
    };
    public readonly Difficulty Level;
    public readonly int Perigee, Apogee, Fuel;
    public readonly double Tolerance;
    public readonly double StartAnomaly;
    public bool Finite => Fuel > 0;
    public double Budget => Isp * PhysicsConstants.StandardGravityMetersPerSecondSquared * Math.Log(1 + (double)Fuel / DryMass);

    public MissionDefinition(Difficulty level, Objective task = Objective.Apogee)
        : this(level, task, task switch
        {
            Objective.FillTheGaps or Objective.DeadAir => FillTheGaps.Rules(3, 3, 700, 55, 1, task == Objective.DeadAir, level),
            Objective.CloseCall or Objective.KnockOnEffect or Objective.LastWindow => EncounterFlight.Rules(task),
            _ => MissionRules.Training
        }) { }

    internal MissionDefinition(Difficulty level, Objective task, MissionRules rules)
    {
        Rules = rules ?? throw new ArgumentNullException(nameof(rules));
        Level = level;
        Task = task;
        if (IsCoverage)
        {
            if (!rules.Constellation.HasValue) throw new ArgumentException("A coverage mission needs a fleet.", nameof(rules));
            if (rules.Constellation.Value.TotalSatellites > FillTheGaps.Capacity(level, task == Objective.DeadAir))
                throw new ArgumentException("Too many satellites for this difficulty.", nameof(rules));
            Perigee = Apogee = FillTheGaps.Altitude(rules.Constellation.Value);
            return;
        }
        if (IsEncounter)
        {
            Fuel = 100;
            Perigee = Apogee = rules.Constellation is { } design ? FillTheGaps.Altitude(design) : 622;
            return;
        }
        int initialCount = rules.Constellation?.TotalSatellites ?? 1;
        if (initialCount + (IsRendezvous ? 1 : 0) > rules.SatelliteLimit)
            throw new ArgumentException("Starting spacecraft exceed the mission limit.", nameof(rules));
        (Perigee, Apogee, Tolerance, Fuel, StartAnomaly) = (task, level) switch
        {
            (Objective.Apogee, Difficulty.Easy) => (400, 400, 50, 0, 0d),
            (Objective.Apogee, Difficulty.Normal) => (350, 500, 20, 46, -Math.PI / 6),
            (Objective.Apogee, Difficulty.Hard) => (300, 600, 10, 24, Math.PI),
            (Objective.Circularize, Difficulty.Easy) => (600, 1000, 50, 0, Math.PI),
            (Objective.Circularize, Difficulty.Normal) => (400, 1000, 20, 42, 5 * Math.PI / 6),
            (Objective.Circularize, Difficulty.Hard) => (300, 1000, 10, 36, 0d),
            (Objective.Descend, Difficulty.Easy) => (600, 1000, 50, 0, Math.PI),
            (Objective.Descend, Difficulty.Normal) => (700, 1000, 20, 54, 5 * Math.PI / 6),
            (Objective.Descend, Difficulty.Hard) => (1000, 1000, 10, 62, 0d),
            (Objective.Trim, Difficulty.Easy) => (400, 900, 40, 0, 0d),
            (Objective.Trim, Difficulty.Normal) => (400, 950, 15, 18, -Math.PI / 6),
            (Objective.Trim, Difficulty.Hard) => (400, 1000, 5, 15, Math.PI),
            (Objective.Reshape, Difficulty.Easy) => (450, 950, 40, 0, Math.PI),
            (Objective.Reshape, Difficulty.Normal) => (400, 1000, 15, 25, 5 * Math.PI / 6),
            (Objective.Reshape, Difficulty.Hard) => (300, 1000, 5, 26, 0d),
            (Objective.Widen, Difficulty.Easy) => (400, 900, 30, 0, 0d),
            (Objective.Widen, Difficulty.Normal) => (500, 800, 15, 24, Math.PI),
            (Objective.Widen, Difficulty.Hard) => (650, 650, 5, 36, 0d),
            (Objective.Climb, Difficulty.Easy) => (600, 600, 40, 0, 0d),
            (Objective.Climb, Difficulty.Normal) => (400, 550, 15, 60, -Math.PI / 6),
            (Objective.Climb, Difficulty.Hard) => (300, 600, 5, 56, Math.PI),
            (Objective.Period, Difficulty.Easy) => (400, 400, 30, 0, 0d),
            (Objective.Period, Difficulty.Normal) => (350, 550, 10, 38, -Math.PI / 6),
            (Objective.Period, Difficulty.Hard) => (300, 600, 3, 30, Math.PI),
            (Objective.Tilt, Difficulty.Easy) => (400, 400, .3, 0, 0d),
            (Objective.Tilt, Difficulty.Normal) => (400, 1000, .15, 78, 5 * Math.PI / 6),
            (Objective.Tilt, Difficulty.Hard) => (300, 2000, .05, 65, 0d),
            (Objective.TimedOrbit, Difficulty.Easy) => (600, 750, 25, 0, 5 * Math.PI / 6),
            (Objective.TimedOrbit, Difficulty.Normal) => (650, 850, 8, 28, 2 * Math.PI / 3),
            (Objective.TimedOrbit, Difficulty.Hard) => (650, 1000, 3, 31, 0d),
            (Objective.Realign, Difficulty.Easy) => (500, 1000, 35, 0, 5 * Math.PI / 6),
            (Objective.Realign, Difficulty.Normal) => (400, 1200, 15, 98, 2 * Math.PI / 3),
            (Objective.Realign, Difficulty.Hard) => (300, 1800, 8, 135, 0d),
            (Objective.Switchback, Difficulty.Easy) => (550, 1000, 35, 0, -Math.PI / 6),
            (Objective.Switchback, Difficulty.Normal) => (600, 900, 15, 148, -Math.PI / 3),
            (Objective.Switchback, Difficulty.Hard) => (700, 800, 8, 153, Math.PI),
            (Objective.Pursuit, Difficulty.Easy) => (500, 500, 25, 0, 0d),
            (Objective.Pursuit, Difficulty.Normal) => (500, 500, 12, 55, 0d),
            (Objective.Pursuit, Difficulty.Hard) => (500, 500, 5, 70, 0d),
            (Objective.DropIn, Difficulty.Easy) => (1100, 1100, 25, 0, 0d),
            (Objective.DropIn, Difficulty.Normal) => (1300, 1300, 12, 62, 0d),
            (Objective.DropIn, Difficulty.Hard) => (1500, 1500, 5, 77, 0d),
            (Objective.Crossing, Difficulty.Easy) => (700, 700, 25, 0, 0d),
            (Objective.Crossing, Difficulty.Normal) => (700, 700, 12, 85, 0d),
            (Objective.Crossing, Difficulty.Hard) => (700, 700, 5, 107, 0d),
            (Objective.Phase, Difficulty.Easy) => (700, 700, 25, 0, 0d),
            (Objective.Phase, Difficulty.Normal) => (700, 700, 12, 19, 0d),
            (Objective.Phase, Difficulty.Hard) => (700, 700, 5, 26, 0d),
            (Objective.Transfer, Difficulty.Easy) => (600, 600, 40, 0, 0d),
            (Objective.Transfer, Difficulty.Normal) => (400, 600, 15, 55, -Math.PI / 6),
            (Objective.Transfer, Difficulty.Hard) => (300, 500, 5, 61, Math.PI),
            (Objective.Shape, Difficulty.Easy) => (500, 500, .005, 0, 0d),
            (Objective.Shape, Difficulty.Normal) => (400, 600, .002, 29, -Math.PI / 6),
            (Objective.Shape, Difficulty.Hard) => (300, 600, .0005, 20, Math.PI),
            (Objective.Recovery, Difficulty.Easy) => (200, 1100, 35, 0, 2 * Math.PI / 3),
            (Objective.Recovery, Difficulty.Normal) => (140, 1100, 12, 25, 5 * Math.PI / 6),
            (Objective.Recovery, Difficulty.Hard) => (80, 1100, 4, 22, 17 * Math.PI / 18),
            (Objective.LongExposure, Difficulty.Easy) => (400, 850, 25, 0, -Math.PI / 6),
            (Objective.LongExposure, Difficulty.Normal) => (350, 1150, 8, 32, -Math.PI / 3),
            (Objective.LongExposure, Difficulty.Hard) => (300, 1800, 3, 29, Math.PI),
            (Objective.InclinedArrival, Difficulty.Easy) => (1100, 1100, 25, 0, 0d),
            (Objective.InclinedArrival, Difficulty.Normal) => (1300, 1300, 12, 116, 0d),
            (Objective.InclinedArrival, Difficulty.Hard) => (1500, 1500, 5, 129, 0d),
            _ => throw new ArgumentOutOfRangeException(nameof(level))
        };
    }

    public bool HasPlaneGoal => Task is Objective.Realign or Objective.Switchback;
    public double InitialTilt => Task switch
    {
        Objective.Realign => ByLevel(1.5, 2.5, 3),
        Objective.Crossing => ByLevel(1, 1.5, 2),
        _ => 0
    };
    public double TargetTilt => Task == Objective.Switchback ? 4 : 0;
    public double TiltTolerance => ByLevel(.3, .15, .08);
    public bool ChecksShape => Task is Objective.TimedOrbit or Objective.LongExposure;
    public double TargetEccentricity => Task == Objective.LongExposure ? .06 : 0;
    public double ShapeTolerance => ByLevel(.006, .002, .0008);
    public double RelayTilt => Task == Objective.InclinedArrival ? ByLevel(1, 1.5, 2) : 0;
    public bool IsRendezvous => Measure == Measurement.Rendezvous;
    // Initial lead = transfer angle minus Relay travel, plus drift before departure.
    // Leave about 2 km along track to avoid contact during the match.
    public double PhaseDegrees => Task switch
    {
        Objective.Pursuit => ByLevel(6.30468, 11.90631, 20.03226),
        Objective.DropIn => ByLevel(-8.82057, -15.73564, -26.27232),
        Objective.Crossing => ByLevel(16.40344, 21.52475, 26.48338),
        Objective.InclinedArrival => ByLevel(-23.25874, -35.08835, -47.04443),
        _ => ByLevel(3, -6, 18)
    };
    public double SpeedLimit => ByLevel(12, 8, 4);
    public const int HoldSeconds = 30;

    private double ByLevel(double easy, double normal, double hard) =>
        Level == Difficulty.Easy ? easy : Level == Difficulty.Normal ? normal : hard;

    public void TargetState(double radius, double mu, out double3 position, out double3 velocity)
    {
        double r = radius + Target / SimulationUnits.KilometersPerUnit;
        double angle = PhaseDegrees * Math.PI / 180;
        double c = Math.Cos(angle), s = Math.Sin(angle);
        double tilt = RelayTilt * Math.PI / 180;
        var along = new double3(0, Math.Sin(tilt), Math.Cos(tilt));
        position = r * (new double3(c, 0, 0) + along * s);
        velocity = Math.Sqrt(mu / r) * (new double3(-s, 0, 0) + along * c);
    }

    public void InitialState(double radius, double mu, out double3 position, out double3 velocity)
    {
        double rp = radius + Perigee / SimulationUnits.KilometersPerUnit;
        double ra = radius + Apogee / SimulationUnits.KilometersPerUnit;
        double e = (ra - rp) / (ra + rp);
        double p = rp * (1 + e);
        double c = Math.Cos(StartAnomaly), s = Math.Sin(StartAnomaly);
        // Put the nodes on the apsides so the plane can be corrected at low speed.
        double tilt = InitialTilt * Math.PI / 180;
        var along = new double3(0, Math.Sin(tilt), Math.Cos(tilt));
        position = (new double3(c, 0, 0) + along * s) * (p / (1 + e * c));
        velocity = (new double3(-s, 0, 0) + along * (e + c)) * Math.Sqrt(mu / p);
    }

    public double Error(double apogee, double perigee, OrbitalParameters orbit = default) =>
        !AltitudeGoal ? Math.Abs(Metric(orbit) - MetricTarget) :
        Math.Max(Math.Abs(apogee - Target), CheckPerigee ? Math.Abs(perigee - LowTarget) : 0);

    public bool MeetsGoal(double apogee, double perigee, OrbitalParameters orbit = default)
    {
        if (IsRendezvous || IsCoverage || IsEncounter || !double.IsFinite(perigee) || !double.IsFinite(apogee) ||
            perigee < Floor || perigee > apogee) return false;
        if ((!AltitudeGoal || HasPlaneGoal) && (!orbit.isValid || !float.IsFinite(orbit.orbitalPeriod) || orbit.orbitalPeriod <= 0)) return false;
        if (HasPlaneGoal && !(Math.Abs(orbit.inclination - TargetTilt) <= TiltTolerance)) return false;
        if (ChecksShape && !(Math.Abs(orbit.eccentricity - TargetEccentricity) <= ShapeTolerance)) return false;
        return Error(apogee, perigee, orbit) <= Tolerance;
    }
}
