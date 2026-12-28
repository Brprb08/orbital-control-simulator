using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using TMPro;
using Unity.Mathematics;
using UnityEngine;

public sealed partial class FleetOperationsTests
{
    [Test]
    public void InitialClearanceIncludesAllPairsAndIgnoresOnlyReplacedMembers()
    {
        PrepareNetwork(1);
        var body = craft[0];
        var service = ctx.BodyService;
        IReadOnlyList<ConstellationGenerator.MemberSpawn> Layout(int phase) =>
            ConstellationGenerator.Generate(new ConstellationDefinition("Demo", 900, 7000000, 0, 51,
                0, 360, 0, 2, 4, phase, 0), 398600441800000d, 10000);
        var replaced = new List<NBody> { body };
        Assert.False(PlacementSafety.ClearAtEpoch(Layout(0), service, out string error, replaced));
        StringAssert.Contains("4 overlapping", error);
        var safe = Layout(1);
        Assert.True(PlacementSafety.ClearAtEpoch(safe, service, out error, replaced), error);
        body.radius = .01f;
        body.state.position = safe[2].Spawn.ExactPosition + new double3(.009, 0, 0);
        Assert.False(PlacementSafety.ClearAtEpoch(safe, service, out error));
        StringAssert.Contains(body.name, error);
        Assert.AreEqual(1, service.SatelliteCount);
    }

    [TestCase(1)]
    [TestCase(-1)]
    public void OppositeCircularPhasesDifferByHalfATurn(int direction)
    {
        PrepareNetwork(1);
        var earth = ctx.BodyService.CentralBody;
        double speed = math.length(craft[0].state.velocity) * direction;
        OrbitalParameters At(int sign) => OrbitalCalculations.CalculateOrbitalParameters(
            earth.TotalMassKilograms, double3.zero, new double3(0, 0, sign * 700), new double3(-sign * speed, 0, 0));
        var first = At(1);
        var second = At(-1);
        Assert.True(first.isCircular && second.isCircular);
        Assert.AreEqual(math.PI, math.abs(first.trueAnomaly - second.trueAnomaly), 1e-5);
        Assert.AreEqual(math.PI, math.abs(first.meanAnomaly - second.meanAnomaly), 1e-5);
    }

    [Test]
    public void ManualReadoutConvertsApogeeToDegreesAndOnlyWarnsOfFutureIntersections()
    {
        PrepareNetwork(1);
        var earth = ctx.BodyService.CentralBody;
        var body = craft[0];
        var label = new GameObject("Phase", typeof(RectTransform)).AddComponent<TextMeshProUGUI>();
        label.transform.SetParent(root.transform, false);
        var fields = new ManualOrbitReadout.References();
        typeof(ManualOrbitReadout.References).GetField("trueAnomalyText", BindingFlags.Instance | BindingFlags.NonPublic)
            .SetValue(fields, label);
        var readout = new ManualOrbitReadout(fields);
        body.transform.position = new Vector3(700, 0, 0);
        string Preview(float x, float z) => readout.Refresh(body.gameObject, new Vector3(x, 0, z), earth, 10);
        Preview(0, .9f * (float)math.length(body.state.velocity));
        StringAssert.Contains("180", label.text);
        StringAssert.Contains("Outbound", Preview(1, .6f));
        StringAssert.Contains("intersects Earth", Preview(-1, .6f));
        body.transform.position = Vector3.right * (earth.radius + .005f);
        StringAssert.Contains("touches Earth", readout.Refresh(body.gameObject, new Vector3(1, 0, .6f), earth, 10, .01f));
    }

    [TestCase(50f)]
    [TestCase(.125f)]
    public void MissionObserverCountsIgnitionsInsideOneStepAndAcrossSteps(float step)
    {
        PrepareNetwork(1);
        ctx.RequireUplink = false;
        var ship = craft[0];
        Assert.True(ship.TrySetUnlimitedPropellant(true));
        var mission = new MissionDefinition(MissionDefinition.Difficulty.Easy);
        var flight = new MissionFlight(ctx, mission, (ship, null));
        ctx.BodyRuntimeCoordinator.SimulationAdvanced += flight.Sample;
        try
        {
            Schedule(ship, 5, 1, BurnType.Prograde);
            Schedule(ship, 10, 1, BurnType.Prograde);
            using var runner = new BodyPhysicsStepper(ctx.BodyService, ctx);
            for (int i = 0; i < 50 / step; i++) runner.Step(step);
            Assert.AreEqual(2, flight.Burns);
            Assert.Greater(flight.DeltaV, 0);
            Assert.AreEqual(ship.DeliveredDeltaVMetersPerSecond, flight.DeltaV, 1e-6);
        }
        finally
        {
            ctx.BodyRuntimeCoordinator.SimulationAdvanced -= flight.Sample;
            flight.Disconnect();
        }
    }

    [TestCase(false, 7)]
    [TestCase(true, 8)]
    public void ForecastPreservesPartialUploadAcrossChannelContentionAndOutages(bool outage, int eta)
    {
        PrepareNetwork(2);
        AddSite();
        if (outage) EditSite(0, site => { site.offlineFrom = 5; site.offlineUntil = 6; });
        Schedule(craft[0], 60, 1, BurnType.Prograde);
        using var runner = new BodyPhysicsStepper(ctx.BodyService, ctx);
        runner.Step(5);
        var forecast = new GroundUplinks.Coordination(ctx.Uplinks, new[] { craft[1] });
        while (forecast.Step()) { }
        Assert.AreEqual(eta, forecast.Receipts[craft[1]], 1e-6);
        Assert.AreEqual(5, ctx.Uplinks.First(craft[0]).Data.progress);
        var cmd = new FleetCommand { Epoch = 5, Delay = 90, Amount = 1, ByDuration = true, Direction = BurnType.Prograde };
        Assert.True(cmd.Apply(ctx, cmd.Preview(ctx, craft[1])));
        runner.Step(eta - 1);
        Assert.AreEqual(0, craft[1].Onboard.Count);
        runner.Step(1);
        Assert.AreEqual(1, craft[1].Onboard.Count);
    }

    [Test]
    public void TrackingAndRestoringCannotBypassSlewLimits()
    {
        PrepareNetwork(2);
        var body = craft[0];
        var attitude = body.GetComponent<AttitudeController>();
        var start = body.transform.rotation = Quaternion.identity;
        attitude.snapAttitude = false;
        attitude.maxSlewRateDegPerSec = 2;
        attitude.SetInertialDirection(Vector3.right);
        attitude.SetMode(AttitudeController.PointingMode.Inertial);
        using var runner = new BodyPhysicsStepper(ctx.BodyService, ctx);
        ctx.CameraController.TrackBody(craft[1]);
        runner.Step(3);
        Assert.AreEqual(6, Quaternion.Angle(start, body.transform.rotation), .01);
        ctx.CameraController.TrackBody(body);
        runner.Step(1);
        Assert.AreEqual(8, Quaternion.Angle(start, body.transform.rotation), .01);
        attitude.FreezeCurrentAttitude();
        ctx.CameraController.TrackBody(craft[1]);
        runner.Step(10);
        Assert.AreEqual(8, Quaternion.Angle(start, body.transform.rotation), .01);
    }

    [Test]
    public void PendingRendezvousPreservesSelectionUntilWithdrawn()
    {
        PrepareNetwork(2);
        var body = craft[0];
        ctx.CameraMovement = root.AddComponent<CameraMovement>();
        ctx.CameraMovement.cameraPivotTransform = root.transform;
        ctx.CameraMovement.cameraTransform = root.transform;
        ctx.CameraController.Initialize(ctx);
        ctx.CameraController.TrackBody(body);
        var packet = new ScenarioData.Upload { body = body.ScenarioId, kind = (int)FleetCommand.Kind.Guidance };
        ctx.Uplinks.Restore(new[] { packet }, new Dictionary<string, NBody> { [body.ScenarioId] = body });
        ctx.CameraController.TrackBody(craft[1]);
        ctx.CameraController.BreakToFreeCam();
        Assert.AreSame(body, ctx.CameraTracker.CurrentBody);
        ctx.Uplinks.Restore(null, null);
        ctx.CameraController.TrackBody(craft[1]);
        Assert.AreSame(craft[1], ctx.CameraTracker.CurrentBody);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void ApprovalRejectsChangedBystanderAreaAndLaterPacket(bool changePacket)
    {
        SetupCorrections();
        ctx.RequireUplink = true;
        ctx.BodyRuntimeCoordinator.AdvanceSimulation(300);
        AddSite(math.normalize(craft[23].state.position).ToVector3());
        var other = craft[0];
        var packets = Enumerable.Range(0, 2).Select(i => new ScenarioData.Upload {
            body = other.ScenarioId, kind = (int)FleetCommand.Kind.Point, deadline = 900 + i
        }).ToArray();
        ctx.Uplinks.Restore(packets, new Dictionary<string, NBody> { [other.ScenarioId] = other });
        var plan = PreviewCorrections();
        var rows = plan.Recipients();
        Assert.AreEqual(1, rows.Length);
        ctx.TimeController.BeginPlanningHold();
        try
        {
            if (changePacket) ctx.Uplinks.Pending[1].Data.progress = 2;
            else Assert.True(other.TrySetDragAreaSquareMeters(123));
            Assert.AreEqual(0, plan.Approve(rows));
            Assert.AreEqual(2, ctx.Uplinks.Pending.Count);
        }
        finally { ctx.TimeController.EndPlanningHold(); }
    }
}
