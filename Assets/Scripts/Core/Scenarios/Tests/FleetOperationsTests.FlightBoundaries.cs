using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

public sealed partial class FleetOperationsTests
{
    [TestCase(.02f)]
    [TestCase(.25f)]
    [TestCase(1f)]
    [TestCase(10f)]
    public void FixedBurnSurvivesOneSecondOutageAtEveryWarp(float step)
    {
        PrepareNetwork(1);
        AddSite();
        EditSite(0, s => { s.offlineFrom = 5; s.offlineUntil = 6; });
        var body = craft[0];
        Schedule(body, 7.5, 1, BurnType.Prograde);
        using var runner = new BodyPhysicsStepper(ctx.BodyService, ctx);
        for (int i = 0; i < Mathf.RoundToInt(10 / step); i++) runner.Step(step);
        Assert.AreEqual(1, body.DeliveredDeltaVMetersPerSecond, 1e-5);
        Assert.IsEmpty(ctx.Uplinks.Pending);
        Assert.IsEmpty(body.Onboard);
    }

    [TestCase(5, false)]
    [TestCase(6, true)]
    public void OutageCreditsTheLastOnlineIntervalAndReleasesTheChannel(int start, bool completed)
    {
        PrepareNetwork(1);
        AddSite();
        EditSite(0, s => { s.offlineFrom = start; s.offlineUntil = 30; });
        var body = craft[0];
        Schedule(body, 40, 1, BurnType.Prograde);
        using var runner = new BodyPhysicsStepper(ctx.BodyService, ctx);
        runner.Step(start);
        Assert.Zero(ctx.Uplinks.Contact(body).Site);
        if (completed)
        {
            Assert.IsEmpty(ctx.Uplinks.Pending);
            Assert.AreEqual(1, body.Onboard.Count);
        }
        else
        {
            var packet = ctx.Uplinks.First(body).Data;
            Assert.AreEqual(5, packet.progress);
            Assert.Zero(packet.station);
        }
    }

    [Test]
    public void FragmentedContactResumesAcrossRestoreWithoutCreditingLostGeometry()
    {
        PrepareNetwork(1);
        AddSite();
        var body = craft[0];
        Schedule(body, 20, 1, BurnType.Prograde);
        var network = ctx.Uplinks;
        float slice = network.Begin(1);
        body.state.position = -body.state.position;
        network.Finish(slice, false);
        Assert.Zero(network.First(body).Data.progress);
        Assert.Zero(network.First(body).Data.station);
        body.state.position = -body.state.position;

        using var runner = new BodyPhysicsStepper(ctx.BodyService, ctx);
        for (int i = 0; i < 6; i++)
        {
            EditSite(0, s => { s.offlineFrom = 2 * i + 1; s.offlineUntil = 2 * i + 2; });
            runner.Step(2);
            if (i == 2)
            {
                var packets = network.Capture();
                network.Restore(packets, new Dictionary<string, NBody> { [body.ScenarioId] = body });
                Assert.AreEqual(3, network.First(body).Data.progress);
            }
        }
        Assert.IsEmpty(network.Pending);
        Assert.AreEqual(1, body.Onboard.Count);
    }

    [Test]
    public void OutageEndingOneSecondBeforeDeadlineStillExpiresOnAnExactTie()
    {
        PrepareNetwork(1);
        AddSite();
        EditSite(0, s => { s.offlineFrom = 5; s.offlineUntil = 6; });
        Schedule(craft[0], 7, 1, BurnType.Prograde);
        using var runner = new BodyPhysicsStepper(ctx.BodyService, ctx);
        runner.Step(10);
        Assert.Zero(craft[0].DeliveredDeltaVMetersPerSecond);
        Assert.IsTrue(craft[0].CommandHistory.Any(s => s.Contains("deadline missed")));
    }

    [TestCase(AttitudeController.PointingMode.Normal, .6f)]
    [TestCase(AttitudeController.PointingMode.AntiNormal, -.6f)]
    [TestCase(AttitudeController.PointingMode.Normal, 0f)]
    [TestCase(AttitudeController.PointingMode.Inertial, .6f)]
    public void ManualThrustFollowsTheNozzleDuringSlew(AttitudeController.PointingMode mode, float y)
    {
        PrepareNetwork(1);
        ctx.RequireUplink = false;
        var body = craft[0];
        Assert.True(body.TrySetUnlimitedPropellant(false));
        body.GetComponent<AttitudeController>().SetMode(mode);
        var forward = new Vector3(0, y, Mathf.Sqrt(1 - y * y));
        body.transform.forward = forward;
        body.isThrusting = true;
        body.AddForce(body.transform.forward * SimulationUnits.ForceNewtonsToWorld(body.EffectiveThrustNewtons));
        var before = body.state.velocity;
        using var runner = new BodyPhysicsStepper(ctx.BodyService, ctx);
        runner.Step(.02f);
        var dv = (body.state.velocity - before) * SimulationUnits.MetersPerUnit;
        // Gravity acts along -X here. Its Z component over 20 ms is below 2 µm/s.
        Assert.AreEqual(.02 * forward.y, dv.y, 3e-6);
        Assert.AreEqual(.02 * forward.z, dv.z, 3e-6);
        Assert.AreEqual(100 - .02 * body.FuelFlowKilogramsPerSecond, body.FuelMassKilograms, 1e-7);
    }

    [TestCase(1, .05)]
    [TestCase(2, .05)]
    [TestCase(1, 0)]
    public void DryBurnRetiresOnceAndRemainingOrdersCanBeSaved(int count, double fuel)
    {
        PrepareNetwork(count);
        ctx.RequireUplink = false;
        var body = craft[0];
        Assert.True(body.TrySetMassesKilograms(900, fuel));
        Assert.True(body.TrySetUnlimitedPropellant(false));
        var first = new ManeuverNode { targetBody = body, isFinalized = true, burnTime = 1,
            duration = 20, burnType = BurnType.Prograde };
        var next = new ManeuverNode { targetBody = body, isFinalized = true, burnTime = 30,
            duration = 1, burnType = BurnType.Retrograde };
        body.ScheduleCommand(first);
        body.ScheduleCommand(next);
        var completed = new List<ManeuverNode>();
        body.CommandCompleted += completed.Add;
        using var runner = new BodyPhysicsStepper(ctx.BodyService, ctx);
        runner.Step(5);
        Assert.Zero(body.FuelMassKilograms);
        Assert.False(body.isThrusting);
        CollectionAssert.AreEqual(new[] { first }, completed);
        Assert.AreSame(next, body.NextCommand);
        Assert.AreEqual(1 + fuel / body.FuelFlowKilogramsPerSecond, first.CompletionTime, 1e-6);
        Assert.AreEqual(20, first.duration);
        Assert.AreEqual(body.DeliveredDeltaVMetersPerSecond, first.deliveredMps, 1e-8);
        var saved = new ScenarioPlan { body = body.ScenarioId, burns = body.CaptureOnboard() };
        Assert.True(saved.Valid(new HashSet<string> { body.ScenarioId }, 5));
        StringAssert.Contains("tank empty", body.CommandHistory.Last());
        runner.Step(27);
        CollectionAssert.AreEqual(new[] { first, next }, completed);
        Assert.AreEqual(first.deliveredMps, body.DeliveredDeltaVMetersPerSecond, 1e-8);
    }
}
