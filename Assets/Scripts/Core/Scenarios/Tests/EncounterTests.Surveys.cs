using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;

public sealed partial class EncounterTests
{
    private void StartSurvey(int channels = 1, double offlineFrom = 0, double offlineUntil = 0, bool both = false)
    {
        Build();
        var start = new System.DateTime(2026, 1, 1);
        ctx.Sky = new SimulationSky(ctx, null, start);
        earth.transform.rotation = Quaternion.identity;
        ctx.Sky.Set(start, false, false);
        relay.state.position = new double3(710, 0, 0);
        relay.state.velocity = new double3(0, 0, math.sqrt(Mu / 710));
        if (channels > 0)
            ctx.Uplinks.Stations.Restore(new[] { new ScenarioData.Site {
                id = 7, normal = ScenarioSnapshot.Vec(Vector3.right), channels = channels,
                offlineFrom = offlineFrom, offlineUntil = offlineUntil
            } }, 0, 8);
        ctx.SetSurvey(new SurfaceSurvey(ctx, new SurveyRegion(0, 180), both ? new[] { ship, relay } : new[] { ship }));
    }

    [Test]
    public void AtlanticWatchUsesFlyableCrossingsAndStartsWithAnEmptySurvey()
    {
        const double units = SimulationUnits.MetersPerUnit;
        var data = AtlanticWatch.Create(Mu * units * units * units);
        Assert.IsEmpty(data.Validate());
        var survey = data.communications.survey;
        Assert.AreEqual(12, survey.recorders.Length);
        Assert.Zero(survey.sample);
        Assert.True(data.enableJ2);
        double3 Position(int index, double seconds)
        {
            var b = data.satellites[index];
            double3 State(double[] v) => new double3(v[0], v[1], v[2]) / units;
            var path = new CoastPath(State(b.positionM), State(b.velocityMps), b.dryKg + b.fuelKg,
                PhysicsConstants.EarthJ2Scale, b.dragCoefficient, (float)(b.dragAreaM2 / (units * units)));
            Assert.True(path.At(Mu, seconds, out var p));
            return p;
        }
        double Range(int a, int b, double at) => math.distance(Position(a, at), Position(b, at)) * units;
        Assert.AreEqual(3, Range(0, 12, AtlanticWatch.FirstPass), .5);
        Assert.AreEqual(390, Range(4, 13, AtlanticWatch.SecondPass), .5);
        Build();
        ctx.EnableJ2 = true;
        ctx.DisableDrag = false;
        var fleet = data.satellites.Select(b =>
        {
            double3 State(double[] v) => new double3(v[0], v[1], v[2]) / units;
            var craft = Body(b.name, State(b.positionM), State(b.velocityMps));
            craft.radius = (float)(b.radiusM / units);
            craft.dragCoefficient = b.dragCoefficient;
            craft.TrySetDragAreaSquareMeters(b.dragAreaM2);
            return new SatelliteContactForecast.Coast(craft, earth, 0);
        }).ToArray();
        var passes = ConjunctionSweep.Find(fleet, Mu, earth.radius, 7200, default);
        foreach (var p in passes)
            TestContext.WriteLine($"{p.A} / {p.B} at {p.Seconds} s   {p.Meters} m");
        Assert.IsFalse(passes.Any(p => p.A < 12 && p.B < 12), "Survey planes must not collide.");
        Assert.IsTrue(passes.All(p => p.Seconds >= AtlanticWatch.FirstPass - 1));
        Assert.IsTrue(passes.Any(p => p.Meters < 8));
        // There must be time to send a command once the first alert is visible.
        var station = data.communications.stations[0];
        var normal = ScenarioSnapshot.Vec(station.normal);
        var mask = new CoverageMask(data.communications.beamDeg, station.elevation);
        for (int t = 900; t <= 1140; t += 30)
        {
            var utc = new System.DateTime(data.utcTicks).AddSeconds(t);
            var local = Quaternion.AngleAxis((float)(SimulationSky.Greenwich(utc) - 180), Vector3.up);
            Assert.True(mask.Linked(local * Position(0, t).ToVector3(), normal, (float)PhysicsConstants.EarthRadiusUnits));
        }
    }

    [Test]
    public void AtlanticWatchHasOneDriftingSlotAndStableReferencesAcrossADay()
    {
        const double units = SimulationUnits.MetersPerUnit;
        var data = AtlanticWatch.Create(Mu * units * units * units);
        var layout = data.constellations[0].Definition();
        var spacing = new FormationSpacing();
        double3 State(double[] v) => new double3(v[0], v[1], v[2]) / units;
        var members = data.satellites.Where(s => s.group == "tern").ToArray();
        var paths = members.Select(s => new CoastPath(State(s.positionM), State(s.velocityMps),
            s.dryKg + s.fuelKg, PhysicsConstants.EarthJ2Scale, s.dragCoefficient, (float)(s.dragAreaM2 / (units * units)))).ToArray();
        var samples = new FormationSpacing.Sample[layout.SatellitesPerPlane];
        for (int plane = 0; plane < layout.Planes; plane++)
        {
            double maxSpread = 0;
            int count = samples.Length;
            System.Array.Clear(samples, 0, count);
            for (int now = 0; now <= 86400; now += 100)
            {
                for (int slot = 0; slot < count; slot++)
                {
                    int i = plane * count + slot;
                    samples[slot].Plane = plane;
                    samples[slot].Slot = slot;
                    Assert.True(paths[i].At(Mu, now, out samples[slot].Position, out samples[slot].Velocity));
                }
                int stable = plane == 3 ? count - 1 : count;
                var refPlane = spacing.Measure(samples, stable, layout, Mu, now);
                maxSpread = math.max(maxSpread, refPlane.SpreadDegrees);
                if (stable == count) continue;
                var report = spacing.Measure(samples, count, layout, Mu, now);
                if (now >= 6500)
                {
                    Assert.False(report.NeedsReview, $"Lost the reference at {now} s");
                    Assert.AreEqual(FormationSpacing.Status.Drifting, samples[2].Reading.State, $"T+{now}");
                }
            }
            TestContext.WriteLine($"Plane {plane + 1} largest reference spread {maxSpread:F6}°");
            Assert.Less(maxSpread, FormationSpacing.Threshold(layout));
        }
    }

    [Test]
    public void ClosestPassJustAfterASeamKeepsItsClosingTimeDespiteRoundedRange()
    {
        var p = new double3(-1e-11, .04, 0);
        var v = new double3(1, 0, 0);
        double distance = ConjunctionSweep.Closest(p, v, p + 30 * v, v, 30, out double u);
        Assert.AreEqual(.04, distance, 1e-15);
        Assert.AreEqual(1e-11, 30 * u, 1e-15);
    }

    [Test]
    public void PeriodWarpStopsBeforeTheFutureCrossingEvenWhenTheGridIsActive()
    {
        Build();
        ctx.BodyService.Deregister(relay);
        ctx.BodyService.Deregister(ship);
        var data = AtlanticWatch.Create(PhysicsConstants.MuMeters(earth));
        ctx.EnableJ2 = data.enableJ2;
        ctx.DisableDrag = data.disableDrag;
        ctx.Sky = new SimulationSky(ctx, null, new System.DateTime(data.utcTicks));
        var byId = new Dictionary<string, NBody>();
        foreach (var b in data.satellites)
        {
            double3 State(double[] v) => new double3(v[0], v[1], v[2]) / SimulationUnits.MetersPerUnit;
            var craft = Body(b.name, State(b.positionM), State(b.velocityMps));
            craft.ScenarioId = b.id;
            craft.TrySetMassesKilograms(b.dryKg, b.fuelKg);
            craft.TryConfigurePropulsion(b.thrustN, b.ispS, b.throttle);
            craft.radius = b.radiusM / SimulationUnits.MetersPerUnit;
            craft.dragCoefficient = b.dragCoefficient;
            craft.TrySetDragAreaSquareMeters(b.dragAreaM2);
            byId.Add(b.id, craft);
        }
        ship = byId[data.selectedId];
        ctx.CameraController.TrackBody(ship);
        CommunicationsSnapshot.Restore(ctx, data.communications, byId);
        using var watch = new ConjunctionMonitor(ctx);
        ctx.Approaches = watch;
        var clock = ctx.TimeController;
        clock.Initialize(ctx);
        clock.TogglePause();
        watch.Tick();
        Assert.IsNull(watch.Current);
        Assert.IsNull(CoastStop.Find(CoastStop.Event.Period, ship, earth, 0, out var at));
        Assert.True(clock.WarpTo(new CoastStop(CoastStop.Event.Period, at, ship)));
        Assert.True(System.Threading.SpinWait.SpinUntil(() =>
        {
            ctx.BodyService.AdvanceEventWarp();
            return clock.Destination == null;
        }, 5000));
        double time = ctx.BodyRuntimeCoordinator.SimulationTimeSeconds;
        Assert.That(time, Is.InRange(900d, 950.01d));
        Assert.IsTrue(clock.Paused);
        Assert.IsTrue(watch.Current.Impact);
        Assert.AreEqual(3600, watch.Current.When, .01);
        Assert.AreEqual(15, ctx.BodyService.SatelliteCount);
        Assert.AreEqual(12, ctx.Survey.Recorders.Count);
        Assert.IsNull(data.satellites.Single(s => s.name == "Tern spare").group);
        Assert.Greater(ctx.Survey.Deliveries, 0);
    }

    [TestCase(0, 180)]
    [TestCase(89, -179)]
    [TestCase(-90, 0)]
    [TestCase(42.5, -37.5)]
    public void SurveyCellCentresRoundTripAtSeamAndPoles(double lat, double lon)
    {
        var area = new SurveyRegion(lat, lon);
        var normals = new double3[SurveyRegion.Cells];
        var surfaces = new double3[SurveyRegion.Cells];
        area.Sites(637.81, normals, surfaces);
        for (int i = 0; i < normals.Length; i++)
        {
            var n = normals[i];
            double x = math.degrees(math.atan2(-n.z, -n.x));
            double y = math.degrees(math.asin(n.y));
            Assert.AreEqual(i, area.CellAt(y, x));
            Assert.AreEqual(i, area.CellAt(y, x + 360));
            Assert.AreEqual(1, math.length(n), 1e-12);
        }
        Assert.AreEqual(-1, area.CellAt(area.Latitude, area.Longitude + 90));
    }

    [TestCase(382f)]
    [TestCase(-382f)]
    public void PolarTrackBreaksAtThePoleButWrapsAcrossTheDateLine(float y)
    {
        Assert.True(GroundTrackPlot.CrossesPole(new Vector2(-215, y), new Vector2(551, y)));
        Assert.True(GroundTrackPlot.CrossesPole(new Vector2(40, Mathf.Sign(y) * 384), new Vector2(550, y)));
        Assert.False(GroundTrackPlot.CrossesPole(new Vector2(760, y), new Vector2(-765, y)));
        Assert.False(GroundTrackPlot.CrossesPole(new Vector2(-215, y), new Vector2(-40, y)));
    }

    [TestCase(0, 180, 180, 0)]
    [TestCase(72.5, -179, 150, 10)]
    [TestCase(-72.5, 0, 180, 0)]
    [TestCase(42.5, -37.5, 55, 20)]
    public void SurveyRowCullingAgreesWithEveryCell(double lat, double lon, float width, float elevation)
    {
        Build();
        var region = new SurveyRegion(lat, lon);
        var mask = new CoverageMask(width, elevation);
        ctx.Uplinks.Stations.SetMask(width, elevation);
        var normals = new double3[SurveyRegion.Cells];
        var surfaces = new double3[SurveyRegion.Cells];
        region.Sites(earth.radius, normals, surfaces);
        int seen = 0;
        for (int j = 0; j < 144; j++)
        {
            double r = j % 3 == 0 ? 4216 : 690;
            ship.state.position = r * (Quaternion.AngleAxis(j * 2.5f, Vector3.up) *
                normals[j % SurveyRegion.Cells].ToVector3()).ToDouble3();
            using var survey = new SurfaceSurvey(ctx, region, new[] { ship });
            var observation = survey.Recorders[0];
            for (int i = 0; i < SurveyRegion.Cells; i++)
            {
                bool visible = mask.Linked(observation.FixedPosition, normals[i], surfaces[i]);
                if (visible) seen++;
                if (visible != (observation.Images[i] == 1))
                    Assert.Fail($"Sample {j}, cell {i}, expected visibility {visible}");
            }
        }
        Assert.Greater(seen, 0);
    }

    [Test]
    public void SurveyKeepsCaptureTimeThroughDeliveryAndWhenALinkIsLost()
    {
        StartSurvey();
        var survey = ctx.Survey;
        int cell = survey.Region.CellAt(0, 180);
        Assert.AreEqual(ship, survey.Carrier(cell));
        Assert.Greater(survey.InOrbit, 0);
        Assert.Zero(survey.Received);
        Assert.AreEqual(7, survey.Recorders[0].Station);
        using var runner = new BodyPhysicsStepper(ctx.BodyService, ctx);
        runner.Step(4.75f);
        Assert.Zero(survey.Deliveries);
        runner.Step(.25f);
        Assert.AreEqual(1, survey.Deliveries);
        Assert.AreEqual(5, survey.GroundAge(cell));
        Assert.Zero(survey.BestAge(cell));
        Assert.AreEqual(7, survey.LastStation);
        Assert.AreEqual(ship.name, survey.LastSender);
        ctx.Uplinks.Stations.RemoveAt(0);
        Assert.AreEqual(1, survey.Interruptions);
        runner.Step(50);
        Assert.AreEqual(1, survey.Deliveries);
        Assert.AreEqual(55, survey.GroundAge(cell));
        ctx.BodyService.Deregister(ship);
        Assert.Zero(survey.Recorders.Count);
        Assert.IsNull(survey.Carrier(cell));
        Assert.AreEqual(55, survey.BestAge(cell));
        survey.SetWindow(900);
        for (int i = 0; i < 17; i++) runner.Step(50);
        Assert.Zero(survey.Received);
        survey.SetWindow(3600);
        Assert.Greater(survey.Received, 0);
    }

    [Test]
    public void AReformedMemberKeepsThePreviousReceiptUntilItsNewPacketArrives()
    {
        StartSurvey();
        ctx.RequireUplink = true;
        using var runner = new BodyPhysicsStepper(ctx.BodyService, ctx);
        runner.Step(5);
        string sender = ship.name;
        Assert.AreEqual(sender, ctx.Survey.LastSender);

        ship.name = "Reformed P01-02";
        ctx.Survey.OrbitEdited(ship);
        Assert.AreEqual(1, ctx.Survey.Interruptions);
        runner.Step(5);
        Assert.AreEqual(sender, ctx.Survey.LastSender);
        runner.Step(5);
        Assert.AreEqual(2, ctx.Survey.Deliveries);
        Assert.AreEqual(ship.name, ctx.Survey.LastSender);
    }

    [TestCase(17.25, 3)]
    [TestCase(15.0, 2)]
    public void GroundKeepsOnlyPacketsReceivedBeforeContact(double crossing, int packets)
    {
        StartSurvey();
        (relay.state.position, relay.state.velocity) = OpposingOrbit(crossing);
        var survey = ctx.Survey;
        int cell = survey.Region.CellAt(0, 180);
        using var runner = new BodyPhysicsStepper(ctx.BodyService, ctx);
        runner.Step(50);
        Assert.AreEqual(packets, survey.Deliveries);
        Assert.AreEqual(5 * packets, survey.LastReceipt);
        Assert.AreEqual(1, survey.Interruptions);
        Assert.IsEmpty(survey.Recorders);
        Assert.IsNull(survey.Carrier(cell));
        Assert.AreEqual(50 - (packets - 1) * 5, survey.GroundAge(cell), .00001);
    }

    [Test]
    public void SurveySkipsSubsampleStationOutageAndSharesTheNextChannelFairly()
    {
        StartSurvey(1, 2.25, 2.5, true);
        var survey = ctx.Survey;
        using var runner = new BodyPhysicsStepper(ctx.BodyService, ctx);
        runner.Step(5);
        Assert.Zero(survey.Deliveries, "Both endpoints were online, the middle was not.");
        Assert.AreEqual(7, survey.Recorders[0].Station);
        Assert.Zero(survey.Recorders[1].Station);
        runner.Step(5);
        Assert.AreEqual(1, survey.Deliveries);
        Assert.AreEqual(7, survey.Recorders[1].Station);
        Assert.Zero(survey.Recorders[0].Station);
        runner.Step(5);
        Assert.AreEqual(2, survey.Deliveries);
        Assert.AreEqual(relay.name, survey.LastSender);
    }

    [TestCase(1, false, 0)]
    [TestCase(2, false, 1)]
    [TestCase(2, true, 0)]
    public void SurveyYieldsToARealCommandOnTheSameChannelOrSpacecraft(int channels, bool sameCraft, int receipts)
    {
        StartSurvey(channels);
        var survey = ctx.Survey;
        ctx.RequireUplink = true;
        using var runner = new BodyPhysicsStepper(ctx.BodyService, ctx);
        runner.Step(2);
        var recipient = sameCraft ? ship : relay;
        var command = new FleetCommand { Epoch = 2, Delay = 90, Amount = 2 };
        var review = command.Preview(ctx, recipient);
        Assert.True(command.Apply(ctx, review), review.Error);
        runner.Step(6);
        Assert.AreEqual(8, ctx.Uplinks.LastReport(recipient.ScenarioId).ended, 1e-7);
        Assert.AreEqual(receipts, survey.Deliveries);
        Assert.AreEqual(1 - receipts, survey.Interruptions);
        runner.Step(7);
        Assert.AreEqual(1 + 2 * receipts, survey.Deliveries);
    }

    [Test]
    public void SurveyCanUseAChannelAtTheExactEndOfAnAcknowledgement()
    {
        StartSurvey();
        ctx.RequireUplink = true;
        using var runner = new BodyPhysicsStepper(ctx.BodyService, ctx);
        runner.Step(4);
        var command = new FleetCommand { Epoch = 4, Delay = 90, Amount = 2 };
        var review = command.Preview(ctx, relay);
        Assert.True(command.Apply(ctx, review), review.Error);
        runner.Step(6);
        Assert.AreEqual(10, ctx.Uplinks.LastReport(relay.ScenarioId).ended, 1e-7);
        Assert.Zero(ctx.Survey.Deliveries);
        Assert.AreEqual(7, ctx.Survey.Recorders[0].Station);
        runner.Step(5);
        Assert.AreEqual(15, ctx.Survey.LastReceipt);
    }

    [Test]
    public void ReplacementStartsOnTheNextSampleWithoutErasingTheGroundArchive()
    {
        StartSurvey();
        using var runner = new BodyPhysicsStepper(ctx.BodyService, ctx);
        var survey = ctx.Survey;
        runner.Step(6);
        var archived = survey.Capture().ground;
        Assert.Greater(archived.Max(), 0);
        survey.Release(ship);
        Assert.IsNull(survey.For(ship));
        Assert.AreEqual(1, survey.Interruptions);
        Assert.IsEmpty(survey.Recorders);
        CollectionAssert.AreEqual(archived, survey.Capture().ground);
        Assert.Zero(survey.InOrbit);
        Assert.False(survey.Enlist(earth));
        Assert.True(survey.Enlist(relay));
        Assert.False(survey.Enlist(relay));
        runner.Step(3);
        Assert.Zero(survey.For(relay).Images.Max());
        runner.Step(1);
        Assert.Greater(survey.NewerCells(survey.For(relay)), 0);
        Assert.AreEqual(7, survey.For(relay).Station);
        runner.Step(5);
        Assert.AreEqual(relay.name, survey.LastSender);
        Assert.AreEqual(2, survey.Deliveries);
    }

    [Test]
    public void PrioritySurvivesTheSaveAndUsesOneSpareSlotAfterAnOutage()
    {
        StartSurvey(1, 0, 8, true);
        using var runner = new BodyPhysicsStepper(ctx.BodyService, ctx);
        var byId = new Dictionary<string, NBody> { [ship.ScenarioId] = ship, [relay.ScenarioId] = relay };
        Assert.False(ctx.Survey.Prioritize(earth));
        Assert.True(ctx.Survey.Prioritize(relay));
        runner.Step(4);
        var saved = CommunicationsSnapshot.Capture(ctx);
        var stations = new HashSet<int> { 7 };
        Assert.True(saved.survey.Valid(4, new HashSet<string>(byId.Keys), stations));
        CommunicationsSnapshot.Restore(ctx, saved, byId);
        Assert.AreEqual(relay, ctx.Survey.Priority.Body);
        runner.Step(7);
        Assert.AreEqual(7, ctx.Survey.For(relay).Station);
        Assert.AreEqual(0, ctx.Survey.For(ship).Station);
        CommunicationsSnapshot.Restore(ctx, CommunicationsSnapshot.Capture(ctx), byId);
        Assert.AreEqual(relay, ctx.Survey.Priority.Body);
        runner.Step(4);
        Assert.IsNull(ctx.Survey.Priority);
        Assert.AreEqual(relay.name, ctx.Survey.LastSender);
        Assert.AreEqual(7, ctx.Survey.For(ship).Station);
        Assert.False(ctx.Survey.Prioritize(ship));
        Assert.True(ctx.Survey.Prioritize(relay));
        ctx.Survey.Release(relay);
        Assert.IsNull(ctx.Survey.Priority);
        saved.survey.priority = "missing";
        Assert.False(saved.survey.Valid(4, new HashSet<string>(byId.Keys), stations));
    }

    [Test]
    public void PriorityDoesNotInterruptTheFirstPacketOrTakeAChannelFromACommand()
    {
        StartSurvey(1, both: true);
        ctx.RequireUplink = true;
        using var runner = new BodyPhysicsStepper(ctx.BodyService, ctx);
        var run = ctx.Survey;
        Assert.True(run.Prioritize(relay));
        runner.Step(5);
        Assert.AreEqual(ship.name, run.LastSender);
        Assert.AreEqual(7, run.For(relay).Station);
        var command = new FleetCommand { Epoch = 5, Delay = 90, Amount = 2 };
        var review = command.Preview(ctx, ship);
        Assert.True(command.Apply(ctx, review), review.Error);
        runner.Step(6);
        Assert.AreEqual(11, ctx.Uplinks.LastReport(ship.ScenarioId).ended, 1e-7);
        Assert.AreEqual(1, run.Deliveries);
        Assert.AreEqual(1, run.Interruptions);
        Assert.AreEqual(relay, run.Priority.Body);
        runner.Step(9);
        Assert.AreEqual(20, run.LastReceipt);
        Assert.AreEqual(relay.name, run.LastSender);
        Assert.IsNull(run.Priority);
    }

    [Test]
    public void SurveySnapshotResumesInFlightAndRejectsFutureImages()
    {
        StartSurvey();
        using var runner = new BodyPhysicsStepper(ctx.BodyService, ctx);
        runner.Step(8);
        var state = CommunicationsSnapshot.Capture(ctx);
        var byId = new Dictionary<string, NBody> { [ship.ScenarioId] = ship };
        var ids = new HashSet<string>(byId.Keys);
        var sites = new HashSet<int> { 7 };
        Assert.True(state.survey.Valid(8, ids, sites));
        var old = ctx.Survey;
        CommunicationsSnapshot.Restore(ctx, state, byId);
        Assert.AreNotSame(old, ctx.Survey);
        Assert.AreEqual(7, ctx.Survey.Recorders[0].Station);
        runner.Step(2);
        Assert.AreEqual(1, old.Deliveries);
        Assert.AreEqual(2, ctx.Survey.Deliveries);
        Assert.AreEqual(10, ctx.Survey.LastReceipt);
        Assert.AreEqual(2, state.survey.recorders[0].images.Max());
        state.survey.recorders[0].images[0] = 3;
        Assert.False(state.survey.Valid(8, ids, sites));
        state.survey = null;
        CommunicationsSnapshot.Restore(ctx, state, byId);
        Assert.IsNull(ctx.Survey);
    }

    [Test]
    public void SurveyFollowsTheSameLivePositionsAtWarpWithJ2AndSiderealRotation()
    {
        StartSurvey(2, both: true);
        ctx.EnableJ2 = true;
        ctx.Sky.Set(new System.DateTime(2026, 1, 1), true, true);
        var region = new SurveyRegion(0, 100);
        var originals = new[] { ship.state, relay.state };
        ScenarioData.Survey Fly(int step)
        {
            ctx.SetSurvey(new SurfaceSurvey(ctx, region, new[] { ship, relay }));
            using var runner = new BodyPhysicsStepper(ctx.BodyService, ctx);
            for (int i = 0; i < 7200; i += step) runner.Step(step);
            return ctx.Survey.Capture();
        }
        var fast = Fly(50);
        ctx.BodyRuntimeCoordinator.RestoreClock(0, 0);
        ctx.Sky.Refresh();
        ship.state = originals[0];
        relay.state = originals[1];
        var slow = Fly(1);
        Assert.Greater(slow.deliveries, 0);
        Assert.AreEqual(slow.deliveries, fast.deliveries);
        CollectionAssert.AreEqual(slow.ground, fast.ground);
        for (int i = 0; i < slow.recorders.Length; i++)
            CollectionAssert.AreEqual(slow.recorders[i].images, fast.recorders[i].images);
    }
}
