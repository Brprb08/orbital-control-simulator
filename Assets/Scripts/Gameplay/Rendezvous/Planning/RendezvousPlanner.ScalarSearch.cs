using System;
using System.Collections.Generic;
using System.Threading;
using Unity.Mathematics;
using Burn = TrajectoryMatchedPredictor.EncounterBurn;

public static partial class RendezvousPlanner
{
    public static Result Solve(
        TrajectoryMatchedPredictionWorkItem a,
        TrajectoryMatchedPredictionWorkItem b,
        Propulsion engine,
        CancellationToken cancel,
        double epoch = 0,
        Progress progress = null,
        int burnCount = 0,
        TimingPreference timingPreference = TimingPreference.SaveFuel,
        Settings settings = null)
    {
        settings ??= Settings.Default;
        Result Fail(string message) => new Result
        {
            Message = message
        };
        cancel.ThrowIfCancellationRequested();
        // Center arrivals still require collision geometry; a default goal has none.
        if (settings.Goal.Mode == ArrivalMode.Center && !(settings.Goal.ContactDistanceMeters > 0))
            return Fail("Center arrival requires the combined satellite radii; use Safe rendezvous instead.");
        if (!float.IsFinite(engine.Thrust) || !double.IsFinite(engine.Isp) || !double.IsFinite(engine.DryMass) || !double.IsFinite(engine.FuelMass) || !double.IsFinite(epoch) || epoch < 0 || engine.FuelMass < 0 || !(engine.Thrust > 0) || !(engine.Isp > 0) || !(engine.DryMass > 0) || (engine.Finite && engine.FuelMass <= 0))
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
            return SolveVectorTransfer(a, b, engine, cancel, epoch, planningHorizon, progress,
                burnCount, timingPreference, settings.WithoutFuelBudget());
        }
        Result circular = null;
        if ((settings.Goal.Mode == ArrivalMode.Safe || settings.Goal.Mode == ArrivalMode.Waypoint) &&
            ea <= .02 && eb <= .02 && planeAngle <= .7 && Math.Abs(ra - rb) < .04 * ra)
        {
            circular = TryCircularWindows(a, b, engine, epoch, ta, tb, ra, rb, burnCount,
                timingPreference, settings, progress, cancel, out double estimate);
            // Only take the shortcut when a validated transfer is already
            // close to the drift / orbit-change estimate. Otherwise compare
            // the general search as well, keeping both sets of proposals.
            if (circular != null && circular.Candidates[0].DeltaV <= estimate + Math.Max(10, estimate * .12))
                return circular;
        }

        // Coplanar circular transfers benefit from tangential seeds even
        // when the two radii differ greatly (for example, LEO to GEO).
        var general = settings.Goal.Mode == ArrivalMode.Intercept || ea > .02 || eb > .02 || planeAngle > .05
            ? SolveVectorTransfer(a, b, engine, cancel, epoch, planningHorizon, progress, burnCount, timingPreference, settings)
            : SolveTangential(a, b, engine, cancel, epoch, planningHorizon, progress, burnCount,
                timingPreference, settings, ra, rb, ta, tb, ha);
        return ComparePlans(circular, general, timingPreference, settings);
    }

    private static Result ComparePlans(Result first, Result alternative, TimingPreference preference, Settings settings)
    {
        if (first == null) return alternative;
        if (!alternative.Success) return first;
        var pool = new List<Result>(first.Candidates);
        pool.AddRange(alternative.Candidates);
        return RankPlans(pool.ToArray(), preference, settings);
    }

    private static Result SolveTangential(TrajectoryMatchedPredictionWorkItem a, TrajectoryMatchedPredictionWorkItem b,
        Propulsion engine, CancellationToken cancel, double epoch, double planningHorizon, Progress progress,
        int burnCount, TimingPreference timingPreference, Settings settings, double ra, double rb,
        double ta, double tb, double3 ha)
    {
        const double lead = 120;
        if (!KeplerPropagator.TryPropagateUniversal(a.StartPosition, a.StartVelocity, a.Mu, lead, out var pa, out _) || !KeplerPropagator.TryPropagateUniversal(b.StartPosition, b.StartVelocity, b.Mu, lead, out var pb, out _))
            return new Result { Message = "Unable to seed the transfer from these states." };
        double phase = Math.Atan2(math.dot(ha, math.cross(pa, pb)), math.dot(pa, pb));
        double transferAxis = (ra + rb) * 0.5;
        double transferTime = Math.PI * Math.Sqrt(transferAxis * transferAxis * transferAxis / a.Mu);
        double va = Math.Sqrt(a.Mu / ra), vb = Math.Sqrt(a.Mu / rb);
        double departureSpeed = Math.Sqrt(a.Mu * (2 / ra - 1 / transferAxis));
        double arrivalSpeed = Math.Sqrt(a.Mu * (2 / rb - 1 / transferAxis));
        var seeds = new List<double[]>();
        // A scalar seed has no latitude yet. Only reject radii that cannot clear
        // the floor anywhere. Evaluate actual positions on the propagated arc.
        const double polarFloor = PhysicsConstants.EarthRadiusUnits * Wgs84.AxisRatio + MinimumTransferAltitudeUnits;
        int targetTurnLimit = Math.Min(64, Math.Max(6, (int)Math.Ceiling(planningHorizon / tb)));
        int phaseTurnLimit = Math.Min(64, Math.Max(4, (int)Math.Ceiling(planningHorizon / ta)));
        for (int targetTurns = 0; targetTurns <= targetTurnLimit; targetTurns++)
            for (int phaseTurns = 1; phaseTurns <= phaseTurnLimit; phaseTurns++)
            {
                double phaseTime = (Math.PI - phase + 2 * Math.PI * targetTurns) / (2 * Math.PI / tb) - transferTime;
                if (phaseTime <= 0 || lead + phaseTime + transferTime > planningHorizon)
                    continue;
                double axis = Math.Pow(a.Mu * Math.Pow(phaseTime / (2 * Math.PI * phaseTurns), 2), 1.0 / 3);
                if (2 * axis - ra < polarFloor || ra < polarFloor)
                    continue;
                double phaseSpeedSq = a.Mu * (2 / ra - 1 / axis);
                if (phaseSpeedSq <= 0)
                    continue;
                double phaseSpeed = Math.Sqrt(phaseSpeedSq);
                seeds.Add(new[] { (phaseSpeed - va) * 10000, (departureSpeed - phaseSpeed) * 10000, (vb - arrivalSpeed) * 10000, lead, lead + phaseTime, lead + phaseTime + transferTime });
            }

        // Two burns: wait for a transfer window, or phase once and recircularize
        // when both satellites share the same circular orbit.
        double na = 2 * Math.PI / ta, nb = 2 * Math.PI / tb;
        if (Math.Abs(na - nb) > 1e-10)
        {
            for (int k = -64; k <= 64; k++)
            {
                double wait = (Math.PI - phase - nb * transferTime + 2 * Math.PI * k) / (nb - na);
                if (wait < 0 || lead + wait + transferTime > planningHorizon)
                    continue;
                seeds.Add(new[] { (departureSpeed - va) * 10000, (vb - arrivalSpeed) * 10000, lead + wait, lead + wait + transferTime });
            }
        }
        else
        {
            foreach (var seed in seeds.ToArray())
                if (Math.Abs(seed[2]) < .01)
                    seeds.Add(new[] { seed[0], seed[1], seed[3], seed[4] });
        }

        // Four burns: transfer to a staging circular orbit, coast there to phase,
        // then transfer to the target. These are distinct maneuvers, not split burns.
        foreach (double rc in new[]
        {
            (ra + rb) * .5,
            Math.Min(ra, rb) * .97,
            Math.Max(ra, rb) * 1.03,
            Math.Max(ra, rb) * 1.08
        }

        )
        {
            if (rc < polarFloor || Math.Abs(rc - ra) < .1 || Math.Abs(rc - rb) < .1)
                continue;
            double ac = (ra + rc) * .5, cb = (rc + rb) * .5;
            double t1 = Math.PI * Math.Sqrt(ac * ac * ac / a.Mu);
            double t2 = Math.PI * Math.Sqrt(cb * cb * cb / a.Mu);
            double vc = Math.Sqrt(a.Mu / rc), nc = vc / rc;
            for (int k = -64; k <= 64; k++)
            {
                double wait = (phase + nb * (t1 + t2) + 2 * Math.PI * k) / (nc - nb);
                if (wait < 30 || lead + t1 + wait + t2 > planningHorizon)
                    continue;
                seeds.Add(new[] { (Math.Sqrt(a.Mu * (2 / ra - 1 / ac)) - va) * 10000, (vc - Math.Sqrt(a.Mu * (2 / rc - 1 / ac))) * 10000, (Math.Sqrt(a.Mu * (2 / rc - 1 / cb)) - vc) * 10000, (vb - Math.Sqrt(a.Mu * (2 / rb - 1 / cb))) * 10000, lead, lead + t1, lead + t1 + wait, lead + t1 + wait + t2 });
            }
        }

        seeds.RemoveAll(x => burnCount != 0 && x.Length / 2 != burnCount);
        seeds.Sort((x, y) =>
        {
            int budget = Budget(x).CompareTo(Budget(y));
            return budget != 0 ? budget : x[x.Length - 1].CompareTo(y[y.Length - 1]);
        });
        // Check engine/fuel constraints before spending any propagation work.
        seeds.RemoveAll(x => !BuildBurns(x, engine, epoch, settings, out _, out _, out _, out _, out _));
        if (seeds.Count == 0)
            return SolveVectorTransfer(a, b, engine, cancel, epoch, planningHorizon, progress, burnCount, timingPreference, settings);
        Trial Evaluate(double[] x, float coastStep)
        {
            cancel.ThrowIfCancellationRequested();
            progress?.BeginEvaluation();
            if (!BuildBurns(x, engine, epoch, settings, out Burn[] burns, out double fuel, out double dv, out var deltaVs, out _))
            {
                return null;
            }

            double end = burns[burns.Length - 1].End;
            if (end < 60 || end > planningHorizon ||
                !TrajectoryMatchedPredictor.TryPropagatePairToTime(a, b, end, cancel, out var state, burns, coastStep))
                return null;

            double[] residual = ArrivalResidual(state, settings.Goal, b.Mu);
            double cost = 0;
            foreach (double value in residual)
                cost += value * value;
            return new Trial
            {
                Burns = burns,
                Residual = residual,
                Cost = cost,
                Fuel = fuel,
                Dv = dv,
                End = end,
                Parameters = (double[])x.Clone(),
                DeltaVs = deltaVs
            };
        }

        Trial Correct(double[] initialX, float coastStep, int maxIterations, double[] residualBias = null)
        {
            Trial Sample(double[] parameters) => ApplyResidualBias(Evaluate(parameters, coastStep), residualBias);
            double[] x = (double[])initialX.Clone();
            int dimension = x.Length, count = dimension / 2;
            Trial current = Sample(x);
            if (current == null)
                return null;
            if (Accept(current, settings))
                return current;
            var jacobian = new double[6, dimension];
            bool BuildJacobian()
            {
                for (int j = 0; j < dimension; j++)
                {
                    double h = j < count ? 0.2 : 1.0;
                    double[] shifted = (double[])x.Clone();
                    shifted[j] += h;
                    Trial perturbed = Sample(shifted);
                    if (perturbed == null)
                    {
                        h = -h;
                        shifted[j] = x[j] + h;
                        perturbed = Sample(shifted);
                        if (perturbed == null) return false;
                    }

                    for (int i = 0; i < 6; i++)
                        jacobian[i, j] = (perturbed.Residual[i] - current.Residual[i]) / h;
                }

                return true;
            }

            if (!BuildJacobian())
                return current;
            double damping = 0.001;
            int rejected = 0, rebuilds = 0;
            for (int iteration = 0; iteration < maxIterations; iteration++)
            {
                cancel.ThrowIfCancellationRequested();
                progress?.SetIteration(progress.Seed, iteration + 1);
                if (Accept(current, settings))
                    break;
                var matrix = new double[dimension, dimension + 1];
                // J^T J
                for (int i = 0; i < dimension; i++)
                {
                    for (int j = 0; j < dimension; j++)
                    {
                        for (int k = 0; k < 6; k++)
                        {
                            matrix[i, j] += jacobian[k, i] * jacobian[k, j];
                        }
                    }

                    matrix[i, i] += damping * Math.Max(1.0, matrix[i, i]);
                    // -J^T r
                    for (int k = 0; k < 6; k++)
                    {
                        matrix[i, dimension] -= jacobian[k, i] * current.Residual[k];
                    }
                }

                if (!SolveLinear(matrix, out var change))
                    break;
                double[] proposal = (double[])x.Clone();
                for (int i = 0; i < dimension; i++)
                {
                    proposal[i] += Math.Clamp(change[i], i < count ? -50.0 : -30.0, i < count ? 50.0 : 30.0);
                }

                Trial next = Sample(proposal);
                if (next == null || next.Cost >= current.Cost)
                {
                    damping *= 10.0;
                    rejected++;
                    // Broyden is inexpensive, but can become stale after timing moves.
                    // Re-linearize only when it demonstrably stops improving.
                    if (rejected >= 2 && rebuilds < 2)
                    {
                        rebuilds++;
                        rejected = 0;
                        damping = .001;
                        if (!BuildJacobian())
                            break;
                    }
                    else if (rejected >= 3)
                        break;
                    continue;
                }

                // -------------------------------------------------
                // Successful step:
                // update J using a Broyden rank-one update.
                //
                // Jnew = J + ((y - J*s) * s^T) / (s^T*s)
                // -------------------------------------------------
                double[] s = new double[dimension];
                double[] y = new double[6];
                double denominator = 0;
                for (int j = 0; j < dimension; j++)
                {
                    s[j] = proposal[j] - x[j];
                    denominator += s[j] * s[j];
                }

                for (int i = 0; i < 6; i++)
                {
                    y[i] = next.Residual[i] - current.Residual[i];
                }

                if (denominator > 1e-12)
                {
                    for (int i = 0; i < 6; i++)
                    {
                        double js = 0;
                        for (int j = 0; j < dimension; j++)
                        {
                            js += jacobian[i, j] * s[j];
                        }

                        double correction = (y[i] - js) / denominator;
                        for (int j = 0; j < dimension; j++)
                        {
                            jacobian[i, j] += correction * s[j];
                        }
                    }
                }

                x = proposal;
                current = next;
                rejected = 0;
                // Long transfers are much more nonlinear in burn timing. A
                // fresh central-difference Jacobian prevents the inexpensive
                // Broyden update from stalling a few hundred metres out.
                damping = Math.Max(1e-7, damping * 0.3);
            }

            return current;
        }

        // Search the same seed windows and burn families for every preference.
        // The preference only ranks plans after the candidate search.
        const float correctionStep = 2f;
        int candidatesPerFamily = settings.ScalarCandidates;
        int correctionIterations = settings.ScalarIterations;
        var acceptedTrials = new List<Trial>();
        int seedNumber = 0;
        int firstFamily = burnCount == 0 ? 2 : burnCount;
        int lastFamily = burnCount == 0 ? 4 : burnCount;
        for (int family = firstFamily; family <= lastFamily; family++)
        {
            Trial closest = null;
            bool familyConverged = false;
            foreach (var seed in DiverseSeeds(seeds, family, candidatesPerFamily, false))
            {
                progress?.SetIteration(++seedNumber, 0);
                Trial candidate = Correct(seed, correctionStep, correctionIterations);
                if (candidate == null)
                    continue;
                if (!HasMeaningfulBurns(candidate))
                    continue;
                if (closest == null || candidate.Cost < closest.Cost)
                    closest = candidate;
                familyConverged |= WithinValidationTolerance(candidate, settings);
                acceptedTrials.Add(candidate);
            }

            // One rescue per unsuccessful family, never a second solve for every seed.
            if (!familyConverged && closest != null)
            {
                var rescued = Correct(closest.Parameters, .5f, Math.Min(6, correctionIterations));
                if (rescued != null && rescued.Cost < closest.Cost && HasMeaningfulBurns(rescued))
                    acceptedTrials.Add(rescued);
            }
        }

        var result = FinishSearch(a, b, cancel, acceptedTrials, timingPreference, settings, x => Evaluate(x, correctionStep), (x, bias) => Correct(x, correctionStep, correctionIterations, residualBias: bias), false, progress, out _);
        if (result == null)
            return SolveVectorTransfer(a, b, engine, cancel, epoch, planningHorizon, progress, burnCount, timingPreference, settings, acceptedTrials);

        // A cheap tangential transfer can converge at arrival but cross the
        // clearance zone first. Compare other approach angles before taking a detour.
        double cheapestValidated = double.PositiveInfinity;
        foreach (var plan in result.Candidates)
            cheapestValidated = Math.Min(cheapestValidated, plan.DeltaV);
        if (settings.Goal.ClearanceMeters <= 0 || !acceptedTrials.Exists(t =>
                WithinValidationTolerance(t, settings) && t.Dv + Math.Max(5, t.Dv * .1) < cheapestValidated))
            return result;

        var alternative = SolveVectorTransfer(a, b, engine, cancel, epoch, planningHorizon, progress,
            burnCount, timingPreference, settings);
        return ComparePlans(result, alternative, timingPreference, settings);
    }

    private static double Budget(double[] x)
    {
        double total = 0;
        for (int i = 0; i < x.Length / 2; i++)
            total += Math.Abs(x[i]);
        return total;
    }
}
