using System;
using System.Linq;
using NUnit.Framework;
using Unity.Mathematics;
using Status = FormationSpacing.Status;

public sealed partial class FleetOperationsTests
{
    private ConstellationDefinition DeploySpacingFleet(int displaced = -1, bool j2 = false, bool drag = false,
        double eccentricity = 0, bool legacy = false)
    {
        ctx.EnableJ2 = j2;
        ctx.DisableDrag = !drag;
        var earth = ctx.BodyService.CentralBody;
        earth.trueMass = 5.972168e24;
        earth.radius = 637.8137f;
        earth.state.velocity = default;
        double mu = PhysicsConstants.GDouble * earth.TotalMassKilograms * 1e12;
        ConstellationDefinition Design(double offset) =>
            new("Test", 900, 6878137 / (1 - eccentricity), eccentricity, 52, 0, 0, 360, 5, 10, 1, offset, 100, legacy);
        var layout = Design(0);
        var initial = ConstellationGenerator.Generate(layout, mu, 10000);
        var shifted = ConstellationGenerator.Generate(Design(1), mu, 10000);
        for (int i = 0; i < craft.Count; i++)
        {
            var body = craft[i];
            var spawn = (i == displaced ? shifted : initial)[i].Spawn;
            body.radius = .0001f;
            body.dragCoefficient = 2.2f;
            Assert.True(body.TrySetMassesKilograms(900, 100));
            Assert.True(body.TrySetDragAreaSquareMeters(4));
            Assert.True(body.TrySetUnlimitedPropellant(false));
            body.state.position = spawn.ExactPosition;
            body.state.velocity = spawn.ExactVelocity;
        }
        ctx.ConstellationRegistry = root.AddComponent<ConstellationRegistry>();
        ctx.ConstellationRegistry.Initialize(ctx);
        ctx.ConstellationRegistry.RegisterConstellation("fleet", layout, craft);
        return layout;
    }

    private static FormationSpacing.Reading Spacing(NBody body) => body.GetComponent<ConstellationMember>().Spacing;

    [TestCase(.2, false)]
    [TestCase(.2, true)]
    [TestCase(.96, false)]
    [TestCase(.96, true)]
    public void EllipticalRestoreSlotsMatchesEveryMemberFromDifferentPlanes(double e, bool legacy)
    {
        var layout = DeploySpacingFleet(eccentricity: e, legacy: legacy);
        var earth = ctx.BodyService.CentralBody;
        Assert.True(craft.All(b => Spacing(b).State == Status.Nominal));
        Assert.IsEmpty(PreviewCorrections().Results);
        foreach (var leader in craft.Take(10).Append(craft[33]))
        foreach (var member in craft)
        {
            var target = new FormationTransfer(leader, member, earth, 0, layout);
            Assert.True(target.Target(0, out var p, out var v));
            Assert.Less(math.distance(p, member.state.position) * SimulationUnits.MetersPerUnit, .1);
            Assert.Less(math.distance(v, member.state.velocity) * SimulationUnits.MetersPerUnit, .001);
        }
    }

    [Test]
    public void SlotDeparturesKeepTheTrackingListUntilMembershipOrLayoutChanges()
    {
        var layout = DeploySpacingFleet();
        var registry = ctx.ConstellationRegistry;
        int changes = 0;
        registry.Changed += () => changes++;
        foreach (var body in craft) registry.MarkDepartedIdeal(body);
        Assert.True(craft.All(registry.HasDepartedIdeal));
        Assert.Zero(changes);
        registry.RegisterConstellation("fleet", layout, craft);
        Assert.AreEqual(1, changes);
        ctx.BodyService.Deregister(craft[0]);
        Assert.AreEqual(2, changes);
    }

    [Test]
    public void SlotChangesKeepThePhysicalFleetAndSurveyIndependent()
    {
        DeploySpacingFleet(23);
        var registry = ctx.ConstellationRegistry;
        var group = registry.Constellations.Single();
        var spare = craft[23];
        var clock = ctx.BodyRuntimeCoordinator;
        var before = spare.state;
        int version = ctx.BodyService.MembershipVersion;
        int layout = registry.LayoutVersion;
        ctx.SetSurvey(new SurfaceSurvey(ctx, new SurveyRegion(0, 180), new[] { spare }));
        var recorder = ctx.Survey.For(spare);
        Assert.IsNotNull(registry.ReleaseSlot(spare, group, 2, 1));
        Assert.IsNull(registry.ReleaseSlot(spare, group, 2, 3));
        Assert.AreEqual(9, group.Planes[2].Spacing.Eligible);
        Assert.IsFalse(registry.IsConstellationMember(spare));
        Assert.IsNull(spare.GetComponent<ConstellationMember>());
        Assert.IsNotNull(registry.AssignSlot(spare, group, 2, 4));
        Assert.IsNotNull(registry.AssignSlot(craft[13], group, 2, 3));
        Assert.IsNotNull(registry.AssignSlot(ctx.BodyService.CentralBody, group, 2, 3));
        Assert.IsNotNull(registry.AssignSlot(spare, group, 2, 10));
        clock.AdvanceSimulation(300);
        Assert.IsNull(registry.AssignSlot(spare, group, 2, 3));
        Assert.AreEqual(10, group.Planes[2].Spacing.Eligible);
        Assert.AreEqual(Status.Observing, Spacing(spare).State);
        Assert.AreEqual(300, Spacing(spare).Since);
        Assert.AreEqual(version, ctx.BodyService.MembershipVersion);
        Assert.AreEqual(layout + 2, registry.LayoutVersion);
        Assert.AreSame(recorder, ctx.Survey.For(spare));
        Assert.AreEqual(before.position, spare.state.position);
        Assert.AreEqual(before.velocity, spare.state.velocity);
        Assert.AreEqual(100, spare.FuelMassKilograms);
        Assert.IsEmpty(ctx.Uplinks.Pending);
        Assert.IsTrue(registry.HasDepartedIdeal(spare));
        clock.AdvanceSimulation(300);
        Assert.AreEqual(Status.Drifting, Spacing(spare).State);
    }

    [Test]
    public void SlotViewSupportsReleaseAndReassignmentWithoutReopeningFleet()
    {
        DeploySpacingFleet();
        TrackFirst();
        map.OpenFleet();
        Click("Slots");
        Click("Slot options");
        Click("Release slot");
        Click("Keep satellite in independent flight");
        Assert.False(ctx.ConstellationRegistry.IsConstellationMember(craft[0]));
        Click("Assign spare");
        var menu = root.GetComponentsInChildren<UnityEngine.UI.Button>().Single(b => b.name == "Fleet menu");
        var option = menu.GetComponentsInChildren<TMPro.TMP_Text>().Single(t => t.text.StartsWith(craft[0].name));
        Click(option.text);
        Click("Assign to slot");
        Assert.True(ctx.ConstellationRegistry.IsConstellationMember(craft[0]));
        Assert.AreEqual(0, craft[0].GetComponent<ConstellationMember>().slotIndex);
        Assert.IsTrue(root.GetComponentsInChildren<TMPro.TMP_Text>().Any(t => t.text == "Spacing nominal"));
        Click("Inspect in fleet");
        Assert.True(map.FleetOpen);
    }

    [TestCase(1)]
    [TestCase(2500)]
    public void SpacingMonitorIsPassiveAtWarp(int warp)
    {
        DeploySpacingFleet(23);
        TrackFirst();
        ctx.ConstellationRegistry.MarkDepartedIdeal(craft[8]);
        Assert.AreEqual(Status.Observing, Spacing(craft[23]).State);
        using var runner = new BodyPhysicsStepper(ctx.BodyService, ctx);
        float step = BodyRuntimeCoordinator.BaseSimulationStep * warp;
        while (ctx.BodyRuntimeCoordinator.SimulationTimeSeconds < 350) runner.Step(step);
        foreach (var body in craft)
        {
            Assert.AreEqual(body == craft[23] ? Status.Drifting : Status.Nominal, Spacing(body).State, body.name);
            Assert.AreEqual(100, body.FuelMassKilograms);
            Assert.AreEqual(0, ctx.ManeuverNodeManager.CountFor(body));
        }
        Assert.AreEqual(1, Spacing(craft[23]).ErrorDegrees, .001);
        Assert.IsEmpty(ctx.Uplinks.Journal.Records);
        Assert.IsEmpty(ctx.Uplinks.Pending);
        Assert.IsFalse(map.FleetOpen);
    }

    [Test]
    public void SpacingMonitorFollowsThePhysicalGapAfterADay([Values] bool j2, [Values] bool drag)
    {
        DeploySpacingFleet(j2: j2, drag: drag);
        TrackFirst();
        using var runner = new BodyPhysicsStepper(ctx.BodyService, ctx);
        for (int i = 0; i < 86400 / 50; i++) runner.Step(50);

        // Measure adjacent radii directly, independently of the monitor's slot
        // offsets. J2 changes the spacing of these osculating circular orbits.
        foreach (var plane in ctx.ConstellationRegistry.Constellations[0].Planes)
        {
            var bodies = plane.Members;
            double largestError = 0;
            for (int i = 0; i < bodies.Count; i++)
            {
                double3 a = math.normalize(bodies[i].state.position);
                double3 b = math.normalize(bodies[(i + 1) % bodies.Count].state.position);
                double gap = math.degrees(Math.Acos(math.dot(a, b)));
                largestError = Math.Max(largestError, Math.Abs(gap - 36));
            }
            Assert.AreEqual(10, plane.Spacing.Eligible);
            Assert.AreEqual(0, plane.Spacing.Drifting);
            Assert.AreEqual(j2, plane.Spacing.NeedsReview);
            if (j2)
            {
                Assert.Greater(largestError, 1);
                Assert.Greater(plane.Spacing.SpreadDegrees, 1);
            }
            else
            {
                Assert.Less(largestError, .001);
                Assert.Less(plane.Spacing.SpreadDegrees, .001);
            }
        }
    }

    [Test]
    public void SpacingMonitorResetsOnReformAndExcludesAnOnboardCoast()
    {
        var layout = DeploySpacingFleet(23);
        var clock = ctx.BodyRuntimeCoordinator;
        var body = craft[23];
        clock.AdvanceSimulation(300);
        Assert.AreEqual(Status.Drifting, Spacing(body).State);
        ctx.BodyService.Deregister(craft[20]);
        clock.AdvanceSimulation(100);
        Assert.AreEqual(Status.Drifting, Spacing(body).State);
        Assert.AreEqual(Status.Unavailable, Spacing(craft[20]).State);
        ctx.ConstellationRegistry.RegisterConstellation("fleet", layout, craft.Where(b => b != craft[20]).ToArray());
        Assert.AreEqual(Status.Observing, Spacing(body).State);
        body.Onboard.Enqueue(new ManeuverNode { targetBody = body, burnTime = 5000, leg = 1, isFinalized = true });
        clock.AdvanceSimulation(400);
        Assert.AreEqual(Status.Busy, Spacing(body).State);
        Assert.AreEqual(Status.Nominal, Spacing(craft[24]).State);
        body.Onboard.Clear();
        clock.AdvanceSimulation(100);
        Assert.AreEqual(Status.Observing, Spacing(body).State);
        clock.AdvanceSimulation(300);
        Assert.AreEqual(Status.Drifting, Spacing(body).State);
    }

    [Test]
    public void SpacingMonitorRestoresElapsedTimeAndRechecksTheLiveError()
    {
        var layout = DeploySpacingFleet(23);
        var clock = ctx.BodyRuntimeCoordinator;
        var member = craft[23].GetComponent<ConstellationMember>();
        clock.AdvanceSimulation(200);
        var saved = ScenarioSnapshot.CaptureSpacing(member.Spacing);
        var data = new ScenarioData { satellites = new[] {
            new ScenarioData.Craft { id = craft[23].ScenarioId, spacing = saved }
        }};
        var bodies = craft.ToDictionary(b => b.ScenarioId);
        ctx.ConstellationRegistry.RegisterConstellation("fleet", layout, craft);
        ScenarioSnapshot.RestoreSpacing(data, ctx, bodies);
        clock.AdvanceSimulation(100);
        Assert.AreEqual(Status.Drifting, member.Spacing.State);
        Assert.AreEqual(1, member.Spacing.ErrorDegrees, .001);
        var corrected = ConstellationGenerator.Generate(layout,
            PhysicsConstants.GDouble * ctx.BodyService.CentralBody.TotalMassKilograms * 1e12, 10000)[23].Spawn;
        craft[23].state.position = corrected.ExactPosition;
        craft[23].state.velocity = corrected.ExactVelocity;
        ScenarioSnapshot.RestoreSpacing(data, ctx, bodies);
        Assert.AreEqual(Status.Nominal, member.Spacing.State);
        Assert.IsNull(ScenarioSnapshot.CaptureSpacing(member.Spacing));
    }
}
