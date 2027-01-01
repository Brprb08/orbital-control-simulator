using System;
using System.Collections.Generic;
using Unity.Mathematics;

public sealed partial class RendezvousPlanner
{
    private bool Fastest => timingPreference == TimingPreference.FastestArrival;

    private Result SolveVectorTransfer(List<Trial> scalarTrials = null)
    {
        progress?.SetStage("Searching vector transfers");
        var transfers = TransferWindows(out int directCount);
        var seeds = ExpandTransfers(transfers, directCount, out var phasingSeeds);
        var warmSeeds = TangentialStarts(scalarTrials);
        seeds.RemoveAll(x => !TryBuildBurns(x, SearchKind.Vector));
        seeds.Sort((x, y) => SeedScore(x).CompareTo(SeedScore(y)));
        if (seeds.Count == 0 && warmSeeds.Count == 0)
            return Fastest ? Fail("No transfer fits this engine and burn window. Try more thrust.") :
                Fail($"No feasible Lambert transfer fit the planning window and {settings.MaxBurnDeltaV:F0} m/s per-burn limit.");

        var acceptedTrials = new List<Trial>();
        int evaluated = 0;
        for (int family = FirstFamily; family <= LastFamily; family++)
        {
            var selected = SelectFamily(seeds, phasingSeeds, warmSeeds, family);
            CorrectFamily(selected, SearchKind.Vector, acceptedTrials, ref evaluated);
        }

        var result = FinishSearch(acceptedTrials, SearchKind.Vector, out string failure);
        if (result != null || settings.Goal.ClearanceMeters <= 0)
            return result ?? Fail(failure);
        if (burnCount == 2)
            return Fail(failure + " A routed approach may need 3 or 4 burns; choose Auto to search those routes.");

        // Staged approaches start from direct arcs, never the multi-revolution seeds.
        transfers.RemoveRange(directCount, transfers.Count - directCount);
        return SearchRoutes(transfers, evaluated, failure);
    }

    private List<double[]> TransferWindows(out int directCount)
    {
        Orbit(a, out double aa, out double pa, out _);
        Orbit(b, out double ab, out double pb, out _);
        double[] departures =
        {
            120,
            600,
            1800,
            Math.Min(pa, pb) * .25,
            Math.Min(pa, pb) * .5,
            Math.Min(pa, pb)
        };
        double transferAxis = (aa + ab) * .5;
        double hohmann = Math.PI * Math.Sqrt(transferAxis * transferAxis * transferAxis / a.Mu);
        // For circular pairs with a modest plane offset, the coplanar Hohmann
        // phase remains a useful departure seed. Lambert then accounts for the
        // actual 3D geometry. Sparse generic windows can miss this low-energy
        // family and favor an unnecessarily radial transfer.
        var departureWindows = new List<double>(departures);
        // Cover the entire horizon, including eccentric and highly inclined
        // cases where the circular phase/node estimates below do not apply.
        for (int window = 0; window <= 96; window++)
            departureWindows.Add(120 + (planningHorizon - 780) * window / 96.0);
        double3 normalA = math.normalizesafe(math.cross(a.StartPosition, a.StartVelocity));
        double3 normalB = math.normalizesafe(math.cross(b.StartPosition, b.StartVelocity));
        double planeCos = math.dot(normalA, normalB);
        double nA = 2 * Math.PI / pa, nB = 2 * Math.PI / pb;
        if (planeCos > Math.Cos(10.0 * Math.PI / 180) && Math.Abs(nB - nA) > 1e-10)
        {
            double phase = Math.Atan2(math.dot(normalA, math.cross(a.StartPosition, b.StartPosition)), math.dot(a.StartPosition, b.StartPosition));
            for (int revolution = -32; revolution <= 32; revolution++)
            {
                double departure = (Math.PI - nB * hohmann - phase + 2 * Math.PI * revolution) / (nB - nA);
                if (departure >= 120 && departure + hohmann < planningHorizon - 60 && !departureWindows.Exists(t => Math.Abs(t - departure) < 1))
                    departureWindows.Add(departure);
            }
        }

        if (planeCos > Math.Cos(10.0 * Math.PI / 180) && planeCos < Math.Cos(.05 * Math.PI / 180))
        {
            void AddNodeWindows(double3 position, double3 velocity, double3 otherNormal, double meanMotion, double arrivalOffset)
            {
                double sine = math.dot(otherNormal, velocity) / meanMotion;
                double cosine = math.dot(otherNormal, position);
                double firstAngle = Math.Atan2(-cosine, sine);
                for (int node = -1; node < 2 * planningHorizon * meanMotion / Math.PI + 2; node++)
                {
                    double center = (firstAngle + node * Math.PI) / meanMotion - arrivalOffset;
                    foreach (double offset in new[] { -300.0, 0.0, 300.0 })
                    {
                        double departure = center + offset;
                        if (departure >= 120 && departure + hohmann < planningHorizon - 60 && !departureWindows.Exists(t => Math.Abs(t - departure) < 1))
                            departureWindows.Add(departure);
                    }
                }
            }

            AddNodeWindows(a.StartPosition, a.StartVelocity, normalB, nA, 0);
            AddNodeWindows(b.StartPosition, b.StartVelocity, normalA, nB, hohmann);
        }

        var times = new List<double>();
        void AddTime(double seconds)
        {
            seconds = Math.Clamp(seconds, 600, planningHorizon - 180);
            for (int i = 0; i < times.Count; i++)
                if (Math.Abs(times[i] - seconds) < 1)
                    return;
            times.Add(seconds);
        }

        if (Fastest)
            foreach (double seconds in new[] { 600d, 900, 1200, 1800, 2400, 3600 })
                AddTime(seconds);

        foreach (double scale in new[]
        {
            .35,
            .5,
            .7,
            .85,
            1.0,
            1.2,
            1.5,
            2.0
        })
            AddTime(hohmann * scale);
        foreach (double scale in new[]
        {
            .25,
            .5,
            1.0,
            1.5,
            2.0
        })
            AddTime(Math.Max(pa, pb) * scale);

        var transferSeeds = new List<double[]>();
        foreach (double departureTime in departureWindows)
            foreach (double flightTime in times)
                for (int branch = 0; branch < 2; branch++)
                {
                    var seed = TransferSeed(departureTime, flightTime, branch == 1);
                    if (seed != null)
                        transferSeeds.Add(seed);
                }

        transferSeeds.Sort((x, y) => SeedScore(x).CompareTo(SeedScore(y)));
        foreach (var initial in DiverseSeeds(transferSeeds, 2, 12, SearchKind.Vector))
        {
            var current = initial;
            double departureStep = Math.Min(pa, pb) * .125;
            double flightStep = hohmann * .15;
            for (int iteration = 0; iteration < 16; iteration++)
            {
                var next = current;
                for (int departureDirection = -1; departureDirection <= 1; departureDirection++)
                    for (int flightDirection = -1; flightDirection <= 1; flightDirection++)
                    {
                        if (departureDirection == 0 && flightDirection == 0)
                            continue;
                        for (int branch = 0; branch < 2; branch++)
                        {
                            var candidate = TransferSeed(current[6] + departureDirection * departureStep,
                                current[7] - current[6] + flightDirection * flightStep, branch == 1);
                            if (SeedScore(candidate) < SeedScore(next))
                                next = candidate;
                        }
                    }

                if (ReferenceEquals(next, current))
                {
                    departureStep *= .5;
                    flightStep *= .5;
                    if (Math.Max(departureStep, flightStep) < 2)
                        break;
                }
                else
                    current = next;
            }

            transferSeeds.Add(current);
        }

        // A natural pass can fall between both the departure grid and the
        // mutual nodes. Aim a small correction at the pass before considering
        // longer phasing arcs. All seeds still require a full flight replay.
        if (!Fastest)
        {
            foreach (double arrival in NaturalPassTimes(a, b, Math.Min(pa, pb), planningHorizon, cancel))
            {
                foreach (double fraction in new[] { .15, .35, .65, .85 })
                {
                    double departure = Math.Max(120, arrival - fraction * pa);
                    var seed = TransferSeed(departure, arrival - departure, fraction > .5);
                    if (seed != null && seed[8] == 0) transferSeeds.Add(seed);
                    if (departure == 120) break;
                }
            }
        }

        directCount = transferSeeds.Count;
        if (!Fastest && planningHorizon > pa + 780)
            AddPhasingWindows(transferSeeds, normalA, normalB, pa, pb);
        return transferSeeds;
    }

    // A direct Lambert arc cannot represent a small period change accumulated
    // over several laps. Sample the target at both mutual nodes, where a
    // contact trajectory can stay in the departure plane. For coplanar
    // orbits the whole orbit is available, so use opposite reference rays.
    private void AddPhasingWindows(List<double[]> transferSeeds, double3 normalA, double3 normalB,
        double pa, double pb)
    {
        double nB = 2 * Math.PI / pb;
        double3 line = math.cross(normalA, normalB);
        double3 ray = math.normalizesafe(line, math.normalize(b.StartPosition));
        double3 h = math.cross(b.StartPosition, b.StartVelocity);
        double3 eccentricity = math.cross(b.StartVelocity, h) / b.Mu - math.normalize(b.StartPosition);
        double e = math.length(eccentricity);
        double3 peri = e > 1e-9 ? eccentricity / e : math.normalize(b.StartPosition);
        double3 transverse = math.cross(normalB, peri);
        double MeanAnomaly(double3 direction)
        {
            double anomaly = Math.Atan2(Math.Sqrt(Math.Max(0, 1 - e * e)) * math.dot(direction, transverse),
                math.dot(direction, peri) + e);
            return anomaly - e * Math.Sin(anomaly);
        }

        double startMean = MeanAnomaly(math.normalize(b.StartPosition));
        foreach (var direction in new[] { ray, -ray })
        {
            double first = (MeanAnomaly(direction) - startMean) / nB;
            first -= Math.Floor(first / pb) * pb;
            int passes = (int)Math.Floor((planningHorizon - 61 - first) / pb);
            // Bound the extra analytic work even for a long planning horizon.
            for (int pass = passes; pass >= 0; pass -= Math.Max(1, (passes + 11) / 12))
            {
                double arrival = first + pass * pb;
                for (int phase = 0; phase < 6; phase++)
                {
                    double departure = 120 + phase * pa / 6;
                    double flight = arrival - departure;
                    if (flight < pa || !KeplerPropagator.TryPropagateUniversal(a.StartPosition,
                        a.StartVelocity, a.Mu, departure, out var position, out _)) continue;
                    bool longWay = math.dot(normalA, math.cross(position, direction)) < 0;
                    int turns = (int)Math.Floor(flight / pa);
                    for (int laps = Math.Max(1, turns - 1); laps <= turns + 1; laps++)
                        for (int root = 0; root < 2; root++)
                        {
                            var seed = TransferSeed(departure, flight, longWay, laps, root == 1);
                            if (seed != null && seed[8] == 0) transferSeeds.Add(seed);
                        }
                }
            }
        }
    }

    // This stage uses analytic propagation only. Refine several different
    // low-cost windows before spending full-physics evaluations on them.
    private double[] TransferSeed(double departureTime, double flightTime, bool longWay, int laps = 0, bool secondRoot = false)
    {
        if (departureTime < 120 || departureTime >= planningHorizon - 600 ||
            flightTime < 600 || departureTime + flightTime >= planningHorizon - 60 ||
            !KeplerPropagator.TryPropagateUniversal(a.StartPosition, a.StartVelocity, a.Mu, departureTime,
                out var departurePosition, out var departureVelocity) ||
            !KeplerPropagator.TryPropagateUniversal(b.StartPosition, b.StartVelocity, b.Mu, departureTime + flightTime,
                out var targetPosition, out var targetVelocity))
            return null;
        cancel.ThrowIfCancellationRequested();
        double3 transferDeparture, transferArrival;
        double r1 = math.length(departurePosition), r2 = math.length(targetPosition);
        double axis = (r1 + r2) * .5;
        double halfPeriod = Math.PI * Math.Sqrt(axis * axis * axis / a.Mu);
        // Lambert's f/g formulation is singular at 180 degrees. Seed the
        // half-ellipse directly in the departure orbital plane, then let
        // finite-burn correction account for the waypoint and plane change.
        if (!longWay && math.dot(departurePosition / r1, targetPosition / r2) < -1 + 1e-8 && Math.Abs(flightTime - halfPeriod) < Math.Max(.01, halfPeriod * 1e-6))
        {
            double3 normal = math.normalizesafe(math.cross(departurePosition, departureVelocity));
            double3 tangent = math.normalizesafe(math.cross(normal, departurePosition));
            transferDeparture = tangent * Math.Sqrt(a.Mu * (2 / r1 - 1 / axis));
            transferArrival = -tangent * Math.Sqrt(a.Mu * (2 / r2 - 1 / axis));
        }
        else if (!TrySolveLambert(departurePosition, targetPosition + settings.Goal.Offset(targetPosition, targetVelocity),
            a.Mu, flightTime, longWay, out transferDeparture, out transferArrival, laps, secondRoot))
            return null;
        double3 dv1 = (transferDeparture - departureVelocity) * SimulationUnits.MetersPerUnit;
        double3 dv2 = settings.Goal.Mode == ArrivalMode.Intercept ? double3.zero :
            (targetVelocity + settings.Goal.OffsetVelocity(targetPosition, targetVelocity, b.Mu) - transferArrival) * SimulationUnits.MetersPerUnit;
        if (math.length(dv1) > settings.MaxBurnDeltaV || math.length(dv2) > settings.MaxBurnDeltaV)
            return null;
        double penalty = TransferArcPenalty(departurePosition, transferDeparture, a.Mu, flightTime, math.length(targetPosition));
        return new[]
        {
            dv1.x,
            dv1.y,
            dv1.z,
            dv2.x,
            dv2.y,
            dv2.z,
            departureTime,
            departureTime + flightTime,
            penalty
        };
    }

    private double SeedScore(double[] seed)
    {
        if (seed == null) return double.PositiveInfinity;
        double dv = VectorBudget(seed);
        return seed[seed.Length - 1] * 1e6 + (Fastest ? RapidArrivalScore(seed[seed.Length - 2], dv) : dv);
    }

    private List<double[]> ExpandTransfers(List<double[]> transferSeeds, int directCount,
        out HashSet<double[]> phasingSeeds)
    {
        var seeds = new List<double[]>();
        phasingSeeds = new HashSet<double[]>();
        for (int transferIndex = 0; transferIndex < transferSeeds.Count; transferIndex++)
        {
            var transfer = transferSeeds[transferIndex];
            bool phasing = transferIndex >= directCount;
            double departureTime = transfer[6], flightTime = transfer[7] - transfer[6];
            var dv1 = new double3(transfer[0], transfer[1], transfer[2]);
            var dv2 = new double3(transfer[3], transfer[4], transfer[5]);
            if (!KeplerPropagator.TryPropagateUniversal(a.StartPosition, a.StartVelocity, a.Mu, departureTime, out var departurePosition, out var departureVelocity))
                continue;
            double3 transferDeparture = departureVelocity + dv1 / SimulationUnits.MetersPerUnit;
            for (int family = FirstFamily; family <= LastFamily; family++)
            {
                if (settings.Goal.Mode == ArrivalMode.Intercept)
                {
                    // Arrival is a coast endpoint, independent of the final correction burn.
                    var intercept = new double[family * 4 + 2];
                    intercept[0] = dv1.x;
                    intercept[1] = dv1.y;
                    intercept[2] = dv1.z;
                    intercept[family * 3] = departureTime;
                    for (int i = 1; i < family; i++)
                    {
                        double3 correction = math.normalizesafe(transferDeparture) * Math.Max(2, math.length(dv1) * .01);
                        intercept[i * 3] = correction.x;
                        intercept[i * 3 + 1] = correction.y;
                        intercept[i * 3 + 2] = correction.z;
                        intercept[family * 3 + i] = departureTime + flightTime * i / family;
                    }

                    intercept[intercept.Length - 2] = departureTime + flightTime;
                    intercept[intercept.Length - 1] = transfer[8];
                    if (phasing) phasingSeeds.Add(intercept);
                    seeds.Add(intercept);
                    continue;
                }

                var seed = new double[family * 4 + 1];
                seed[0] = dv1.x;
                seed[1] = dv1.y;
                seed[2] = dv1.z;
                seed[(family - 1) * 3] = dv2.x;
                seed[(family - 1) * 3 + 1] = dv2.y;
                seed[(family - 1) * 3 + 2] = dv2.z;
                seed[family * 3] = departureTime;
                seed[family * 4 - 1] = departureTime + flightTime;
                // Seed a real intermediate correction, not a near-zero
                // placeholder that only inflates the reported burn count.
                for (int middle = 1; middle < family - 1; middle++)
                {
                    double fraction = (double)middle / (family - 1);
                    if (!KeplerPropagator.TryPropagateUniversal(departurePosition, transferDeparture, a.Mu, flightTime * fraction, out _, out var midVelocity))
                        midVelocity = transferDeparture;
                    double3 direction = math.normalizesafe(midVelocity, new double3(1, 0, 0));
                    double middleDeltaV = Math.Max(2.0, (math.length(dv1) + math.length(dv2)) * .01);
                    middleDeltaV = Math.Max(middleDeltaV, engine.Thrust / (engine.DryMass + engine.FuelMass) * MinExtraBurnDurationSeconds * 2);
                    seed[middle * 3] = direction.x * middleDeltaV;
                    seed[middle * 3 + 1] = direction.y * middleDeltaV;
                    seed[middle * 3 + 2] = direction.z * middleDeltaV;
                    seed[family * 3 + middle] = departureTime + flightTime * fraction;
                }

                seed[seed.Length - 1] = transfer[8];
                if (phasing) phasingSeeds.Add(seed);
                seeds.Add(seed);
            }
        }
        return seeds;
    }

    // Scalar burns can stall because they only adjust tangential thrust.
    // Preserve their best transfer windows when moving to vector correction,
    // instead of throwing away that work and relying only on Lambert seeds.
    private List<double[]> TangentialStarts(List<Trial> scalarTrials)
    {
        var warmSeeds = new List<double[]>();
        if (scalarTrials == null) return warmSeeds;
        for (int family = 2; family <= 4; family++)
        {
            Trial closest = null, cheapest = null;
            foreach (var trial in scalarTrials)
                if (trial.Burns.Length == family)
                {
                    if (closest == null || trial.Cost < closest.Cost)
                        closest = trial;
                    if (cheapest == null || trial.Dv < cheapest.Dv)
                        cheapest = trial;
                }

            var sources = new List<Trial>();
            if (cheapest != null)
                sources.Add(cheapest);
            if (closest != null && !ReferenceEquals(cheapest, closest))
                sources.Add(closest);
            foreach (var source in sources)
            {
                var seed = new double[family * 4 + 1];
                bool valid = true;
                for (int i = 0; i < family; i++)
                {
                    var burn = source.Burns[i];
                    double center = burn.Start + burn.Duration * .5;
                    progress?.BeginEvaluation();
                    if (!TrajectoryMatchedPredictor.TryPropagatePairToTime(a, b, center, cancel, out var state, source.Burns, 2f))
                    {
                        valid = false;
                        break;
                    }

                    double3 direction = math.normalizesafe(state.VA);
                    double magnitude = source.DeltaVs[i] * (burn.Type == BurnType.Retrograde ? -1 : 1);
                    seed[i * 3] = direction.x * magnitude;
                    seed[i * 3 + 1] = direction.y * magnitude;
                    seed[i * 3 + 2] = direction.z * magnitude;
                    seed[family * 3 + i] = center;
                }

                if (valid && TryBuildBurns(seed, SearchKind.Vector))
                    warmSeeds.Add(seed);
            }
        }
        return warmSeeds;
    }

    private List<double[]> SelectFamily(List<double[]> seeds, HashSet<double[]> phasingSeeds,
        List<double[]> warmSeeds, int family)
    {
        int candidateLimit = burnCount == 0 ? settings.VectorCandidates : settings.ExplicitVectorCandidates;
        // Long coasts are expensive to correct. Preserve direct alternatives
        // when many near-identical late phasing windows outrank them.
        var familySeeds = DiverseSeeds(seeds, family, candidateLimit, SearchKind.Vector);
        int longLimit = Math.Max(1, Math.Min(2, candidateLimit / 2));
        if (familySeeds.FindAll(phasingSeeds.Contains).Count > longLimit)
        {
            var direct = DiverseSeeds(seeds.FindAll(s => !phasingSeeds.Contains(s)),
                family, candidateLimit - longLimit, SearchKind.Vector);
            int keep = Math.Max(longLimit, candidateLimit - direct.Count);
            int seen = 0;
            familySeeds.RemoveAll(s => phasingSeeds.Contains(s) && ++seen > keep);
            foreach (var seed in direct)
                if (familySeeds.Count < candidateLimit && !familySeeds.Contains(seed))
                    familySeeds.Add(seed);
        }
        int warmCount = 0;
        foreach (var warm in warmSeeds)
            if ((warm.Length - 1) / 4 == family)
            {
                if (warmCount >= Math.Max(1, candidateLimit / 2))
                    break;
                if (familySeeds.Count == candidateLimit)
                    familySeeds.RemoveAt(familySeeds.Count - 1);
                familySeeds.Insert(warmCount++, warm);
            }

        return familySeeds;
    }

    private double3 RouteOffset(int route, int stage, int count, double3 position, double3 velocity)
    {
        double radius = Math.Max(settings.Goal.DistanceMeters * 2, settings.Goal.ContactDistanceMeters + 300);
        var staging = new ArrivalGoal(ArrivalMode.Waypoint, (WaypointDirection)(route - 1), radius, settings.Goal.ContactDistanceMeters);
        double3 offset = staging.Offset(position, velocity);
        if (count == 4 && stage == 2)
        {
            double3 final = settings.Goal.Offset(position, velocity);
            double distance = radius / SimulationUnits.MetersPerUnit;
            offset = math.normalizesafe(offset + math.normalizesafe(final) * distance,
                math.normalizesafe(math.cross(position, velocity))) * distance;
        }

        return offset;
    }

    // Bounded dogleg search. Every leg has its own Lambert seed, and every
    // staging point remains constrained during correction. Full-path clearance
    // validation below still decides whether a route is safe to offer.
    private Result SearchRoutes(List<double[]> transferSeeds, int evaluated, string failure)
    {
        progress?.SetStage("Searching approach routes");
        transferSeeds.Sort((x, y) => SeedScore(x).CompareTo(SeedScore(y)));
        var routed = new List<Trial>();
        var routeWindows = DiverseSeeds(transferSeeds, 2, 2, SearchKind.Vector);
        foreach (var window in routeWindows)
        {
            int first = burnCount == 0 ? 3 : burnCount;
            int last = burnCount == 0 ? 4 : burnCount;
            for (int count = first; count <= last; count++)
                for (int route = 1; route <= 6; route++)
                {
                    cancel.ThrowIfCancellationRequested();
                    double departure = window[6], arrivalTime = window[7], flight = arrivalTime - departure;
                    double approach = Math.Min(flight * .4, Math.Clamp(settings.Goal.DistanceMeters / 2, 300, 1800));
                    var timesAt = new double[count];
                    var positionsAt = new double3[count];
                    var desiredVelocity = new double3[count];
                    timesAt[0] = departure;
                    timesAt[count - 1] = arrivalTime;
                    bool valid = KeplerPropagator.TryPropagateUniversal(a.StartPosition, a.StartVelocity, a.Mu, departure, out positionsAt[0], out desiredVelocity[0]);
                    for (int stage = 1; stage < count && valid; stage++)
                    {
                        if (stage < count - 1)
                            timesAt[stage] = arrivalTime - approach * (count - 1 - stage) / (count - 2);
                        valid = KeplerPropagator.TryPropagateUniversal(b.StartPosition, b.StartVelocity, b.Mu,
                            timesAt[stage], out var targetPosition, out var targetVelocity);
                        positionsAt[stage] = targetPosition + (stage == count - 1
                            ? settings.Goal.Offset(targetPosition, targetVelocity)
                            : RouteOffset(route, stage, count, targetPosition, targetVelocity));
                        desiredVelocity[stage] = targetVelocity + settings.Goal.OffsetVelocity(targetPosition, targetVelocity, b.Mu);
                    }

                    if (!valid)
                        continue;
                    var impulses = new double3[count];
                    double3 incoming = desiredVelocity[0];
                    for (int leg = 0; leg < count - 1 && valid; leg++)
                    {
                        valid = TrySolveLambert(positionsAt[leg], positionsAt[leg + 1], a.Mu, timesAt[leg + 1] - timesAt[leg], false, out var outgoing, out var arriving);
                        impulses[leg] = (outgoing - incoming) * SimulationUnits.MetersPerUnit;
                        incoming = arriving;
                    }

                    if (!valid)
                        continue;
                    impulses[count - 1] = (desiredVelocity[count - 1] - incoming) * SimulationUnits.MetersPerUnit;
                    var seed = new double[count * 4 + 1];
                    for (int i = 0; i < count; i++)
                    {
                        seed[i * 3] = impulses[i].x;
                        seed[i * 3 + 1] = impulses[i].y;
                        seed[i * 3 + 2] = impulses[i].z;
                        seed[count * 3 + i] = timesAt[i];
                    }

                    seed[seed.Length - 1] = -route;
                    if (!TryBuildBurns(seed, SearchKind.Vector))
                        continue;
                    progress?.SetIteration(++evaluated, 0);
                    var trial = Correct(seed, SearchKind.Vector);
                    if (trial != null && HasMeaningfulBurns(trial))
                        routed.Add(trial);
                }

            // Validate after each window so a successful route ends the fallback.
            var result = FinishSearch(routed, SearchKind.Vector, out var routeFailure);
            if (result != null)
                return result;
            if (routed.Count > 0)
                failure = routeFailure;
            routed.Clear();
        }

        return Fail(failure + " No clear staged approach was found within the route search budget.");
    }
}
