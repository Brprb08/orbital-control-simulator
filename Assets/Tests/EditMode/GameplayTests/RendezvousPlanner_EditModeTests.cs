using System;
using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;
using Burn = TrajectoryMatchedPredictor.EncounterBurn;

public class RendezvousPlanner_EditModeTests
{
    [Test]
    public void Concurrent_searches_keep_their_own_arrival_goal_and_burn_count()
    {
        var chaser = CircularOrbit(700, 0, 0);
        var engine = new RendezvousPlanner.Propulsion(10000, 600, 400, 350, true);
        var center = new RendezvousPlanner.ArrivalGoal(RendezvousPlanner.ArrivalMode.Center,
            RendezvousPlanner.WaypointDirection.Retrograde, 0, 2);
        var intercept = new RendezvousPlanner.ArrivalGoal(RendezvousPlanner.ArrivalMode.Intercept,
            RendezvousPlanner.WaypointDirection.Retrograde, 0, 2);
        var first = System.Threading.Tasks.Task.Run(() => RendezvousPlanner.Solve(
            chaser, CircularOrbit(750, .2, 0), engine, default, burnCount: 3,
            timingPreference: RendezvousPlanner.TimingPreference.Balanced,
            settings: RendezvousPlanner.Settings.Default.WithGoal(center)));
        var second = System.Threading.Tasks.Task.Run(() => RendezvousPlanner.Solve(
            chaser, CircularOrbit(735, .2, .05), engine, default, burnCount: 1,
            settings: RendezvousPlanner.Settings.Default.WithGoal(intercept)));
        System.Threading.Tasks.Task.WaitAll(first, second);

        Assert.IsTrue(first.Result.Success, first.Result.Message);
        Assert.IsTrue(second.Result.Success, second.Result.Message);
        Assert.AreEqual(center.Mode, first.Result.Goal.Mode);
        Assert.AreEqual(intercept.Mode, second.Result.Goal.Mode);
        Assert.AreEqual(3, first.Result.Burns.Length);
        Assert.AreEqual(1, second.Result.Burns.Length);
    }

    [Test]
    public void Nearby_orbits_use_low_cost_phasing_and_offer_an_earlier_arrival()
    {
        const double r = 677.8137, mu = 398.600408824;
        double angle = 52 * Math.PI / 180;
        var x = new double3(1, 0, 0);
        var t = new double3(0, Math.Sin(angle), Math.Cos(angle));
        TrajectoryInitialState At(double u) => new(
            r * (x * Math.Cos(u) + t * Math.Sin(u)),
            Math.Sqrt(mu / r) * (t * Math.Cos(u) - x * Math.Sin(u)),
            1000, 2.2f, 4e-8f, mu, PhysicsConstants.EarthJ2Scale);
        var goal = new RendezvousPlanner.ArrivalGoal(RendezvousPlanner.ArrivalMode.Safe,
            RendezvousPlanner.WaypointDirection.Retrograde, 102, 2);
        var settings = RendezvousPlanner.Settings.Default.WithGoal(goal);
        var plan = RendezvousPlanner.Solve(At(0), At(.045),
            new RendezvousPlanner.Propulsion(10000, 600, 400, 350, true), default, settings: settings);
        Assert.True(plan.Success, plan.Message);
        Assert.AreEqual(2, plan.Burns.Length);
        Assert.Less(plan.DeltaV, 8, "This 400 km transfer previously cost 592 m/s.");
        Assert.LessOrEqual(plan.ArrivalSeconds, settings.MaxHorizon);
        Assert.IsTrue(Array.Exists(plan.Choices, other => other.ArrivalSeconds < plan.ArrivalSeconds));
        foreach (var option in plan.Choices)
        {
            Assert.True(option.Prediction.TrySample(option.ArrivalSeconds, out var end));
            Assert.True(goal.IsSatisfied(end.A, end.VA, end.B, end.VB, mu,
                settings.ValidationDistance, settings.ValidationSpeed));
        }
    }

    [TestCase(0, 60)]
    [TestCase(2, 60)]
    [TestCase(3, 60)]
    [TestCase(4, 60)]
    public void Circular_raise_compares_clear_approach_angles(int count, double budget)
    {
        var a = CircularOrbit(700, 0, 0);
        var b = CircularOrbit(710, .2, 0);
        var goal = new RendezvousPlanner.ArrivalGoal(RendezvousPlanner.ArrivalMode.Safe,
            RendezvousPlanner.WaypointDirection.Retrograde, 102, 2);
        var plan = RendezvousPlanner.Solve(a, b,
            new RendezvousPlanner.Propulsion(10000, 600, 400, 350, true), default,
            burnCount: count, settings: RendezvousPlanner.Settings.Default.WithGoal(goal));
        Assert.True(plan.Success, plan.Message);
        Assert.Less(plan.DeltaV, budget);
        if (count != 0) Assert.AreEqual(count, plan.Burns.Length);
        else
        {
            for (int family = 2; family <= 4; family++)
                Assert.True(Array.Exists(plan.Candidates, option => option.Burns.Length == family));
            foreach (var option in plan.Candidates)
                Assert.LessOrEqual(plan.DeltaV, option.DeltaV);
        }
        Assert.IsTrue(plan.Prediction.MaintainsClearance(goal.ClearanceMeters));
        Assert.IsTrue(TrajectoryMatchedPredictor.TryPropagatePairToTime(a, b,
            plan.ArrivalSeconds, default, out var end, plan.Burns));
        Assert.True(goal.IsSatisfied(end.A, end.VA, end.B, end.VB, a.Mu, 200, .2));
    }

    [Test]
    public void Save_fuel_keeps_the_cheapest_plan_when_arrival_choices_overlap()
    {
        var best = Plan(100, 11000);
        var early = Plan(106, 4500);
        var earliest = Plan(109, 110);
        var other = Plan(110, 120);
        var pool = new[] { other, earliest, early, best };
        foreach (var plan in pool) plan.Phasing = true;
        var winner = RendezvousPlanner.RankPlans(pool, RendezvousPlanner.TimingPreference.SaveFuel, null);
        Assert.AreSame(best, winner);
        CollectionAssert.AreEquivalent(pool, winner.Candidates);
        Assert.LessOrEqual(winner.Choices.Length, 3);
        CollectionAssert.AllItemsAreUnique(winner.Choices);
    }

    [Test]
    public void Safe_phasing_handles_a_wide_gap_with_J2()
    {
        const double mu = 398.600408824, r = 700;
        double inclination = 52 * Math.PI / 180;
        var axis = new double3(1, 0, 0);
        var tangent = new double3(0, Math.Sin(inclination), Math.Cos(inclination));
        TrajectoryInitialState At(double u) => new(
            r * (axis * Math.Cos(u) + tangent * Math.Sin(u)),
            Math.Sqrt(mu / r) * (tangent * Math.Cos(u) - axis * Math.Sin(u)),
            1000, 0, 0, mu, PhysicsConstants.EarthJ2Scale);
        var goal = new RendezvousPlanner.ArrivalGoal(RendezvousPlanner.ArrivalMode.Safe,
            RendezvousPlanner.WaypointDirection.Retrograde, 102, 2);
        var plan = RendezvousPlanner.Solve(At(0), At(.65),
            new RendezvousPlanner.Propulsion(10000, 600, 400, 350, true), default,
            settings: RendezvousPlanner.Settings.Default.WithGoal(goal));
        Assert.True(plan.Success, plan.Message);
        Assert.Less(plan.DeltaV, 60, "The previous search spent 234 m/s on this transfer.");
        Assert.True(plan.Prediction.MaintainsClearance(goal.ClearanceMeters));
        Assert.True(plan.Prediction.TrySample(plan.ArrivalSeconds, out var end));
        Assert.True(goal.IsSatisfied(end.A, end.VA, end.B, end.VB, mu, 200, .2));
    }

    [Test]
    public void Safe_arrival_rejects_a_slow_drift_back_into_the_target()
    {
        const double r = 700, gap = 102;
        var target = CircularOrbit(r, 0, 0);
        var follower = CircularOrbit(r, -gap / (10000 * r), 0);
        var goal = new RendezvousPlanner.ArrivalGoal(RendezvousPlanner.ArrivalMode.Safe,
            RendezvousPlanner.WaypointDirection.Retrograde, gap, 2);
        double period = 2 * Math.PI * Math.Sqrt(r * r * r / target.Mu);
        // A small retrograde offset causes the follower to close the entire
        // gap after one revolution, well outside the old 60 second check.
        var slow = follower.StartVelocity - math.normalize(follower.StartVelocity) * (gap / (3 * period * 10000));
        bool Clear(double3 velocity) => RendezvousPlanner.ClearAfterArrival(follower, target,
            new TrajectoryMatchedPredictor.EncounterSample(0, follower.StartPosition, target.StartPosition,
                velocity, target.StartVelocity), 0, goal.ClearanceMeters, default);
        Assert.True(goal.IsSatisfied(follower.StartPosition, slow, target.StartPosition,
            target.StartVelocity, target.Mu, 200, .2));
        Assert.False(Clear(slow));
        Assert.True(Clear(follower.StartVelocity));
    }

    [Test]
    public void Completed_burn_queue_keeps_plan_active_for_arrival_coast()
    {
        var owner = new GameObject("Rendezvous lifecycle test");
        try
        {
            var manager = owner.AddComponent<ManeuverNodeManager>();
            var first = new ManeuverNode { burnTime = 10, duration = 2, isFinalized = true };
            var second = new ManeuverNode { burnTime = 20, duration = 3, isFinalized = true };
            var body = owner.AddComponent<NBody>();
            first.targetBody = second.targetBody = body;
            body.Onboard.Schedule(first);
            body.Onboard.Schedule(second);
            manager.AttachSchedule(body);
            typeof(ManeuverNodeManager).GetProperty("HasRendezvousPlan").SetValue(manager, true);
            typeof(ManeuverNodeManager).GetField("rendezvousPlan", BindingFlags.Instance | BindingFlags.NonPublic)
                .SetValue(manager, new RendezvousPlanner.Result { ArrivalSeconds = 40 });

            body.Onboard.Complete(first);
            Assert.AreSame(second, manager.CurrentNode);
            Assert.AreEqual(1, manager.GetRendezvousSchedule().Length);
            body.Onboard.Complete(second);
            Assert.IsNull(manager.CurrentNode);
            Assert.IsTrue(manager.HasRendezvousPlan, "Arrival must still be verified after the final burn.");
            Assert.IsEmpty(manager.GetRendezvousSchedule());
            Assert.IsFalse(RendezvousFlightSchedule.TryGetLastBurnEnd(
                Array.Empty<Burn>(), out _));
        }
        finally { UnityEngine.Object.DestroyImmediate(owner); }
    }

    [Test]
    public void Remaining_burn_schedule_reports_last_end_without_assuming_a_burn_exists()
    {
        var burns = new[] {
            new Burn(10, 2, BurnType.Prograde, 1000, 500, 20, 300, true),
            new Burn(20, 3, BurnType.Retrograde, 1000, 500, 20, 300, true)
        };
        Assert.IsTrue(RendezvousFlightSchedule.TryGetLastBurnEnd(burns, out double end));
        Assert.AreEqual(23, end);
        Assert.IsFalse(RendezvousFlightSchedule.TryGetLastBurnEnd(null, out end));
        Assert.AreEqual(0, end);
    }

    [TestCase(RendezvousPlanner.WaypointDirection.Prograde, 0, 10, 0)]
    [TestCase(RendezvousPlanner.WaypointDirection.Retrograde, 0, -10, 0)]
    [TestCase(RendezvousPlanner.WaypointDirection.RadialOut, 10, 0, 0)]
    [TestCase(RendezvousPlanner.WaypointDirection.RadialIn, -10, 0, 0)]
    public void Waypoint_offsets_follow_target_orbital_frame(
        RendezvousPlanner.WaypointDirection direction, double x, double y, double z)
    {
        var goal = new RendezvousPlanner.ArrivalGoal(
            RendezvousPlanner.ArrivalMode.Waypoint, direction, 10, 1);
        double3 offset = goal.Offset(new double3(700, 0, 0), new double3(0, 0.75, 0));
        Assert.AreEqual(x, offset.x * SimulationUnits.MetersPerUnit, 1e-8);
        Assert.AreEqual(y, offset.y * SimulationUnits.MetersPerUnit, 1e-8);
        Assert.AreEqual(z, offset.z * SimulationUnits.MetersPerUnit, 1e-8);
    }

    [Test]
    public void Safe_arrival_rejects_contact_even_when_position_and_velocity_match()
    {
        var goal = new RendezvousPlanner.ArrivalGoal(
            RendezvousPlanner.ArrivalMode.Safe,
            RendezvousPlanner.WaypointDirection.Prograde, 20, 5);
        var target = new double3(700, 0, 0);
        var velocity = new double3(0, 0.75, 0);
        Assert.IsTrue(goal.IsSatisfied(target + goal.Offset(target, velocity),
            velocity + goal.OffsetVelocity(target, velocity, 398.6), target, velocity,
            398.6, 5, 0.5));
        Assert.IsFalse(goal.IsSatisfied(target, velocity, target, velocity,
            398.6, 100, 100));
    }

    [Test]
    public void Intercept_arrival_is_confirmed_by_collision_not_proximity_rule()
    {
        var goal = new RendezvousPlanner.ArrivalGoal(
            RendezvousPlanner.ArrivalMode.Intercept,
            RendezvousPlanner.WaypointDirection.Prograde, 0, 10);
        var same = new double3(700, 0, 0);
        Assert.IsFalse(goal.IsSatisfied(same, double3.zero, same, double3.zero,
            398.6, 100, 100));
    }

    [Test]
    public void RankPlans_changes_choice_with_wait_preference_but_preserves_candidate_pool()
    {
        var early = Plan(120, 100);
        var efficient = Plan(100, 7200);
        var settings = RendezvousPlanner.Settings.Default;
        var fuelChoice = RendezvousPlanner.RankPlans(new[] { early, efficient },
            RendezvousPlanner.TimingPreference.SaveFuel, settings);
        Assert.AreSame(efficient, fuelChoice);
        var soonChoice = RendezvousPlanner.RankPlans(new[] { early, efficient },
            RendezvousPlanner.TimingPreference.StartSooner, settings);
        Assert.AreSame(early, soonChoice);
        Assert.AreEqual(2, soonChoice.Candidates.Length);
    }

    [TestCase(100, 126, 72000)] // Long waits cannot override the percentage cap.
    [TestCase(1500, 1601, 72000)] // Absolute cap on expensive transfers.
    [TestCase(100, 101, 160)] // Spending 1% for a minute is poor value.
    [TestCase(3, 4, 72000)] // Cheap phasing transfers stay cheap.
    public void Start_sooner_rejects_overpriced_departures(double cost, double earlyCost, double start)
    {
        var efficient = Plan(cost, start);
        var winner = RendezvousPlanner.RankPlans(new[] { Plan(earlyCost, 100), efficient },
            RendezvousPlanner.TimingPreference.StartSooner, null);
        CollectionAssert.AreEqual(new[] { efficient }, winner.Choices);
        Assert.AreEqual(2, winner.Candidates.Length);
    }

    [Test]
    public void Timing_priorities_keep_the_same_pool_and_exclude_late_arrivals()
    {
        var efficient = Plan(100, 10800);
        var balanced = Plan(105, 5400);
        var sooner = Plan(120, 120);
        var detour = Plan(101, 60);
        detour.ArrivalSeconds = efficient.ArrivalSeconds + 3600;
        var pool = new[] { detour, sooner, efficient, balanced };
        var expected = new[] { efficient, balanced, sooner, sooner };
        foreach (RendezvousPlanner.TimingPreference mode in Enum.GetValues(typeof(RendezvousPlanner.TimingPreference)))
        {
            var winner = RendezvousPlanner.RankPlans(pool, mode, null);
            Assert.AreSame(expected[(int)mode], winner);
            if (mode == RendezvousPlanner.TimingPreference.FastestArrival)
                CollectionAssert.AreEqual(new[] { sooner }, winner.Choices);
            else
                CollectionAssert.Contains(winner.Choices, efficient);
            CollectionAssert.DoesNotContain(winner.Choices, detour);
            CollectionAssert.AreEquivalent(pool, winner.Candidates);
            pool = (RendezvousPlanner.Result[])winner.Candidates.Clone();
            Array.Reverse(pool);
        }
    }

    [Test]
    public void Settings_enforce_valid_search_and_validation_ranges()
    {
        var defaults = RendezvousPlanner.Settings.Default;
        var settings = new RendezvousPlanner.Settings(double.NaN, double.PositiveInfinity,
            0, 100, 0, 0, 100, -1, -3, -2, 0, 0, 0, 0, 0, 0, 0);
        Assert.GreaterOrEqual(settings.MinHorizon, 3600);
        Assert.GreaterOrEqual(settings.MaxHorizon, settings.MinHorizon);
        Assert.AreEqual(1, settings.ScalarCandidates);
        Assert.AreEqual(16, settings.VectorCandidates);
        Assert.AreEqual(0, settings.FuelIterations);
        Assert.GreaterOrEqual(settings.ValidationDistance, settings.OptimizerDistance);
        Assert.GreaterOrEqual(settings.ValidationSpeed, settings.OptimizerSpeed);
        Assert.AreEqual(defaults.Goal.Mode, settings.Goal.Mode);
    }

    [Test]
    public void What_budget_spends_extra_delta_v_only_for_meaningful_time_savings()
    {
        var expensive = Plan(22000, 120);
        var close = Plan(12000, 150);
        var late = Plan(12000, 5400);
        const RendezvousPlanner.TimingPreference mode = RendezvousPlanner.TimingPreference.FastestArrival;
        Assert.AreSame(close, RendezvousPlanner.RankPlans(new[] { expensive, close }, mode, null));
        Assert.AreSame(expensive, RendezvousPlanner.RankPlans(new[] { late, expensive }, mode, null));
    }

    [Test]
    public void Fastest_arrival_requires_unlimited_fuel_and_can_exceed_the_normal_budget()
    {
        const double mu = PhysicsConstants.EarthMuMeters / 1e12;
        var a = new TrajectoryInitialState(new double3(700, 0, 0),
            new double3(0, 1.18 * Math.Sqrt(mu / 700), 0), 1000, 0, 0, mu);
        var b = CircularOrbit(678, .5, 1.4);
        var goal = new RendezvousPlanner.ArrivalGoal(RendezvousPlanner.ArrivalMode.Safe,
            RendezvousPlanner.WaypointDirection.Retrograde, 102, 2);
        var settings = RendezvousPlanner.Settings.Default.WithGoal(goal);
        RendezvousPlanner.Result Solve(bool finite) => RendezvousPlanner.Solve(a, b,
            new RendezvousPlanner.Propulsion(50000, 600, 400, 350, finite), default,
            timingPreference: RendezvousPlanner.TimingPreference.FastestArrival, settings: settings);

        Assert.IsFalse(Solve(true).Success);
        var plan = Solve(false);
        Assert.IsTrue(plan.Success, plan.Message);
        Assert.Greater(plan.DeltaV, settings.MaxVectorDeltaV);
        Assert.IsTrue(plan.Prediction.MaintainsClearance(goal.ClearanceMeters));
        Assert.IsTrue(TrajectoryMatchedPredictor.TryPropagatePairToTime(a, b,
            plan.ArrivalSeconds, default, out var end, plan.Burns));
        Assert.IsTrue(goal.IsSatisfied(end.A, end.VA, end.B, end.VB, mu,
            settings.ValidationDistance, settings.ValidationSpeed));
    }

    [TestCase(700, .05, 0, 60)]
    [TestCase(720, .2, 0, 180)]
    [TestCase(710, .1, .025, 220)]
    public void Safe_transfer_replays_with_clearance_and_within_delta_v_budget(
        double radius, double phase, double tilt, double budget)
    {
        // Circular orbits, no drag, 10 km per simulation unit. The first two
        // cases used to select clear but expensive detours above 500 m/s.
        const double mu = PhysicsConstants.EarthMuMeters / 1e12;
        var controlled = CircularOrbit(700, 0, 0);
        var target = CircularOrbit(radius, phase, tilt);
        var engine = new RendezvousPlanner.Propulsion(10000, 600, 400, 350, true);
        var goal = new RendezvousPlanner.ArrivalGoal(RendezvousPlanner.ArrivalMode.Safe,
            RendezvousPlanner.WaypointDirection.Retrograde, 102, 2);
        var settings = RendezvousPlanner.Settings.Default.WithGoal(goal);
        var plan = RendezvousPlanner.Solve(controlled, target, engine, default, settings: settings);

        Assert.IsTrue(plan.Success, plan.Message);
        Assert.Less(plan.DeltaV, budget);
        Assert.IsTrue(plan.Prediction.MaintainsClearance(goal.ClearanceMeters));
        // Replay from the original states, independently of timeline interpolation.
        Assert.IsTrue(TrajectoryMatchedPredictor.TryPropagatePairToTime(controlled, target,
            plan.ArrivalSeconds, default, out var end, plan.Burns));
        Assert.IsTrue(goal.IsSatisfied(end.A, end.VA, end.B, end.VB, mu,
            settings.ValidationDistance, settings.ValidationSpeed));
    }

    // Deliberately opt-in: these cases replay long transfers with flight physics.
    [Test, Explicit("Runs 20 full intercept searches")]
    public void SaveFuel_randomized_intercept_benchmark()
    {
        var goal = new RendezvousPlanner.ArrivalGoal(RendezvousPlanner.ArrivalMode.Intercept,
            default, 0, 20);
        var settings = RendezvousPlanner.Settings.Default.WithGoal(goal);
        var engine = new RendezvousPlanner.Propulsion(50000, 600, 400, 350, false);
        var failures = new List<int>();
        for (int i = 0; i < 20; i++)
        {
            var random = new System.Random(40878 + i);
            double Next() => random.NextDouble();
            int kind = i % 5;
            double radius = 700 + 200 * Next();
            double other = radius + (kind == 0 ? 0 : kind == 1 ? 100 * Next() : 20 * Next() - 10);
            double inclination = kind switch
            {
                0 => 0,                         // coplanar
                1 => .2 * Next(),               // eccentric
                2 => Math.PI * .5,              // polar
                3 => Math.PI * (.65 + .35 * Next()), // retrograde
                _ => .4 + .7 * Next()           // inclined
            };
            var a = PeriapsisOrbit(radius, 6.28 * Next(), 0, kind == 1 ? .3 * Next() : 0);
            var b = PeriapsisOrbit(other, 6.28 * Next(), inclination, kind == 1 ? .4 * Next() : 0);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var result = RendezvousPlanner.Solve(a, b, engine, default, burnCount: i < 5 ? 0 : 1,
                timingPreference: RendezvousPlanner.TimingPreference.SaveFuel, settings: settings);
            TestContext.WriteLine($"Case {i}: {result.DeltaV:F3} m/s, arrival {result.ArrivalSeconds:F0} s, " +
                $"{clock.ElapsedMilliseconds} ms, {result.Message}");
            if (!result.Success || !double.IsFinite(result.DeltaV) || !(result.SeparationMeters <= goal.ContactDistanceMeters))
                failures.Add(i);
        }
        Assert.IsEmpty(failures, "Failed intercept cases");
    }

    private static TrajectoryInitialState CircularOrbit(double r, double angle, double inclination)
        => PeriapsisOrbit(r, angle, inclination, 0);

    private static TrajectoryInitialState PeriapsisOrbit(double r, double angle, double inclination, double eccentricity)
    {
        const double mu = PhysicsConstants.EarthMuMeters / 1e12;
        double3 tangent = new double3(0, Math.Cos(inclination), Math.Sin(inclination));
        double3 radial = new double3(1, 0, 0);
        double c = Math.Cos(angle), s = Math.Sin(angle);
        return new TrajectoryInitialState((radial * c + tangent * s) * r,
            (tangent * c - radial * s) * Math.Sqrt(mu * (1 + eccentricity) / r), 1000, 0, 0, mu);
    }

    private static RendezvousPlanner.Result Plan(double deltaV, double start) =>
        new RendezvousPlanner.Result {
            DeltaV = deltaV, ArrivalSeconds = start + 1000,
            Burns = new[] { new Burn(start, 5, BurnType.Prograde, 1000, 500, 20, 300, true) }
        };
}
