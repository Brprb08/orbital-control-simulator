using System;
using System.Collections.Generic;
using System.Linq;

/// <summary>
/// Worker-only rendezvous solver. Seeds near-circular transfers analytically and
/// inclined or eccentric transfers with Lambert arcs, then corrects finite burns
/// with the shared flight predictor. No scene objects or live state.
/// </summary>
public static partial class RendezvousPlanner
{
    // Shared 20 km altitude floor: one simulation unit is 10 km.
    private const double MinimumTransferAltitudeUnits = SimulationLimits.MinimumTransferAltitudeUnits;

    // Weight velocity error as the distance it accumulates over five minutes.
    private const double VelocityResidualScaleSeconds = 300;
    private const double VelocityResidualScaleSquared = VelocityResidualScaleSeconds * VelocityResidualScaleSeconds;
    private const double MinExtraBurnDeltaVMetersPerSecond = 1;
    private const double MinExtraBurnDurationSeconds = 0.1;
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
