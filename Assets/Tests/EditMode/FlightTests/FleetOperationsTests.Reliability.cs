using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.UI;

public sealed partial class FleetOperationsTests
{
    [Test]
    public void AutomaticRemovalsNotifyInOrderAndRebuildTheFleetOnce()
    {
        var runtime = ctx.BodyRuntimeCoordinator;
        var bodies = ctx.BodyService;
        int initial = bodies.SatelliteCount;
        int rebuilds = 0;
        var removed = new System.Collections.Generic.List<string>();
        var expected = new[] { craft[2].name, craft[0].name, craft[1].name };
        bodies.MembershipChanged += () => rebuilds++;
        bodies.BodyRemoved += body =>
        {
            removed.Add(body.name);
            if (body == craft[2]) runtime.QueueRemoval(craft[1]);
        };

        runtime.QueueRemoval(craft[2]);
        runtime.QueueRemoval(craft[0]);
        runtime.QueueRemoval(craft[2]);
        runtime.FlushPendingRemovals();
        runtime.FlushPendingRemovals();

        CollectionAssert.AreEqual(expected, removed);
        Assert.AreEqual(1, rebuilds);
        Assert.AreEqual(initial - 3, bodies.SatelliteCount);
    }

    [Test]
    public void ConstellationLinesSurviveCameraChangesAndShrinkWithTheFleet()
    {
        DeploySpacingFleet();
        var overlay = root.AddComponent<ConstellationTrajectoryOverlay>();
        overlay.Initialize(ctx);
        for (int i = 1; i < craft.Count; i++)
            overlay.Refresh(i - 1, craft[i], ctx.BodyService.CentralBody);

        var lines = root.GetComponentsInChildren<ProceduralLineRenderer>()
            .Where(line => line.name.StartsWith("Constellation orbit")).ToArray();
        Assert.AreEqual(49, lines.Length);
        overlay.LateUpdate();
        Assert.True(lines.All(line => line));

        foreach (var body in craft.Skip(3)) ctx.BodyService.Deregister(body);
        overlay.LateUpdate();
        Assert.AreEqual(2, lines.Count(line => line));
        overlay.Refresh(0, craft[1], ctx.BodyService.CentralBody);
        Assert.True(lines[0].HasPoints);

        foreach (var body in craft.Take(3)) ctx.BodyService.Deregister(body);
        overlay.LateUpdate();
        Assert.True(lines.All(line => !line));
    }

    [Test]
    public void RebindingTimeControlsLeavesOneListenerAndDisposalRemovesIt()
    {
        var button = new GameObject("Pause", typeof(RectTransform)).AddComponent<Button>();
        var slider = new GameObject("Warp", typeof(RectTransform)).AddComponent<Slider>();
        button.transform.SetParent(root.transform, false);
        slider.transform.SetParent(root.transform, false);
        var ui = new TimeUI(new UIReferences.TimeControls { pauseButton = button, timeSlider = slider });
        int clicks = 0, changes = 0;
        for (int i = 0; i < 50; i++) ui.Initialize(_ => changes++, () => clicks++);
        button.onClick.Invoke();
        slider.value = 4;
        Assert.AreEqual(1, clicks);
        Assert.AreEqual(1, changes);
        ui.Dispose();
        button.onClick.Invoke();
        slider.value = 5;
        Assert.AreEqual(1, clicks);
        Assert.AreEqual(1, changes);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void ThrustLimitAndPlanningHoldRespectPauseAndLatestWarpChoice(bool changeWarp)
    {
        float scale = Time.timeScale, fixedStep = Time.fixedDeltaTime;
        int frameRate = Application.targetFrameRate;
        try
        {
            var time = ctx.TimeController;
            time.Initialize(ctx);
            time.SetTimeScale(500);
            Assert.True(time.BeginTemporaryMaxTimeScale(30));
            if (changeWarp) time.OnTimeScaleChanged(2);
            time.TogglePause();
            time.BeginPlanningHold();
            time.Initialize(ctx);
            Assert.Zero(Time.timeScale);
            time.EndTemporaryMaxTimeScale();
            time.EndPlanningHold();
            Assert.True(time.Paused);
            Assert.Zero(Time.timeScale);
            time.TogglePause();
            Assert.AreEqual(changeWarp ? 2 : 500, time.ActiveTimeScale);
            Assert.AreEqual(changeWarp ? 2 : 100, Time.timeScale);
        }
        finally
        {
            Time.timeScale = scale;
            Time.fixedDeltaTime = fixedStep;
            Application.targetFrameRate = frameRate;
        }
    }

    [Test]
    public void InvalidWarpCannotPoisonTheNextTickOrTheSavedClock()
    {
        float scale = Time.timeScale, fixedStep = Time.fixedDeltaTime;
        try
        {
            var time = ctx.TimeController;
            var clock = ctx.BodyRuntimeCoordinator;
            time.BeginPlanningHold();
            time.SetTimeScale(12);
            clock.RestoreClock(int.MaxValue, 1000);
            foreach (float invalid in new[] { float.NaN, float.PositiveInfinity, float.NegativeInfinity, -1, 0, 1e-20f })
            {
                time.SetTimeScale(invalid);
                Assert.False(time.BeginTemporaryMaxTimeScale(invalid));
                Assert.AreEqual(12, time.RequestedScale);
                if (invalid < 0 || !float.IsFinite(invalid)) clock.AdvanceSimulation(invalid);
            }
            time.EndPlanningHold();
            Assert.AreEqual(1000, clock.SimulationTimeSeconds);
            clock.AdvanceSimulation(time.SimulationStepSeconds);
            Assert.AreEqual(1000.24, clock.SimulationTimeSeconds, 1e-6);
            Assert.AreEqual(int.MaxValue, clock.simulationStep);
        }
        finally
        {
            Time.timeScale = scale;
            Time.fixedDeltaTime = fixedStep;
        }
    }

    [Test]
    public void DeregisteredAttitudeStopsFollowingSelectionAndCanBeReused()
    {
        var body = craft[0];
        var attitude = body.GetComponent<AttitudeController>();
        ctx.CameraController.TrackBody(body);
        Assert.True(attitude.enabled);
        ctx.BodyService.Deregister(body);
        Assert.False(attitude.enabled);
        ctx.CameraController.TrackBody(craft[1]);
        ctx.BodyService.Register(body);
        Assert.False(attitude.enabled);
        ctx.CameraController.TrackBody(body);
        Assert.True(attitude.enabled);
    }

    [Test]
    public void DuplicateRemovalDuringSimultaneousBurnsLeavesOtherSpacecraftFlying()
    {
        float scale = Time.timeScale, fixedStep = Time.fixedDeltaTime;
        int frameRate = Application.targetFrameRate;
        try
        {
            PrepareNetwork(3);
            AddSite();
            TrackFirst();
            ctx.CameraController.TrackBody(craft[0]);
            ctx.TimeController.Initialize(ctx);
            SubmitBurn(new FleetCommand { Amount = 40, ByDuration = true, Delay = 30, Direction = BurnType.Prograde }, 3);
            ctx.BodyService.AdvancePhysics(32);
            Assert.True(craft.Take(3).All(b => b.isThrusting));
            var runtime = ctx.BodyRuntimeCoordinator;
            Assert.True(runtime.IsTrackedBurnInProgress);
            ctx.TimeController.TogglePause();
            Assert.False(ctx.TimeController.Paused);
            runtime.QueueRemoval(ctx.BodyService.CentralBody);
            runtime.QueueRemoval(craft[0]);
            runtime.QueueRemoval(craft[0]);
            runtime.FlushPendingRemovals();
            Assert.True(ctx.BodyService.CentralBody);
            Assert.AreSame(craft[1], ctx.CameraController.CurrentBody);
            ctx.BodyService.AdvancePhysics(50);
            var outcomes = ctx.Journal.Records.Single().results;
            Assert.AreEqual(2, outcomes.Count(x => x.state == FleetState.Verified));
            Assert.AreEqual(1, outcomes.Count(x => x.state == FleetState.Canceled));
            Assert.AreEqual(2, ctx.BodyService.SatelliteCount);
        }
        finally
        {
            Time.timeScale = scale;
            Time.fixedDeltaTime = fixedStep;
            Application.targetFrameRate = frameRate;
        }
    }

    [Test]
    public void RemovedFleetRowCannotRetargetCameraBeforeNextRefresh()
    {
        PrepareNetwork(3);
        ctx.CameraController.TrackBody(craft[0]);
        map.OpenFleet();
        ctx.BodyService.Deregister(craft[0]);
        ctx.CameraController.TrackBody(craft[2]);
        Click("Track satellite");
        Assert.AreSame(craft[2], ctx.CameraController.CurrentBody);
        Assert.True(map.FleetOpen);
        Click("Track satellite");
        Assert.AreSame(craft[1], ctx.CameraController.CurrentBody);
        Assert.False(map.FleetOpen);
        map.OpenFleet();
        Assert.True(map.FleetOpen);
        Click("Ground Track");
        Assert.False(map.FleetOpen);
    }

    [Test]
    public void SortingRadioDeadlinesKeepsEqualPriorityOrdersInSubmissionOrder()
    {
        PrepareNetwork(3);
        AddSite();
        Schedule(craft[0], 40, 1, BurnType.Prograde);
        Schedule(craft[1], 30, 1, BurnType.Prograde);
        Schedule(craft[2], 30, 1, BurnType.Prograde);
        ctx.BodyService.AdvancePhysics(6);
        Assert.IsNull(craft[0].NextCommand);
        Assert.NotNull(craft[1].NextCommand);
        Assert.IsNull(craft[2].NextCommand);
        ctx.BodyService.AdvancePhysics(6);
        Assert.NotNull(craft[2].NextCommand);
        Assert.IsNull(craft[0].NextCommand);
    }
}
