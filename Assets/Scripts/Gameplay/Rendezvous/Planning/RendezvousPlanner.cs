using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Unity.Mathematics;

/// <summary>
/// Worker-only rendezvous solver. Seeds near-circular transfers analytically and
/// inclined or eccentric transfers with Lambert arcs, then corrects finite burns
/// with the shared flight predictor. No scene objects or live state.
/// </summary>
public sealed partial class RendezvousPlanner
{
    // Shared 20 km altitude floor: one simulation unit is 10 km.
    private const double MinimumTransferAltitudeUnits = SimulationLimits.MinimumTransferAltitudeUnits;

    // Weight velocity error as the distance it accumulates over five minutes.
    private const double VelocityResidualScaleSeconds = 300;
    private const double VelocityResidualScaleSquared = VelocityResidualScaleSeconds * VelocityResidualScaleSeconds;
    private const double MinExtraBurnDeltaVMetersPerSecond = 1;
    private const double MinExtraBurnDurationSeconds = 0.1;

    // Each call owns its inputs. Candidate lists and scratch arrays stay local to the search.
    private readonly TrajectoryInitialState a, b; // chaser, target
    private readonly Propulsion engine;
    private readonly double epoch, planningHorizon;
    private readonly int burnCount;
    private readonly TimingPreference timingPreference;
    private readonly Settings settings;
    private readonly Progress progress;
    private readonly CancellationToken cancel;

    private RendezvousPlanner(TrajectoryInitialState a, TrajectoryInitialState b, Propulsion engine,
        CancellationToken cancel, double epoch, double planningHorizon, Progress progress, int burnCount,
        TimingPreference timingPreference, Settings settings)
    {
        this.a = a;
        this.b = b;
        this.engine = engine;
        this.cancel = cancel;
        this.epoch = epoch;
        this.planningHorizon = planningHorizon;
        this.progress = progress;
        this.burnCount = burnCount;
        this.timingPreference = timingPreference;
        this.settings = settings;
    }

    private int FirstFamily => burnCount != 0 ? burnCount : settings.Goal.Mode == ArrivalMode.Intercept ? 1 : 2;
    private int LastFamily => burnCount == 0 ? 4 : burnCount;

    private static Result Fail(string message) => new() { Message = message };

    public static Result Solve(
        TrajectoryInitialState a,
        TrajectoryInitialState b,
        Propulsion engine,
        CancellationToken cancel,
        double epoch = 0,
        Progress progress = null,
        int burnCount = 0,
        TimingPreference timingPreference = TimingPreference.SaveFuel,
        Settings settings = null)
    {
        settings ??= Settings.Default;
        cancel.ThrowIfCancellationRequested();
        // Center arrivals still require collision geometry; a default goal has none.
        if (settings.Goal.Mode == ArrivalMode.Center && !(settings.Goal.ContactDistanceMeters > 0))
            return Fail("Center arrival requires the combined satellite radii; use Safe rendezvous instead.");
        if (!float.IsFinite(engine.Thrust) || !double.IsFinite(engine.Isp) ||
            !double.IsFinite(engine.DryMass) || !double.IsFinite(engine.FuelMass) ||
            !double.IsFinite(epoch) || epoch < 0 || engine.FuelMass < 0 ||
            !(engine.Thrust > 0) || !(engine.Isp > 0) || !(engine.DryMass > 0) ||
            (engine.Finite && engine.FuelMass <= 0))
            return Fail("A usable engine and propellant are required.");
        if (!Orbit(a, out double ra, out double ta, out double ea) || !Orbit(b, out double rb, out double tb, out double eb))
            return Fail("Both satellites need bound orbits.");
        if (!TryGetOrbitNormal(a.StartPosition, a.StartVelocity, out double3 ha) ||
            !TryGetOrbitNormal(b.StartPosition, b.StartVelocity, out double3 hb))
            return Fail("Both satellites need a defined orbital plane; stationary or purely radial motion cannot be used for rendezvous.");
        double planeAngle = Math.Acos(math.clamp(math.dot(ha, hb), -1, 1)) * 180 / Math.PI;
        if (burnCount != 0 && (burnCount < (settings.Goal.Mode == ArrivalMode.Intercept ? 1 : 2) || burnCount > 4))
            return Fail("Choose Auto or a supported burn count.");
        double planningHorizon = Math.Min(settings.MaxHorizon, Math.Max(settings.MinHorizon, 2 * Math.Max(ta, tb)));
        if (timingPreference == TimingPreference.FastestArrival)
        {
            if (engine.Finite) return Fail("What Budget? requires unlimited fuel.");
            settings = settings.WithoutFuelBudget();
        }

        var planner = new RendezvousPlanner(a, b, engine, cancel, epoch, planningHorizon, progress,
            burnCount, timingPreference, settings);
        if (timingPreference == TimingPreference.FastestArrival)
            return planner.SolveVectorTransfer();

        Result circular = null;
        if ((settings.Goal.Mode == ArrivalMode.Safe || settings.Goal.Mode == ArrivalMode.Waypoint) &&
            ea <= .02 && eb <= .02 && planeAngle <= .7 && Math.Abs(ra - rb) < .04 * ra)
        {
            circular = planner.TryCircularWindows(ta, tb, ra, rb, out double estimate);
            // Only take the shortcut when a validated transfer is already
            // close to the drift / orbit-change estimate. Otherwise compare
            // the general search as well, keeping both sets of proposals.
            if (circular != null && circular.Candidates[0].DeltaV <= estimate + Math.Max(10, estimate * .12))
                return circular;
        }

        // Coplanar circular transfers benefit from tangential seeds even
        // when the two radii differ greatly (for example, LEO to GEO).
        var general = settings.Goal.Mode == ArrivalMode.Intercept || ea > .02 || eb > .02 || planeAngle > .05
            ? planner.SolveVectorTransfer()
            : planner.SolveTangential(ra, rb, ta, tb, ha);
        return planner.ComparePlans(circular, general);
    }

    private Result ComparePlans(Result first, Result alternative)
    {
        if (first == null) return alternative;
        if (!alternative.Success) return first;
        var pool = new List<Result>(first.Candidates);
        pool.AddRange(alternative.Candidates);
        return RankPlans(pool.ToArray(), timingPreference, settings);
    }

    // Search all three priorities regardless of which one the player selected.
    private static double WaitCost(TimingPreference preference, Settings settings) => preference switch
    {
        TimingPreference.StartSooner => settings.StartSoonerWaitCost,
        TimingPreference.Balanced => settings.BalancedWaitCost,
        _ => 0
    };

    private static double PreferenceScore(double deltaV, double firstBurnSeconds, TimingPreference preference, Settings settings)
        => deltaV + firstBurnSeconds / 3600 * WaitCost(preference, settings);

    // What Budget? trades 30 seconds per km/s plus a growing premium for extreme burns.
    private static double RapidArrivalScore(double arrivalSeconds, double deltaV)
    {
        double kmPerSecond = deltaV / 1000;
        return arrivalSeconds + kmPerSecond * (30 + 2 * kmPerSecond);
    }

    public static Result RankPlans(Result[] candidates, TimingPreference preference, Settings settings)
    {
        settings ??= Settings.Default;
        // Stable tie breaks keep equal scores independent of the previous UI selection.
        var byFuel = candidates.OrderBy(p => p.DeltaV).ThenBy(p => p.Burns[0].Start)
            .ThenBy(p => p.ArrivalSeconds).ThenBy(p => p.Burns.Length).ToArray();
        if (preference == TimingPreference.FastestArrival)
        {
            var fastest = byFuel.OrderBy(p => RapidArrivalScore(p.ArrivalSeconds, p.DeltaV)).First();
            fastest.Candidates = byFuel;
            fastest.Choices = new[] { fastest };
            fastest.Message = "Fast arrival. Unlimited fuel required.";
            return fastest;
        }
        var efficient = byFuel[0];
        double start = efficient.Burns[0].Start;
        double premium = preference == TimingPreference.Balanced
            ? Math.Min(50, efficient.DeltaV * .10)
            : Math.Min(100, efficient.DeltaV * .25);
        // Saving a few minutes should only buy a fraction of the hourly allowance.
        bool saveFuel = preference == TimingPreference.SaveFuel;
        double hourly = Math.Min(premium, WaitCost(saveFuel ? TimingPreference.StartSooner : preference, settings));
        double Score(Result p) => p.DeltaV - hourly * ((start - p.Burns[0].Start) / 3600);

        // Always offer the minimum-fuel plan and at most two distinct upgrades.
        var choices = new List<Result>(3);
        foreach (var plan in byFuel.OrderBy(Score))
        {
            if (Score(plan) >= efficient.DeltaV) break;
            if (plan.DeltaV > efficient.DeltaV + premium || plan.ArrivalSeconds > efficient.ArrivalSeconds)
                continue;
            if (choices.Exists(other =>
                (other.DeltaV <= plan.DeltaV && other.Burns[0].Start <= plan.Burns[0].Start &&
                 other.ArrivalSeconds <= plan.ArrivalSeconds) ||
                (other.Burns.Length == plan.Burns.Length && Math.Abs(other.Burns[0].Start - plan.Burns[0].Start) < 60 &&
                 Math.Abs(other.ArrivalSeconds - plan.ArrivalSeconds) < 60)))
                continue;
            choices.Add(plan);
            if (choices.Count == 2) break;
        }

        choices.Insert(saveFuel ? 0 : choices.Count, efficient);
        // Phasing options depart together. Start-time ranking alone would hide
        // an earlier arrival, even when a small fuel premium saves many hours.
        if (efficient.Phasing && choices.Count < 3)
        {
            foreach (var plan in byFuel)
            {
                if (!plan.Phasing || choices.Contains(plan) || plan.DeltaV > efficient.DeltaV + Math.Max(10, efficient.DeltaV) ||
                    plan.ArrivalSeconds > .75 * choices[choices.Count - 1].ArrivalSeconds) continue;
                choices.Add(plan);
                if (choices.Count == 3) break;
            }
        }
        var best = choices[0];
        // Preserve every validated candidate for preference switches and expired departures.
        foreach (var candidate in byFuel)
            candidate.Candidates = byFuel;
        best.Choices = choices.ToArray();
        best.Message = $"Validated {best.Burns.Length}-burn {best.Goal.Mode.ToString().ToLowerInvariant()} proposal; review before scheduling.";
        return best;
    }
}
