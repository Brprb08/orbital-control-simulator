using System;
using System.Collections.Generic;
using Unity.Mathematics;

public sealed partial class RendezvousPlanner
{
    private Result SolveTangential(double ra, double rb, double ta, double tb, double3 ha)
    {
        const double lead = 120;
        if (!KeplerPropagator.TryPropagateUniversal(a.StartPosition, a.StartVelocity, a.Mu, lead, out var pa, out _) ||
            !KeplerPropagator.TryPropagateUniversal(b.StartPosition, b.StartVelocity, b.Mu, lead, out var pb, out _))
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
                seeds.Add(new[]
                {
                    (phaseSpeed - va) * SimulationUnits.MetersPerUnit,
                    (departureSpeed - phaseSpeed) * SimulationUnits.MetersPerUnit,
                    (vb - arrivalSpeed) * SimulationUnits.MetersPerUnit,
                    lead, lead + phaseTime, lead + phaseTime + transferTime
                });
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
                seeds.Add(new[]
                {
                    (departureSpeed - va) * SimulationUnits.MetersPerUnit, (vb - arrivalSpeed) * SimulationUnits.MetersPerUnit,
                    lead + wait, lead + wait + transferTime
                });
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
        })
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
                seeds.Add(new[]
                {
                    (Math.Sqrt(a.Mu * (2 / ra - 1 / ac)) - va) * SimulationUnits.MetersPerUnit,
                    (vc - Math.Sqrt(a.Mu * (2 / rc - 1 / ac))) * SimulationUnits.MetersPerUnit,
                    (Math.Sqrt(a.Mu * (2 / rc - 1 / cb)) - vc) * SimulationUnits.MetersPerUnit,
                    (vb - Math.Sqrt(a.Mu * (2 / rb - 1 / cb))) * SimulationUnits.MetersPerUnit,
                    lead, lead + t1, lead + t1 + wait, lead + t1 + wait + t2
                });
            }
        }

        seeds.RemoveAll(x => burnCount != 0 && x.Length / 2 != burnCount);
        seeds.Sort((x, y) =>
        {
            int budget = Budget(x).CompareTo(Budget(y));
            return budget != 0 ? budget : x[x.Length - 1].CompareTo(y[y.Length - 1]);
        });
        // Check engine/fuel constraints before spending any propagation work.
        seeds.RemoveAll(x => !TryBuildBurns(x, SearchKind.Tangential));
        if (seeds.Count == 0) return SolveVectorTransfer();

        var acceptedTrials = new List<Trial>();
        int seedNumber = 0;
        for (int family = FirstFamily; family <= LastFamily; family++)
        {
            var familySeeds = DiverseSeeds(seeds, family, settings.ScalarCandidates, SearchKind.Tangential);
            CorrectFamily(familySeeds, SearchKind.Tangential, acceptedTrials, ref seedNumber);
        }

        var result = FinishSearch(acceptedTrials, SearchKind.Tangential, out _);
        if (result == null) return SolveVectorTransfer(acceptedTrials);

        // A cheap tangential transfer can converge at arrival but cross the
        // clearance zone first. Compare other approach angles before taking a detour.
        double cheapestValidated = double.PositiveInfinity;
        foreach (var plan in result.Candidates)
            cheapestValidated = Math.Min(cheapestValidated, plan.DeltaV);
        if (settings.Goal.ClearanceMeters <= 0 || !acceptedTrials.Exists(t =>
                WithinValidationTolerance(t, settings) && t.Dv + Math.Max(5, t.Dv * .1) < cheapestValidated))
            return result;

        return ComparePlans(result, SolveVectorTransfer());
    }

    private static double Budget(double[] x)
    {
        double total = 0;
        for (int i = 0; i < x.Length / 2; i++)
            total += Math.Abs(x[i]);
        return total;
    }
}
