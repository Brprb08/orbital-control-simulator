using System.Linq;
using System.Reflection;
using NUnit.Framework;
using TMPro;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

public sealed partial class FleetOperationsTests
{
    [Test]
    public void SaveCompletionOnlyClearsChangesPresentInTheSnapshot()
    {
        var changes = new ScenarioChanges();
        changes.Modified();
        int captured = changes.Revision;
        changes.Modified();
        changes.Saved(captured, 12);
        Assert.IsTrue(changes.Unsaved);
        Assert.IsTrue(changes.NeedsAutosave(12));
        changes.Saved(changes.Revision, 12);
        Assert.IsFalse(changes.Unsaved);
        Assert.IsFalse(changes.NeedsAutosave(12));
        Assert.IsTrue(changes.NeedsAutosave(13));
    }

    [Test]
    public void OverfullPlanIsRejectedBeforeAnyOrdersChange()
    {
        var body = craft[0];
        var plan = body.Onboard;
        for (int i = 0; i < SpacecraftPlan.Capacity; i++)
            plan.Schedule(new ManeuverNode { targetBody = body, isFinalized = true, burnTime = 20 * i, duration = 2 });
        var original = plan.ToArray();
        var extra = new ManeuverNode { targetBody = body, isFinalized = true, burnTime = 100, duration = 2 };
        Assert.Throws<System.InvalidOperationException>(() => plan.Schedule(extra));
        CollectionAssert.AreEqual(original, plan);
    }

    [Test]
    public void OnboardPlanOnlyAcceptsFinalizedOrdersForItsOwnerAndFinishesTheHeadOnce()
    {
        var body = craft[0];
        var plan = body.Onboard;
        var first = new ManeuverNode { targetBody = body, burnTime = 30, duration = 2 };
        Assert.Throws<System.InvalidOperationException>(() => plan.Schedule(first));
        first.isFinalized = true;
        Assert.Throws<System.InvalidOperationException>(() => craft[1].Onboard.Schedule(first));
        var second = new ManeuverNode { targetBody = body, isFinalized = true, burnTime = 60, duration = 1 };
        plan.Schedule(first);
        plan.Schedule(second);
        int completed = 0;
        plan.Completed += _ => completed++;
        plan.Complete(second);
        Assert.AreSame(first, body.NextCommand);
        plan.Complete(first);
        plan.Complete(first);
        Assert.AreSame(second, body.NextCommand);
        Assert.AreEqual(1, completed);
        Assert.AreEqual(1, plan.History.Count);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void ReloadingRendezvousKeepsFullHistoryEvenDuringFinalCoast(bool coasting)
    {
        PrepareNetwork(2);
        var body = craft[0];
        var target = craft[1];
        var history = Enumerable.Range(1, SpacecraftPlan.HistoryLimit).Select(i => $"Entry {i}").ToArray();
        var data = new ScenarioPlan
        {
            body = body.ScenarioId, target = target.ScenarioId, arrival = 90,
            contactM = 2, distanceM = 102, arrivalM = 60, arrivalMps = 1, flightM = 20, flightMps = 1,
            completed = coasting ? 2 : 1,
            burns = coasting ? System.Array.Empty<ScenarioPlan.Command>() : new[] {
                new ScenarioPlan.Command { start = 30, duration = 1, type = (int)BurnType.Prograde, deltaVMps = 1 }
            }
        };
        var bodies = new[] { body, target }.ToDictionary(b => b.ScenarioId);
        for (int i = 0; i < 2; i++)
        {
            body.Onboard.RestoreHistory(history);
            ScenarioSnapshot.RestorePlan(data, ctx, bodies);
            CollectionAssert.AreEqual(history, body.Onboard.History);
            Assert.IsTrue(ctx.ManeuverNodeManager.HasRendezvousPlan);
            data = ScenarioPlan.Capture(ctx.ManeuverNodeManager);
            Assert.AreEqual(coasting ? 2 : 1, data.completed);
            Assert.AreEqual(coasting ? 0 : 1, data.burns.Length);
            ctx.ManeuverNodeManager.ClearNode();
        }
    }

    [Test]
    public void RepeatedRecipientGetsOnlyOneOrderAndOneReceipt()
    {
        PrepareNetwork(1);
        AddSite();
        var order = new FleetCommand { Delay = 15, Amount = 1, ByDuration = true, Direction = BurnType.Prograde };
        var review = order.Preview(ctx, craft[0]);
        Assert.IsNull(review.Error);
        Assert.AreEqual(1, order.Submit(ctx, new[] { review, review }));
        Assert.AreEqual(1, ctx.Uplinks.Pending.Count);
        Assert.AreEqual(order.Batch, ctx.Journal.LastBatch);
        Assert.AreEqual(1, ctx.Journal.BatchSize);
        ctx.BodyService.AdvancePhysics(30);
        Assert.AreEqual(FleetState.Verified, ctx.Journal.Records.Single().results.Single().state);
        Assert.AreEqual(1, ctx.Journal.Delivered);
        Assert.AreEqual(1, ctx.Journal.Completed);
    }

    [TestCase(0, FleetState.Waiting)]
    [TestCase(6, FleetState.Onboard)]
    [TestCase(20, FleetState.Verified)]
    public void RestoredUploadCannotRepeatAnApprovedBurn(int elapsed, FleetState expected)
    {
        PrepareNetwork(1);
        AddSite();
        var b = craft[0];
        SubmitBurn(new FleetCommand { Timing = FleetTiming.AfterReceipt, Delay = 5,
            Amount = 1, ByDuration = true, Direction = BurnType.Prograde }, 1);
        var replay = ctx.Uplinks.Capture().Single();
        replay.id = System.Guid.NewGuid().ToString("N");
        if (elapsed > 0) ctx.BodyService.AdvancePhysics(elapsed);
        var data = new ScenarioData {
            simulationSeconds = ctx.BodyRuntimeCoordinator.SimulationTimeSeconds,
            satellites = new[] { new ScenarioData.Craft { id = b.ScenarioId, orders = ScenarioSnapshot.CaptureOrders(b) } },
            communications = CommunicationsSnapshot.Capture(ctx)
        };
        var radio = data.communications;
        Assert.AreEqual(expected, radio.operations.Single().results.Single().state);
        radio.outbox = radio.outbox.Append(replay).ToArray();
        var issues = new System.Collections.Generic.List<string>();
        CommunicationsSnapshot.Reconcile(data, issues);
        Assert.AreEqual(1, issues.Count);
        Assert.AreEqual(elapsed == 0 ? 1 : 0, radio.outbox.Length);
        CommunicationsSnapshot.Restore(ctx, radio, new[] { b }.ToDictionary(body => body.ScenarioId));
        ctx.BodyService.AdvancePhysics(50);
        Assert.AreEqual(1, b.DeliveredDeltaVMetersPerSecond, .002);
        Assert.AreEqual(FleetState.Verified, ctx.Journal.Records.Single().results.Single().state);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void OfflineCancellationReleasesQueueWhenCorrectionCanNoLongerBeCanceled(bool loseReference)
    {
        var op = QueueGroundCorrection();
        var row = op.results.Single();
        var b = craft[23];
        ctx.BodyService.AdvancePhysics(6);
        Assert.True(ctx.Uplinks.CancelMaintenance(b, op.id));
        ClearSites();
        if (loseReference)
        {
            ctx.BodyService.Deregister(craft.Single(x => x.ScenarioId == row.reference));
            Assert.AreEqual(FleetState.Failed, row.state);
        }
        else
        {
            FinishPlanning(op);
            Assert.AreEqual(2, b.Onboard.Count);
            Assert.NotNull(ctx.Uplinks.First(b));
            double start = b.NextCommand.burnTime;
            double end = ManeuverBurnMath.GetBurnEndTime(b.Onboard.Last());
            for (int i = 0; i < 10000 && ctx.BodyRuntimeCoordinator.SimulationTimeSeconds < start + 1; i++)
                ctx.BodyService.AdvancePhysics(5);
            Assert.IsNull(ctx.Uplinks.First(b));
            for (int i = 0; i < 10000 && ctx.BodyRuntimeCoordinator.SimulationTimeSeconds < end + 1; i++)
                ctx.BodyService.AdvancePhysics(50);
            Assert.AreEqual(FleetState.Verified, row.state, row.reason);
            Assert.AreEqual(2, row.completed);
        }
        Assert.IsNull(ctx.Uplinks.First(b));
        Assert.IsNull(ctx.Uplinks.Conflict(b, FleetCommand.Kind.Burn));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void FullQueuesDeliverExactlyOnceAcrossUnevenStepsAndRadioRestores(bool restore)
    {
        const int recipients = 16;
        PrepareNetwork(recipients);
        for (int i = 0; i < 4; i++) AddSite();
        for (int i = 0; i < GroundUplinks.MaxPending; i++)
            SubmitBurn(new FleetCommand { Timing = FleetTiming.AfterReceipt, Delay = 10, Amount = 1,
                ByDuration = true, Direction = i % 2 == 0 ? BurnType.Prograde : BurnType.Retrograde }, recipients);
        var byId = craft.Take(recipients).ToDictionary(b => b.ScenarioId);
        var random = new System.Random(423);
        int restores = 0;
        for (int i = 0; i < 1000 && ctx.BodyRuntimeCoordinator.SimulationTimeSeconds < 750; i++)
        {
            ctx.BodyService.AdvancePhysics((float)(random.NextDouble() * 7 + .01));
            if (!restore || !ctx.Uplinks.Active || byId.Values.Any(b => b.isThrusting)) continue;
            var data = CommunicationsSnapshot.Capture(ctx);
            CommunicationsSnapshot.Restore(ctx, data, byId);
            restores++;
        }
        if (restore) Assert.Greater(restores, 1);
        Assert.IsEmpty(ctx.Uplinks.Pending);
        var rows = ctx.Journal.Records.SelectMany(op => op.results).ToArray();
        Assert.AreEqual(recipients * GroundUplinks.MaxPending, rows.Length);
        Assert.True(rows.All(row => row.state == FleetState.Verified));
        foreach (var b in byId.Values)
            Assert.AreEqual(GroundUplinks.MaxPending, b.DeliveredDeltaVMetersPerSecond, .01, b.name);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void ThirtyDaysAtMaxWarpPreservesCoastingFleetAndClock(bool perturbations)
    {
        DeploySpacingFleet(j2: perturbations, drag: perturbations);
        foreach (var b in craft.Skip(6)) ctx.BodyService.Deregister(b);
        var active = craft.Take(6).ToArray();
        const float step = BodyRuntimeCoordinator.BaseSimulationStep * TimeController.MaxWarp;
        const int duration = 30 * 86400;
        double min = double.MaxValue, max = double.MinValue;
        for (int i = 0; i < duration / step; i++)
        {
            ctx.BodyService.AdvancePhysics(step);
            if (i % 12 != 0) continue;
            foreach (var b in active)
            {
                double altitudeKm = math.length(b.state.position) * SimulationUnits.KilometersPerUnit - 6378.137;
                if (!double.IsFinite(altitudeKm) || !math.all(math.isfinite(b.state.velocity)))
                    Assert.Fail($"Nonfinite state on {b.name} after step {i}");
                min = math.min(min, altitudeKm);
                max = math.max(max, altitudeKm);
            }
        }
        Assert.AreEqual(duration, ctx.BodyRuntimeCoordinator.SimulationTimeSeconds, .001);
        Assert.True(active.All(b => ctx.BodyService.Bodies.Contains(b) && b.FuelMassKilograms == 100));
        // Circular two-body coast should hold altitude. Allow radial excursions with J2 and drag.
        double toleranceKm = perturbations ? 100 : .1;
        Assert.Greater(min, 500 - toleranceKm);
        Assert.Less(max, 500 + toleranceKm);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void FixedUploadCanArriveDuringAnEarlierBurn(bool tracked)
    {
        PrepareNetwork(1);
        AddSite();
        if (tracked) TrackFirst();
        var b = craft[0];
        Assert.True(b.TrySetUnlimitedPropellant(false));
        // Enough for both orders, but not enough to count the first half-second twice.
        Assert.True(b.TrySetFuelMassKilograms(4.1 * b.FuelFlowKilogramsPerSecond));
        SubmitBurn(new FleetCommand { Delay = 11.5, Amount = 3, ByDuration = true, Direction = BurnType.Prograde }, 1);
        SubmitBurn(new FleetCommand { Delay = 30, Amount = 1, ByDuration = true, Direction = BurnType.Retrograde }, 1);

        ctx.BodyService.AdvancePhysics(12);
        Assert.True(b.isThrusting);
        Assert.IsEmpty(ctx.Uplinks.Pending);
        CollectionAssert.AreEqual(new[] { 11.5, 30 }, b.Onboard.Select(n => n.burnTime));
        ctx.BodyService.AdvancePhysics(28);
        Assert.AreEqual(2, ctx.Journal.Records.Count(op => op.results.Single().state == FleetState.Verified));
        Assert.AreEqual(.1 * b.FuelFlowKilogramsPerSecond, b.FuelMassKilograms, 1e-5);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void FirstNodeFollowsIntegratedDragOrbit(bool j2)
    {
        PrepareNetwork(1);
        ctx.GroundControl = false;
        ctx.EnableJ2 = j2;
        ctx.BodyService.CentralBody.radius = (float)PhysicsConstants.EarthRadiusUnits;
        var b = craft[0];
        Circular(b, PhysicsConstants.EarthRadiusUnits + 20);
        b.dragCoefficient = 2.2f;
        TrackFirst();
        var manager = ctx.ManeuverNodeManager;
        manager.trajectoryRenderer.predictionDeltaTime = 5;
        manager.OnAddManeuverNode();
        var node = manager.EditingNode;
        Assert.NotNull(node);
        manager.NudgeNodeTime(4000 - node.burnTime);
        Assert.AreEqual(4000, node.burnTime, .001);
        var marker = node.position.ToDouble3();
        for (int i = 0; i < 80; i++) ctx.BodyService.AdvancePhysics(50);
        Assert.Less(math.distance(marker, b.state.position) * SimulationUnits.MetersPerUnit, 2);
    }

    private void ApplyNewOrbit(NBody b)
    {
        ctx.TimeController.BeginPlanningHold();
        var edit = new OrbitEdit(ctx, b, null);
        var design = new ConstellationDefinition("Orbit", 900, 8000000, 0, 0, 0, 0, 360, 1, 1, 0, 0);
        Assert.True(edit.Prepare(design, out var error), error);
        Assert.True(edit.CanApply(out error), error);
        Assert.True(edit.ClearsPlan);
        edit.Commit();
        ctx.TimeController.EndPlanningHold();
        Assert.AreEqual(800, math.length(b.state.position), 1e-4);
    }

    [Test]
    public void OrbitEditDiscardsUnconfirmedNode()
    {
        PrepareNetwork(1);
        ctx.GroundControl = false;
        craft[0].dragCoefficient = 2.2f;
        TrackFirst();
        ctx.ManeuverNodeManager.OnAddManeuverNode();
        Assert.NotNull(ctx.ManeuverNodeManager.EditingNode);
        ApplyNewOrbit(craft[0]);
        Assert.IsNull(ctx.ManeuverNodeManager.EditingNode);
        Assert.False(ctx.ManeuverNodeManager.HasNode);
    }

    [TestCase(0)]
    [TestCase(3)]
    [TestCase(6)]
    public void OrbitEditClearsOnlyAffectedPendingTransmittingOrOnboardBurns(int elapsed)
    {
        PrepareNetwork(2);
        AddSite();
        SubmitBurn(new FleetCommand { Delay = 30, Amount = 1, ByDuration = true, Direction = BurnType.Prograde }, 2);
        if (elapsed > 0) ctx.BodyService.AdvancePhysics(elapsed);
        ctx.GroundControl = false;
        ApplyNewOrbit(craft[0]);
        Assert.IsEmpty(craft[0].Onboard);
        Assert.IsNull(ctx.Uplinks.First(craft[0]));
        Assert.NotNull(ctx.Uplinks.First(craft[1]));
        ctx.GroundControl = true;
        ctx.BodyService.AdvancePhysics(40);
        Assert.Zero(craft[0].DeliveredDeltaVMetersPerSecond);
        Assert.Greater(craft[1].DeliveredDeltaVMetersPerSecond, 0);
        var results = ctx.Journal.Records.Single().results;
        Assert.AreEqual(elapsed == 6 ? FleetState.Canceled : FleetState.Withdrawn, results[0].state);
        Assert.AreEqual(FleetState.Verified, results[1].state);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void EditingTheReferenceOrbitCancelsDependentStationKeeping(bool acknowledged)
    {
        var operation = QueueGroundCorrection();
        var row = operation.results.Single();
        var leader = craft.Single(b => b.ScenarioId == row.reference);
        if (acknowledged)
        {
            ctx.BodyService.AdvancePhysics(6);
            Assert.True(ctx.Uplinks.CancelMaintenance(craft[23], operation.id));
        }
        ApplyNewOrbit(leader);
        Assert.IsEmpty(ctx.Uplinks.Pending);
        Assert.IsEmpty(ctx.Maintenance.Capture());
        Assert.AreEqual(acknowledged ? FleetState.Canceled : FleetState.Withdrawn, row.state);
        ctx.BodyService.AdvancePhysics(10);
        Assert.IsEmpty(craft[23].Onboard);
    }

    [Test]
    public void UnlimitedStationKeepingApprovalCannotSpendFiniteFuel()
    {
        SetupCorrections();
        var b = craft[23];
        Assert.True(b.TrySetUnlimitedPropellant(true));
        ctx.GroundControl = true;
        ctx.BodyRuntimeCoordinator.AdvanceSimulation(300);
        AddSite(math.normalize(b.state.position).ToVector3());
        var plan = PreviewCorrections();
        ctx.TimeController.BeginPlanningHold();
        Assert.AreEqual(1, plan.Approve(plan.Recipients()));
        ctx.TimeController.EndPlanningHold();
        var op = ctx.Journal.Records.Single();
        ctx.BodyService.AdvancePhysics(6);
        Assert.True(ctx.Maintenance.Busy(b));
        Assert.True(b.TrySetUnlimitedPropellant(false));
        FinishPlanning(op);
        Assert.AreEqual(FleetState.Blocked, op.results.Single().state);
        Assert.IsEmpty(b.Onboard);
        Assert.AreEqual(100, b.FuelMassKilograms, 1e-6);
    }

    [Test]
    public void SandboxExpiresMissedUploadsAndReleasesSpacingStatus()
    {
        DeploySpacingFleet();
        var b = craft[0];
        ctx.GroundControl = true;
        SubmitBurn(new FleetCommand { Delay = 10, Amount = 1, ByDuration = true, Direction = BurnType.Prograde }, 1);
        ctx.GroundControl = false;
        ctx.BodyService.AdvancePhysics(20);
        Assert.IsEmpty(ctx.Uplinks.Pending);
        Assert.AreEqual(FleetState.Expired, ctx.Journal.Records.Single().results.Single().state);
        var sample = ctx.ConstellationRegistry.Monitor.Read(b, b.GetComponent<ConstellationMember>());
        Assert.False(sample.Busy);
    }

    private ConfirmDialog RemovalDialog()
    {
        var dialog = root.AddComponent<ConfirmDialog>();
        dialog.panel = new GameObject("Remove", typeof(RectTransform));
        dialog.panel.transform.SetParent(root.transform, false);
        dialog.message = new GameObject("Question", typeof(RectTransform)).AddComponent<TextMeshProUGUI>();
        dialog.message.transform.SetParent(dialog.panel.transform, false);
        Button ButtonFor(string label)
        {
            var button = new GameObject(label, typeof(RectTransform), typeof(Image)).AddComponent<Button>();
            button.transform.SetParent(dialog.panel.transform, false);
            button.targetGraphic = button.GetComponent<Image>();
            var text = new GameObject("Caption", typeof(RectTransform)).AddComponent<TextMeshProUGUI>();
            text.transform.SetParent(button.transform, false);
            text.text = label;
            text.raycastTarget = false;
            return button;
        }
        dialog.yesButton = ButtonFor("Remove");
        dialog.noButton = ButtonFor("Cancel");
        typeof(ConfirmDialog).GetMethod("Awake", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(dialog, null);
        return dialog;
    }

    [Test]
    public void TrackingRingCannotCoverTheRemovalPanelOrInterceptPlaneClicks()
    {
        var caster = root.AddComponent<GraphicRaycaster>();
        var pointer = new PointerEventData(root.AddComponent<EventSystem>());
        var hud = new GameObject("HUD", typeof(RectTransform)).transform;
        hud.SetParent(root.transform, false);
        var dialog = RemovalDialog();
        dialog.panel.transform.SetParent(hud, false);
        var background = dialog.panel.AddComponent<Image>();
        var ring = new GameObject("Ring", typeof(RectTransform)).AddComponent<Image>();
        ring.transform.SetParent(root.transform, false);
        var indicator = root.AddComponent<TrackedTargetIndicator>();
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        typeof(TrackedTargetIndicator).GetField("_iconRect", flags).SetValue(indicator, ring.rectTransform);
        typeof(TrackedTargetIndicator).GetMethod("Awake", flags).Invoke(indicator, null);
        ring.gameObject.SetActive(true);
        Assert.False(ring.raycastTarget);

        dialog.ShowRemoval("Test 1", "Test Plane 1", 10, "Test", 50, _ => { });
        var plane = (RectTransform)dialog.panel.transform.Find("Plane");
        Assert.AreSame(root.transform, dialog.panel.transform.parent);
        Assert.Greater(dialog.panel.transform.GetSiblingIndex(), ring.transform.GetSiblingIndex());
        if (SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null) return;

        var camera = new GameObject("Dialog camera").AddComponent<Camera>();
        var target = RenderTexture.GetTemporary(960, 540, 24);
        try
        {
            camera.targetTexture = target;
            var canvas = root.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceCamera;
            canvas.worldCamera = camera;
            Canvas.ForceUpdateCanvases();
            camera.Render();
            Assert.Greater(background.depth, ring.depth);
            var backdrop = root.transform.Find("Removal backdrop").GetComponent<Image>();
            Assert.IsTrue(backdrop.raycastTarget);
            Assert.Greater(backdrop.depth, ring.depth);
            Assert.Greater(background.depth, backdrop.depth);
            var hits = new System.Collections.Generic.List<RaycastResult>();
            foreach (float x in new[] { -.45f, 0f, .45f })
            {
                var point = plane.TransformPoint(plane.rect.center + Vector2.right * (x * plane.rect.width));
                pointer.position = RectTransformUtility.WorldToScreenPoint(camera, point);
                hits.Clear();
                caster.Raycast(pointer, hits);
                Assert.IsNotEmpty(hits, $"No hit at {pointer.position} on {plane.rect} at depth {plane.GetComponent<Image>().depth}");
                Assert.AreSame(plane.gameObject, hits[0].gameObject);
                ExecuteEvents.ExecuteHierarchy(hits[0].gameObject, pointer, ExecuteEvents.pointerClickHandler);
                StringAssert.Contains("10 satellites", dialog.message.text);
            }
        }
        finally
        {
            camera.targetTexture = null;
            RenderTexture.ReleaseTemporary(target);
            Object.DestroyImmediate(camera.gameObject);
        }
    }

    [TestCase("Satellite", 1)]
    [TestCase("Plane", 10)]
    [TestCase("Constellation", 50)]
    public void RemovalScopeControlsCountSelectionAndRegistry(string scope, int count)
    {
        DeploySpacingFleet();
        var dialog = RemovalDialog();
        ctx.CameraController.TrackBody(craft[0]);
        dialog.Show(ctx.CameraController.CurrentBody, ctx.BodyRuntimeCoordinator, ctx.ConstellationRegistry, ctx.TimeController);
        Click(scope);
        StringAssert.Contains($"Remove {count} satellite", dialog.message.text);
        Assert.AreEqual(50, ctx.BodyService.SatelliteCount);
        Click("Remove");
        Assert.AreEqual(50 - count, ctx.BodyService.SatelliteCount);
        Assert.True(craft.Take(count).All(b => !b));
        Assert.True(craft.Skip(count).All(b => b));
        Assert.AreEqual(count < 50, ctx.ConstellationRegistry.TryGetConstellation("fleet", out _));
        Assert.AreEqual(count < 50 ? 1 : 0, ctx.ConstellationRegistry.Constellations.Count);
        Assert.AreSame(craft.Skip(count).FirstOrDefault(), ctx.CameraController.CurrentBody);
    }

    [Test]
    public void RemovingOneConstellationPreservesOtherMembersAndTheirPendingOrders()
    {
        PrepareNetwork(4);
        var registry = ctx.ConstellationRegistry = root.AddComponent<ConstellationRegistry>();
        registry.Initialize(ctx);
        foreach (var id in new[] { "A", "B" })
        {
            var pair = craft.Skip(id == "A" ? 0 : 2).Take(2).ToArray();
            for (int i = 0; i < pair.Length; i++)
                pair[i].GetComponent<ConstellationMember>().Configure(id, id, 0, i, i + 1);
            var layout = new ConstellationDefinition(id, 900, 7000000, 0, 0, 0, 0, 360, 1, 2, 0, 0);
            registry.RegisterConstellation(id, layout, pair);
        }
        SubmitBurn(new FleetCommand { Delay = 30, Amount = 1, ByDuration = true, Direction = BurnType.Prograde }, 4);
        var dialog = RemovalDialog();
        ctx.CameraController.TrackBody(craft[0]);
        dialog.Show(ctx.CameraController.CurrentBody, ctx.BodyRuntimeCoordinator, ctx.ConstellationRegistry, ctx.TimeController);
        Click("Constellation");
        Click("Remove");
        Assert.AreEqual("B", registry.Constellations.Single().Id);
        Assert.AreSame(craft[2], ctx.CameraController.CurrentBody);
        CollectionAssert.AreEqual(craft.Skip(2).Take(2), ctx.Uplinks.Pending.Select(t => t.Body));
    }

    [Test]
    public void StaleRemovalAndCancellationPreserveSurvivorsAndRestoreTheSinglePrompt()
    {
        DeploySpacingFleet();
        var dialog = RemovalDialog();
        var rect = (RectTransform)dialog.panel.transform;
        var size = rect.sizeDelta;
        ctx.CameraController.TrackBody(craft[0]);
        dialog.Show(ctx.CameraController.CurrentBody, ctx.BodyRuntimeCoordinator, ctx.ConstellationRegistry, ctx.TimeController);
        Assert.True(ctx.TimeController.IsPlanningHeld);
        Click("Constellation");
        Click("Cancel");
        Assert.False(ctx.TimeController.IsPlanningHeld);
        Assert.False(root.transform.Find("Removal backdrop").gameObject.activeSelf);
        Assert.AreEqual(50, ctx.BodyService.SatelliteCount);
        dialog.Show(ctx.CameraController.CurrentBody, ctx.BodyRuntimeCoordinator, ctx.ConstellationRegistry, ctx.TimeController);
        StringAssert.Contains("Remove 1 satellite?", dialog.message.text);
        Click("Plane");
        ctx.BodyService.Deregister(craft[1]);
        Click("Remove");
        Assert.False(ctx.TimeController.IsPlanningHeld);
        Assert.AreEqual(49, ctx.BodyService.SatelliteCount);
        ctx.BodyService.Register(craft[1]);
        ctx.CameraController.TrackBody(craft[1]);
        dialog.Show(ctx.CameraController.CurrentBody, ctx.BodyRuntimeCoordinator, ctx.ConstellationRegistry, ctx.TimeController);
        Assert.AreEqual($"Remove {craft[1].name}?", dialog.message.text);
        Assert.AreEqual(size, rect.sizeDelta);
        Assert.AreEqual(2, dialog.panel.GetComponentsInChildren<Button>().Length);
        Click("Remove");
        Assert.AreEqual(49, ctx.BodyService.SatelliteCount);
        Assert.True(craft[0]);
    }
}
