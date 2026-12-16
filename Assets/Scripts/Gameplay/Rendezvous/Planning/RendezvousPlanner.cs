using System;
using System.Collections.Generic;

/// <summary>
/// Worker-only rendezvous solver. Seeds near-circular transfers analytically and
/// inclined or eccentric transfers with Lambert arcs, then corrects finite burns
/// with the shared flight predictor. No scene objects or live state.
/// </summary>
public static partial class RendezvousPlanner
{
    // Shared 20 km altitude floor: one simulation unit is 10 km.
    private const double MinimumTransferAltitudeUnits = 20000.0 / SimulationUnits.MetersPerUnit;

    // Weight velocity error as the distance it accumulates over five minutes.
    private const double VelocityResidualScaleSeconds = 300;
    private const double VelocityResidualScaleSquared = VelocityResidualScaleSeconds * VelocityResidualScaleSeconds;
    private const double MinExtraBurnDeltaVMetersPerSecond = 1;
    private const double MinExtraBurnDurationSeconds = 0.1;
    // Convert departure wait to a comparison cost, never to an extra burn or
    // fuel estimate. Arrival accuracy and physical limits remain hard checks.
    private static double PreferenceScore(double deltaV, double firstBurnSeconds, TimingPreference preference, Settings settings) => deltaV + firstBurnSeconds / 3600.0 * (preference == TimingPreference.StartSooner ? settings.StartSoonerWaitCost : preference == TimingPreference.Balanced ? settings.BalancedWaitCost : 0.0);
    public static Result RankPlans(Result[] candidates, TimingPreference preference, Settings settings)
    {
        settings ??= Settings.Default;
        var ranked = new List<Result>(candidates);
        ranked.Sort((x, y) =>
        {
            int score = PreferenceScore(x.DeltaV, x.Burns[0].Start, preference, settings).CompareTo(PreferenceScore(y.DeltaV, y.Burns[0].Start, preference, settings));
            if (score != 0)
                return score;
            int fuel = x.DeltaV.CompareTo(y.DeltaV);
            if (fuel != 0)
                return fuel;
            int start = x.Burns[0].Start.CompareTo(y.Burns[0].Start);
            return start != 0 ? start : x.ArrivalSeconds.CompareTo(y.ArrivalSeconds);
        });
        var best = ranked[0];
        var choices = new List<Result>
        {
            best
        };
        double bestScore = PreferenceScore(best.DeltaV, best.Burns[0].Start, preference, settings);
        foreach (var candidate in ranked)
        {
            if (choices.Count == 3)
                break;
            double score = PreferenceScore(candidate.DeltaV, candidate.Burns[0].Start, preference, settings);
            if (score > bestScore + Math.Max(25, bestScore * (preference == TimingPreference.SaveFuel ? .10 : .15)))
                continue;
            if (choices.Exists(other => candidate.Burns.Length == other.Burns.Length && Math.Abs(candidate.Burns[0].Start - other.Burns[0].Start) < 900 && Math.Abs(candidate.ArrivalSeconds - other.ArrivalSeconds) < 1800))
                continue;
            choices.Add(candidate);
        }

        foreach (var candidate in candidates)
            candidate.Candidates = candidates;
        best.Choices = choices.ToArray();
        best.Message = $"Validated {best.Burns.Length}-burn {best.Goal.Mode.ToString().ToLowerInvariant()} proposal; review before scheduling.";
        return best;
    }
}
