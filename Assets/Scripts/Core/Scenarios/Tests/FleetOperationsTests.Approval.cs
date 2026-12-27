using System.Linq;
using NUnit.Framework;
using TMPro;
using Unity.Mathematics;

public sealed partial class FleetOperationsTests
{
    private void WaitForSpacing(string text)
    {
        for (int i = 0; i < 2000; i++)
        {
            if (root.GetComponentsInChildren<TMP_Text>().Any(t => t.text == text)) return;
            map.TickFleet(false);
        }
        Assert.Fail($"Missing spacing action {text}");
    }

    [Test]
    public void MultiPlaneCancelAndBackReleaseTheHoldWithoutSubmitting()
    {
        OpenMultiPlanePreview();
        Click("Close");
        Assert.False(ctx.TimeController.IsPlanningHeld);
        Click("More tools");
        Click("Station keeping");
        Click("Preview corrections");
        WaitForSpacing("Review all planes");
        Click("Review all planes");
        WaitForSpacing("Confirm 11 corrections");
        Click("Back to preview");
        Assert.True(ctx.TimeController.IsPlanningHeld);
        WaitForSpacing("Review all planes");
        Click("Close");
        Assert.False(ctx.TimeController.IsPlanningHeld);
        Assert.IsEmpty(ctx.Uplinks.Journal.Records);
        Assert.AreEqual(0, craft.Sum(ctx.ManeuverNodeManager.CountFor));
    }

    [Test]
    public void ApprovalReviewKeepsFleetContextAndSubmitsOnlyListedRecipients()
    {
        SetupCorrections();
        ShiftSlot(33, -1);
        ctx.ConstellationRegistry.Monitor.Refresh();
        ctx.BodyRuntimeCoordinator.AdvanceSimulation(300);
        map.OpenFleet();
        Click("Select matches");
        var before = map.CaptureSettings(0).fleet;
        var camera = ctx.CameraController.CurrentBody;
        Click("Review");
        Click("Preview corrections");
        WaitForSpacing("Review 2 corrections");
        Click("Review 2 corrections");
        Click("Preview in 3D");
        Assert.True(map.ViewingFleetNodes);
        map.TickFleet(true);
        Assert.False(map.ViewingFleetNodes);
        Click("Back to preview");
        Assert.True(ctx.TimeController.IsPlanningHeld);
        Assert.IsEmpty(ctx.Uplinks.Journal.Records);
        Click("Review 2 corrections");
        Click("Confirm 2 corrections");
        Assert.False(ctx.TimeController.IsPlanningHeld);
        var op = ctx.Uplinks.Journal.Records.Single();
        Assert.True(op.maintainSpacing);
        Assert.AreEqual(2, op.results.Select(r => r.reference).Distinct().Count());
        CollectionAssert.AreEquivalent(new[] { craft[23].ScenarioId, craft[33].ScenarioId }, op.results.Select(r => r.body));
        Assert.AreEqual(4, craft.Sum(b => ctx.ManeuverNodeManager.CountFor(b)));
        Assert.True(op.results.All(r => r.state == FleetState.Onboard));
        Click("Back to fleet");
        var after = map.CaptureSettings(0).fleet;
        Assert.AreEqual(before.body, after.body);
        Assert.AreEqual(before.groupKey, after.groupKey);
        Assert.AreSame(camera, ctx.CameraController.CurrentBody);
        Click("Choose command (50)");
        Click("Configure propulsion");
        Click("Close");
    }

    [Test]
    public void ApprovalComparisonSeparatesPlaneFromIndividualCorrections()
    {
        SetupCorrections();
        for (int i = 0; i < 5; i++) ShiftSlot(i, -1);
        ctx.ConstellationRegistry.Monitor.Refresh();
        ctx.BodyRuntimeCoordinator.AdvanceSimulation(300);
        map.OpenFleet();
        Click("More tools");
        Click("Station keeping");
        Click("Preview corrections");
        WaitForSpacing("Plane 1     /     Review plane");
        Click("Plane 1     /     Review plane");
        Click("Compare whole plane");
        WaitForSpacing("Review 5 corrections");
        Click("Review 5 corrections");
        Click("Back to preview");
        Click("Review 5 corrections");
        Click("Confirm 5 corrections");
        Assert.AreEqual(0, craft[23].Onboard.Count);
        var op = ctx.Uplinks.Journal.Records.Single();
        Assert.AreEqual(5, op.results.Length);
        Assert.True(op.results.All(r => r.plane == 0 && r.reference == op.reference));
        Assert.AreEqual(10, craft.Sum(b => ctx.ManeuverNodeManager.CountFor(b)));
        Assert.False(ctx.TimeController.IsPlanningHeld);
    }

    private void OpenMultiPlanePreview(bool ground = false, bool blockSecond = false)
    {
        SetupCorrections();
        ctx.RequireUplink = ground;
        for (int i = 0; i < 20; i++)
        {
            if (i % 10 < 5) ShiftSlot(i, -1);
            if (blockSecond && i >= 10) Assert.True(craft[i].TrySetMassesKilograms(900, .0001));
        }
        ctx.ConstellationRegistry.Monitor.Refresh();
        ctx.BodyRuntimeCoordinator.AdvanceSimulation(300);
        if (ground)
        {
            foreach (var b in craft.Take(20).Append(craft[23]))
            {
                AddSite();
                ctx.Uplinks.Stations[ctx.Uplinks.Stations.Count - 1] = math.normalize(b.state.position).ToVector3();
            }
        }
        map.OpenFleet();
        Click("More tools");
        Click("Station keeping");
        Click("Preview corrections");
        WaitForSpacing("Review all planes");
        Click("Review all planes");
    }

    [TestCase(false)]
    [TestCase(true)]
    public void MultiPlaneReviewCombinesTwoLayoutsAndOneDrifterInOneOperation(bool ground)
    {
        OpenMultiPlanePreview(ground);
        string confirm = ground ? "Queue 11 for upload" : "Confirm 11 corrections";
        WaitForSpacing(confirm);
        var labels = root.GetComponentsInChildren<TMP_Text>().Select(t => t.text).ToArray();
        Assert.True(labels.Any(t => t.Contains("3 planes") && t.Contains("Clock held")));
        Assert.True(labels.Any(t => t.Contains("11 satellites") && t.Contains("22 burns") && t.Contains("kg")));
        Click("Preview in 3D");
        Assert.True(map.ViewingFleetNodes);
        map.TickFleet(true);
        Assert.True(ctx.TimeController.IsPlanningHeld);
        Assert.IsEmpty(ctx.Uplinks.Journal.Records);
        Click(confirm);
        Assert.False(ctx.TimeController.IsPlanningHeld);
        var op = ctx.Uplinks.Journal.Records.Single();
        Assert.True(op.maintainSpacing);
        Assert.IsNull(op.reference);
        CollectionAssert.AreEqual(new[] { 5, 5, 1 }, op.results.GroupBy(r => r.plane).Select(g => g.Count()));
        foreach (var row in op.results)
        {
            var anchor = craft.Single(b => b.ScenarioId == row.reference);
            Assert.AreEqual(row.plane, anchor.GetComponent<ConstellationMember>().planeIndex);
            Assert.False(op.results.Any(r => r.body == row.reference));
        }
        if (ground)
        {
            Assert.AreEqual(0, craft.Sum(b => b.Onboard.Count));
            var tickets = ctx.Uplinks.Capture();
            Assert.AreEqual(11, tickets.Length);
            Assert.AreEqual(10, tickets.Count(t => t.wholePlane));
            Assert.True(tickets.All(t => t.partner == op.results.Single(r => r.body == t.body).reference));
            using var runner = new BodyPhysicsStepper(ctx.BodyService, ctx);
            runner.Step(6);
            Assert.IsEmpty(ctx.Uplinks.Pending);
            FinishPlanning(runner, op);
        }
        Assert.True(op.results.All(r => r.state == FleetState.Onboard),
            string.Join(", ", op.results.Select(r => r.reason)));
        Assert.AreEqual(22, craft.Sum(b => ctx.ManeuverNodeManager.CountFor(b)));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void MultiPlaneFiveLayoutsUseOneReviewAndIndependentTiming(bool ground)
    {
        SetupCorrections();
        ShiftSlot(23, -1);
        for (int i = 0; i < 50; i++)
            if (i % 10 < 5) ShiftSlot(i, -1);
        ctx.RequireUplink = ground;
        if (ground) AddSite();
        ctx.ConstellationRegistry.Monitor.Refresh();
        ctx.TimeController.BeginPlanningHold();
        var plan = PreviewCorrections();
        Assert.AreEqual(5, plan.Results.Count(r => r.Disputed));
        var batch = new FormationCorrections.Comparison();
        var work = plan.CompareAll(batch);
        while (work.MoveNext()) { }
        var rows = plan.Recipients(batch);
        Assert.AreEqual(25, rows.Length, string.Join(", ", batch.Skipped.Values));
        Assert.AreEqual(5, rows.Select(r => r.Command.Reference).Distinct().Count());
        Assert.AreEqual(0, plan.Approve(rows.Skip(1).ToArray(), batch));
        Assert.IsEmpty(ctx.Uplinks.Journal.Records);
        if (ground)
        {
            var shared = new GroundUplinks.Coordination(ctx.Uplinks, rows.Select(r => r.Body).ToArray());
            while (shared.Step()) { }
            Assert.AreEqual(25, shared.Receipts.Values.Distinct().Count());
            foreach (var row in rows)
            {
                double receipt = shared.Receipts[row.Body];
                Assert.AreEqual(receipt, row.Command.EstimatedReceipts[row.Body]);
                Assert.GreaterOrEqual(row.Review.Node.burnTime, receipt + row.Command.Delay - .001);
            }
            Assert.True(craft[0].TryConfigurePropulsion(9000, 350));
            Assert.AreEqual(0, plan.Approve(rows, batch));
            Assert.IsEmpty(ctx.Uplinks.Pending);
            ctx.TimeController.EndPlanningHold();
            return;
        }

        Assert.AreEqual(25, plan.Approve(rows, batch));
        ctx.TimeController.EndPlanningHold();
        var operation = ctx.Uplinks.Journal.Records.Single();
        Assert.AreEqual(50, craft.Sum(ctx.ManeuverNodeManager.CountFor));
        using var runner = new BodyPhysicsStepper(ctx.BodyService, ctx);
        double end = rows.Max(r => r.CheckTime);
        var clock = ctx.BodyRuntimeCoordinator;
        while (clock.SimulationTimeSeconds < end - 1e-5)
            runner.Step((float)math.min(50, end - clock.SimulationTimeSeconds));
        ctx.ConstellationRegistry.Monitor.Refresh();
        double spread = plan.Group.Planes.Max(p => p.Spacing.SpreadDegrees);
        double fuel = rows.Sum(r => 100 - r.Body.FuelMassKilograms);
        TestContext.WriteLine($"Five-plane flight at {end:F1} s, peak spread {spread:F7} deg, fuel {fuel:F5} kg");
        Assert.True(operation.results.All(r => r.state == FleetState.Verified && r.arrivalRecorded && !r.ArrivalMissed));
        Assert.Less(spread, .005);
        Assert.AreEqual(rows.Sum(r => r.Review.Fuel), fuel, .001);
    }

    [Test]
    public void MultiPlaneSkipsUnfundedLayoutAndPreservesSeparateReview()
    {
        OpenMultiPlanePreview(blockSecond: true);
        WaitForSpacing("Review 6 corrections");
        Assert.True(root.GetComponentsInChildren<TMP_Text>().Any(t =>
            t.text.StartsWith("Plane 2") && t.text.ToLowerInvariant().Contains("fuel")));
        Click("Review 6 corrections");
        Click("Back to preview");
        Click("Back to preview");
        Assert.True(ctx.TimeController.IsPlanningHeld);
        Assert.IsEmpty(ctx.Uplinks.Journal.Records);
        Click("Review 1 correction");
        Click("Confirm 1 correction");
        Assert.AreEqual(craft[23].ScenarioId, ctx.Uplinks.Journal.Records.Single().results.Single().body);
    }

    [Test]
    public void ApprovalStaleReviewAndCloseSendNothing()
    {
        SetupCorrections();
        ctx.BodyRuntimeCoordinator.AdvanceSimulation(300);
        map.OpenFleet();
        Click("Review");
        Click("Preview corrections");
        WaitForSpacing("Review 1 correction");
        Click("Review 1 correction");
        Assert.True(craft[23].TryConfigurePropulsion(2000, 300));
        Click("Confirm 1 correction");
        Click("Close");
        Assert.False(ctx.TimeController.IsPlanningHeld);
        Assert.IsEmpty(ctx.Uplinks.Journal.Records);
        Assert.True(craft.All(b => ctx.ManeuverNodeManager.CountFor(b) == 0));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void ApprovalGroundRechecksSavedUploadAtContact(bool unsafePath)
    {
        SetupCorrections();
        ctx.RequireUplink = true;
        ctx.BodyRuntimeCoordinator.AdvanceSimulation(300);
        AddSite();
        var body = craft[23];
        ctx.Uplinks.Stations[0] = math.normalize(body.state.position).ToVector3();
        map.OpenFleet();
        Click("Review");
        Click("Preview corrections");
        WaitForSpacing("Review 1 correction");
        Click("Review 1 correction");
        Click("Queue 1 for upload");
        Assert.AreEqual(0, body.Onboard.Count);
        using var runner = new BodyPhysicsStepper(ctx.BodyService, ctx);
        runner.Step(3);
        var packets = ctx.Uplinks.Capture();
        var saved = ctx.Uplinks.Journal.Capture();
        Assert.True(packets.Single().maintainSpacing);
        Assert.True(GroundUplinks.Valid(packets[0], craft.Select(b => b.ScenarioId).ToHashSet(), 303));
        Assert.AreEqual(3, packets[0].progress, .001);
        ctx.Uplinks.Restore(packets, craft.ToDictionary(b => b.ScenarioId));
        ctx.Uplinks.Journal.Restore(saved);
        var op = ctx.Uplinks.Journal.Records.Single();
        Assert.True(op.maintainSpacing);
        Assert.AreEqual(packets[0].partner, op.results.Single().reference);
        var original = craft[38].state;
        if (unsafePath)
        {
            // An opposing spacecraft will cross the departure coast after ACK.
            craft[38].state.position = body.state.position;
            craft[38].state.velocity = -body.state.velocity;
            ShiftSlot(38, -2);
        }
        runner.Step(3);
        Assert.IsEmpty(ctx.Uplinks.Pending);
        var row = op.results.Single();
        Assert.AreEqual(FleetState.Planning, row.state, row.reason);
        Assert.AreEqual(306, row.acknowledged, .001);
        Assert.AreEqual(0, body.Onboard.Count);
        ctx.Uplinks.Stations.Clear();
        ctx.Uplinks.StationIds.Clear();
        var objectives = ctx.Maintenance.Capture();
        Assert.AreEqual(1, objectives.Length);
        Assert.Greater(objectives[0].fuelLimit, 0);
        Assert.True(ctx.Maintenance.Busy(body));
        ctx.Maintenance.Restore(objectives, craft.ToDictionary(b => b.ScenarioId));
        FinishPlanning(runner, op);
        if (unsafePath)
        {
            Assert.AreEqual(FleetState.Deferred, row.state, row.reason);
            Assert.AreEqual(0, body.Onboard.Count);
            StringAssert.Contains(craft[38].name, row.reason);
            craft[38].state = original;
            runner.Step(61);
            FinishPlanning(runner, op);
        }
        Assert.AreEqual(FleetState.Onboard, row.state, row.reason);
        Assert.AreEqual(2, body.Onboard.Count);
        Assert.Greater(row.scheduled, ctx.BodyRuntimeCoordinator.SimulationTimeSeconds);
        Assert.AreEqual(306, row.acknowledged, .001);
        Assert.IsFalse(ctx.Maintenance.Busy(body));
    }

    private static void FinishPlanning(BodyPhysicsStepper runner, FleetOperation op)
    {
        for (int i = 0; i < 1000 && op.results.Any(r => r.state == FleetState.Planning); i++)
            runner.Step(.02f);
        Assert.IsFalse(op.results.Any(r => r.state == FleetState.Planning));
    }

    private FleetOperation QueueGroundCorrection(double eccentricity = 0)
    {
        SetupCorrections(eccentricity: eccentricity);
        ctx.RequireUplink = true;
        ctx.BodyRuntimeCoordinator.AdvanceSimulation(300);
        AddSite();
        ctx.Uplinks.Stations[0] = math.normalize(craft[23].state.position).ToVector3();
        var plan = PreviewCorrections();
        ctx.TimeController.BeginPlanningHold();
        Assert.AreEqual(1, plan.Approve(plan.Recipients()));
        ctx.TimeController.EndPlanningHold();
        return ctx.Uplinks.Journal.Records.Single();
    }

    [TestCase(0)]
    [TestCase(.2)]
    public void ApprovalHighWarpReservesPlanningTimeAndFliesAfterContactLoss(double eccentricity)
    {
        ctx.TimeController.SetTimeScale(TimeController.MaxWarp);
        FleetOperation op;
        try { op = QueueGroundCorrection(eccentricity); }
        finally { ctx.TimeController.SetTimeScale(1); }
        var packet = ctx.Uplinks.Capture().Single();
        Assert.Greater(packet.delay, 60);
        using var runner = new BodyPhysicsStepper(ctx.BodyService, ctx);
        runner.Step(6);
        ctx.Uplinks.Stations.Clear();
        ctx.Uplinks.StationIds.Clear();
        var row = op.results.Single();
        for (int i = 0; i < 500 && row.Planning; i++) runner.Step(50);
        Assert.AreEqual(FleetState.Onboard, row.state, row.reason);
        Assert.GreaterOrEqual(row.scheduled, row.acknowledged + packet.delay);
        var body = craft[23];
        double end = ManeuverBurnMath.GetBurnEndTime(body.Onboard.Last());
        while (ctx.BodyRuntimeCoordinator.SimulationTimeSeconds < end + 5700) runner.Step(50);
        Assert.AreEqual(FleetState.Verified, row.state, row.reason);
        Assert.AreEqual(2, row.completed);
        Assert.True(row.arrivalRecorded);
        Assert.False(row.ArrivalMissed);
        Assert.LessOrEqual(100 - body.FuelMassKilograms, packet.fuelLimit);
        var leader = craft.Single(b => b.ScenarioId == row.reference);
        Assert.True(TransferProgress.MeasureSlot(ctx, leader, body, out var meters, out var speed, true));
        Assert.True(FormationTransfer.WithinSlot(meters, speed));
    }

    [Test]
    public void ApprovalGroundCapsFuelBeforeScheduling()
    {
        var op = QueueGroundCorrection();
        var packet = ctx.Uplinks.Pending.Single().Data;
        Assert.Greater(packet.fuelLimit, .01);
        packet.fuelLimit = .001;
        using var runner = new BodyPhysicsStepper(ctx.BodyService, ctx);
        runner.Step(6);
        FinishPlanning(runner, op);
        var row = op.results.Single();
        Assert.AreEqual(FleetState.Blocked, row.state);
        StringAssert.Contains("fuel limit", row.reason);
        Assert.AreEqual(0, craft[23].Onboard.Count);
        Assert.AreEqual(100, craft[23].FuelMassKilograms);
        Assert.IsEmpty(ctx.Maintenance.Capture());
    }

    [TestCase(false)]
    [TestCase(true)]
    public void ApprovalCancellationNeedsContactAndOnlyClearsThisCorrection(bool plannedWhileWaiting)
    {
        var op = QueueGroundCorrection();
        var b = craft[23];
        using var runner = new BodyPhysicsStepper(ctx.BodyService, ctx);
        runner.Step(6);
        Assert.IsTrue(ctx.Uplinks.CancelMaintenance(b, op.id));
        Assert.IsFalse(ctx.Uplinks.CancelMaintenance(b, op.id));
        var cancellation = ctx.Uplinks.Capture().Single();
        Assert.True(GroundUplinks.Valid(cancellation, craft.Select(s => s.ScenarioId).ToHashSet(), 306));
        Assert.AreEqual(op.id, cancellation.cancelMaintenance);
        Assert.AreEqual(FleetState.Planning, op.results.Single().state);
        if (plannedWhileWaiting)
        {
            ctx.Uplinks.Stations.Clear();
            ctx.Uplinks.StationIds.Clear();
            FinishPlanning(runner, op);
            Assert.AreEqual(2, b.Onboard.Count);
            Assert.IsFalse(ctx.Maintenance.Cancel(b, "different batch"));
            Assert.AreEqual(2, b.Onboard.Count);
            AddSite();
            ctx.Uplinks.Stations[0] = math.normalize(b.state.position).ToVector3();
        }
        runner.Step(6);
        Assert.IsEmpty(ctx.Uplinks.Pending);
        Assert.AreEqual(FleetState.Canceled, op.results.Single().state);
        Assert.AreEqual(0, b.Onboard.Count);
        Assert.IsEmpty(ctx.Maintenance.Capture());
    }

    [Test]
    public void ApprovalSupersededFlightStateDoesNotCommitStalePrediction()
    {
        var op = QueueGroundCorrection();
        using var runner = new BodyPhysicsStepper(ctx.BodyService, ctx);
        runner.Step(6);
        runner.Step(.02f);
        Assert.True(op.results[0].Planning);
        ctx.Maintenance.OrbitEdited();
        FinishPlanning(runner, op);
        Assert.AreEqual(FleetState.Deferred, op.results[0].state);
        Assert.AreEqual(0, craft[23].Onboard.Count);
        Assert.IsTrue(ctx.Maintenance.Busy(craft[23]));
        ctx.RequireUplink = false;
        Assert.IsTrue(ctx.Uplinks.CancelMaintenance(craft[23], op.id));
        Assert.IsEmpty(ctx.Uplinks.Pending);
        Assert.AreEqual(FleetState.Canceled, op.results[0].state);
    }

    [TestCase(true)]
    [TestCase(false)]
    public void MaintenanceHistoryKeepsArrivalSeparateFromLiveSpacing(bool recorded)
    {
        SetupCorrections(false, true);
        var body = craft[1];
        var leader = craft[0];
        var row = new FleetOperation.Result {
            body = body.ScenarioId, name = body.name, reference = leader.ScenarioId,
            completed = 2, first = 5, second = 4, actual = 9, state = FleetState.Verified,
            arrivalRecorded = recorded, arrivalMeters = 2.5, arrivalMps = .003
        };
        ctx.Uplinks.Journal.Restore(new[] { new FleetOperation {
            id = System.Guid.NewGuid().ToString("N"), title = "Station keeping",
            timing = (int)FleetTiming.Formation, maintainSpacing = true, results = new[] { row }
        } });
        var op = ctx.Uplinks.Journal.Records.Single();
        row = op.results.Single();
        ShiftSlot(1, .11);
        ctx.ConstellationRegistry.Monitor.Refresh();
        Assert.True(TransferProgress.MeasureSlot(ctx, leader, body, out var meters, out _, true));
        Assert.Greater(meters, 1000);
        Assert.AreEqual(FormationSpacing.Status.Nominal, Spacing(body).State);
        bool Shown(string text) => root.GetComponentsInChildren<TMP_Text>().Any(t => t.text.Contains(text));
        map.OpenFleet();
        Click("Activity");
        Assert.True(Shown("Spacing nominal"));
        Assert.True(Shown(recorded ? "Arrival on target" : "Arrival not recorded"));
        Assert.True(Shown("Burns verified"));
        Assert.False(Shown("Outside slot"));
        Click("Slot details");
        Assert.True(Shown("At cutoff") && Shown("When opened"));
        Click("Close");
        ShiftSlot(1, 1);
        ctx.ConstellationRegistry.Monitor.Refresh();
        ctx.BodyRuntimeCoordinator.AdvanceSimulation(300);
        ctx.ConstellationRegistry.Monitor.Refresh();
        Click("Back to fleet");
        Click("Activity");
        Assert.True(Shown("Drift confirmed"));
        Assert.True(Shown(recorded ? "Arrival on target" : "Arrival not recorded"));
        Assert.False(row.Issue);
        if (recorded) Assert.AreEqual(2.5, row.arrivalMeters);
    }

    [Test]
    public void MaintenanceArrivalMissRequiresReviewEvenWhenImpulseWasVerified()
    {
        SetupCorrections();
        var journal = ctx.Uplinks.Journal;
        var row = new FleetOperation.Result {
            body = craft[1].ScenarioId, name = craft[1].name, reference = craft[0].ScenarioId,
            completed = 2, first = 1, second = 1, actual = 2, state = FleetState.Verified,
            arrivalRecorded = true, arrivalMeters = 100, arrivalMps = .001
        };
        journal.Restore(new[] { new FleetOperation {
            id = System.Guid.NewGuid().ToString("N"), title = "Station keeping",
            timing = (int)FleetTiming.Formation, maintainSpacing = true, results = new[] { row }
        } });
        var op = journal.Records.Single();
        var progress = new TransferProgress();
        progress.Update(ctx, op);
        Assert.AreEqual(1, progress.Attention);
        Assert.AreEqual(0, progress.InPosition);
        Assert.AreEqual(row.body, progress.FirstIssue);
        map.OpenFleet();
        Click("Activity");
        Click("Review 1 issue");
        var labels = root.GetComponentsInChildren<TMP_Text>().Select(t => t.text).ToArray();
        Assert.True(labels.Any(t => t.Contains("Arrival off target")));
        Assert.True(labels.Any(t => t.Contains("Burns verified")));
        Assert.True(labels.Any(t => t.Contains("Spacing nominal")));
    }


    [Test]
    public void ApprovalUsesPerturbedTargetToMeasureVerifiedTransfers()
    {
        SetupCorrections(true, true);
        var leader = craft[0];
        var body = craft[3];
        var earth = ctx.BodyService.CentralBody;
        var layout = ctx.ConstellationRegistry.Constellations.Single().Definition;
        var goal = new FormationTransfer(leader, body, earth, 0, layout, true);
        Assert.True(goal.Target(0, out body.state.position, out body.state.velocity));
        Assert.True(TransferProgress.MeasureSlot(ctx, leader, body, out var meters, out var speed, true));
        Assert.True(FormationTransfer.WithinSlot(meters, speed));
        var op = new FleetOperation {
            maintainSpacing = true,
            results = new[] { new FleetOperation.Result {
                reference = leader.ScenarioId, body = body.ScenarioId, state = FleetState.Verified
            }}
        };
        var progress = new TransferProgress();
        progress.Update(ctx, op);
        Assert.AreEqual(1, progress.InPosition);
        op.maintainSpacing = false;
        progress.Update(ctx, op);
        Assert.AreEqual(1, progress.Attention);
    }

    [Test]
    public void ApprovalGroundComparisonHandlesPartialDeliveryAndWithdrawal()
    {
        SetupCorrections();
        for (int i = 0; i < 5; i++) ShiftSlot(i, -1);
        ctx.RequireUplink = true;
        ctx.ConstellationRegistry.Monitor.Refresh();
        for (int i = 0; i < 10; i++)
        {
            AddSite();
            ctx.Uplinks.Stations[i] = math.normalize(craft[i].state.position).ToVector3();
        }
        var plan = PreviewCorrections();
        var comparison = ComparePlane(plan);
        Assert.IsNull(comparison.Issue, comparison.Issue);
        var rows = plan.Recipients(comparison);
        ctx.TimeController.BeginPlanningHold();
        Assert.AreEqual(5, plan.Approve(rows, comparison));
        ctx.TimeController.EndPlanningHold();
        var op = ctx.Uplinks.Journal.Records.Single();
        var tickets = ctx.Uplinks.Pending.ToArray();
        Assert.True(tickets.All(t => t.Data.wholePlane && t.Data.maintainSpacing));
        ctx.Uplinks.Withdraw(tickets[0]);
        var first = tickets[1].Body;
        ctx.Uplinks.Stations.Clear();
        ctx.Uplinks.StationIds.Clear();
        AddSite();
        ctx.Uplinks.Stations[0] = math.normalize(first.state.position).ToVector3();
        using var runner = new BodyPhysicsStepper(ctx.BodyService, ctx);
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        runner.Step(6);
        TestContext.WriteLine($"Single acknowledgement took {elapsed.Elapsed.TotalMilliseconds:F3} ms.");
        Assert.AreEqual(1, op.results.Count(r => r.Planning));
        FinishPlanning(runner, op);
        Assert.AreEqual(1, op.results.Count(r => r.state == FleetState.Withdrawn));
        Assert.AreEqual(1, op.results.Count(r => r.state == FleetState.Onboard),
            string.Join(", ", op.results.Select(r => r.reason)));
        Assert.AreEqual(3, ctx.Uplinks.Pending.Count);
        Assert.AreEqual(2, ctx.ManeuverNodeManager.CountFor(first));
        Assert.AreEqual(2, craft.Sum(b => ctx.ManeuverNodeManager.CountFor(b)));
        foreach (var t in tickets.Skip(2))
        {
            AddSite();
            ctx.Uplinks.Stations[ctx.Uplinks.Stations.Count - 1] = math.normalize(t.Body.state.position).ToVector3();
        }
        elapsed.Restart();
        runner.Step(6);
        TestContext.WriteLine($"Three simultaneous acknowledgements took {elapsed.Elapsed.TotalMilliseconds:F3} ms.");
        Assert.AreEqual(3, op.results.Count(r => r.Planning));
        FinishPlanning(runner, op);
        Assert.IsEmpty(ctx.Uplinks.Pending);
        Assert.AreEqual(4, op.results.Count(r => r.state == FleetState.Onboard),
            string.Join(", ", op.results.Select(r => r.reason)));
        Assert.AreEqual(8, craft.Sum(b => ctx.ManeuverNodeManager.CountFor(b)));
    }
}
