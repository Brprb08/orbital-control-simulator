using System;
using System.Linq;
using NUnit.Framework;
using Unity.Mathematics;
using TMPro;
using Status = FormationSpacing.Status;

public sealed partial class FleetOperationsTests
{
    private void SetupCorrections(bool drag = false, bool j2 = false, double eccentricity = 0)
    {
        DeploySpacingFleet(23, j2, drag, eccentricity);
        TrackFirst();
        foreach (var body in craft) Assert.True(body.TryConfigurePropulsion(10000, 350));
    }

    private void ShiftSlot(int index, double degrees)
    {
        var body = craft[index];
        var normal = math.normalize(math.cross(body.state.position, body.state.velocity));
        double3 Rotate(double3 x) => x * math.cos(math.radians(degrees)) +
            math.cross(normal, x) * math.sin(math.radians(degrees));
        body.state.position = Rotate(body.state.position);
        body.state.velocity = Rotate(body.state.velocity);
    }

    private FormationCorrections PreviewCorrections()
    {
        var plan = new FormationCorrections(ctx, ctx.ConstellationRegistry.Constellations.Single());
        var work = plan.Run();
        while (work.MoveNext()) { }
        Assert.True(plan.Complete);
        foreach (var row in plan.Results)
            TestContext.WriteLine($"Plane {row.Plane + 1} {row.Body?.name}  {row.Blocked ?? "ready"}");
        return plan;
    }

    [Test]
    public void CorrectionMixedBatchOnlyOffersFeasibleWorkAndDiscardsCleanly()
    {
        SetupCorrections();
        ShiftSlot(33, -1);
        Assert.True(craft[33].TrySetMassesKilograms(900, .0001));
        for (int i = 40; i < 49; i++) craft[i].GetComponent<ConstellationMember>().SetMaintenanceExcluded(true);
        ctx.ConstellationRegistry.Monitor.Refresh();
        ctx.BodyRuntimeCoordinator.AdvanceSimulation(300);
        var before = craft.Select(b => (b.state.position, b.state.velocity, b.FuelMassKilograms, Spacing(b))).ToArray();
        var plan = PreviewCorrections();
        Assert.AreEqual(9, plan.Excluded);
        Assert.AreEqual(3, plan.Results.Count);
        var ready = plan.Results.Single(r => r.Ready);
        Assert.AreSame(craft[23], ready.Body);
        Assert.AreEqual(2, ready.Command.Reference.GetComponent<ConstellationMember>().planeIndex);
        StringAssert.Contains("fuel", plan.Results.Single(r => r.Body == craft[33]).Blocked.ToLowerInvariant());
        StringAssert.Contains("reference", plan.Results.Single(r => r.Plane == 4).Blocked);
        Assert.True(craft.All(b => ctx.ManeuverNodeManager.CountFor(b) == 0));
        Assert.IsEmpty(ctx.Uplinks.Journal.Records);
        Assert.IsEmpty(ctx.Uplinks.Pending);
        CollectionAssert.AreEqual(before, craft.Select(b => (b.state.position, b.state.velocity, b.FuelMassKilograms, Spacing(b))).ToArray());
    }

    [TestCase(false)]
    [TestCase(true)]
    public void CorrectionForecastMatchesFlightAfterAnotherOrbit(bool drag)
    {
        SetupCorrections(drag);
        using var runner = new BodyPhysicsStepper(ctx.BodyService, ctx);
        for (int i = 0; i < 7; i++) runner.Step(50);
        var row = PreviewCorrections().Results.Single();
        Assert.True(row.Ready, row.Blocked);
        Assert.AreEqual(1, ctx.Uplinks.Journal.Submit(ctx, row.Command, new[] { row.Review }));
        double expected = row.Review.Fuel;
        double until = row.CheckTime;
        var clock = ctx.BodyRuntimeCoordinator;
        while (clock.SimulationTimeSeconds < until - 1e-5)
            runner.Step((float)Math.Min(50, until - clock.SimulationTimeSeconds));
        ctx.ConstellationRegistry.Monitor.Refresh();
        var reading = Spacing(craft[23]);
        double spent = 100 - craft[23].FuelMassKilograms;
        TestContext.WriteLine($"At {until:F2} s, coast {row.CoastError:F7} deg, forecast {row.CorrectedError:F7} deg, flown {reading.ErrorDegrees:F7} deg. Fuel {expected:F7} vs {spent:F7} kg.");
        Assert.AreEqual(Status.Nominal, reading.State);
        Assert.AreEqual(row.CorrectedError, reading.ErrorDegrees, .001);
        Assert.Less(Math.Abs(reading.ErrorDegrees), Math.Abs(row.CoastError));
        Assert.AreEqual(expected, spent, .0001);
        Assert.AreEqual(0, craft[23].Onboard.Count);
    }

    [Test]
    public void CorrectionDefersDisputedPlanesAndBusyMembers()
    {
        SetupCorrections();
        for (int i = 0; i < 5; i++) ShiftSlot(i, -1);
        ctx.BodyRuntimeCoordinator.AdvanceSimulation(300);
        craft[23].Onboard.Enqueue(new ManeuverNode { targetBody = craft[23], burnTime = 10000, duration = .1, isFinalized = true });
        var plan = PreviewCorrections();
        Assert.AreEqual(1, plan.Busy);
        StringAssert.Contains("majority", plan.Results.Single().Blocked);
        Assert.AreEqual(1, craft[23].Onboard.Count);
    }

    [Test]
    public void CorrectionGroundControlRequiresPredictedDelivery()
    {
        SetupCorrections();
        ctx.RequireUplink = true;
        ctx.BodyRuntimeCoordinator.AdvanceSimulation(300);
        StringAssert.Contains("upload", PreviewCorrections().Results.Single().Blocked);
        AddSite(math.normalize(craft[23].state.position).ToVector3());
        var row = PreviewCorrections().Results.Single();
        Assert.True(row.Ready, row.Blocked);
        Assert.True(row.Review.Estimated);
        Assert.GreaterOrEqual(row.Review.Node.burnTime, 300 + GroundUplinks.Seconds + 60);
        Assert.False(row.Command.Apply(ctx, row.Review));
        Assert.IsEmpty(ctx.Uplinks.Pending);
    }

    [Test]
    public void CorrectionMenuRetainsInspectionAndReleasesTime()
    {
        SetupCorrections();
        ctx.BodyRuntimeCoordinator.AdvanceSimulation(300);
        map.OpenFleet();
        var before = CaptureSettings().fleet.body;
        Click("More tools");
        Click("Station keeping");
        Click("Exclude satellite on assignment");
        Assert.True(craft[0].GetComponent<ConstellationMember>().MaintenanceExcluded);
        Click("Return satellite to maintenance");
        Assert.False(craft[0].GetComponent<ConstellationMember>().MaintenanceExcluded);
        Click("Preview corrections");
        Assert.True(ctx.TimeController.IsPlanningHeld);
        Click("Close");
        Assert.False(ctx.TimeController.IsPlanningHeld);
        Click("More tools");
        Click("Station keeping");
        Click("Preview corrections");
        string Label() => root.GetComponentsInChildren<TMP_Text>().FirstOrDefault(t =>
            t.text.StartsWith(craft[23].name + "     /     "))?.text;
        for (int i = 0; i < 1000 && Label() == null; i++) map.TickFleet(false);
        Assert.IsNotNull(Label());
        Click(Label());
        Assert.True(ctx.TimeController.IsPlanningHeld);
        Click("Back to preview");
        Click("Close");
        Assert.False(ctx.TimeController.IsPlanningHeld);
        Assert.IsEmpty(ctx.Uplinks.Journal.Records);
        Assert.AreEqual(before, CaptureSettings().fleet.body);
    }

    private static FormationCorrections.Comparison ComparePlane(FormationCorrections plan)
    {
        var result = new FormationCorrections.Comparison();
        var work = plan.ComparePlane(plan.Results.First(r => r.Disputed), result);
        while (work.MoveNext()) { }
        TestContext.WriteLine($"Comparison {result.Tried} attempts. {result.Issue}  Before {result.Before}, coast {result.Coasting}, corrected {result.Corrected}, fuel {result.Transfers?.Sum(r => r.Review.Fuel)}");
        return result;
    }

    [Test]
    public void CorrectionComparisonAllowsCommonRotationWithoutPickingAStraggler()
    {
        SetupCorrections();
        for (int i = 0; i < 10; i++) ShiftSlot(i, i < 5 ? 15 : 16);
        var plan = PreviewCorrections();
        Assert.True(plan.Results.Single().Disputed);
        var result = ComparePlane(plan);
        Assert.IsNull(result.Issue, result.Issue);
        Assert.AreEqual(2, result.Tried);
        Assert.AreEqual(5, result.Transfers.Length);
        Assert.Less(result.Corrected, .001);
        Assert.False(plan.Results.Any(r => r.Ready));
        Assert.True(craft.All(b => b.Onboard.Count == 0));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void EllipticalStationKeepingFliesTheCorrectionAndVerifiesArrival(bool legacy)
    {
        var layout = DeploySpacingFleet(23, eccentricity: .2, legacy: legacy);
        TrackFirst();
        foreach (var b in craft) Assert.True(b.TryConfigurePropulsion(10000, 350));
        var group = ctx.ConstellationRegistry.Constellations.Single();
        var body = craft[23];
        Assert.AreEqual(Status.Observing, Spacing(body).State);
        ctx.BodyRuntimeCoordinator.AdvanceSimulation(300);
        Assert.AreEqual(Status.Drifting, Spacing(body).State);
        map.OpenFleet();
        Click("Review");
        Assert.True(root.GetComponentsInChildren<TMP_Text>().Any(t => t.text == "Drift confirmed"));
        Click("Back to fleet");

        var plan = PreviewCorrections();
        var row = plan.Results.Single();
        Assert.AreSame(body, row.Body);
        Assert.True(row.Ready, row.Blocked);
        ctx.TimeController.BeginPlanningHold();
        Assert.AreEqual(1, plan.Approve(plan.Recipients()));
        ctx.TimeController.EndPlanningHold();
        using var runner = new BodyPhysicsStepper(ctx.BodyService, ctx);
        var clock = ctx.BodyRuntimeCoordinator;
        while (clock.SimulationTimeSeconds < row.CheckTime - 1e-5)
            runner.Step((float)Math.Min(50, row.CheckTime - clock.SimulationTimeSeconds));
        ctx.ConstellationRegistry.Monitor.Refresh();
        var result = ctx.Uplinks.Journal.Records.Single().results.Single();
        Assert.AreEqual(FleetState.Verified, result.state, result.reason);
        Assert.True(result.arrivalRecorded && !result.ArrivalMissed);
        Assert.AreEqual(Status.Nominal, Spacing(body).State);
        Assert.AreEqual(row.CorrectedError, Spacing(body).ErrorDegrees, .005);
        Assert.AreEqual(layout.SatellitesPerPlane, group.Planes[2].Spacing.Eligible);
    }

    [Test]
    public void CorrectionAfterTwoNodeRaiseKeepsReviewStableAcrossTheOrbit()
    {
        var layout = DeploySpacingFleet(j2: true);
        TrackFirst();
        foreach (var body in craft)
        {
            Assert.True(body.TryConfigurePropulsion(10000, 350));
            Assert.True(body.TrySetUnlimitedPropellant(true));
        }
        using var runner = new BodyPhysicsStepper(ctx.BodyService, ctx);
        void FlyPast(double cutoff)
        {
            while (ctx.BodyRuntimeCoordinator.SimulationTimeSeconds < cutoff + FormationMonitor.IntervalSeconds)
                runner.Step(50);
        }

        // These two prograde burns leave the instantaneous eccentricity cycling
        // across 0.01. The old grid kept losing members at that boundary.
        double end = 0;
        foreach (var timing in new[] { FleetTiming.Ascending, FleetTiming.Descending })
        {
            var burn = new FleetCommand { Timing = timing, Direction = BurnType.Prograde, Delay = 60,
                Amount = timing == FleetTiming.Ascending ? 100 : 135 };
            var reviews = craft.Select(b => burn.Preview(ctx, b)).ToArray();
            Assert.AreEqual(craft.Count, ctx.Uplinks.Journal.Submit(ctx, burn, reviews));
            end = reviews.Max(r => r.Node.predictedBurnEndTime);
        }
        FlyPast(end);
        var plane = ctx.ConstellationRegistry.Constellations.Single().Planes[0];
        Assert.AreEqual(layout.SatellitesPerPlane, plane.Spacing.Eligible);
        Assert.True(plane.Spacing.NeedsReview);
        map.OpenFleet();
        Click("Review");
        Assert.True(root.GetComponentsInChildren<TMP_Text>().Any(t => t.text == "Check"));
        Click("Back to fleet");

        var plan = PreviewCorrections();
        var comparison = ComparePlane(plan);
        Assert.IsNull(comparison.Issue, comparison.Issue);
        var rows = plan.Recipients(comparison);
        Assert.AreEqual(0, rows[0].Plane);
        ctx.TimeController.BeginPlanningHold();
        Assert.AreEqual(rows.Length, plan.Approve(rows, comparison));
        ctx.TimeController.EndPlanningHold();
        FlyPast(rows.Max(r => r.Review.Second.predictedBurnEndTime));
        for (int i = 0; i < 300; i++)
        {
            runner.Step(50);
            Assert.AreEqual(layout.SatellitesPerPlane, plane.Spacing.Eligible);
            Assert.True(plane.Members.All(b => Spacing(b).State == Status.Nominal));
        }

        ShiftSlot(1, 1.5);
        ctx.ConstellationRegistry.Monitor.Refresh();
        Assert.AreEqual(Status.Observing, Spacing(craft[1]).State);
        for (int i = 0; i < 8; i++) runner.Step(50);
        Assert.AreEqual(Status.Drifting, Spacing(craft[1]).State);
    }

    [TestCase(0)]
    [TestCase(.2)]
    public void CorrectionChecksJ2ConsensusBeforeAndAfterCutoff(double eccentricity)
    {
        SetupCorrections(true, true, eccentricity);
        using var runner = new BodyPhysicsStepper(ctx.BodyService, ctx);
        for (int i = 0; i < 7; i++) runner.Step(50);
        var near = PreviewCorrections().Results.Single();
        Assert.AreSame(craft[23], near.Body);
        StringAssert.Contains("forecast", near.Blocked);
        for (int i = 0; i < 1728; i++) runner.Step(50);
        var later = PreviewCorrections();
        Assert.AreEqual(5, later.Results.Count);
        Assert.True(later.Results.All(row => !row.Body && row.Blocked.Contains("majority")));
        var comparison = ComparePlane(later);
        Assert.AreEqual(3, comparison.Tried);
        Assert.IsNull(comparison.Issue, comparison.Issue);
        Assert.Less(comparison.Corrected, FormationSpacing.EnterDegrees);
        var rows = comparison.Transfers;
        ctx.TimeController.BeginPlanningHold();
        Assert.AreEqual(rows.Length, later.Approve(rows, comparison));
        ctx.TimeController.EndPlanningHold();
        var operation = ctx.Uplinks.Journal.Records.Single();
        Assert.True(operation.maintainSpacing);
        var clock = ctx.BodyRuntimeCoordinator;
        double end = rows[0].CheckTime;
        while (clock.SimulationTimeSeconds < end - 1e-5)
            runner.Step((float)Math.Min(50, end - clock.SimulationTimeSeconds));
        ctx.ConstellationRegistry.Monitor.Refresh();
        double spread = ctx.ConstellationRegistry.Constellations.Single().Planes[0].Spacing.SpreadDegrees;
        double spent = rows.Sum(r => 100 - r.Body.FuelMassKilograms);
        TestContext.WriteLine($"At {end:F2} s, J2 flown spread {spread:F7} deg, fuel {spent:F7} kg.");
        Assert.True(operation.results.All(r => r.state == FleetState.Verified));
        foreach (var result in operation.results)
        {
            Assert.True(result.arrivalRecorded, result.name);
            Assert.False(result.ArrivalMissed, $"{result.name} {result.arrivalMeters:F3} m, {result.arrivalMps:F5} m/s");
        }
        var progress = new TransferProgress();
        progress.Update(ctx, operation);
        Assert.AreEqual(rows.Length, progress.InPosition);
        Assert.AreEqual(comparison.Corrected, spread, .005);
        Assert.AreEqual(rows.Sum(r => r.Review.Fuel), spent, .001);
    }

    [Test]
    public void CorrectionSimultaneousTransfersCanShareAPlane()
    {
        SetupCorrections();
        ShiftSlot(27, -1);
        ctx.ConstellationRegistry.Monitor.Refresh();
        ctx.BodyRuntimeCoordinator.AdvanceSimulation(300);
        var plan = PreviewCorrections();
        CollectionAssert.AreEquivalent(new[] { craft[23], craft[27] },
            plan.Results.Where(r => r.Ready).Select(r => r.Body));
    }

    [Test]
    public void CorrectionChecksClosePassBetweenSamplesEvenForExcludedCraft()
    {
        SetupCorrections();
        ShiftSlot(33, -1);
        ctx.ConstellationRegistry.Monitor.Refresh();
        ctx.BodyRuntimeCoordinator.AdvanceSimulation(300);
        var body = craft[15];
        body.GetComponent<ConstellationMember>().SetMaintenanceExcluded(true);
        body.state.position = craft[23].state.position;
        body.state.velocity = -craft[23].state.velocity;
        ShiftSlot(15, -1);
        var results = PreviewCorrections().Results;
        var row = results.Single(r => r.Body == craft[23]);
        Assert.False(row.Ready);
        StringAssert.Contains(body.name, row.Blocked);
        Assert.False(row.Command.Apply(ctx, row.Review));
        var survivor = results.Single(r => r.Body == craft[33]);
        Assert.True(survivor.Ready, survivor.Blocked);
    }

    [Test]
    public void CorrectionComparisonMenuKeepsTheClockHeldOnReturn()
    {
        SetupCorrections();
        for (int i = 0; i < 5; i++) ShiftSlot(i, -1);
        map.OpenFleet();
        Click("More tools");
        Click("Station keeping");
        Click("Preview corrections");
        Click("Plane 1     /     Review plane");
        Click("Compare whole plane");
        bool Shown(string label) => root.GetComponentsInChildren<TMP_Text>().Any(t => t.text.StartsWith(label));
        for (int i = 0; i < 1000 && !Shown("Back to preview"); i++) map.TickFleet(false);
        Assert.True(Shown("Slot spread now"));
        Click("Back to preview");
        Assert.True(ctx.TimeController.IsPlanningHeld);
        Click("Close");
        Assert.False(ctx.TimeController.IsPlanningHeld);
        Assert.IsEmpty(ctx.Uplinks.Journal.Records);
    }

    [Test]
    public void CorrectionSweepRejectsTwoConvergingBurnsAndChecksAltitude()
    {
        SetupCorrections();
        var a = craft[0];
        var b = craft[1];
        // 50 m apart. Each path alone clears the other's coasting position.
        // Burning together closes 50 m in three seconds.
        b.state.position = a.state.position;
        b.state.velocity = a.state.velocity;
        ShiftSlot(1, math.degrees(50 / 6878137.0));
        FormationCorrections.Result Make(NBody body, BurnType direction) => new(0, body, 0) {
            CheckTime = 3,
            Review = new FleetCommand.Review {
                Node = new ManeuverNode { targetBody = body, burnTime = 0, duration = 1, burnType = direction },
                Second = new ManeuverNode { targetBody = body, burnTime = 10, duration = 1 }
            }
        };
        void Screen(params FormationCorrections.Result[] rows)
        {
            foreach (var step in FormationClearance.Screen(ctx, 0, rows)) { }
        }
        var left = Make(a, BurnType.Prograde);
        var right = Make(b, BurnType.Retrograde);
        // Both start prograde. The second spacecraft cannot reverse its
        // thrust instantly, so these two forward pulses remain separated.
        Screen(left, right);
        Assert.True(left.Ready && right.Ready);
        // Point the second nozzle back along the track before ignition.
        b.transform.forward = -b.state.velocity.ToVector3().normalized;
        b.GetComponent<AttitudeController>().FreezeCurrentAttitude();
        Screen(left);
        Screen(right);
        Assert.True(left.Ready && right.Ready);
        Screen(left, right);
        StringAssert.Contains(b.name, left.Blocked);
        StringAssert.Contains(a.name, right.Blocked);
        ctx.BodyService.CentralBody.radius = (float)math.length(a.state.position) - 1;
        var low = Make(a, BurnType.Prograde);
        Screen(low);
        StringAssert.Contains("altitude", low.Blocked);
    }

    [Test]
    public void CorrectionExclusionSurvivesRestorationAndRestartsTheHold()
    {
        SetupCorrections();
        var clock = ctx.BodyRuntimeCoordinator;
        clock.AdvanceSimulation(300);
        var member = craft[23].GetComponent<ConstellationMember>();
        var data = new ScenarioData { satellites = new[] {
            new ScenarioData.Craft { id = craft[23].ScenarioId, maintenanceExcluded = true,
                spacing = ScenarioSnapshot.CaptureSpacing(member.Spacing) }
        }};
        ScenarioSnapshot.RestoreSpacing(data, ctx, craft.ToDictionary(b => b.ScenarioId));
        Assert.AreEqual(Status.Excluded, member.Spacing.State);
        Assert.IsEmpty(PreviewCorrections().Results);
        member.SetMaintenanceExcluded(false);
        ctx.ConstellationRegistry.Monitor.Refresh();
        Assert.AreEqual(Status.Observing, member.Spacing.State);
        clock.AdvanceSimulation(300);
        Assert.AreEqual(Status.Drifting, member.Spacing.State);
    }
}
