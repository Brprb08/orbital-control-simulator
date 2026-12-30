using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;
using Forecast = TrajectoryMatchedPredictor;

public sealed partial class EncounterTests
{
    private Forecast.EncounterTimeline ForecastPair(double horizon = 120)
    {
        var request = new TrajectoryPredictionRequest(1, .02f, 0, 5, true, TrajectoryPredictionBackend.NativeMatched, 2);
        Assert.True(Forecast.TryBuildWorkItem(ship, ctx.BodyService, request, out var a));
        Assert.True(Forecast.TryBuildWorkItem(relay, ctx.BodyService, request, out var b));
        return Forecast.PredictFlight(a, b, horizon, default,
            RendezvousFlightSchedule.Snapshot(ship, 0), RendezvousFlightSchedule.Snapshot(relay, 0),
            new Forecast.EncounterRadii(ship.radius, relay.radius, earth.radius));
    }

    [Test]
    public void TargetFramePreservesCentimetresAtGeostationaryRadius()
    {
        var target = new double3(4216, 0, 0);
        var velocity = new double3(.12, 0, .31);
        var displacement = new double3(-.01, 5, 12) / SimulationUnits.MetersPerUnit;
        var motion = new RelativeMotion(new Forecast.EncounterSample(0, target + displacement, target,
            velocity + new double3(.00003, -.00004, 0), velocity));
        Assert.AreEqual(-.01, motion.Radial, 1e-8);
        Assert.AreEqual(5, motion.Normal, 1e-8);
        Assert.AreEqual(12, motion.Along, 1e-8);
        Assert.AreEqual(math.sqrt(169.0001), motion.Range, 1e-8);
        Assert.AreEqual(.5, motion.Speed, 1e-8);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void RelativePredictionIncludesTargetQueueAndBothEngines(bool simultaneous)
    {
        Build();
        HoldPrograde(7);
        Assert.True(relay.TryConfigurePropulsion(3000, 400));
        var attitude = relay.GetComponent<AttitudeController>();
        attitude.FreezeCurrentAttitude();
        attitude.maxSlewRateDegPerSec = 23;
        var first = new FleetCommand { Direction = BurnType.Normal, Delay = 1.2, Amount = 2, ByDuration = true };
        var second = new FleetCommand { Direction = BurnType.AntiNormal, Delay = 4, Amount = 1, ByDuration = true };
        Assert.True(first.Apply(ctx, first.Preview(ctx, relay)));
        Assert.True(second.Apply(ctx, second.Preview(ctx, relay)));
        if (simultaneous) QueueBurn(BurnType.Retrograde, 1, 3.6);
        var path = ForecastPair();
        Assert.AreEqual(2, path.TargetBurns.Length);
        Assert.AreEqual(simultaneous ? 1 : 0, path.ControlledBurns.Length);
        Assert.True(path.TrySample(10, out var pair));
        using var runner = new BodyPhysicsStepper(ctx.BodyService, ctx);
        runner.Step(10);
        Assert.Less(math.distance(pair.B, relay.state.position) * SimulationUnits.MetersPerUnit, .002);
        Assert.Less(math.distance(pair.A, ship.state.position) * SimulationUnits.MetersPerUnit, .002);
        Assert.Less(math.distance(pair.VB, relay.state.velocity) * SimulationUnits.MetersPerUnit, .0001);
        Assert.Less(math.distance(pair.VA, ship.state.velocity) * SimulationUnits.MetersPerUnit, .0001);
    }

    [Test]
    public void RelativePlotPreservesSubsecondBurnAndFirstPassAcrossLongCoast()
    {
        Build();
        QueueBurn(BurnType.Normal, 30.157, .074);
        var path = ForecastPair(12000);
        Assert.True(path.TryGetClosest(0, out var pass));
        Assert.True(path.TrySample(0, out var initial));
        var trace = new RelativeTrace();
        trace.Fill(initial, path, pass.Seconds, 6000, false, RelativeTrace.Window.Full);
        Assert.AreEqual(path.Horizon, trace.Span);
        bool start = false, cutoff = false, encounter = false;
        for (int i = 1; i < trace.Count; i++)
        {
            var point = trace.Points[i];
            Assert.Greater(point.Time, trace.Points[i - 1].Time);
            start |= point.Time == path.ControlledBurns[0].Start && point.Event == RelativeTrace.Mark.Burn;
            cutoff |= point.Time == path.ControlledBurns[0].End;
            encounter |= point.Time == pass.Seconds && point.Event == RelativeTrace.Mark.Pass;
        }
        Assert.True(start && cutoff && encounter);
        trace.Fill(initial, path, pass.Seconds, 6000, true, RelativeTrace.Window.Auto);
        Assert.AreEqual(pass.Seconds, trace.Span);
        trace.Fill(initial, path, pass.Seconds, 6000, false, RelativeTrace.Window.Minute);
        Assert.AreEqual(60, trace.Span);
        trace.Fill(initial, null, 0, 6000, false, RelativeTrace.Window.Full);
        Assert.AreEqual(1, trace.Count, "Clear the previous path when a new forecast is pending.");
    }

    [Test]
    public void RelativePlotDoesNotOfferTheEndOfACoastAsAPass()
    {
        Build();
        // The pair is still closing at 700 s. Extending the search finds
        // the true minimum at 915 s. Only that event belongs on the plot.
        var shortPath = ForecastPair(700);
        Assert.True(shortPath.TryGetApproach(0, out var endpoint, out var kind));
        Assert.AreEqual(Forecast.ApproachKind.Boundary, kind);
        Assert.AreEqual(shortPath.Horizon, endpoint.Seconds);
        Assert.True(shortPath.TrySample(0, out var live));
        var trace = new RelativeTrace();
        trace.Fill(live, shortPath, -1, 500, false, RelativeTrace.Window.Full);
        Assert.AreEqual(RelativeTrace.Mark.Coast, trace.Points[trace.Count - 1].Event);

        var full = ForecastPair(1500);
        Assert.True(full.TryGetApproach(0, out var pass, out kind));
        Assert.AreEqual(Forecast.ApproachKind.Closest, kind);
        Assert.AreEqual(915, pass.Seconds, .001);
        trace.Fill(live, full, pass.Seconds, 500, false, RelativeTrace.Window.Auto);
        Assert.Greater(trace.Span, pass.Seconds);
        trace.Fill(live, full, pass.Seconds, 500, false, RelativeTrace.Window.Orbit);
        Assert.AreEqual(500, trace.Span);
        Assert.True(full.TryGetApproach(950, out _, out kind));
        Assert.AreEqual(Forecast.ApproachKind.Boundary, kind);
    }

    [Test]
    public void ApproachTrajectoryStopsAtHullContactBetweenSamples()
    {
        Build();
        const double crossing = 47.271;
        (relay.state.position, relay.state.velocity) = OpposingOrbit(crossing);
        var path = ForecastPair();
        Assert.AreEqual(Forecast.EncounterEnd.Contact, path.End);
        Assert.AreEqual(crossing - (ship.radius + relay.radius) / (2 * math.sqrt(Mu / 700)), path.Horizon, .000001);
        Assert.True(path.TrySample(path.Horizon, out var hit));
        Assert.AreEqual(40, hit.AsEncounter.DistanceMeters, .001);
        Assert.False(path.TrySample(crossing, out _));
    }

    [TestCase(true)]
    [TestCase(false)]
    public void RelativePredictionStopsAtEitherSurfaceContact(bool controlled)
    {
        Build();
        var falling = controlled ? ship : relay;
        falling.state.position = new double3(0, 642, 0);
        falling.state.velocity = new double3(.02, -.13, 0);
        var path = ForecastPair();
        Assert.AreEqual(controlled ? Forecast.EncounterEnd.ControlledImpact : Forecast.EncounterEnd.TargetImpact, path.End);
        Assert.True(path.TrySample(path.Horizon, out var hit));
        var p = controlled ? hit.A : hit.B;
        p.y *= Wgs84.ContactScaleY(earth.radius, falling.radius);
        Assert.AreEqual((double)earth.radius + falling.radius, math.length(p), 1e-7);
        Assert.False(path.TrySample(path.Horizon + .0001, out _));
    }
}
