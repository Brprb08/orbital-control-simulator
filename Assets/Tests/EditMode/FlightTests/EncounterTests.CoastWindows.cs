using System.Threading;
using NUnit.Framework;
using Unity.Mathematics;
using Coast = SatelliteContactForecast.Coast;

public sealed partial class EncounterTests
{
    [TestCase(-8, 0, .190983005625)]
    [TestCase(0, 8, .5)]
    [TestCase(-4, 4, .5)]
    public void CurvedContactCanEnterAndLeaveBetweenIdenticalClearEndpoints(
        double initialRate, double finalRate, double expectedEntry)
    {
        // Both inner controls matter. The last case just touches the sphere.
        var p = new double3(2, 0, 0);
        var v = new double3(initialRate, 0, 0);
        var w = new double3(finalRate, 0, 0);
        Assert.False(ContactGeometry.ArcClearsSphere(p, v, p, w, 1, 1));
        Assert.True(ContactGeometry.RelativeContact(p, v, p, w, 1, 1, out double entry));
        Assert.AreEqual(expectedEntry, entry, initialRate == -4 ? .00005 : 1e-7);
    }

    [Test]
    public void DiagonalPassCanClearTheSphereEvenWhenItsBoxOverlaps()
    {
        var p = new double3(4, 3, 0);
        var q = new double3(3, 4, 0);
        var v = q - p;
        Assert.True(ContactGeometry.ArcClearsSphere(p, v, q, v, 1, 4.7));
        Assert.False(ContactGeometry.RelativeContact(p, v, q, v, 1, 4.7, out _));
        Assert.True(ContactGeometry.RelativeContact(p, v, q, v, 1, 4.96, out _));
    }

    [TestCase(31.5)]
    [TestCase(900)]
    [TestCase(912.345)]
    [TestCase(914.999)]
    public void ANewCoastSeesTheSameCrossingAsAFreshSweep(double elapsed)
    {
        Build();
        const double horizon = 1187.25;
        var window = new ConjunctionSweep.CoastWindow(2, horizon);
        var before = ConjunctionSweep.Find(new[] {
            new Coast(ship.state.position, ship.state.velocity, ship, 10), new Coast(relay, earth, 0)
        }, Mu, earth.radius, horizon, default, window: window);
        Assert.IsEmpty(before);

        Coast Advance(NBody body, double at)
        {
            var path = new Coast(body, earth, 0);
            Assert.True(path.Advance(Mu, at));
            return new Coast(path.Position, path.Velocity, body, double.PositiveInfinity);
        }
        var a = Advance(ship, elapsed);
        var b = Advance(relay, elapsed);
        var after = window.Revise(before, new[] { 0 }, new[] { a, b }, Mu, earth.radius, elapsed, default);
        var check = ConjunctionSweep.Find(new[] { a, b }, Mu, earth.radius, horizon - elapsed, default);
        Assert.AreEqual(1, check.Count);
        Assert.AreEqual(1, after.Count);
        Assert.AreEqual(check[0].Meters, after[0].Meters, .01);
        Assert.AreEqual(elapsed + check[0].Seconds, after[0].Seconds, 1e-6);

        // Another command in the same interval, followed by two simultaneous
        // cutoffs. Never keep the old warning or report the same pair twice.
        elapsed += .0001;
        var hidden = window.Revise(after, new[] { 1 }, new[] { Advance(ship, elapsed), default }, Mu, earth.radius, elapsed, default);
        Assert.IsEmpty(hidden);
        elapsed += .0001;
        var both = window.Revise(hidden, new[] { 0, 1 }, new[] { Advance(ship, elapsed), Advance(relay, elapsed) },
            Mu, earth.radius, elapsed, default);
        Assert.AreEqual(1, both.Count);
        Assert.AreEqual(80, both[0].Meters, .01);

        var cancelled = new CancellationToken(true);
        Assert.Throws<System.OperationCanceledException>(() =>
            window.Revise(both, new[] { 1 }, new[] { a, b }, Mu, earth.radius, elapsed, cancelled));
    }

    [Test]
    public void WarpCannotUseAHitOrAnUncheckedJoinAsAClearWarningHorizon()
    {
        Build();
        var progress = new ConjunctionSweep.ClearPrefix();
        Assert.False(progress.Covers(0));
        (relay.state.position, relay.state.velocity) = OpposingOrbit(2800);
        double first = 2790 - ConjunctionSweep.Horizon;
        var passes = ConjunctionSweep.Find(new[] { new Coast(ship, earth, 0), new Coast(relay, earth, 0) },
            Mu, earth.radius, 4800, default, clear: progress);
        Assert.That(passes[0].Seconds, Is.InRange(2799.99, 2800.01));
        Assert.True(progress.Covers(first - .01));
        Assert.False(progress.Covers(first));
        Assert.False(progress.Covers(100));

        progress = new ConjunctionSweep.ClearPrefix();
        relay.state.position = new double3(900, 0, 0);
        relay.state.velocity = new double3(0, 0, math.sqrt(Mu / 900));
        var clear = ConjunctionSweep.Find(new[] { new Coast(ship, earth, 0), new Coast(relay, earth, 0) },
            Mu, earth.radius, ConjunctionSweep.Horizon + 60, default, clear: progress);
        Assert.IsEmpty(clear);
        Assert.True(progress.Covers(50));
        Assert.False(progress.Covers(60));
    }

    [Test]
    public void AvoidanceForecastFollowsTheRevisedPassBeyondTheWarningHorizon()
    {
        Build();
        const double horizon = ConjunctionSweep.Horizon;
        (relay.state.position, relay.state.velocity) = OpposingOrbit(horizon - .01);
        using var watch = new ConjunctionMonitor(ctx);
        watch.Tick();
        Assert.True(watch.Current.Impact);
        var burn = new FleetCommand { Amount = 1, Direction = BurnType.Prograde, Delay = 60 };
        var draft = burn.Preview(ctx, ship).Node;
        var clipped = ConjunctionSweep.After(draft, relay, earth, 0, horizon).Value;
        var full = ConjunctionSweep.After(draft, relay, earth, 0, horizon + 600).Value;
        Assert.Greater(full.Seconds, horizon);
        Assert.Greater(clipped.Meters, full.Meters + 100);
        Assert.True(clipped.ClosingAtEnd);
        var displayed = ConjunctionSweep.After(draft, relay, earth, 0, watch.Current.ReviewSeconds(0)).Value;
        Assert.False(displayed.ClosingAtEnd);
        Assert.AreEqual(full.Meters, displayed.Meters, .01);
        Assert.AreEqual(full.Seconds, displayed.Seconds, .00001);

        relay.Onboard.Schedule(new ManeuverNode { targetBody = relay, isFinalized = true,
            burnTime = horizon, duration = 1, burnType = BurnType.Prograde });
        Assert.AreEqual(horizon, watch.Current.ReviewSeconds(0));
        Assert.AreEqual(horizon - 20, watch.Current.ReviewSeconds(20));
    }

    [Test]
    public void AFailedScreenCannotAuthorizeTheNextWarpAtTheSameEpoch()
    {
        Build();
        (relay.state.position, relay.state.velocity) = OpposingOrbit(EncounterFlight.PassTime);
        using var watch = new ConjunctionMonitor(ctx);
        ctx.Approaches = watch;
        var clock = ctx.TimeController;
        clock.Initialize(ctx);
        var trip = new CoastStop(CoastStop.Event.Period, 1200, ship);
        Assert.True(clock.WarpTo(trip));
        Assert.False(watch.ReadyForWarp());

        // Replace the worker after it captured the current epoch and revision.
        var field = typeof(ConjunctionMonitor).GetField("job",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
        var job = (ForecastJob<System.Collections.Generic.List<ConjunctionSweep.Pass>>)field.GetValue(watch);
        UnityEngine.TestTools.LogAssert.Expect(UnityEngine.LogType.Exception,
            new System.Text.RegularExpressions.Regex("Intentional screening failure"));
        job.Start(_ => throw new System.InvalidOperationException("Intentional screening failure"));
        Assert.True(SpinWait.SpinUntil(() =>
        {
            watch.Tick();
            return clock.Destination == null;
        }, 5000));
        Assert.AreEqual(1, clock.RequestedScale);
        Assert.True(clock.WarpTo(trip));
        Assert.False(watch.ReadyForWarp(), "A retry must wait for a new screen.");
        Assert.True(SpinWait.SpinUntil(() =>
        {
            ctx.BodyService.AdvanceEventWarp();
            return clock.Destination == null;
        }, 5000));
        Assert.True(watch.Current.Impact);
        Assert.AreEqual(0, ctx.BodyRuntimeCoordinator.SimulationTimeSeconds);
    }

    [Test]
    public void AbandonedForecastCannotPublishAfterItsReplacement()
    {
        var job = new ForecastJob<int>();
        using var started = new ManualResetEventSlim();
        using var done = new ManualResetEventSlim();
        job.Start(token =>
        {
            started.Set();
            token.WaitHandle.WaitOne(5000);
            done.Set();
            return 17;
        });
        Assert.True(started.Wait(5000));
        job.Start(_ => 42);
        Assert.True(done.Wait(5000));
        int result = 0;
        System.Exception error = null;
        Assert.True(SpinWait.SpinUntil(() => job.TryTake(out result, out error), 5000));
        Assert.IsNull(error);
        Assert.AreEqual(42, result);
        Assert.False(job.Pending);
        Assert.False(job.TryTake(out _, out _));
    }

    [Test]
    public void StoppingAPlannerDrainsTheWorkerAndDiscardsItsResult()
    {
        var job = new ForecastJob<int>();
        job.Start(_ => 17);
        job.RequestStop();
        Assert.True(job.Pending && job.Stopping);
        Assert.True(SpinWait.SpinUntil(() =>
        {
            Assert.False(job.TryTake(out var result, out var error));
            Assert.Zero(result);
            Assert.IsNull(error);
            return !job.Pending;
        }, 5000));
        Assert.False(job.Stopping);
    }

    [Test]
    public void WarpStopsWhenTheWarningWindowOpensBetweenTwoTicks()
    {
        Build();
        const double warning = 73.456;
        (relay.state.position, relay.state.velocity) = OpposingOrbit(ConjunctionSweep.Horizon + warning);
        using var watch = new ConjunctionMonitor(ctx);
        ctx.Approaches = watch;
        var clock = ctx.TimeController;
        clock.Initialize(ctx);
        Assert.True(clock.WarpTo(new CoastStop(CoastStop.Event.Period, 800, ship)));
        Assert.True(SpinWait.SpinUntil(() =>
        {
            ctx.BodyService.AdvanceEventWarp();
            return clock.Destination == null;
        }, 5000));
        Assert.True(watch.AutoPaused);
        Assert.True(watch.Current.Impact);
        double stopped = ctx.BodyRuntimeCoordinator.SimulationTimeSeconds;
        Assert.AreEqual(warning, stopped, .001);
        Assert.AreEqual(ConjunctionSweep.Horizon, watch.Current.When - stopped, .000001);
        Assert.AreEqual(1, clock.RequestedScale);
    }

    [TestCase(50)]
    [TestCase(1)]
    public void CollisionBoundsIncludeAccelerationFromAnUpcomingIgnition(int step)
    {
        Build();
        ctx.DisableDrag = false;
        ctx.EnableJ2 = true;
        // Same orbit, 300 m apart. A burn after 22 s closes the gap, even
        // though the initial relative velocity is zero.
        relay.state.position = ship.state.position + new double3(0, 0, .03);
        relay.state.velocity = ship.state.velocity;
        ship.Onboard.Schedule(new ManeuverNode { targetBody = ship, isFinalized = true,
            burnTime = 22, duration = 25, burnType = BurnType.Prograde });
        int contacts = 0;
        ctx.BodyRuntimeCoordinator.SatellitesCollided += (a, b, p) => contacts++;
        for (int i = 0; i < 50 && contacts == 0; i += step) ctx.BodyService.AdvancePhysics(step);
        Assert.AreEqual(1, contacts);
    }

    [Test]
    public void LargeFleetWarpStopsOnANewPostBurnEncounterAndInvalidatesOnEdit()
    {
        Build();
        var clock = ctx.TimeController;
        clock.Initialize(ctx);
        NBody other = null;
        for (int i = 0; i < 126; i++)
        {
            double angle = 2 * math.PI * i / 126;
            other = Body("Fleet " + i, 950 * new double3(math.cos(angle), 0, math.sin(angle)),
                math.sqrt(Mu / 950) * new double3(-math.sin(angle), 0, math.cos(angle)));
        }
        relay.Onboard.Schedule(new ManeuverNode { targetBody = relay, isFinalized = true,
            burnTime = 61, duration = .1f, burnType = BurnType.Prograde });
        other.Onboard.Schedule(new ManeuverNode { targetBody = other, isFinalized = true,
            burnTime = 201, duration = 1, burnType = BurnType.Prograde });

        using var watch = new ConjunctionMonitor(ctx);
        ctx.Approaches = watch;
        Assert.True(clock.WarpTo(new CoastStop(CoastStop.Event.Period, 430, ship)));
        Assert.True(SpinWait.SpinUntil(() =>
        {
            ctx.BodyService.AdvanceEventWarp();
            return clock.Destination == null;
        }, 10000));
        Assert.IsTrue(clock.Paused);
        Assert.That(ctx.BodyRuntimeCoordinator.SimulationTimeSeconds, Is.InRange(61d, 112d));
        Assert.NotNull(watch.Current);
        Assert.AreEqual(915, watch.Current.When, .1);
        Assert.Greater(relay.DeliveredDeltaVMetersPerSecond, 0);
        Assert.AreEqual(0, other.DeliveredDeltaVMetersPerSecond);
        relay.state.position *= 1.2;
        ctx.BodyService.InvalidateCoasts();
        watch.Tick();
        Assert.IsNull(watch.Current);
    }
}
