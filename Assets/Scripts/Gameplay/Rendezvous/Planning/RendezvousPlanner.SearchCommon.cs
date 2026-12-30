using System;
using System.Collections.Generic;
using System.Threading;
using System.Linq;
using Unity.Mathematics;
using Timeline = TrajectoryMatchedPredictor.EncounterTimeline;

public static partial class RendezvousPlanner
{
    private static double HohmannReference(TrajectoryMatchedPredictionWorkItem a, TrajectoryMatchedPredictionWorkItem b)
    {
        if (!Orbit(a, out double ra, out _, out double ea) || !Orbit(b, out double rb, out _, out double eb) || ea > 0.02 || eb > 0.02 || Math.Abs(ra - rb) / Math.Min(ra, rb) < 0.01)
            return double.NaN;
        double3 na = math.normalizesafe(math.cross(a.StartPosition, a.StartVelocity));
        double3 nb = math.normalizesafe(math.cross(b.StartPosition, b.StartVelocity));
        if (math.dot(na, nb) < Math.Cos(0.05 * Math.PI / 180.0))
            return double.NaN;
        double axis = (ra + rb) * 0.5;
        double first = Math.Abs(Math.Sqrt(a.Mu * (2 / ra - 1 / axis)) - Math.Sqrt(a.Mu / ra));
        double second = Math.Abs(Math.Sqrt(a.Mu / rb) - Math.Sqrt(a.Mu * (2 / rb - 1 / axis)));
        return (first + second) * 10000.0;
    }

    private static List<double[]> DiverseSeeds(List<double[]> sortedSeeds, int family, int limit, bool vector)
    {
        var familySeeds = new List<double[]>();
        foreach (var seed in sortedSeeds)
            if ((vector ? (seed.Length - 1) / 4 : seed.Length / 2) == family)
                familySeeds.Add(seed);
        int departureIndex = vector ? family * 3 : family;
        int arrivalIndex = vector ? (familySeeds.Count > 0 && familySeeds[0].Length % 4 == 2 ? family * 4 : family * 4 - 1) : family * 2 - 1;
        var byDeparture = new List<double[]>(familySeeds);
        var byArrival = new List<double[]>(familySeeds);
        int CompareTime(double[] x, double[] y, int index)
        {
            int time = x[index].CompareTo(y[index]);
            return time != 0 ? time : (vector ? VectorBudget(x).CompareTo(VectorBudget(y)) : Budget(x).CompareTo(Budget(y)));
        }

        byDeparture.Sort((x, y) => CompareTime(x, y, departureIndex));
        byArrival.Sort((x, y) => CompareTime(x, y, arrivalIndex));
        var selected = new List<double[]>(limit);
        bool SameWindow(double[] x, double[] y) => Math.Abs(x[departureIndex] - y[departureIndex]) < 900 && Math.Abs(x[arrivalIndex] - y[arrivalIndex]) < 1800;
        void Add(double[] seed, bool requireNewWindow)
        {
            if (selected.Count >= limit || selected.Contains(seed))
                return;
            if (requireNewWindow && selected.Exists(other => SameWindow(seed, other)))
                return;
            // Do not spend correction work on identical copies of refined seeds.
            if (selected.Exists(other =>
            {
                for (int i = 0; i <= arrivalIndex; i++)
                    if (Math.Abs(seed[i] - other[i]) > 1e-6)
                        return false;
                return true;
            }))
                return;
            selected.Add(seed);
        }

        // Reserve most work for low-energy windows and one slot for early
        // timing coverage. Fill unused diversity slots with alternate
        // geometries in the same window instead of silently doing less work.
        foreach (var seed in familySeeds)
        {
            if (selected.Count >= Math.Max(1, limit - 1))
                break;
            Add(seed, true);
        }

        foreach (var ordering in new[]
        {
            byDeparture,
            byArrival
        }

        )
        {
            int before = selected.Count;
            foreach (var seed in ordering)
            {
                Add(seed, true);
                if (selected.Count > before || selected.Count == limit)
                    break;
            }
        }

        foreach (var seed in familySeeds)
            Add(seed, false);
        return selected;
    }

    private static bool HasMeaningfulBurns(Trial trial)
    {
        if (trial.Burns.Length <= 2)
            return true;
        // Constrained staging burns can be small compared with the orbital transfer.
        bool routed = trial.Residual.Length > 6;
        double minimumDeltaV = routed ? .01 : Math.Max(MinExtraBurnDeltaVMetersPerSecond, trial.Dv * 0.005);
        for (int i = 0; i < trial.Burns.Length; i++)
            if (trial.DeltaVs[i] < minimumDeltaV || trial.Burns[i].Duration < (routed ? .02 : MinExtraBurnDurationSeconds))
                return false;
        return true;
    }

    private static Result ValidatedResult(
        TrajectoryMatchedPredictionWorkItem a,
        TrajectoryMatchedPredictionWorkItem b,
        Trial trial,
        Timeline path,
        TrajectoryMatchedPredictor.EncounterSample arrival,
        Settings settings)
    {
        double positionBudget = Math.Min(25, settings.Goal.PositionTolerance(settings.ValidationDistance) / 4);
        if (settings.Goal.ClearanceMeters > 0)
            positionBudget = Math.Min(positionBudget, (settings.Goal.ClearanceMeters - settings.Goal.ContactDistanceMeters) / 8);
        // The validated timeline already contains the unpowered coast before
        // departure. ProposalCurrent never samples this reference after that.
        return new Result
        {
            Burns = trial.Burns,
            BurnDeltaVs = trial.DeltaVs,
            Prediction = path,
            CoastReference = path,
            ArrivalSeconds = trial.End,
            SeparationMeters = math.distance(arrival.A, arrival.B) * 10000,
            RelativeSpeed = math.distance(arrival.VA, arrival.VB) * 10000,
            FuelKg = trial.Fuel,
            DeltaV = trial.Dv,
            Goal = settings.Goal,
            Mu = a.Mu,
            ArrivalDistanceTolerance = settings.ValidationDistance,
            ArrivalSpeedTolerance = settings.ValidationSpeed,
            FlightPositionTolerance = positionBudget,
            FlightSpeedTolerance = Math.Min(settings.ValidationSpeed / 4, positionBudget / 30),
            HohmannOrbitChangeDeltaV = HohmannReference(a, b)
        };
    }

    private static double[] ArrivalResidual(TrajectoryMatchedPredictor.PropagatedPairState state, ArrivalGoal goal, double mu)
    {
        ArrivalError(state.A, state.VA, state.B, state.VB, goal, mu, out var dr, out var dv);
        return Residual(dr, dv);
    }

    private static void ArrivalError(double3 a, double3 va, double3 b, double3 vb, ArrivalGoal goal,
        double mu, out double3 dr, out double3 dv)
    {
        dr = (a - b - goal.Offset(b, vb)) * SimulationUnits.MetersPerUnit;
        dv = goal.Mode == ArrivalMode.Intercept ? double3.zero :
            (va - vb - goal.OffsetVelocity(b, vb, mu)) * SimulationUnits.MetersPerUnit;
    }

    private static double[] Residual(double3 dr, double3 dv) =>
        new[] { dr.x, dr.y, dr.z, dv.x * VelocityResidualScaleSeconds,
            dv.y * VelocityResidualScaleSeconds, dv.z * VelocityResidualScaleSeconds };

    private static Trial ApplyResidualBias(Trial trial, double[] bias)
    {
        if (trial == null || bias == null)
            return trial;
        trial.Cost = 0;
        for (int i = 0; i < trial.Residual.Length; i++)
        {
            if (i < bias.Length)
                trial.Residual[i] += bias[i];
            trial.Cost += trial.Residual[i] * trial.Residual[i];
        }

        return trial;
    }

    private static Result FinishSearch(
        TrajectoryMatchedPredictionWorkItem a,
        TrajectoryMatchedPredictionWorkItem b,
        CancellationToken cancel,
        List<Trial> candidates,
        TimingPreference preference,
        Settings settings,
        Func<double[],
        Trial> evaluate,
        Func<double[],
        double[],
        Trial> correct,
        bool vector,
        Progress progress,
        out string failure)
    {
        failure = "No physically valid burn sequence survived correction.";
        if (candidates.Count == 0)
            return null;
        candidates.Sort((x, y) => x.Dv.CompareTo(y.Dv));
        Trial cheapest = candidates.Find(candidate => candidate.Residual.Length == 6 && Accept(candidate, settings));
        double reference = HohmannReference(a, b);
        // A transfer already near the circular orbit-change reference gains
        // little from another numerical optimization of every burn family.
        bool intercept = settings.Goal.Mode == ArrivalMode.Intercept;
        bool refine = intercept
            ? preference != TimingPreference.FastestArrival
            : !double.IsFinite(reference) || cheapest != null && cheapest.Dv > reference + Math.Max(5, reference * .01);
        if (cheapest != null && refine && settings.FuelIterations > 0)
        {
            progress?.SetStage("Refining fuel");
            Trial refined = RefineFuel(cheapest, cheapest.Burns.Length * (vector ? 3 : 1), evaluate, x => correct(x, null), settings.FuelIterations, settings);
            if (!ReferenceEquals(refined, cheapest))
                candidates.Add(refined);
        }

        candidates.Sort((x, y) => x.Dv.CompareTo(y.Dv));
        // Prefer converged endpoints, but retain near misses for flight-model
        // recovery. All preferences use exactly the same selection procedure.
        var orderings = new List<Trial>[3];
        for (int mode = 0; mode < orderings.Length; mode++)
        {
            var timing = (TimingPreference)mode;
            orderings[mode] = new List<Trial>(candidates);
            orderings[mode].Sort((x, y) =>
            {
                bool xConverged = WithinValidationTolerance(x, settings);
                bool yConverged = WithinValidationTolerance(y, settings);
                if (xConverged != yConverged)
                    return xConverged ? -1 : 1;
                if (!xConverged)
                {
                    int accuracy = x.Cost.CompareTo(y.Cost);
                    if (accuracy != 0)
                        return accuracy;
                }

                int score = PreferenceScore(x.Dv, x.Burns[0].Start, timing, settings).CompareTo(PreferenceScore(y.Dv, y.Burns[0].Start, timing, settings));
                if (score != 0)
                    return score;
                int fuel = x.Dv.CompareTo(y.Dv);
                return fuel != 0 ? fuel : x.End.CompareTo(y.End);
            });
        }

        var shortlist = new List<Trial>();
        void Add(Trial candidate)
        {
            if (candidate != null && shortlist.Count < 9 && !shortlist.Contains(candidate))
                shortlist.Add(candidate);
        }

        // Start with each preference winner, then retain the closest endpoint
        // from each burn family. Agreement between preferences must not shrink
        // the recovery pool down to two nearly identical failed candidates.
        if (preference == TimingPreference.FastestArrival)
            Add(candidates.FindAll(t => WithinValidationTolerance(t, settings))
                .OrderBy(t => RapidArrivalScore(t.End, t.Dv)).FirstOrDefault());
        foreach (var ordering in orderings)
            Add(ordering[0]);
        // Keep the original converged transfer if a cheaper correction fails
        // replay with the flight integrator.
        if (intercept) Add(cheapest);
        // A cheap near miss can be repaired by flight-model recovery. Do not
        // discard it just because a much more expensive arc converged first.
        for (int family = settings.Goal.Mode == ArrivalMode.Intercept ? 1 : 2; family <= 4; family++)
            Add(candidates.Find(candidate => candidate.Burns.Length == family));
        for (int family = settings.Goal.Mode == ArrivalMode.Intercept ? 1 : 2; family <= 4; family++)
        {
            Trial closest = null;
            foreach (var candidate in candidates)
                if (candidate.Burns.Length == family && (closest == null || candidate.Cost < closest.Cost))
                    closest = candidate;
            Add(closest);
        }

        for (int rank = 1; rank < candidates.Count && shortlist.Count < 9; rank++)
            foreach (var ordering in orderings)
                Add(ordering[rank]);
        return ValidateTrials(a, b, cancel, shortlist, preference, settings, progress, out failure, evaluate, correct);
    }

    private static Result ValidateTrials(TrajectoryMatchedPredictionWorkItem a, TrajectoryMatchedPredictionWorkItem b,
        CancellationToken cancel, List<Trial> shortlist, TimingPreference preference, Settings settings,
        Progress progress, out string failure, Func<double[], Trial> evaluate = null,
        Func<double[], double[], Trial> correct = null, bool phasing = false)
    {
        failure = "No physically valid burn sequence survived correction.";
        bool unsafeCoast = false;
        var validated = new List<Result>();
        int index = 0;
        int recoveryReplays = 6; // At most fifteen full replays including nine initial validations.
        double bestError = double.PositiveInfinity;
        foreach (var initial in shortlist)
        {
            Trial candidate = initial;
            progress?.SetStage($"Validating {++index}/{shortlist.Count}");
            // Near misses enter here too. Re-measure the error after correction,
            // sharing a fixed recovery budget across the whole shortlist.
            // Never build a Jacobian by replaying an entire orbit at 0.02 s.
            double previousCost = double.PositiveInfinity;
            for (int pass = 0; pass < 3; pass++)
            {
                cancel.ThrowIfCancellationRequested();
                double horizon = candidate.End + 60;
                double clearance = settings.Goal.ClearanceMeters;
                if (!phasing && horizon > 3600 && clearance > .5 && WithinValidationTolerance(candidate, settings) &&
                    TrajectoryMatchedPredictor.CrossesClearance(a, b, horizon, cancel, candidate.Burns, clearance))
                {
                    failure = "Candidate approach passes inside the target clearance zone.";
                    break;
                }
                var path = TrajectoryMatchedPredictor.PredictEncounterTimeline(a, b, horizon, cancel, sequence: candidate.Burns);
                if (!path.IsValid || !path.TrySample(candidate.End, out var arrival))
                {
                    if (!double.IsFinite(bestError))
                        failure = path.Error ?? path.Notice ?? "Flight prediction did not reach arrival.";
                    break;
                }

                if (!TimelineWithinTransferBounds(path, candidate.End))
                {
                    if (!double.IsFinite(bestError))
                        failure = "Candidate trajectories exceeded the transfer altitude limits.";
                    break;
                }

                ArrivalError(arrival.A, arrival.VA, arrival.B, arrival.VB, settings.Goal, b.Mu, out var dr, out var dv);
                double fullCost = math.lengthsq(dr) + math.lengthsq(dv) * VelocityResidualScaleSquared;
                if (fullCost < bestError)
                {
                    bestError = fullCost;
                    failure = $"Closest checked arrival: {math.length(dr):F1} m and {math.length(dv):F3} m/s; " + $"requires <= {settings.Goal.PositionTolerance(settings.ValidationDistance):F0} m" + (settings.Goal.Mode == ArrivalMode.Intercept ? "." : $" and <= {settings.ValidationSpeed:F3} m/s.");
                }

                if (math.length(dr) <= settings.Goal.PositionTolerance(settings.ValidationDistance) &&
                    math.length(dv) <= settings.ValidationSpeed)
                {
                    // Endpoint correction has no clearance constraint. Replaying
                    // this converged geometry cannot route it around the target.
                    if (clearance > 0 && (!path.TryGetClosest(0, out var closest, 0) ||
                        closest.DistanceMeters < clearance || !path.MaintainsClearance(clearance)))
                        failure = "Candidate approach passes inside the target clearance zone.";
                    else if (settings.Goal.Mode == ArrivalMode.Safe &&
                        !ClearAfterArrival(a, b, arrival, candidate.Fuel, clearance, cancel))
                        unsafeCoast = true;
                    else
                    {
                        var plan = ValidatedResult(a, b, candidate, path, arrival, settings);
                        plan.Phasing = phasing;
                        validated.Add(plan);
                    }
                    break;
                }

                if (evaluate == null || pass == 2 || recoveryReplays == 0 || !(fullCost < previousCost))
                    break;
                previousCost = fullCost;
                Trial coarse = evaluate(candidate.Parameters);
                if (coarse == null)
                    break;
                double[] bias = Residual(dr, dv);
                for (int i = 0; i < bias.Length; i++)
                    bias[i] -= coarse.Residual[i];
                candidate = correct(candidate.Parameters, bias);
                if (candidate == null || !HasMeaningfulBurns(candidate))
                    break;
                recoveryReplays--;
            }
        }

        if (validated.Count == 0 && unsafeCoast)
            failure = "No safe approach maintained target clearance for 24 h after arrival.";
        return validated.Count == 0 ? null : RankPlans(validated.ToArray(), preference, settings);
    }

    // A small closing rate can still cause a collision hours later. Screen a
    // separate coast so near-horizon arrivals get the same check and so the
    // displayed transfer and execution clocks still end at arrival.
    internal const int SafeCoastSeconds = 24 * 60 * 60;
    internal static bool ClearAfterArrival(TrajectoryMatchedPredictionWorkItem a,
        TrajectoryMatchedPredictionWorkItem b, TrajectoryMatchedPredictor.EncounterSample arrival,
        double consumedKg, double clearanceMeters, CancellationToken cancel)
    {
        double3 p = arrival.A, v = arrival.VA, q = arrival.B, w = arrival.VB;
        double mass = a.Mass - consumedKg;
        if (!(mass > 0) || !(b.Mass > 0)) return false;
        const int dt = 20;
        for (int t = 0; t < SafeCoastSeconds; t += dt)
        {
            cancel.ThrowIfCancellationRequested();
            double3 start = p - q, control = start + (v - w) * (dt / 3.0);
            NativePhysics.CoastEarth(ref p, ref v, a.Mu, dt, mass, a.DragCoefficient, a.CrossSectionArea, a.J2Scale);
            NativePhysics.CoastEarth(ref q, ref w, b.Mu, dt, b.Mass, b.DragCoefficient, b.CrossSectionArea, b.J2Scale);
            double3 end = p - q;
            if (Wgs84.Inside(p) || Wgs84.Inside(q) ||
                !Timeline.ClearSegment(start, control, end - (v - w) * (dt / 3.0), end,
                    clearanceMeters / SimulationUnits.MetersPerUnit, 0)) return false;
        }
        return true;
    }

    // Reduce dV along the directions left free by the active encounter constraints.
    // The corrector restores the nonlinear encounter after each proposed step;
    // a cheaper candidate is retained only if it still satisfies the constraints.
    private static Trial RefineFuel(
        Trial initial,
        int burnParameters,
        Func<double[],
        Trial> evaluate,
        Func<double[],
        Trial> correct,
        int iterationLimit,
        Settings settings)
    {
        if (iterationLimit == 0)
            return initial;
        // Derivatives and the base residual must use the same propagation accuracy.
        Trial current = evaluate(initial.Parameters);
        if (current == null)
            return initial;
        if (!Accept(current, settings))
            current = correct(initial.Parameters);
        if (current == null || !Accept(current, settings) || !HasMeaningfulBurns(current))
            return initial;
        // Intercepts have an independent coast endpoint after the last burn.
        // Only position is constrained; matching velocity would prevent contact
        // trajectories from using the extra timing freedom.
        bool intercept = settings.Goal.Mode == ArrivalMode.Intercept;
        int dimension = burnParameters + initial.Burns.Length + (intercept ? 1 : 0);
        int constraints = intercept ? 3 : 6;
        for (int iteration = 0; iteration < iterationLimit; iteration++)
        {
            var jacobian = new double[constraints, dimension];
            var gradient = new double[dimension];
            var scales = new double[dimension];
            for (int j = 0; j < dimension; j++)
            {
                scales[j] = j < burnParameters ? 20 : 120;
                double h = j < burnParameters ? .5 : 2;
                var shifted = (double[])current.Parameters.Clone();
                shifted[j] += h;
                Trial perturbed = evaluate(shifted);
                if (perturbed == null)
                {
                    shifted[j] -= 2 * h;
                    h = -h;
                    perturbed = evaluate(shifted);
                }

                if (perturbed == null)
                    return current;
                for (int row = 0; row < constraints; row++)
                    jacobian[row, j] = (perturbed.Residual[row] - current.Residual[row]) / h * scales[j];
                gradient[j] = (perturbed.Dv - current.Dv) / h * scales[j];
            }

            // Normalize constraint rows so meters and velocity weighting do not
            // set the regularization strength or hide nearly coplanar directions.
            for (int row = 0; row < constraints; row++)
            {
                double norm = 0;
                for (int j = 0; j < dimension; j++)
                    norm += jacobian[row, j] * jacobian[row, j];
                norm = Math.Sqrt(Math.Max(norm, 1e-20));
                for (int j = 0; j < dimension; j++)
                    jacobian[row, j] /= norm;
            }

            var system = new double[constraints, constraints + 1];
            for (int row = 0; row < constraints; row++)
            {
                for (int col = 0; col < constraints; col++)
                    for (int j = 0; j < dimension; j++)
                        system[row, col] += jacobian[row, j] * jacobian[col, j];
                system[row, row] += 1e-8;
                for (int j = 0; j < dimension; j++)
                    system[row, constraints] += jacobian[row, j] * gradient[j];
            }

            if (!SolveLinear(system, out var multiplier))
                break;
            double largest = 0;
            for (int j = 0; j < dimension; j++)
            {
                for (int row = 0; row < constraints; row++)
                    gradient[j] -= jacobian[row, j] * multiplier[row];
                largest = Math.Max(largest, Math.Abs(gradient[j]));
            }

            if (largest < 1e-5)
                break;
            Trial improvement = null;
            for (double step = 1; step >= .25; step *= .5)
            {
                var proposal = (double[])current.Parameters.Clone();
                for (int j = 0; j < dimension; j++)
                    proposal[j] -= step * scales[j] * gradient[j] / largest;
                Trial candidate = correct(proposal);
                if (candidate != null && Accept(candidate, settings) && HasMeaningfulBurns(candidate) && candidate.Dv < current.Dv - .1)
                {
                    improvement = candidate;
                    break;
                }
            }

            if (improvement == null)
                break;
            current = improvement;
        }

        return current.Dv < initial.Dv ? current : initial;
    }

    private static bool RouteSatisfied(Trial trial)
    {
        for (int i = 6; i < trial.Residual.Length; i += 3)
            if (trial.Residual[i] * trial.Residual[i] + trial.Residual[i + 1] * trial.Residual[i + 1] + trial.Residual[i + 2] * trial.Residual[i + 2] > 100)
                return false;
        return true;
    }

    private static bool Accept(Trial trial, Settings settings) =>
        WithinTolerance(trial, settings.Goal.PositionTolerance(settings.OptimizerDistance), settings.OptimizerSpeed);

    private static bool WithinValidationTolerance(Trial trial, Settings settings) =>
        WithinTolerance(trial, settings.Goal.PositionTolerance(settings.ValidationDistance), settings.ValidationSpeed);

    private static bool WithinTolerance(Trial trial, double positionTolerance, double speedTolerance)
    {
        double distanceSq = 0, speedSq = 0;
        for (int i = 0; i < 3; i++)
        {
            distanceSq += trial.Residual[i] * trial.Residual[i];
            speedSq += trial.Residual[i + 3] * trial.Residual[i + 3] / VelocityResidualScaleSquared;
        }

        return RouteSatisfied(trial) && distanceSq <= positionTolerance * positionTolerance &&
               speedSq <= speedTolerance * speedTolerance;
    }
}
