using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using TMPro;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.EventSystems;

public sealed partial class FleetOperationsTests
{
    private GameObject root;
    private Transform timePanel;
    private GroundTrackMap map;
    private SimContext ctx;
    private readonly List<NBody> craft = new();

    [SetUp]
    public void Build()
    {
        root=new GameObject("Fleet test",typeof(RectTransform),typeof(Canvas));
        ctx=new SimContext
        {
            BodyService=root.AddComponent<BodyService>(),
            CameraController=root.AddComponent<CameraController>(),
            BodyRuntimeCoordinator=root.AddComponent<BodyRuntimeCoordinator>(),
            ThrustController=root.AddComponent<ThrustController>(),
            TimeController=root.AddComponent<TimeController>()
        };
        ctx.BodyService.Initialize(ctx);
        ctx.BodyRuntimeCoordinator.Initialize(ctx);
        ctx.ManeuverNodeManager=root.AddComponent<ManeuverNodeManager>();
        ctx.ManeuverNodeManager.Initialize(ctx);
        NBody Add(string name,bool central)
        {
            var go=new GameObject(name);
            go.transform.SetParent(root.transform,false);
            if (!central) go.tag="Satellite";
            var body=go.AddComponent<NBody>();
            body.isCentralBody=central;
            body.radius=central ? 637 : 1;
            body.state.position=central ? double3.zero : new double3(700,0,0);
            body.state.velocity=new double3(0,0,0.76);
            ctx.BodyService.Register(body);
            return body;
        }
        Add("Earth",true).trueMass=5.972e24;
        for (int i=0;i<50;i++)
        {
            var body=Add($"Test P{i/10+1:00}-{i%10+1:00}",false);
            body.gameObject.AddComponent<ConstellationMember>().Configure("fleet","Test",i/10,i%10,i);
            craft.Add(body);
        }
        timePanel=new GameObject("Time controls",typeof(RectTransform)).transform;
        timePanel.SetParent(root.transform,false);
        map=new GroundTrackMap(ctx,root.GetComponent<Canvas>(),timePanel);
    }

    [TearDown]
    public void Cleanup()
    {
        Object.DestroyImmediate(root);
        craft.Clear();
    }

    private void Click(string caption)
    {
        var buttons=root.GetComponentsInChildren<Button>();
        var modal=buttons.SingleOrDefault(b=>b.name=="Fleet menu");
        if (modal) buttons=modal.GetComponentsInChildren<Button>();
        var button=buttons.Single(b=>
            b.GetComponentsInChildren<TMP_Text>().Any(t=>t.text==caption && t.GetComponentInParent<Button>()==b) ||
            b.name==caption && b.GetComponentInChildren<TMP_Text>()==null);
        Assert.IsTrue(button.interactable);
        button.onClick.Invoke();
    }

    [Test]
    public void ActivityKeepsHistoricalSlotsAndSkipsDimmedRecipientsWhenPaging()
    {
        var roster = new FleetRoster(ctx.BodyService, ctx.ConstellationRegistry, ctx.Uplinks);
        roster.Refresh("", overview: true);
        var results = craft.Select((body, i) => new FleetOperation.Result
        {
            body = body.ScenarioId, group = "Test", plane = i / 10, slot = i % 10, state = FleetState.Verified
        }).ToList();
        results[0].state = FleetState.Failed;
        results[0].acknowledged = 12;
        results[1].state = FleetState.Expired;
        results[2].state = FleetState.Failed;
        results[2].actual = 1;
        results.Add(new FleetOperation.Result
        {
            body = "lost", group = "Test", plane = 5, slot = 3, state = FleetState.Failed
        });
        var operation = new FleetOperation { ground = true, results = results.ToArray() };
        var grid = new FleetActivityGrid();
        grid.SetFilter(FleetActivityGrid.Status.Missed);
        grid.Rebuild(roster, operation, null);
        Assert.AreEqual(2, grid.Matches.Count);
        Assert.AreEqual(2, grid.PageCount);
        Assert.IsFalse(grid.Rows[0].Slots[0].Highlighted);
        Assert.AreSame(craft[1], grid.Focus.Live.Body);
        grid.Select(0);
        Assert.AreEqual(craft[1].ScenarioId, grid.FocusId);
        grid.FocusId = grid.NextPage.Id;
        grid.Rebuild(roster, operation, null);
        Assert.AreEqual(1, grid.Page);
        Assert.AreSame(grid.Rows[5].Slots[3], grid.Focus);
        Assert.IsNull(grid.Focus.Live);
        Assert.AreEqual("lost", grid.Focus.Order.body);
        grid.Step(1);
        grid.Rebuild(roster, operation, null);
        Assert.AreSame(craft[1], grid.Focus.Live.Body);
    }

    [Test]
    public void ActivityShowsReleasedSlotsEvenWhenTheRosterIsFiltered()
    {
        DeploySpacingFleet();
        var registry = ctx.ConstellationRegistry;
        var group = registry.Constellations.Single();
        var roster = new FleetRoster(ctx.BodyService, registry, ctx.Uplinks);
        roster.Refresh("", overview: true);
        Assert.IsNull(registry.ReleaseSlot(craft[23], group, 2, 3));
        roster.Refresh("no matches", overview: true);
        Assert.IsEmpty(roster.Matches);
        var grid = new FleetActivityGrid { FocusId = FleetActivityGrid.VacancyId(2, 3) };
        grid.Rebuild(roster, null, group);
        Assert.AreEqual(50, grid.Matches.Count);
        Assert.AreSame(grid.Rows[2].Slots[3], grid.Focus);
        Assert.IsTrue(grid.Focus.Vacancy.HasValue);
        Assert.IsNull(grid.Focus.Live);
        Assert.AreSame(craft[24], grid.Rows[2].Slots[4].Live.Body);
    }

    [Test]
    public void RosterKeepsCommandOrderAndHiddenRecipientsAcrossFilters()
    {
        var roster = new FleetRoster(ctx.BodyService, ctx.ConstellationRegistry, ctx.Uplinks);
        roster.SortBy(0);
        roster.Refresh("", overview: true);
        Assert.That(roster.Matches[0].Body, Is.SameAs(craft[49]));

        roster.ToggleRow(0);
        roster.TurnPage(4);
        roster.ToggleRow(9);
        roster.Refresh("P01", overview: true);
        Assert.That(roster.HiddenCount, Is.EqualTo(1));
        CollectionAssert.AreEqual(new[] { craft[0], craft[49] }, roster.Selected());
        CollectionAssert.AreEqual(new[] { craft[0] }, roster.Selected(matchesOnly: true));

        ctx.BodyService.Deregister(craft[49]);
        roster.Refresh("", overview: true);
        CollectionAssert.AreEqual(new[] { craft[0] }, roster.Selected());
    }

    [Test]
    public void CollapsedGroupsSelectOnlyMatchesAndRevealRestoresTheRightPage()
    {
        var roster = new FleetRoster(ctx.BodyService, ctx.ConstellationRegistry, ctx.Uplinks);
        roster.ToggleGrouping();
        roster.Refresh("", overview: true);
        Assert.That(roster.Items.Count, Is.EqualTo(1));
        roster.ToggleRow(0);
        roster.Refresh("P02", overview: true);
        Assert.That(roster.Items[0].Checked, Is.EqualTo(10));
        roster.ToggleRow(0);
        roster.Refresh("", overview: true);
        Assert.That(roster.SelectedCount, Is.EqualTo(40));
        Assert.That(roster.Items[0].Checked, Is.EqualTo(40));
        roster.Reveal(roster.All[49]);
        roster.Refresh("", overview: true);
        var saved = roster.Capture(0, "");
        roster.ReleaseRows();
        roster.Restore(saved);
        roster.Refresh("", overview: true);
        Assert.That(roster.Current.Body, Is.SameAs(craft[49]));
        Assert.That(roster.VisibleBodies().Count(b => b == craft[49]), Is.EqualTo(1));
        Assert.That(roster.Items.Skip(roster.Page * FleetRoster.PageSize).Take(FleetRoster.PageSize)
            .Any(i => i.Craft?.Body == craft[49]), Is.True);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void DisposeAfterCanvasChildrenAreDestroyedReleasesTheDraft(bool fleetBurn)
    {
        Circular(craft[0],700);
        if (fleetBurn)
        {
            PreviewCamera();
            map.OpenFleet();
            Click("Choose command");
            Click("Schedule maneuver");
            Click("Prograde");
            Click("Edit burn in 3D");
            Assert.True(map.ViewingFleetNodes);
        }
        else
        {
            map.OpenEditor(craft[0]);
            Assert.True(map.Editing);
        }
        Assert.True(ctx.TimeController.IsPlanningHeld);

        // Unity can destroy the canvas children before UIRoot.OnDestroy runs.
        foreach (var child in root.transform.OfType<RectTransform>().ToArray())
            Object.DestroyImmediate(child.gameObject);
        map.Dispose();
        Assert.False(ctx.TimeController.IsPlanningHeld);
        Assert.False(map.Editing);
        Assert.AreEqual(0,craft[0].Onboard.Count);
    }

    [Test]
    public void NavigateAcrossPlanesWithoutRetargetingAndRestoreSelection()
    {
        map.OpenFleet();
        Assert.IsTrue(map.FleetOpen);
        var before=ctx.CameraController.CurrentBody;
        for (int i=0;i<10;i++) Click("Next");
        Assert.AreEqual(craft[10].ScenarioId,CaptureSettings().fleet.body);
        Click("Previous");
        Assert.AreSame(before,ctx.CameraController.CurrentBody);
        string previous="Overview";
        foreach (var view in new[]{"Propulsion","Communications","Orbit","Attitude","Maneuvers","Timeline"})
        {
            Click("View   /   "+previous);
            Click(view);
            previous=view;
        }
        var saved=CaptureSettings();
        Assert.AreEqual(6,saved.fleet.tab);
        Assert.AreEqual(craft[9].ScenarioId,saved.fleet.body);
        CollectionAssert.Contains(saved.fleet.expanded,"g:fleet:0");
        Click("Close   [F]");
        Assert.IsFalse(map.FleetOpen);
        LoadSettings(saved,craft.ToDictionary(c=>c.ScenarioId));
        map.OpenFleet();
        Click("Next");
        Assert.AreEqual(craft[10].ScenarioId,CaptureSettings().fleet.body);
    }

    [Test]
    public void OverviewKeepsToolsCollapsedAndFollowsTheVisiblePage()
    {
        map.OpenFleet();
        bool Shown(string text)=>root.GetComponentsInChildren<TMP_Text>().Any(t=>t.text==text);
        Assert.IsFalse(Shown("Maneuvers") || Shown("Quick find") || Shown("Flight plan") || Shown("History"));
        Assert.IsTrue(Shown("View   /   Overview"));
        Assert.IsTrue(Shown("Altitude"));
        Assert.IsTrue(Shown("1-10 of 50"));
        Click("Select matches");
        Click("Next page");
        Assert.AreEqual(craft[10].ScenarioId,CaptureSettings().fleet.body);
        Assert.IsTrue(Shown("11-20 of 50"));
        Assert.IsTrue(Shown("Choose command (50)"));
        Click("Previous page");
        Assert.AreEqual(craft[0].ScenarioId,CaptureSettings().fleet.body);
        Circular(craft[0],700);
        Schedule(craft[0],90,1,BurnType.Prograde);
        Click("Clear");
        Assert.IsTrue(Shown("Flight plan") && Shown("History"));
        Click("All statuses");
        Click("Scheduled");
        Assert.IsTrue(Shown("Test P01-01"));
        Assert.IsFalse(Shown("Test P01-02"));
        Click("More tools");
        Click("Reset view");
        Assert.IsTrue(Shown("1-10 of 50"));
    }

    [Test]
    public void OverviewSurfacesPendingOrdersAndSwitchesToContactWithAStation()
    {
        PrepareNetwork(1);
        AddSite();
        Schedule(craft[0],90,1,BurnType.Prograde);
        map.OpenFleet();
        var labels=root.GetComponentsInChildren<TMP_Text>();
        Assert.IsTrue(labels.Any(t=>t.text=="Contact"));
        Assert.IsTrue(labels.Any(t=>t.text=="In outbox"));
        Click("Outbox");
        Assert.IsTrue(root.GetComponentsInChildren<TMP_Text>().Any(t=>t.text.Contains("due T+90")));
        Click("Close");
        Assert.AreEqual(1,ctx.Uplinks.Pending.Count);
    }

    [Test]
    public void SearchAndCommandPresetAreIndependentOfCameraSelection()
    {
        map.OpenFleet();
        var query=root.GetComponentInChildren<TMP_InputField>();
        query.text="P04-02";
        var state=CaptureSettings();
        Assert.AreEqual(craft[31].ScenarioId,state.fleet.body);
        Assert.AreEqual("P04-02",state.fleet.search);
        Click("More tools");
        Click("Mode   /   Sandbox");
        Click("Apply preset");
        Assert.IsTrue(CaptureSettings().requireUplink);
        Assert.IsFalse(ctx.Uplinks.AllowsManualControl(craft[31]));
        Click("More tools");
        Click("Mode   /   Ground control");
        Click("Apply preset");
        Assert.IsTrue(ctx.Uplinks.AllowsManualControl(craft[31]));
        Click("More tools");
        Click("Reset view");
        Assert.AreEqual("",query.text);
    }

    [Test]
    public void BatchFuelUsesAllMatchingPagesAndPreservesLockedBodiesAndFuel()
    {
        foreach (var b in craft) b.TrySetFuelMassKilograms(100);
        craft[17].isThrusting=true;
        map.OpenFleet();
        Click("All spacecraft");
        Click("Test");
        Click("More tools");
        Click("Batch fuel");
        Click("Use finite fuel     /     49 changes");
        Assert.AreEqual(49,craft.Count(b=>!b.UnlimitedPropellant));
        Assert.IsTrue(craft[17].UnlimitedPropellant);
        craft[31].CommitFuelFromPhysics(35);
        Click("Test");
        Click("Test   /   Plane 04");
        Click("More tools");
        Click("Batch fuel");
        Click("Use unlimited fuel     /     10 changes");
        Assert.AreEqual(11,craft.Count(b=>b.UnlimitedPropellant));
        Assert.AreEqual(35,craft[31].FuelMassKilograms);
        Assert.AreEqual(100,craft[31].FuelReferenceKg);
        Assert.IsFalse(ctx.GroundControl);
        Assert.AreEqual("g:fleet:3",CaptureSettings().fleet.groupKey);
    }

    [Test]
    public void TrackedConstellationOpensOnMemberAndSelectsAcrossPages()
    {
        craft[0].GetComponent<ConstellationMember>().Configure("other","Other",0,0,0);
        ctx.CameraController.TrackBody(craft[35]);
        map.OpenFleet();
        var state=CaptureSettings().fleet;
        Assert.AreEqual("g:fleet",state.groupKey);
        Assert.AreEqual(craft[35].ScenarioId,state.body);
        Click("Select constellation");
        Click("Choose command (49)");
        Click("Configure propulsion");
        Click("Close");
        Click("Test");
        Click("All spacecraft");
        Assert.IsNull(CaptureSettings().fleet.groupKey);
    }

    [Test]
    public void GroundTrackReturnsToInspectedSpacecraftAndQueue()
    {
        map.OpenFleet();
        Click("View   /   Overview");
        Click("Maneuvers");
        Click("Next");
        var b=craft[1];
        Circular(b,700);
        Schedule(b,20,1,BurnType.Prograde);
        Schedule(b,40,1,BurnType.Retrograde);
        Click("Ground Track");
        Assert.IsTrue(map.IsOpen);
        Click("Back to Fleet");
        Assert.IsTrue(map.FleetOpen);
        Assert.IsFalse(map.IsOpen);
        var state=CaptureSettings().fleet;
        Assert.AreEqual(5,state.tab);
        Assert.AreEqual(b.ScenarioId,state.body);
        Assert.IsTrue(root.GetComponentsInChildren<TMP_Text>().Any(t=>
            t.text.Contains("1.  Prograde") && t.text.Contains("2.  Retrograde")));
    }

    [Test]
    public void QuickFindRevealsMatchInGroupedViewWithoutTracking()
    {
        map.OpenFleet();
        var before=ctx.CameraController.CurrentBody;
        Click("More tools");
        Click("Group by plane");
        Click("More tools");
        Click("Quick find");
        var search=root.GetComponentsInChildren<TMP_InputField>().Single(t=>t.name=="Find spacecraft");
        search.text="P05-09";
        Click("Test P05-09     /     Test   /   P05-09");
        var view=CaptureSettings().fleet;
        Assert.AreEqual(craft[48].ScenarioId,view.body);
        CollectionAssert.Contains(view.expanded,"g:fleet:4");
        Assert.AreSame(before,ctx.CameraController.CurrentBody);
        Assert.IsTrue(map.FleetOpen);
    }

    [Test]
    public void BlockedOnlyReviewShowsTheRightReasonAndKeepsEligibleRecipients()
    {
        PrepareNetwork(2);
        AddSite();
        craft[1].isThrusting = true;
        map.OpenFleet();
        Click("Select matches");
        Click("Choose command (2)");
        Click("Set attitude");
        Click("Nadir");
        for (int i = 0; i < 3; i++) map.TickFleet();
        Click("Show blocked (1)");
        var text = root.GetComponentsInChildren<TMP_Text>().Select(label => label.text);
        CollectionAssert.Contains(text, "Flight controls busy");
        Click("Queue 1 for upload");
        Assert.That(ctx.Uplinks.Pending.Single().Body, Is.SameAs(craft[0]));
        Assert.That(ctx.Journal.Records.Single().results.Count(row => row.state == FleetState.Blocked), Is.EqualTo(1));
    }

    [Test]
    public void ChangingExpiryRebuildsDeliveryEstimatesBeforeApproval()
    {
        PrepareNetwork(2);
        AddSite();
        var command = new FleetCommand { Timing = FleetTiming.Receipt, Direction = BurnType.Prograde,
            ByDuration = true, Amount = 1, Lifetime = 8 };
        var review = new FleetReview(command, craft.Take(2).ToArray());
        void Compute()
        {
            review.Begin(ctx);
            for (int i = 0; review.Computing && i < 100; i++) review.Step(ctx);
            Assert.True(review.Complete);
            Assert.True(review.CanSubmit);
            Assert.IsEmpty(ctx.Uplinks.Pending);
        }

        Compute();
        Assert.AreEqual(1, command.EstimatedReceipts.Count);
        command.Lifetime = 60;
        Compute();
        Assert.AreEqual(2, command.EstimatedReceipts.Count);
        Assert.AreEqual(12, command.EstimatedReceipts[craft[1]], .001);
        review.Invalidate();
        Assert.False(review.CanSubmit);
        Assert.IsEmpty(review.Rows);
    }

    [Test]
    public void ReviewSpansPagesAndRequiresConfirmation()
    {
        map.OpenFleet();
        Click("Select matches");
        Click("Choose command (50)");
        Click("Set attitude");
        Click("Nadir");
        Assert.IsTrue(ctx.TimeController.IsPlanningHeld);
        Assert.IsTrue(craft.All(b=>b.GetComponent<AttitudeController>().mode!=AttitudeController.PointingMode.Nadir));
        for(int i=0;i<50;i++) map.TickFleet();
        Click("Confirm for 50 ready spacecraft");
        Assert.IsFalse(ctx.TimeController.IsPlanningHeld);
        Assert.IsTrue(craft.All(b=>b.GetComponent<AttitudeController>().mode==AttitudeController.PointingMode.Nadir));
        Assert.IsTrue(craft.All(b=>b.Onboard.History.Count==1));
        Click("Clear");
        Click("Choose command");
        Click("Configure propulsion");
        Click("Close");
        Assert.IsFalse(ctx.TimeController.IsPlanningHeld);
    }

    [Test]
    public void FleetOrdersRespectContactAndLocks()
    {
        var command=new FleetCommand {Action=FleetCommand.Kind.Engine,Amount=225,Isp=345,Scale=0.5};
        var b=craft[0];
        ctx.GroundControl=true;
        Assert.IsNull(command.Preview(ctx,b).Error);
        ctx.GroundControl=false;
        var review=command.Preview(ctx,b);
        Assert.IsTrue(command.Apply(ctx,review));
        Assert.AreEqual(112.5,b.EffectiveThrustNewtons);
        b.isThrusting=true;
        Assert.IsFalse(command.Apply(ctx,review));
    }

    private void Circular(NBody b,double radius,double angle=0)
    {
        b.dragCoefficient=0;
        b.TrySetMassesKilograms(900,100);
        b.TryConfigurePropulsion(1000,350);
        double speed=math.sqrt(PhysicsConstants.GDouble*ctx.BodyService.CentralBody.TotalMassKilograms/radius);
        b.state.position=radius*new double3(math.cos(angle),0,math.sin(angle));
        b.state.velocity=speed*new double3(-math.sin(angle),0,math.cos(angle));
    }

    [Test]
    public void PositionMenuStaggersBurnsAtOnePoint()
    {
        // Five distinct ascending-node directions, ten initial phases per plane.
        double3 Axis(int i)
        {
            double longitude=(i/10)*math.PI/5;
            return new double3(math.cos(longitude),0,math.sin(longitude));
        }
        for(int i=0;i<craft.Count;i++)
        {
            var b=craft[i];
            Circular(b,700,i*math.PI/100);
            var up=new double3(0,1,0);
            b.state.position=b.state.position.x*Axis(i)+b.state.position.z*up;
            b.state.velocity=b.state.velocity.x*Axis(i)+b.state.velocity.z*up;
        }
        map.OpenFleet();
        Click("Select matches");
        Click("Choose command (50)");
        Click("Schedule maneuver");
        Click("Prograde");
        Click("Burn timing   /   Simultaneous");
        Click("Orbital position");
        root.GetComponentsInChildren<TMP_InputField>().Single(f=>f.name=="Command input 2").text="180";
        root.GetComponentsInChildren<TMP_InputField>().Single(f=>f.name=="Command input 2").onEndEdit.Invoke("180");
        for(int i=0;i<50;i++) map.TickFleet();
        root.GetComponentsInChildren<Button>().Single(b=>b.name=="Next page" && b.transform.parent.name=="Review").onClick.Invoke();
        var camera=new GameObject("Preview camera").AddComponent<Camera>();
        camera.transform.SetParent(root.transform,false);
        camera.transform.position=new Vector3(0,0,-1500);
        camera.orthographic=true;
        camera.orthographicSize=950;
        camera.farClipPlane=4000;
        var canvas=root.GetComponent<Canvas>();
        canvas.renderMode=RenderMode.ScreenSpaceCamera;
        canvas.worldCamera=camera;
        Click("Edit burn in 3D");
        var marker=root.GetComponentsInChildren<Image>().Single(i=>i.name=="Proposed burn");
        Assert.AreEqual((Color)new Color32(255,185,64,255),marker.color);
        Assert.IsTrue(map.ViewingFleetNodes);
        Assert.IsTrue(ctx.TimeController.IsPlanningHeld);
        Assert.IsTrue(craft.All(b=>b.NextCommand==null));
        var ignition=root.GetComponentsInChildren<TMP_InputField>().Single(f=>f.name=="Ignition delay input");
        Assert.IsFalse(ignition.interactable);
        Click("Delta-v (m/s)");
        Click("Duration (s)");
        ignition.onEndEdit.Invoke("100");
        root.GetComponentsInChildren<Slider>().Single(x=>x.name=="Duration slider").value=Mathf.Log(2);
        Click("Next");
        map.TickFleet(fleetKey:true);
        for(int i=0;i<50;i++) map.TickFleet();
        Assert.IsTrue(root.GetComponentsInChildren<TMP_Text>().Any(t=>t.text=="Burn duration (s)"));
        Assert.IsFalse(map.ViewingFleetNodes);
        Assert.AreEqual("180",root.GetComponentsInChildren<TMP_InputField>().Single(f=>f.name=="Command input 2").text);
        Assert.IsTrue(root.GetComponentsInChildren<TMP_Text>().Any(t=>t.text=="10-18 of 50"));
        Click("Confirm for 50 ready spacecraft");
        Assert.IsTrue(craft.All(b=>math.abs(b.NextCommand.duration-2)<.001));
        Assert.AreEqual(50,craft.Select(b=>b.NextCommand.burnTime).Distinct().Count());
        Assert.Greater(craft[0].NextCommand.burnTime,craft[25].NextCommand.burnTime);
        for(int i=0;i<craft.Count;i++)
            Assert.Less(Vector3.Distance((-700*Axis(i)).ToVector3(),craft[i].NextCommand.position),.01f);
    }

    [Test]
    public void EarthViewOverlaysFollowTrackingAfterInspectingAnotherConstellation()
    {
        var registry=ctx.ConstellationRegistry=root.AddComponent<ConstellationRegistry>();
        registry.Initialize(ctx);
        var layout=new ConstellationDefinition("Set",500,7000000,0,60,0,0,360,1,2,0,0);
        for(int i=0;i<4;i++)
        {
            craft[i].GetComponent<ConstellationMember>().Configure(i<2 ? "a" : "b","Set",0,i%2,i);
            craft[i].transform.position=new Vector3(i*100,700,20);
        }
        registry.RegisterConstellation("a",layout,craft.Take(2).ToArray());
        registry.RegisterConstellation("b",layout,craft.Skip(2).Take(2).ToArray());
        ctx.CameraController.TrackBody(craft[0]);
        LoadSettings(new ScenarioData.Communications {selectedId=craft[0].ScenarioId,cones=2},
            craft.ToDictionary(b=>b.ScenarioId));
        var state=(CameraTrackingState)typeof(CameraController).GetField("_state",
            System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance).GetValue(ctx.CameraController);
        state.EnterEarth();
        state.SetMode(CameraMode.Earth);
        ctx.CameraController.TrackBodyPreservingCameraMode(craft[3]);
        Assert.AreSame(craft[0],map.Selected);
        var overlay=root.AddComponent<GlobeComms>();
        overlay.Initialize(ctx,map,null);
        var origin=new Vector3(15,7,3);
        var points=overlay.CollectEndpoints(origin,true,out int primary);
        Assert.AreEqual(2,points.Length);
        Assert.AreEqual(1,primary);
        Assert.AreEqual(craft[2].RenderPosition,origin+points[0]);
        Assert.AreEqual(craft[3].RenderPosition,origin+points[1]);
        craft[3].transform.position+=new Vector3(42,-11,6);
        points=overlay.CollectEndpoints(origin,false,out primary);
        Assert.AreEqual(1,points.Length);
        Assert.AreEqual(craft[3].RenderPosition,origin+points[primary]);
    }

    [Test]
    public void ConeEndpointsResampleBothMembersAfterBurnAtHighWarp()
    {
        PrepareNetwork(2);
        ctx.GroundControl=false;
        var registry=ctx.ConstellationRegistry=root.AddComponent<ConstellationRegistry>();
        registry.Initialize(ctx);
        registry.RegisterConstellation("fleet",new ConstellationDefinition("Test",500,7000000,0,60,0,0,360,1,2,0,0),
            craft.Take(2).ToArray());
        var overlay=root.AddComponent<GlobeComms>();
        overlay.Initialize(ctx,map,null);
        for(int i=0;i<2;i++)
        {
            craft[i].transform.position=craft[i].state.position.ToVector3();
            Schedule(craft[i],10,1,BurnType.Prograde);
        }
        ctx.CameraController.TrackBody(craft[0]);
        var before=overlay.CollectEndpoints(Vector3.zero,true,out _).ToArray();
        ctx.BodyService.AdvancePhysics(120);
        var after=overlay.CollectEndpoints(Vector3.zero,true,out _);
        Assert.AreEqual(2,after.Length);
        for(int i=0;i<2;i++)
        {
            Assert.Greater(craft[i].DeliveredDeltaVMetersPerSecond,0);
            Assert.AreEqual(craft[i].RenderPosition,after[i]);
            Assert.Greater(Vector3.Distance(before[i],after[i]),10);
        }
    }

    [Test]
    public void CloseUpCutoffUsesTrackedBodyForFleetMarkersAndLines()
    {
        DeploySpacingFleet();
        var camera=new GameObject("Cutoff camera").AddComponent<Camera>();
        camera.transform.SetParent(root.transform,false);
        var body=craft[0];
        ctx.CameraController.TrackBody(body);
        var selected=CameraVisibilityPolicy.SelectedBody(ctx.CameraController);
        Assert.AreSame(body,selected);
        var renderer=root.AddComponent<TrajectoryRenderer>();
        float cutoff=renderer.lineDisableDistance;
        camera.transform.position=body.RenderPosition+Vector3.forward*(cutoff-1);
        Assert.IsFalse(CameraVisibilityPolicy.IsTrackedOrbitVisible(ctx.CameraController,camera,selected,cutoff));
        Assert.IsNull(CameraVisibilityPolicy.VisibleConstellation(ctx.CameraController, camera,
            ctx.ConstellationRegistry, cutoff, out _));
        camera.transform.position=body.RenderPosition+Vector3.forward*(cutoff+1);
        Assert.IsTrue(CameraVisibilityPolicy.IsTrackedOrbitVisible(ctx.CameraController,camera,selected,cutoff));
        var group = CameraVisibilityPolicy.VisibleConstellation(ctx.CameraController, camera,
            ctx.ConstellationRegistry, cutoff, out var tracked);
        Assert.AreSame(body, tracked);
        Assert.NotNull(group);
        Assert.AreSame(ctx.ConstellationRegistry.GroupOf(body), group);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void EditDirectionAndComparePlanesWithoutChangingRecipients(bool ascending)
    {
        DeploySpacingFleet();
        foreach (var b in craft) b.TryConfigurePropulsion(10000,350);
        PreviewCamera();
        map.OpenFleet();
        Click("Select matches");
        Click("Choose command (50)");
        Click("Schedule maneuver");
        Click("Prograde");
        if (ascending)
        {
            Click("Burn timing   /   Simultaneous");
            Click("Ascending node");
        }
        void Finish() { for(int i=0;i<55;i++) map.TickFleet(); }
        Finish();
        Click("Prograde");
        Click("Retrograde");
        Finish();
        var rows=root.GetComponentsInChildren<Button>().Where(b=>b.name=="Review row").ToArray();
        var row=rows.Single(b=>b.GetComponentsInChildren<TMP_Text>().Any(t=>t.text==craft[8].name));
        Assert.True(row.enabled);
        row.onClick.Invoke();
        bool Has(string text)=>root.GetComponentsInChildren<TMP_Text>().Any(t=>t.text==text);
        Assert.True(Has(craft[8].name) && Has("Retrograde") && Has("Editing all 50"));
        Assert.True(Has("Delta-v (m/s)"));
        Click(ascending ? "Show all planes" : "Show all orbits");
        Finish();
        int others=ascending ? 4 : 49;
        ProceduralLineRenderer[] OtherOrbits()=>root.GetComponentsInChildren<ProceduralLineRenderer>()
            .Where(l=>l.name=="Comparison orbit").ToArray();
        Assert.AreEqual(others,OtherOrbits().Length);
        Assert.AreEqual(1,root.GetComponentsInChildren<Image>().Count(i=>i.name=="Proposed burn"));
        var before=OtherOrbits()[0].GetWorldPointsCopy();
        Click("Retrograde");
        Click("Prograde");
        var slider=root.GetComponentsInChildren<Slider>().Single(s=>s.name=="Duration slider");
        slider.value=Mathf.Log(50);
        map.TickFleet(); // Change the draft again while secondary paths may still be pending.
        slider.value=Mathf.Log(20);
        Finish();
        Assert.AreEqual(others,OtherOrbits().Length);
        Assert.Greater(OtherOrbits()[0].GetWorldPointsCopy().Max(p=>p.magnitude),before.Max(p=>p.magnitude)+1);
        var focused=root.GetComponentsInChildren<ProceduralLineRenderer>().Single(l=>l.name=="Proposed post-burn orbit");
        // Each conic starts at its own predicted cutoff.
        var paths=OtherOrbits().Append(focused).Select(l=>l.GetWorldPointsCopy()).ToArray();
        if (!ascending)
        {
            Assert.AreEqual(50,paths.Select(p=>p[0]).Distinct().Count());
            Click("Next");
            Finish();
            Assert.AreEqual(49,OtherOrbits().Length);
            Assert.AreEqual(1,root.GetComponentsInChildren<Image>().Count(i=>i.name=="Proposed burn"));
            Assert.AreNotEqual(paths.Last()[0],focused.GetWorldPointsCopy()[0]);
            Click("Previous");
            Finish();
        }
        Click(ascending ? "One per plane" : "All orbits");
        Assert.Zero(OtherOrbits().Length);
        Click("Next");
        Assert.True(Has(craft[9].name));
        Click("Review edits [F]");
        Finish();
        Assert.True(Has("10-18 of 50") && Has("Prograde") && Has("Delta-v (m/s)"));
        Assert.IsEmpty(ctx.Journal.Records);
        Click("Edit burn in 3D");
        Assert.True(Has(craft[9].name));
        Click("Back to review [F]");
        Click("Confirm for 50 ready spacecraft");
        Assert.True(craft.All(b=>b.NextCommand.burnType==BurnType.Prograde &&
            math.abs(b.NextCommand.predictedPropulsiveDeltaVMetersPerSecond-20)<.001));
        if (!ascending)
        {
            var earth=ctx.BodyService.CentralBody;
            foreach (var b in craft)
            {
                var burn=b.NextCommand;
                Assert.True(TrajectoryConicSampler.TrySampleBoundOrbit(burn.predictedPostBurnPosition,
                    burn.predictedPostBurnVelocity,earth.state.position,earth.TotalMassKilograms,256,
                    out var expected,earth.radius));
                var preview=paths.Single(p=>Vector3.Distance(p[0],expected[0])<.001f);
                Assert.AreEqual(expected.Length,preview.Length);
                for(int i=0;i<expected.Length;i++)
                    Assert.Less(Vector3.Distance(preview[i],expected[i]),.001f,b.name);
            }
        }
    }

    [TestCase("Upon receipt")]
    [TestCase("Delay after receipt")]
    [TestCase("Fixed time")]
    [TestCase("Simultaneous")]
    public void TimeBasedGroundPreviewsIncludeBothSpacecraftInOnePlane(string timing)
    {
        PrepareNetwork(2);
        AddSite();
        PreviewCamera();
        map.OpenFleet();
        Click("Select matches");
        Click("Choose command (2)");
        Click("Schedule maneuver");
        Click("Prograde");
        if (timing!="Upon receipt")
        {
            Click("Burn timing   /   Upon receipt");
            Click(timing);
        }
        for(int i=0;i<50;i++) map.TickFleet();
        Click("Edit burn in 3D");
        Click("Show all orbits");
        for(int i=0;i<4;i++) map.TickFleet();
        var lines=root.GetComponentsInChildren<ProceduralLineRenderer>();
        var main=lines.Single(l=>l.name=="Proposed post-burn orbit");
        var other=lines.Single(l=>l.name=="Comparison orbit");
        Assert.AreNotEqual(main.GetWorldPointsCopy()[0],other.GetWorldPointsCopy()[0]);
        Click("Back to review [F]");
        Assert.False(other.gameObject.activeSelf);
        Assert.IsEmpty(ctx.Uplinks.Pending);
    }

    [TestCase(true,false)]
    [TestCase(false,false)]
    [TestCase(true,true)]
    public void AltitudeTargetSolvesOneFiniteBurnWithTheChosenTiming(bool apogee,bool perturbed)
    {
        var b=craft[0];
        Circular(b,700);
        b.TrySetUnlimitedPropellant(false);
        b.TryConfigurePropulsion(10000,350);
        ctx.EnableJ2=perturbed;
        ctx.DisableDrag=!perturbed;
        if (perturbed)
        {
            b.dragCoefficient=2.2f;
            b.TrySetDragAreaSquareMeters(4);
            Schedule(b,10,1,BurnType.Prograde);
        }
        map.OpenFleet();
        Click("Choose command");
        Click("Schedule maneuver");
        Click(apogee ? "Prograde" : "Retrograde");
        Click("Edit burn in 3D");
        Click("Target altitude");
        var input=root.GetComponentsInChildren<TMP_InputField>().Single(f=>f.name=="Target altitude input");
        input.text=apogee ? "500" : "800";
        Click("Find delta-v");
        for(int i=0;i<40;i++) map.TickFleet();
        Assert.True(input.gameObject.activeInHierarchy,"The wrong direction must not apply a draft.");
        input.text=apogee ? "900" : "410";
        Click("Find delta-v");
        for(int i=0;i<40;i++) map.TickFleet();
        Assert.False(input.gameObject.activeInHierarchy);
        Assert.True(ctx.TimeController.IsPlanningHeld);
        Assert.AreEqual(perturbed ? 1 : 0,b.Onboard.Count);
        Click("Review edits [F]");
        Click("Confirm for 1 ready spacecraft");
        var node=b.Onboard.Last();
        Assert.AreEqual(60,node.burnTime,.001);
        var earth=ctx.BodyService.CentralBody;
        var orbit=OrbitalCalculations.CalculateOrbitalParameters(earth.TotalMassKilograms,earth.state.position,
            node.predictedPostBurnPosition,node.predictedPostBurnVelocity);
        double km=((apogee ? orbit.apogeeRadius : orbit.perigeeRadius)-earth.radius)*SimulationUnits.KilometersPerUnit;
        Assert.AreEqual(apogee ? 900 : 410,km,.025);
        Assert.AreEqual(perturbed ? 2 : 1,b.Onboard.Count);
    }

    [Test]
    public void GroundAltitudeDraftKeepsOneDeltaVAndIndividualUploadTimes()
    {
        PrepareNetwork(2);
        AddSite();
        for(int i=0;i<2;i++)
        {
            craft[i].TryConfigurePropulsion(10000*(i+1),350);
            craft[i].TrySetUnlimitedPropellant(true);
        }
        map.OpenFleet();
        Click("Select matches");
        Click("Choose command (2)");
        Click("Schedule maneuver");
        Click("Retrograde");
        void Finish() { for(int i=0;i<60;i++) map.TickFleet(); }
        Finish();
        Click("Edit burn in 3D");
        Click("Retrograde");
        Click("Prograde");
        Click("Target altitude");
        root.GetComponentsInChildren<TMP_InputField>().Single(f=>f.name=="Target altitude input").text="1200";
        Click("Find delta-v");
        Finish();
        Assert.IsEmpty(ctx.Uplinks.Pending);
        Assert.False(root.GetComponentsInChildren<Slider>().Any(x=>x.name=="Ignition delay slider"));
        Click("Review edits [F]");
        Finish();
        var amount=root.GetComponentsInChildren<TMP_InputField>().Single(f=>f.name=="Command input 1");
        double Read()=>double.Parse(amount.text,System.Globalization.CultureInfo.InvariantCulture);
        double dv=Read();
        Assert.Greater(dv,10);
        Click("Use seconds");
        Finish();
        Assert.AreEqual(dv/10,Read(),.001);
        Click("Use delta-v");
        Finish();
        Assert.AreEqual(dv,Read(),.001);
        Click("Queue 2 for upload");
        Assert.True(ctx.Uplinks.Pending.All(t=>t.Data.Flexible && !t.Data.byDuration && math.abs(t.Data.amount-dv)<.001));
        Assert.AreEqual(2,ctx.Uplinks.Pending.Count);
        ctx.BodyService.AdvancePhysics(16);
        Assert.AreEqual(6,craft[0].NextCommand.burnTime,.001);
        Assert.AreEqual(12,craft[1].NextCommand.burnTime,.001);
        Assert.AreEqual(BurnType.Prograde,craft[0].NextCommand.burnType);
        Assert.AreEqual(craft[0].NextCommand.duration/2,craft[1].NextCommand.duration,.001);
    }

    [Test]
    public void SingleNodeEditsMirrorTimeAndDeltaVWithoutSubmitting()
    {
        var body=craft[0];
        Circular(body,700);
        body.TrySetUnlimitedPropellant(true);
        body.TryConfigurePropulsion(1000,350,.5f);
        map.OpenFleet();
        Click("Choose command");
        Click("Schedule maneuver");
        Click("Prograde");
        Click("Edit burn in 3D");
        TMP_InputField Field(string name) => root.GetComponentsInChildren<TMP_InputField>().Single(f=>f.name==name);
        Field("Ignition delay input").onEndEdit.Invoke("98.25");
        Click("Delta-v (m/s)");
        Click("Duration (s)");
        Field("Duration input").onEndEdit.Invoke("6");
        Click("Review edits [F]");
        Assert.AreEqual("98.25",Field("Command input 0").text);
        Assert.AreEqual(6,double.Parse(Field("Command input 1").text,System.Globalization.CultureInfo.InvariantCulture),.001);
        Assert.AreEqual(.5f,body.ThrustScale);
        Click("Close");
        Assert.AreEqual(0,body.Onboard.Count);
    }

    private void PreviewCamera()
    {
        var camera=new GameObject("Node inspection camera").AddComponent<Camera>();
        camera.transform.SetParent(root.transform,false);
        camera.transform.position=new Vector3(0,0,-4000);
        camera.orthographic=true;
        camera.orthographicSize=3600;
        camera.farClipPlane=8000;
        var canvas=root.GetComponent<Canvas>();
        canvas.renderMode=RenderMode.ScreenSpaceCamera;
        canvas.worldCamera=camera;
    }

    [Test]
    public void EllipticalSliderSweepsFullOrbitAndInputUpdatesWithoutLosingDecimals()
    {
        var b=craft[0];
        Circular(b,1336);
        b.state.velocity=math.length(b.state.velocity)*math.sqrt(2-2*1336d/(1336+2639))*new double3(0,1,0);
        b.TryConfigurePropulsion(12500,340);
        b.TrySetUnlimitedPropellant(false);
        var orbit=BodyOrbit.Parameters(b,ctx.BodyService);
        Assert.Greater(orbit.orbitalPeriod,27000);
        PreviewCamera();
        map.OpenFleet();
        Click("Choose command");
        Click("Schedule maneuver");
        Click("Prograde");
        Click("Edit burn in 3D");
        var slider=root.GetComponentsInChildren<Slider>().Single(s=>s.name=="Ignition delay slider");
        var marker=root.GetComponentsInChildren<Image>().Single(i=>i.name=="Proposed burn").rectTransform;
        Assert.AreEqual(orbit.orbitalPeriod,slider.maxValue-slider.minValue,.02);
        slider.normalizedValue=0;
        var start=marker.anchorMin;
        slider.normalizedValue=.5f;
        Assert.Less(marker.anchorMin.x,.5f);
        slider.normalizedValue=1;
        Assert.Less(Vector2.Distance(start,marker.anchorMin),.0001f);
        TMP_InputField Field(string key)=>root.GetComponentsInChildren<TMP_InputField>().Single(f=>f.name==key);
        var duration=Field("Duration input");
        var delay=Field("Ignition delay input");
        duration.onEndEdit.Invoke(duration.text);
        delay.text="120.";
        Assert.AreEqual("120.",delay.text);
        Assert.AreEqual(120,slider.value,.001);
        delay.text="120.080";
        Assert.AreEqual("120.080",delay.text);
        Assert.AreEqual(120.08,slider.value,.001);
        Click("Review edits [F]");
        Assert.IsTrue(root.GetComponentsInChildren<TMP_Text>().Any(t=>t.text=="Delta-v (m/s)"));
        Assert.AreEqual("120.08",Field("Command input 0").text);
        Assert.AreEqual(0,b.Onboard.Count);
    }

    [Test]
    public void ThirdFleetBurnUsesPrecedingCoastAndOnlyProjectsInspectedSlot()
    {
        PreviewCamera();
        foreach(var b in craft)
        {
            Circular(b,700,b==craft[0] ? 0 : math.PI);
            Schedule(b,10,2,BurnType.Prograde);
            Schedule(b,25,3,BurnType.Prograde);
        }
        var last=craft[0].Onboard.Last();
        var earth=ctx.BodyService.CentralBody;
        var coast=OrbitalCalculations.CalculateOrbitalParameters(earth.TotalMassKilograms,earth.state.position,
            last.predictedPostBurnPosition,last.predictedPostBurnVelocity);
        map.OpenFleet();
        Click("Select matches");
        Click("Choose command (50)");
        Click("Schedule maneuver");
        Click("Prograde");
        for(int i=0;i<60;i++) map.TickFleet();
        Click("Edit burn in 3D");
        var slider=root.GetComponentsInChildren<Slider>().Single(s=>s.name=="Ignition delay slider");
        Assert.AreEqual(28,slider.minValue,.0001);
        Assert.AreEqual(coast.orbitalPeriod,slider.maxValue-slider.minValue,.001);
        Image Marker()=>root.GetComponentsInChildren<Image>().Single(i=>i.name=="Proposed burn");
        var marker=Marker();
        Assert.Greater(marker.rectTransform.anchorMin.x,.5f);
        Click("Next");
        Assert.AreSame(marker,Marker());
        Assert.Less(marker.rectTransform.anchorMin.x,.5f);
        Click("Delta-v (m/s)");
        Click("Duration (s)");
        var duration=root.GetComponentsInChildren<TMP_InputField>().Single(f=>f.name=="Duration input");
        duration.text="0.";
        Assert.AreEqual("0.",duration.text);
        duration.text="0.064";
        Button Precision(string key)=>root.GetComponentsInChildren<Button>().Single(b=>b.name==key+" precision");
        Precision("Ignition delay").onClick.Invoke();
        Assert.AreEqual(20,slider.maxValue-slider.minValue,.001);
        Precision("Duration").onClick.Invoke();
        var fine=root.GetComponentsInChildren<Slider>().Single(s=>s.name=="Duration slider");
        Assert.AreEqual(.1,fine.maxValue-fine.minValue,.0001);
        var plus=root.GetComponentsInChildren<HoldRepeatButton>().Single(t=>t.name=="Increase Duration");
        plus.OnPointerClick(null);
        Assert.AreEqual("0.065",duration.text);
        Assert.IsTrue(craft.All(b=>b.Onboard.Count==2));
        map.TickFleet(fleetKey:true);
        for(int i=0;i<60;i++) map.TickFleet();
        Click("Confirm for 50 ready spacecraft");
        Assert.IsTrue(craft.All(b=>b.Onboard.Count==3 && math.abs(b.Onboard.Last().duration-.065)<1e-6));
    }

    [Test]
    public void MinimumPreviewIsEditableButRequiresExplicitDuration()
    {
        foreach(var b in craft)
        {
            Circular(b,700);
            b.TryConfigurePropulsion(100000,350);
        }
        map.OpenFleet();
        Click("Select matches");
        Click("Choose command (50)");
        Click("Schedule maneuver");
        Click("Prograde");
        void Finish() { for(int i=0;i<55;i++) map.TickFleet(); }
        Finish();
        TMP_InputField Amount()=>root.GetComponentsInChildren<TMP_InputField>().Single(f=>f.name=="Command input 1");
        // A fresh high-thrust order starts at one step. An explicitly smaller
        // impulse still needs the operator to accept that duration.
        Assert.AreEqual("0.02",Amount().text);
        Assert.True(root.GetComponentsInChildren<Button>().Any(b=>b.interactable &&
            b.GetComponentInChildren<TMP_Text>()?.text=="Confirm for 50 ready spacecraft"));
        Click("Use delta-v");
        Finish();
        Amount().text="1";
        Amount().onEndEdit.Invoke("1");
        Finish();
        Click("Edit burn in 3D");
        bool Has(string value)=>root.GetComponentsInChildren<TMP_Text>().Any(t=>t.text.Contains(value));
        Assert.IsTrue(Has("Preview only"));
        Assert.IsTrue(Has("After burn"));
        Click("Show angles");
        Assert.IsTrue(Has("True anomaly"));
        Click("Show orbit");
        map.TickFleet(fleetKey:true);
        Assert.IsTrue(Has("0 ready"));
        Click("Edit burn in 3D");
        Click("Use 0.02 s");
        map.TickFleet(fleetKey:true);
        Finish();
        Assert.IsTrue(craft.All(b=>b.NextCommand==null));
        Click("Confirm for 50 ready spacecraft");
        Assert.IsTrue(craft.All(b=>math.abs(b.NextCommand.duration-.02)<1e-5));
    }

    [Test]
    public void ClosingAPickerKeepsTheDraftAndOnlyLeavingReviewReleasesTheClock()
    {
        Circular(craft[0], 700);
        PreviewCamera();
        var hud = new GameObject("Flight overlay", typeof(RectTransform), typeof(CanvasGroup)).GetComponent<CanvasGroup>();
        hud.transform.SetParent(root.transform, false);
        hud.alpha = .65f;
        hud.interactable = false;
        hud.blocksRaycasts = true;

        map.OpenFleet();
        Click("Choose command");
        Click("Schedule maneuver");
        Click("Prograde");
        Click("Edit burn in 3D");
        Assert.Zero(hud.alpha);
        Assert.False(hud.blocksRaycasts);

        Click("Prograde");
        map.TickFleet(fleetKey: true);
        Assert.True(map.ViewingFleetNodes);
        Assert.True(ctx.TimeController.IsPlanningHeld);
        Assert.False(root.GetComponentsInChildren<Button>().Any(b => b.name == "Fleet menu"));

        Click("Prograde");
        Click("Retrograde");
        Click("Review edits [F]");
        Assert.False(map.ViewingFleetNodes);
        Assert.True(ctx.TimeController.IsPlanningHeld);
        Assert.AreEqual(.65f, hud.alpha);
        Assert.False(hud.interactable);
        Assert.True(hud.blocksRaycasts);

        Click("Retrograde");
        Click("Prograde");
        Click("Close");
        Assert.False(ctx.TimeController.IsPlanningHeld);
        Assert.IsEmpty(ctx.Journal.Records);
        Assert.IsTrue(craft.All(body => body.NextCommand == null));
    }

    [Test]
    public void NodeEditorChangesBatchAndRechecksQueue()
    {
        foreach (var b in craft) Circular(b,700);
        Schedule(craft[0],10,2,BurnType.Prograde);
        map.OpenFleet();
        Click("Select matches");
        Click("Choose command (50)");
        Click("Schedule maneuver");
        Click("Retrograde");
        for(int i=0;i<50;i++) map.TickFleet();
        Click("Edit burn in 3D");
        void Edit(string key,string value)
        {
            var field=root.GetComponentsInChildren<TMP_InputField>().Single(f=>f.name==key+" input");
            field.text=value;
            field.onEndEdit.Invoke(value);
        }
        Edit("Ignition delay","11");
        Assert.IsTrue(root.GetComponentsInChildren<TMP_Text>().Any(t=>t.text.Contains("Last valid")));
        Edit("Ignition delay","120");
        Click("Delta-v (m/s)");
        Click("Duration (s)");
        var slider=root.GetComponentsInChildren<Slider>().Single(x=>x.name=="Duration slider");
        var path=root.GetComponentsInChildren<ProceduralLineRenderer>().Single(l=>l.name=="Proposed post-burn orbit");
        float before=path.GetWorldPointsCopy().Min(p=>p.magnitude);
        slider.value=Mathf.Log(4);
        Assert.Less(path.GetWorldPointsCopy().Min(p=>p.magnitude),before-.1f);
        Assert.AreEqual(1,craft[0].Onboard.Count);
        Click("Reset edits");
        Assert.AreEqual("60",root.GetComponentsInChildren<TMP_InputField>().Single(f=>f.name=="Ignition delay input").text);
        Edit("Ignition delay","125");
        Click("Delta-v (m/s)");
        Click("Duration (s)");
        slider.value=Mathf.Log(3);
        Click("Review edits [F]");
        for(int i=0;i<50;i++) map.TickFleet();
        Click("Confirm for 50 ready spacecraft");
        var burn=craft[0].Onboard.Last();
        Assert.AreEqual(125,burn.burnTime,.001);
        Assert.AreEqual(3,burn.duration,.001);
        Assert.AreEqual(BurnType.Retrograde,burn.burnType);
        Assert.Greater(burn.predictedPropulsiveDeltaVMetersPerSecond,2.9);
        Assert.AreEqual(125,craft[1].NextCommand.burnTime,.001);
        Assert.AreEqual(3,craft[1].NextCommand.duration,.001);
    }

    [TestCase("Next apogee")]
    [TestCase("Next perigee")]
    [TestCase("Ascending node")]
    [TestCase("Descending node")]
    public void EventEditorOnlyChangesDuration(string timing)
    {
        var b=craft[0];
        Circular(b,700);
        b.state.velocity=new double3(0,.76,0);
        map.OpenFleet();
        Click("Choose command");
        Click("Schedule maneuver");
        Click("Prograde");
        Click("Burn timing   /   Simultaneous");
        Click(timing);
        Click("Edit burn in 3D");
        var time=root.GetComponentsInChildren<TMP_InputField>().Single(f=>f.name=="Ignition delay input");
        Assert.IsFalse(time.interactable);
        Assert.IsFalse(root.GetComponentsInChildren<Slider>().Any(x=>x.name=="Ignition delay slider"));
        Click("Delta-v (m/s)");
        Click("Duration (s)");
        string original=time.text;
        root.GetComponentsInChildren<Slider>().Single(x=>x.name=="Duration slider").value=Mathf.Log(2);
        Assert.AreEqual(original,time.text);
        Click("Review edits [F]");
        Click("Confirm for 1 ready spacecraft");
        Assert.AreEqual(double.Parse(original,System.Globalization.CultureInfo.InvariantCulture),b.NextCommand.burnTime,.001);
        Assert.AreEqual(2,b.NextCommand.duration,.001);
    }

    [Test]
    public void CrossingsRejectUndefinedEventsAndChooseCorrectHalfOrbit()
    {
        var b=craft[0];
        Circular(b,700);
        var cmd=new FleetCommand { Timing=FleetTiming.Ascending,Delay=1,Amount=1 };
        Assert.IsNotNull(cmd.Preview(ctx,b).Error);
        cmd.Timing=FleetTiming.Perigee;
        Assert.IsNotNull(cmd.Preview(ctx,b).Error);
        b.state.velocity=new double3(0,.76,0);
        foreach(var mode in new[]{FleetTiming.Ascending,FleetTiming.Descending,FleetTiming.Perigee,FleetTiming.Apogee})
        {
            cmd.Timing=mode;
            var review=cmd.Preview(ctx,b);
            Assert.IsNull(review.Error,review.Error);
            int sign=mode==FleetTiming.Ascending || mode==FleetTiming.Perigee ? 1 : -1;
            Assert.Greater(sign*review.Node.position.x,690);
            Assert.Less(math.abs(review.Node.position.y),.01);
        }
    }

    private ConstellationDefinition Formation(double axis=7100000,double ecc=0,double tilt=55)
    {
        var def=new ConstellationDefinition("Test",900,7000000,0,55,0,0,360,5,10,1,0,100);
        var target=new ConstellationDefinition("Test",900,axis,ecc,tilt,23,0,360,5,10,1,0,100);
        ctx.ConstellationRegistry=root.AddComponent<ConstellationRegistry>();
        ctx.ConstellationRegistry.Initialize(ctx);
        ctx.ConstellationRegistry.RegisterConstellation("fleet",def,craft);
        double mu=PhysicsConstants.GDouble*ctx.BodyService.CentralBody.TotalMassKilograms*1e12;
        var initial=ConstellationGenerator.Generate(def,mu,10000);
        var moved=ConstellationGenerator.Generate(target,mu,10000);
        for(int i=0;i<craft.Count;i++)
        {
            var b=craft[i];
            Circular(b,700);
            b.TryConfigurePropulsion(10000,350);
            b.TrySetUnlimitedPropellant(true);
            var s=(i==0 ? moved : initial)[i].Spawn;
            b.state.position=s.Position.ToDouble3();
            b.state.velocity=s.Velocity.ToDouble3();
        }
        return def;
    }

    [Test]
    public void TransferPanelFollowsItsOwnOperationAndCollapses()
    {
        Formation();
        var transfer=new FleetCommand {Timing=FleetTiming.Formation,Reference=craft[0],Delay=60};
        var journal=ctx.Journal;
        var review=transfer.Preview(ctx,craft[1]);
        Assert.AreEqual(1,transfer.Submit(ctx, new[]{review}));
        var unrelated=new FleetCommand {Delay=15,Amount=5};
        Assert.AreEqual(1,unrelated.Submit(ctx, new[]{unrelated.Preview(ctx,craft[2])}));
        map.TickTransfer(true);
        bool Shown(string text)=>root.GetComponentsInChildren<TMP_Text>().Any(t=>t.text.Contains(text));
        Assert.IsTrue(Shown("Awaiting departure"));
        Click("Hide");
        Assert.IsFalse(Shown("View operation"));
        Click("Show");
        Click("View operation");
        Assert.IsTrue(map.FleetOpen);
        Assert.IsTrue(Shown("Restore slots"));
        Assert.IsTrue(Shown("Back to fleet"));
        Assert.IsFalse(Shown("View operation"));
    }

    [Test]
    public void TransferProgressSeparatesPendingStoppedAndCoastingOrders()
    {
        Formation();
        var cmd=new FleetCommand {Timing=FleetTiming.Formation,Reference=craft[0],Delay=60};
        var reviews=craft.Skip(1).Take(4).Select(b=>cmd.Preview(ctx,b)).ToArray();
        Assert.AreEqual(4,cmd.Submit(ctx, reviews));
        var op=ctx.Journal.Records.Single();
        var progress=new TransferProgress();
        progress.Update(ctx,op);
        Assert.AreEqual(4,progress.Departures);
        Assert.AreEqual(reviews.Max(r=>r.Second.predictedBurnEndTime),progress.Remaining,.001);
        op.results[0].state=FleetState.Interrupted;
        op.results[1].state=FleetState.Canceled;
        op.results[2].completed=1;
        op.results[3].state=FleetState.Executing;
        progress.Update(ctx,op);
        Assert.AreEqual(1,progress.Uploads);
        Assert.AreEqual(1,progress.Attention);
        Assert.AreEqual(2,progress.Transferring);
        Assert.AreEqual(0,progress.InPosition);
        Assert.IsTrue(double.IsNaN(progress.Remaining));
    }

    [Test]
    public void FormationMenuFliesTheWholeFleetToItsAssignedSlots()
    {
        var layout=Formation();
        foreach(var b in craft)
        {
            b.radius=.0001f;
            b.TrySetUnlimitedPropellant(false);
        }
        map.OpenFleet();
        Click("Select matches");
        Click("Choose command (50)");
        Click("Match reference orbit");
        Click("Prefer lower fuel use");
        for(int i=0;i<60;i++) map.TickFleet();
        Assert.IsTrue(root.GetComponentsInChildren<TMP_Text>().Any(t=>t.text.Contains("98 burns")),string.Join(" / ",
            root.GetComponentsInChildren<TMP_Text>().Select(t=>t.text).Where(t=>t.Contains("blocked") || t.Contains("fuel"))));
        Click("Confirm for 49 ready spacecraft");
        Click("Close   [F]");
        Assert.AreEqual(0,craft[0].Onboard.Count);
        Assert.IsTrue(ctx.Journal.Records.Single().preferEarlier);
        var earth=ctx.BodyService.CentralBody;
        double finish=craft.Skip(1).Max(b=>b.Onboard.Last().predictedBurnEndTime);
        int until=(int)System.Math.Ceiling(finish)+1;
        for(int i=0;i<until;i++) ctx.BodyService.AdvancePhysics(1);
        double worst=0;
        foreach(var b in craft.Skip(1))
        {
            Assert.AreEqual(0,b.Onboard.Count);
            var transfer=new FormationTransfer(craft[0],b,earth,until,layout);
            Assert.IsTrue(transfer.Target(until,out var p,out _));
            worst=math.max(worst,math.distance(b.state.position,p)*SimulationUnits.KilometersPerUnit);
        }
        TestContext.WriteLine($"Final maximum slot error {worst} km at {until} s");
        Assert.Less(worst,1);
        var progress=new TransferProgress();
        var op=ctx.Journal.Records.Single();
        progress.Update(ctx,op);
        Assert.IsTrue(progress.Finished);
        Assert.AreEqual(49,progress.InPosition);
        craft[1].state.position.x+=1;
        craft[2].state.velocity.z+=.01;
        progress.Update(ctx,op);
        Assert.AreEqual(47,progress.InPosition);
        Assert.AreEqual(2,progress.Attention);
        Assert.IsTrue(op.results.All(row=>row.state==FleetState.Verified));
    }

    [Test]
    public void FormationUsesTheInspectedMemberAsAnchorUnderJ2()
    {
        var def=Formation();
        ctx.EnableJ2=true;
        var leader=craft[25];
        var cmd=new FleetCommand {Timing=FleetTiming.Formation,Reference=leader,Delay=30};
        var b=craft[0];
        var review=cmd.Preview(ctx,b);
        Assert.IsNull(review.Error,review.Error);
        Assert.IsTrue(cmd.Apply(ctx,review));
        foreach(var other in craft.Where(x=>x!=b && x!=leader)) ctx.BodyService.Deregister(other);
        b.radius=leader.radius=.0001f;
        int until=(int)System.Math.Ceiling(review.Second.predictedBurnEndTime)+1;
        for(int i=0;i<until;i++) ctx.BodyService.AdvancePhysics(1);
        var target=new FormationTransfer(leader,b,ctx.BodyService.CentralBody,until,def);
        Assert.IsTrue(target.Target(until,out var p,out _));
        Assert.Less(math.distance(p,b.state.position),.1);
    }

    [Test]
    public void FormationLeavesCorrectSlotsAlone()
    {
        Formation(7000000);
        Circular(craft[0],700);
        var cmd=new FleetCommand {Timing=FleetTiming.Formation,Reference=craft[0],Delay=60};
        var b=craft[1];
        Circular(b,700,math.PI/5);
        var review=cmd.Preview(ctx,b);
        Assert.IsTrue(review.InSlot);
        Assert.IsFalse(cmd.Apply(ctx,review));
        Assert.IsNull(b.NextCommand);
    }

    [Test]
    public void FormationUploadReplansOnLateReceiptAfterReload()
    {
        Formation();
        ctx.GroundControl=true;
        var b=craft[1];
        var cmd=new FleetCommand {Timing=FleetTiming.Formation,Reference=craft[0]};
        var review=cmd.Preview(ctx,b);
        Assert.IsNull(review.Error,review.Error);
        Assert.AreEqual(1,cmd.Submit(ctx, new[]{review}));
        var saved=CaptureSettings();
        Assert.IsTrue(UplinkPacket.Valid(saved.outbox.Single(),craft.Select(x=>x.ScenarioId).ToHashSet(),0));
        LoadSettings(saved,craft.ToDictionary(x=>x.ScenarioId));
        ctx.BodyService.AdvancePhysics(130);
        Assert.IsNull(b.NextCommand);
        AddSite(b.state.position.ToVector3().normalized);
        ctx.BodyService.AdvancePhysics(7);
        Assert.AreEqual(2,b.Onboard.Count);
        Assert.IsTrue(b.NextCommand.usesVectorDirection);
        Assert.Greater(b.NextCommand.burnTime,136);
        Assert.AreNotEqual(review.Node.burnTime,b.NextCommand.burnTime);
    }

    [Test]
    public void WalkerTransferAcrossAllPlanesKeepsReferenceAndRestoresSlots()
    {
        Formation();
        var cmd=new FleetCommand {Timing=FleetTiming.Formation,Reference=craft[0],Delay=60};
        Assert.IsTrue(cmd.Preview(ctx,craft[0]).IsLeader);
        var expected=ConstellationGenerator.Generate(new ConstellationDefinition("Test",900,7100000,0,55,23,0,360,5,10,1,0,100),
            PhysicsConstants.GDouble*ctx.BodyService.CentralBody.TotalMassKilograms*1e12,10000);
        for(int i=1;i<craft.Count;i++)
        {
            var b=craft[i];
            var review=cmd.Preview(ctx,b);
            Assert.IsNull(review.Error,$"{i} {review.Error}");
            Assert.IsTrue(review.Node.usesVectorDirection && review.Second.usesVectorDirection);
            Assert.GreaterOrEqual(review.Node.burnTime,60);
            var end=review.Second;
            double mu=PhysicsConstants.GDouble*ctx.BodyService.CentralBody.TotalMassKilograms;
            Assert.IsTrue(KeplerPropagator.TryPropagateUniversal(expected[i].Spawn.Position.ToDouble3(),
                expected[i].Spawn.Velocity.ToDouble3(),mu,end.predictedBurnEndTime,out var p,out var v));
            Assert.Less(math.distance(p,end.predictedPostBurnPosition),.08);
            Assert.Less(math.distance(v,end.predictedPostBurnVelocity),.00008);
        }
    }

    [TestCase(7100000,0,55)]
    [TestCase(8000000,.08,56)]
    [TestCase(7000000,0,55)]
    public void FlyFormationTransferAndRestoreVectorOrders(double axis,double ecc,double tilt)
    {
        var def=Formation(axis,ecc,tilt);
        var b=craft[13];
        var cmd=new FleetCommand {Timing=FleetTiming.Formation,Reference=craft[0],Delay=60};
        var review=cmd.Preview(ctx,b);
        Assert.IsNull(review.Error,review.Error);
        Assert.IsTrue(cmd.Apply(ctx,review));
        var saved=ScenarioSnapshot.CaptureOrders(b);
        Assert.IsNotNull(saved[0].vector);
        b.Onboard.CancelAll();
        ScenarioSnapshot.RestoreOrders(b, saved);
        Assert.IsTrue(b.NextCommand.usesVectorDirection);
        foreach(var other in craft.Where(x=>x!=b && x!=craft[0])) ctx.BodyService.Deregister(other);
        b.radius=craft[0].radius=.0001f;
        int until=(int)System.Math.Ceiling(review.Second.predictedBurnEndTime)+1;
        for(int i=0;i<until;i++) ctx.BodyService.AdvancePhysics(1);
        Assert.AreEqual(0,b.Onboard.Count);
        var target=new FormationTransfer(craft[0],b,ctx.BodyService.CentralBody,until,def);
        Assert.IsTrue(target.Target(until,out var p,out var v));
        Assert.Less(math.distance(p,b.state.position),.1);
        Assert.Less(math.distance(v,b.state.velocity),.0001);
    }

    [Test]
    public void ReferenceTransferSchedulesBothBurnsAndLeavesLeaderAlone()
    {
        Circular(craft[0],710);
        Circular(craft[1],700);
        var cmd=new FleetCommand { Timing=FleetTiming.Reference,Reference=craft[0],Delay=1 };
        Assert.IsNotNull(cmd.Preview(ctx,craft[0]).Error);
        var review=cmd.Preview(ctx,craft[1]);
        Assert.IsNull(review.Error,review.Error);
        Assert.Greater(review.Second.burnTime,review.Node.burnTime+review.Node.duration);
        Assert.IsTrue(cmd.Apply(ctx,review));
        Assert.AreEqual(2,craft[1].Onboard.Count);
        Assert.AreEqual(0,craft[0].Onboard.Count);
    }

    [TestCase(700,800)]
    [TestCase(800,700)]
    public void LargeReferenceTransfer(double from,double to)
    {
        Circular(craft[0],to);
        var b=craft[1];
        Circular(b,from,.4);
        b.TrySetUnlimitedPropellant(true);
        b.TryConfigurePropulsion(1000,350);
        var cmd=new FleetCommand { Timing=FleetTiming.Reference,Reference=craft[0],Delay=60 };
        var review=cmd.Preview(ctx,b);
        Assert.IsNull(review.Error,review.Error);
        Assert.GreaterOrEqual(review.Node.burnTime,60);
        var end=review.Second;
        var earth=ctx.BodyService.CentralBody;
        var orbit=OrbitalCalculations.CalculateOrbitalParameters(earth.TotalMassKilograms,
            earth.state.position,end.predictedPostBurnPosition,end.predictedPostBurnVelocity);
        Assert.AreEqual(to,orbit.apogeeRadius,.1);
        Assert.AreEqual(to,orbit.perigeeRadius,.1);
        Assert.IsTrue(cmd.Apply(ctx,review));
        foreach(var other in craft.Skip(2)) ctx.BodyService.Deregister(other);
        b.radius=craft[0].radius=.0001f;
        double until=end.predictedBurnEndTime+1;
        for(int step=0;step<until;step++) ctx.BodyService.AdvancePhysics(1);
        Assert.AreEqual(0,b.Onboard.Count);
        var flown=OrbitalCalculations.CalculateOrbitalParameters(earth.TotalMassKilograms,
            earth.state.position,b.state.position,b.state.velocity);
        Assert.AreEqual(to,flown.apogeeRadius,.1);
        Assert.AreEqual(to,flown.perigeeRadius,.1);
    }

    [Test]
    public void FiniteFuelAltitudeTransferToEllipticalReference()
    {
        var b=craft[1];
        Circular(craft[0],750);
        craft[0].state.velocity*=math.sqrt(2-750d/800d);
        Circular(b,700,.5);
        b.TrySetMassesKilograms(600,400);
        b.TrySetUnlimitedPropellant(false);
        b.state.velocity=new double3(b.state.velocity.x,b.state.velocity.z,0);
        b.state.position=new double3(b.state.position.x,b.state.position.z,0);
        var cmd=new FleetCommand {Timing=FleetTiming.ReferenceAltitude,Reference=craft[0],Delay=60};
        var result=cmd.Preview(ctx,b);
        Assert.IsNull(result.Error,result.Error);
        Assert.Greater(result.Fuel,0);
        var last=result.Second;
        var earth=ctx.BodyService.CentralBody;
        var orbit=OrbitalCalculations.CalculateOrbitalParameters(earth.TotalMassKilograms,
            earth.state.position,last.predictedPostBurnPosition,last.predictedPostBurnVelocity);
        Assert.AreEqual(750,orbit.perigeeRadius,.1);
        Assert.AreEqual(850,orbit.apogeeRadius,.1);
    }

    [Test]
    public void AltitudeMatchPreservesDifferentPlanesAndLeavesLeaderAlone()
    {
        Circular(craft[0],800);
        for(int i=1;i<craft.Count;i++)
        {
            var b=craft[i];
            Circular(b,700);
            b.TryConfigurePropulsion(10000,350);
            b.TrySetUnlimitedPropellant(true);
            double angle=i*.055;
            b.state.velocity=math.length(b.state.velocity)*new double3(0,math.sin(angle),math.cos(angle));
        }
        var strict=new FleetCommand {Timing=FleetTiming.Reference,Reference=craft[0],Delay=60};
        Assert.IsNotNull(strict.Preview(ctx,craft[1]).Error);
        map.OpenFleet();
        Click("Select matches");
        Click("Choose command (50)");
        Click("Match reference orbit");
        for(int i=0;i<60;i++) map.TickFleet();
        Assert.IsTrue(root.GetComponentsInChildren<TMP_Text>().Any(t=>t.text.Contains("0 blocked") && t.text.Contains("1 reference")));
        Click("Confirm for 49 ready spacecraft");
        Assert.AreEqual(0,craft[0].Onboard.Count);
        foreach(var b in craft.Skip(1))
        {
            var last=b.Onboard.Last();
            var h=math.normalize(math.cross(b.state.position,b.state.velocity));
            var next=math.normalize(math.cross(last.predictedPostBurnPosition,last.predictedPostBurnVelocity));
            Assert.Greater(math.dot(h,next),.9999999);
            Assert.AreEqual(800,math.length(last.predictedPostBurnPosition),.1);
        }
    }

    private FleetCommand.Review Schedule(NBody b,double delay,double seconds,BurnType type)
    {
        var cmd=new FleetCommand {Delay=delay,Amount=seconds,ByDuration=true,Direction=type};
        var review=cmd.Preview(ctx,b);
        Assert.IsNull(review.Error);
        Assert.IsTrue(cmd.Apply(ctx,review));
        return review;
    }

    [TestCase(0.02f)]
    [TestCase(4f)]
    public void ConcurrentUntrackedBurnsMatchNativePreview(float step)
    {
        var a=craft[0];
        var b=craft[1];
        foreach(var other in craft.Skip(2)) ctx.BodyService.Deregister(other);
        b.state.position=new double3(-700,0,0);
        b.state.velocity=new double3(0,0,-.76);
        foreach(var sat in new[]{a,b})
        {
            sat.radius=.0001f;
            sat.dragCoefficient=0;
            Assert.IsTrue(sat.TrySetMassesKilograms(600,400));
            Assert.IsTrue(sat.TryConfigurePropulsion(10000,350));
            Assert.IsTrue(sat.TrySetUnlimitedPropellant(false));
        }
        var first=Schedule(a,.12,.48,BurnType.Prograde);
        var second=Schedule(b,.25,.61,BurnType.Normal);
        var last=Schedule(a,1.11,.37,BurnType.Retrograde);
        Assert.IsFalse(a.TrySetUnlimitedPropellant(true));
        for (int i=0;i<Mathf.RoundToInt(4/step);i++) ctx.BodyService.AdvancePhysics(step);
        Assert.AreEqual(4,ctx.BodyRuntimeCoordinator.SimulationTimeSeconds,1e-5);
        Assert.AreEqual(0,a.Onboard.Count+b.Onboard.Count);
        Assert.AreEqual(first.Cost+last.Cost,a.DeliveredDeltaVMetersPerSecond,1e-4);
        Assert.AreEqual(second.Cost,b.DeliveredDeltaVMetersPerSecond,1e-4);
        Assert.AreEqual(last.Node.predictedPostBurnFuelKg,a.FuelMassKilograms,1e-5);
        Assert.AreEqual(second.Node.predictedPostBurnFuelKg,b.FuelMassKilograms,1e-5);
        Assert.IsFalse(a.isThrusting || b.isThrusting);
        Assert.IsTrue(math.abs(b.state.velocity.y)>.0001);
    }

    [TestCase(500,-1,false)]
    [TestCase(2500,7,false)]
    [TestCase(2500,2,true)]
    public void StaggeredAntiNormalBurnsMatchEachAscendingNodePreview(int warp,int tracked,bool perturbed)
    {
        ctx.EnableJ2=perturbed;
        ctx.DisableDrag=!perturbed;
        if (tracked>=0)
        {
            TrackFirst();
            ctx.ManeuverNodeManager.trajectoryRenderer.trackedBody=craft[tracked];
            ctx.CameraController.TrackBody(craft[tracked]);
        }
        var def=new ConstellationDefinition("Test",900,7000000,0,52,0,0,360,5,10,1,0,100);
        double mu=PhysicsConstants.GDouble*ctx.BodyService.CentralBody.TotalMassKilograms;
        var initial=ConstellationGenerator.Generate(def,mu*1e12,10000);
        var command=new FleetCommand {Timing=FleetTiming.Ascending,Direction=BurnType.AntiNormal,
            Delay=60,ByDuration=true,Amount=10.123};
        var nodes=new List<ManeuverNode>();
        for (int i=0;i<craft.Count;i++)
        {
            var b=craft[i];
            b.radius=.0001f;
            b.dragCoefficient=perturbed ? 2.2f : 0;
            Assert.IsTrue(b.TrySetDragAreaSquareMeters(4));
            Assert.IsTrue(b.TrySetMassesKilograms(900,100));
            Assert.IsTrue(b.TryConfigurePropulsion(10000,350));
            Assert.IsTrue(b.TrySetUnlimitedPropellant(false));
            b.state.position=initial[i].Spawn.Position.ToDouble3();
            b.state.velocity=initial[i].Spawn.Velocity.ToDouble3();
            var review=command.Preview(ctx,b);
            Assert.IsNull(review.Error,review.Error);
            Assert.IsTrue(command.Apply(ctx,review));
            nodes.Add(review.Node);
        }
        if (tracked>=0) Assert.AreSame(nodes[tracked],ctx.ManeuverNodeManager.CurrentNode);
        float dt=warp*BodyRuntimeCoordinator.BaseSimulationStep;
        for (int i=0;i<Mathf.RoundToInt(6000/dt);i++) ctx.BodyService.AdvancePhysics(dt);
        Assert.AreEqual(6000,ctx.BodyRuntimeCoordinator.SimulationTimeSeconds,1e-6);
        Assert.IsFalse(ctx.ManeuverNodeManager.HasNode);
        foreach (var node in nodes)
        {
            var b=node.targetBody;
            Assert.IsNull(b.NextCommand,b.name);
            Assert.AreEqual(node.predictedPostBurnFuelKg,b.FuelMassKilograms,1e-6,b.name);
            Assert.AreEqual(node.predictedPropulsiveDeltaVMetersPerSecond,b.DeliveredDeltaVMetersPerSecond,1e-4,b.name);
            var coast=new CoastPath(node.predictedPostBurnPosition,node.predictedPostBurnVelocity,b);
            Assert.IsTrue(coast.At(mu,6000-node.predictedBurnEndTime,out var p,out var v));
            Assert.Less(math.distance(p,b.state.position)*SimulationUnits.MetersPerUnit,.1,b.name);
            Assert.Less(math.distance(v,b.state.velocity)*SimulationUnits.MetersPerUnit,.0001,b.name);
        }
    }

    [TestCase(false)]
    [TestCase(true)]
    public void CoastingPairStillCollidesDuringAnotherSpacecraftsBurn(bool tracked)
    {
        foreach (var other in craft.Skip(3)) ctx.BodyService.Deregister(other);
        if (tracked) TrackFirst();
        Circular(craft[0],700);
        Schedule(craft[0],.1,5,BurnType.AntiNormal);
        for (int i=1;i<=2;i++)
        {
            var b=craft[i];
            Circular(b,800);
            b.radius=.001f;
            b.state.position.z=i==1 ? -1 : 1;
            b.state.velocity.z=i==1 ? .75 : -.75;
        }
        int impacts=0;
        ctx.BodyRuntimeCoordinator.SatellitesCollided+=(a,b,position)=>impacts++;
        ctx.BodyService.AdvancePhysics(10);
        Assert.AreEqual(1,impacts);
        Assert.Greater(craft[0].DeliveredDeltaVMetersPerSecond,0);
    }

    [Test]
    public void FleetScreenSchedulesAndFiresEveryMemberWithOneTracked()
    {
        var renderer=root.AddComponent<TrajectoryRenderer>();
        renderer.trackedBody=craft[0];
        ctx.ManeuverNodeManager.trajectoryRenderer=renderer;
        var template=new GameObject("Test exhaust").AddComponent<ParticleSystem>();
        ctx.ThrustController.thrustParticles=template;
        ctx.ThrustController.Initialize(ctx);
        try
        {
            for (int i=0;i<craft.Count;i++)
            {
                var sat=craft[i];
                double angle=2*math.PI*i/craft.Count;
                sat.state.position=700*new double3(math.cos(angle),0,math.sin(angle));
                sat.state.velocity=.76*new double3(-math.sin(angle),0,math.cos(angle));
                sat.radius=.0001f;
                sat.dragCoefficient=0;
                sat.TrySetMassesKilograms(900,100);
                sat.TryConfigurePropulsion(1000,350);
                sat.TrySetUnlimitedPropellant(false);
            }
            map.OpenFleet();
            Click("Select matches");
            Click("Choose command (50)");
            Click("Schedule maneuver");
            Click("Prograde");
            var inputs=root.GetComponentsInChildren<TMP_InputField>();
            inputs.Single(f=>f.name=="Command input 0").text="2";
            inputs.Single(f=>f.name=="Command input 1").text="5";
            inputs.Single(f=>f.name=="Command input 1").onEndEdit.Invoke("5");
            for(int i=0;i<50;i++) map.TickFleet();
            Click("Confirm for 50 ready spacecraft");
            Assert.AreSame(craft[0],ctx.ManeuverNodeManager.CurrentNode.targetBody);
            Assert.AreEqual(50,craft.Count(b=>b.NextCommand!=null));
            Click("Close   [F]");
            var overlay=root.AddComponent<ConstellationTrajectoryOverlay>();
            for(int i=1;i<craft.Count;i++) overlay.Refresh(i-1,craft[i],ctx.BodyService.CentralBody);
            var lines=root.GetComponentsInChildren<ProceduralLineRenderer>()
                .Where(line=>line.name.StartsWith("Constellation orbit")).ToArray();
            Assert.AreEqual(49,lines.Length);
            var initial=lines.Select(line=>line.GetWorldPointsCopy().Max(p=>p.magnitude)).ToArray();
            ctx.BodyService.AdvancePhysics(3);
            Assert.AreEqual(50,craft.Count(b=>b.isThrusting));
            Assert.AreEqual(50,craft.Count(b=>b.RecentImpulse));
            var batch=ctx.Journal.Records.Single();
            Assert.AreEqual(50,batch.results.Count(r=>r.state==FleetState.Executing));
            ctx.BodyService.AdvancePhysics(6);
            for(int i=1;i<craft.Count;i++)
            {
                overlay.Refresh(i-1,craft[i],ctx.BodyService.CentralBody);
                Assert.Greater(lines[i-1].GetWorldPointsCopy().Max(p=>p.magnitude),initial[i-1]+.1f);
            }
            foreach(var b in craft)
            {
                Assert.That(b.DeliveredDeltaVMetersPerSecond,Is.EqualTo(5).Within(.001),b.name);
                Assert.Less(b.FuelMassKilograms,100,b.name);
                var outcome=ctx.Journal.Find(batch.id,b.ScenarioId);
                Assert.AreEqual(FleetState.Verified,outcome.state,b.name);
                Assert.AreEqual(5,outcome.actual,.001);
                StringAssert.Contains($"{5.0:N3} m/s delivered",b.Onboard.History.Last(),b.name);
                Assert.IsNull(b.NextCommand,b.name);
            }
        }
        finally { if (template) Object.DestroyImmediate(template.gameObject); }
    }

    [Test]
    public void ForegroundAndOnboardBurnTogetherAtHighWarp()
    {
        var a=craft[0];
        var b=craft[1];
        foreach(var other in craft.Skip(2)) ctx.BodyService.Deregister(other);
        b.state.position=new double3(-700,0,0);
        b.state.velocity=new double3(0,0,-.76);
        ctx.ThrustController.thrustParticles=root.AddComponent<ParticleSystem>();
        ctx.ThrustController.Initialize(ctx);
        foreach(var sat in new[]{a,b})
        {
            sat.radius=.0001f;
            sat.dragCoefficient=0;
            sat.TrySetMassesKilograms(600,400);
            sat.TryConfigurePropulsion(10000,350);
        }
        Schedule(a,.15,.3,BurnType.Prograde);
        Schedule(b,.1,.6,BurnType.Retrograde);
        var change=typeof(ManeuverNodeManager).GetMethod("OnTrackedBodyChanged",
            System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic);
        change.Invoke(ctx.ManeuverNodeManager,new object[]{null,a});
        ctx.BodyService.AdvancePhysics(3);
        Assert.AreEqual(3,a.DeliveredDeltaVMetersPerSecond,1e-4);
        Assert.AreEqual(6,b.DeliveredDeltaVMetersPerSecond,1e-4);
        Assert.AreEqual(3,ctx.BodyRuntimeCoordinator.SimulationTimeSeconds,1e-5);
        Assert.IsFalse(ctx.ManeuverNodeManager.HasNode);
        Assert.IsNull(b.NextCommand);
    }

    [Test]
    public void DeltaVReviewUsesIndividualMassAndRejectsOverlapAndStaleConfirmation()
    {
        var a=craft[0];
        var b=craft[1];
        a.TrySetMassesKilograms(900,100);
        b.TrySetMassesKilograms(400,100);
        a.TryConfigurePropulsion(1000,350);
        b.TryConfigurePropulsion(1000,350);
        var cmd=new FleetCommand {Delay=5,Amount=1};
        var one=cmd.Preview(ctx,a);
        var two=cmd.Preview(ctx,b);
        Assert.AreEqual(1,one.Node.duration,1e-5);
        Assert.AreEqual(.5,two.Node.duration,1e-5);
        Assert.IsTrue(cmd.Apply(ctx,one));
        Assert.IsFalse(cmd.Apply(ctx,one));
        Assert.IsNotNull(cmd.Preview(ctx,a).Error);
        ctx.BodyRuntimeCoordinator.AdvanceSimulation(.02f);
        Assert.IsFalse(cmd.Apply(ctx,two));
        ctx.BodyService.Deregister(a);
        Assert.IsNull(a.NextCommand);
    }

    [Test]
    public void SwitchingBodiesKeepsCommandsOnTheirSpacecraftAndCancellationIsLocal()
    {
        var a=craft[0];
        var b=craft[1];
        foreach(var sat in new[]{a,b}) sat.TrySetMassesKilograms(600,400);
        var first=Schedule(a,30,.2,BurnType.Prograde);
        var second=Schedule(b,30,.2,BurnType.Retrograde);
        var change=typeof(ManeuverNodeManager).GetMethod("OnTrackedBodyChanged",
            System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic);
        var manager=ctx.ManeuverNodeManager;
        change.Invoke(manager,new object[]{null,a});
        Assert.AreSame(first.Node,manager.CurrentNode);
        Assert.AreSame(first.Node,a.NextCommand);
        change.Invoke(manager,new object[]{a,b});
        Assert.AreSame(second.Node,manager.CurrentNode);
        Assert.AreSame(first.Node,a.NextCommand);
        manager.CancelFor(b);
        Assert.IsNull(manager.CurrentNode);
        change.Invoke(manager,new object[]{b,a});
        Assert.AreSame(first.Node,manager.CurrentNode);
        Assert.AreEqual(1,a.Onboard.Count);
        Assert.AreSame(first.Node,a.NextCommand);
    }

    [Test]
    public void GroundControlQueuesOfflineAndDeliversOnceAfterContact()
    {
        PrepareNetwork(1);
        var b=craft[0];
        map.OpenFleet();
        Click("Choose command");
        Click("Schedule maneuver");
        Click("Prograde");
        Click("Burn timing   /   Upon receipt");
        Click("Fixed time");
        Click("Queue 1 for upload");
        Assert.AreEqual(7,CaptureSettings().fleet.tab);
        Assert.IsNull(b.NextCommand);
        Click("Close   [F]");
        ctx.BodyService.AdvancePhysics(2);
        Assert.Zero(ctx.Uplinks.First(b).Data.progress);
        AddSite();
        ctx.BodyService.AdvancePhysics(3);
        var settings=CaptureSettings();
        Assert.AreEqual(3,settings.outbox[0].progress);
        Assert.AreEqual(1,settings.outbox[0].station);
        LoadSettings(settings,craft.ToDictionary(c=>c.ScenarioId));
        ctx.BodyService.AdvancePhysics(3);
        Assert.AreEqual(3,settings.outbox[0].progress);
        Assert.IsNull(ctx.Uplinks.First(b));
        Assert.AreEqual(1,b.Onboard.Count);
        Assert.AreEqual(60,b.NextCommand.burnTime);
        ClearSites();
        ctx.BodyService.AdvancePhysics(61);
        Assert.IsNull(b.NextCommand);
        Assert.AreEqual(1,b.DeliveredDeltaVMetersPerSecond,.001);
    }

    [Test]
    public void HighWarpFindsAnUplinkDuringAnApproachingPass()
    {
        PrepareNetwork(1);
        var b=craft[0];
        Circular(b,700,-.55);
        AddSite();
        Schedule(b,250,1,BurnType.Prograde);
        ctx.BodyService.AdvancePhysics(1);
        Assert.Zero(ctx.Uplinks.First(b).Data.progress);
        ctx.BodyService.AdvancePhysics(269);
        Assert.IsNull(b.NextCommand);
        Assert.Greater(b.DeliveredDeltaVMetersPerSecond,0);
        Assert.IsTrue(b.Onboard.History.Any(s=>s.Contains("acknowledged")));
    }

    [Test]
    public void EngineAndPointingWaitForAcknowledgement()
    {
        PrepareNetwork(2);
        var engine=new FleetCommand {Action=FleetCommand.Kind.Engine,Amount=251,Isp=330,Scale=1};
        var point=new FleetCommand {Action=FleetCommand.Kind.Point,Pointing=AttitudeController.PointingMode.Nadir};
        var attitude=craft[1].GetComponent<AttitudeController>();
        Assert.IsTrue(engine.Apply(ctx,engine.Preview(ctx,craft[0])));
        Assert.IsTrue(point.Apply(ctx,point.Preview(ctx,craft[1])));
        AddSite();
        ctx.BodyService.AdvancePhysics(5);
        Assert.AreNotEqual(251,craft[0].EngineThrustNewtons);
        ctx.BodyService.AdvancePhysics(1);
        Assert.AreEqual(251,craft[0].EngineThrustNewtons);
        Assert.AreNotEqual(point.Pointing,attitude.mode);
        ctx.BodyService.AdvancePhysics(6);
        Assert.AreEqual(point.Pointing,attitude.mode);
    }

    [Test]
    public void SingleTickBurnPublishesBothTransitionsWithoutControllerOrEditor()
    {
        PrepareNetwork(1);
        ctx.GroundControl=false;
        var b=craft[0];
        var command=Schedule(b,1,.125,BurnType.Normal).Node;
        var changes=new List<bool>();
        b.ThrustChanged+=craftBody=>changes.Add(craftBody.isThrusting);
        int completions=0;
        b.Onboard.Completed+=finished=>{Assert.AreSame(command,finished); completions++;};
        ctx.ThrustController=null;
        ctx.ManeuverNodeManager=null;
        ctx.BodyService.AdvancePhysics(3);
        CollectionAssert.AreEqual(new[]{true,false},changes);
        Assert.AreEqual(1,completions);
        Assert.AreEqual(command.predictedPropulsiveDeltaVMetersPerSecond,b.DeliveredDeltaVMetersPerSecond,.0001);
        Assert.Greater(b.DeliveredDeltaVMetersPerSecond,0);
        Assert.IsNull(b.NextCommand);
        Assert.False(ctx.BodyRuntimeCoordinator.AnySpacecraftThrusting);
    }

    [Test]
    public void UploadAndSaveShareBurnParametersButOnlySaveRestoresExecution()
    {
        var b=craft[0];
        var n=new ManeuverNode {targetBody=b, isFinalized=true, burnTime=21.125, duration=2.75,
            usesVectorDirection=true, vectorDirectionWorld=Vector3.up, burnType=BurnType.Normal,
            predictedPropulsiveDeltaVMetersPerSecond=7, pinnedWorldPosition=Vector3.right*700,
            batch="batch", leg=1, moreInBatch=true, deliveredMps=2};
        b.Onboard.Schedule(n);
        var upload=ScenarioPlan.ManualNode(b,ScenarioPlan.Command.FromManeuver(n));
        var saved=ScenarioPlan.ManualNode(b,ScenarioSnapshot.CaptureOrders(b).Single());
        foreach (var restored in new[] {upload,saved})
        {
            Assert.AreEqual(n.burnTime,restored.burnTime);
            Assert.AreEqual(n.duration,restored.duration);
            Assert.AreEqual(n.burnType,restored.burnType);
            Assert.True(restored.usesVectorDirection);
            Assert.AreEqual(n.vectorDirectionWorld,restored.vectorDirectionWorld);
            Assert.AreEqual(n.predictedPropulsiveDeltaVMetersPerSecond,restored.predictedPropulsiveDeltaVMetersPerSecond);
            Assert.AreEqual(n.pinnedWorldPosition,restored.pinnedWorldPosition);
        }
        Assert.IsNull(upload.batch);
        Assert.AreEqual(0,upload.leg);
        Assert.False(upload.moreInBatch);
        Assert.AreEqual(0,upload.deliveredMps);
        Assert.AreEqual(n.batch,saved.batch);
        Assert.AreEqual(n.leg,saved.leg);
        Assert.True(saved.moreInBatch);
        Assert.AreEqual(n.deliveredMps,saved.deliveredMps);
    }

    [Test]
    public void OnlySelectedBurnDrivesEffectsAndBackgroundBurnStillBlocksSaving()
    {
        PrepareNetwork(2);
        ctx.GroundControl=false;
        TrackFirst();
        var manager=ctx.ManeuverNodeManager;
        var renderer=manager.trajectoryRenderer;
        renderer.TrackedBodyChanged+=manager.OnTrackedBodyChanged;
        var runtime=ctx.BodyRuntimeCoordinator;
        var thrust=ctx.ThrustController;
        var a=craft[0];
        var b=craft[1];
        Schedule(a,1,4,BurnType.Prograde);
        Schedule(b,1,2,BurnType.Retrograde);
        ctx.BodyService.AdvancePhysics(1.5f);
        Assert.True(a.IsExecutingScheduledBurn && b.IsExecutingScheduledBurn);
        Assert.True(runtime.IsTrackedBurnInProgress && runtime.AnySpacecraftThrusting);
        Assert.True(thrust.IsShowingScheduledBurn);
        thrust.StopManualThrustAndEffects();
        Assert.False(thrust.IsPresentingThrust);
        Assert.True(runtime.IsTrackedBurnInProgress && a.isThrusting);
        renderer.SetTrackedBody(b);
        Assert.True(thrust.IsShowingScheduledBurn);
        ctx.BodyService.AdvancePhysics(2);
        Assert.False(thrust.IsPresentingThrust || runtime.IsTrackedBurnInProgress);
        Assert.False(b.isThrusting);
        Assert.True(a.isThrusting && runtime.AnySpacecraftThrusting);
        Assert.Throws<System.InvalidOperationException>(()=>ScenarioPlan.Capture(manager));
        renderer.SetTrackedBody(a);
        Assert.True(thrust.IsShowingScheduledBurn);
        manager.CancelFor(a);
        Assert.False(runtime.AnySpacecraftThrusting || thrust.IsPresentingThrust);
        Assert.IsNull(ScenarioPlan.Capture(manager));
    }

    [Test]
    public void SelectionOnlyChangesTheViewOfAnExistingPlan()
    {
        PrepareNetwork(2);
        ctx.GroundControl=false;
        TrackFirst();
        var manager=ctx.ManeuverNodeManager;
        var renderer=manager.trajectoryRenderer;
        renderer.TrackedBodyChanged+=manager.OnTrackedBodyChanged;
        var a=craft[0];
        var b=craft[1];
        var first=Schedule(a,10,.4,BurnType.Normal).Node;
        var last=Schedule(a,20,.2,BurnType.Prograde).Node;
        var other=Schedule(b,30,1,BurnType.RadialOut).Node;
        var history=a.Onboard.History.ToArray();
        for(int i=0;i<25;i++)
        {
            renderer.SetTrackedBody(b);
            Assert.AreSame(other,manager.CurrentNode);
            renderer.SetTrackedBody(null);
            Assert.IsFalse(manager.HasNode);
            renderer.SetTrackedBody(a);
            Assert.AreSame(first,manager.CurrentNode);
            Assert.AreEqual(2,a.Onboard.Count);
            CollectionAssert.AreEqual(new[]{first,last},a.Onboard);
            Assert.AreSame(other,b.NextCommand);
        }
        CollectionAssert.AreEqual(history,a.Onboard.History);
        Assert.False(a.CanEditFlightConfiguration);
        manager.CancelFor(b);
        Assert.AreSame(first,manager.CurrentNode);
        Assert.IsNull(b.NextCommand);
        Assert.AreEqual(2,ScenarioPlan.Capture(manager).burns.Length);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void RapidWarpAndTrackingChangesMatchSteadyFlightAndFixedUploads(bool j2)
    {
        PrepareNetwork(2);
        AddSite();
        TrackFirst();
        ctx.EnableJ2=j2;
        var manager=ctx.ManeuverNodeManager;
        var renderer=manager.trajectoryRenderer;
        renderer.TrackedBodyChanged+=manager.OnTrackedBodyChanged;
        var clock=ctx.BodyRuntimeCoordinator;
        var b=craft[0];
        Assert.True(b.TryConfigurePropulsion(10000,300));
        Assert.True(b.TrySetUnlimitedPropellant(false));
        var start=b.state;
        var neighbor=craft[1].state;
        var rates=new[]{1f,4f,30f,100f,2f,2500f,.5f,10f};
        float scale=Time.timeScale, fixedDt=Time.fixedDeltaTime;
        (double3 p,double3 v,double fuel,double dv) Fly(bool switching,bool upload)
        {
            clock.RestoreClock(0,0);
            ctx.GroundControl=upload;
            b.state=start;
            craft[1].state=neighbor;
            b.cumulativeDeltaVUsed=0;
            Assert.True(b.TrySetFuelMassKilograms(100));
            renderer.SetTrackedBody(b);
            Schedule(b,20.113,.731,BurnType.Prograde);
            Schedule(b,23.897,.235,BurnType.Normal);
            var last=Schedule(b,31.4,.159,BurnType.RadialIn).Node;
            int changes=0;
            void AdvanceTo(double end)
            {
                while (clock.SimulationTimeSeconds<end-1e-9)
                {
                    if (switching)
                    {
                        // Include many slider events between simulation ticks.
                        for(int i=0;i<13;i++) ctx.TimeController.SetTimeScale(rates[changes++%rates.Length]);
                    }
                    else ctx.TimeController.SetTimeScale(1);
                    ctx.BodyService.AdvancePhysics((float)math.min(ctx.TimeController.SimulationStepSeconds,end-clock.SimulationTimeSeconds));
                }
            }
            AdvanceTo(20.3);
            Assert.True(b.isThrusting);
            if (switching)
            {
                renderer.SetTrackedBody(craft[1]);
                Assert.True(b.isThrusting);
                Assert.False(ctx.ThrustController.IsShowingScheduledBurn);
            }
            AdvanceTo(24);
            if (switching)
            {
                renderer.SetTrackedBody(b);
                Assert.True(ctx.ThrustController.IsShowingScheduledBurn);
            }
            AdvanceTo(31.559);
            Assert.IsEmpty(b.Onboard);
            Assert.IsEmpty(ctx.Uplinks.Pending);
            Assert.False(ctx.ThrustController.IsShowingScheduledBurn);
            Assert.AreEqual(last.predictedPostBurnFuelKg,b.FuelMassKilograms,.00001);
            Assert.Less(math.distance(last.predictedPostBurnPosition,b.state.position)*SimulationUnits.MetersPerUnit,.1);
            Assert.Less(math.distance(last.predictedPostBurnVelocity,b.state.velocity)*SimulationUnits.MetersPerUnit,.001);
            return (b.state.position,b.state.velocity,b.FuelMassKilograms,b.DeliveredDeltaVMetersPerSecond);
        }
        try
        {
            var reference=Fly(false,false);
            foreach(bool upload in new[]{false,true})
            {
                var actual=Fly(true,upload);
                Assert.Less(math.distance(reference.p,actual.p)*SimulationUnits.MetersPerUnit,.01);
                Assert.Less(math.distance(reference.v,actual.v)*SimulationUnits.MetersPerUnit,.0001);
                Assert.AreEqual(reference.fuel,actual.fuel,.00001);
                Assert.AreEqual(reference.dv,actual.dv,.00001);
            }
        }
        finally
        {
            Time.timeScale=scale;
            Time.fixedDeltaTime=fixedDt;
        }
    }

    [Test]
    public void TrackedFixedUploadsPredictFromThePreviousCutoff()
    {
        PrepareNetwork(1);
        TrackFirst();
        var manager=ctx.ManeuverNodeManager;
        manager.previewController=root.AddComponent<ManeuverPreviewController>();
        manager.previewController.Initialize(ctx.BodyService,ctx.BodyRuntimeCoordinator,manager.trajectoryRenderer);
        var b=craft[0];
        Assert.True(b.TryConfigurePropulsion(10000,300));
        Assert.True(b.TrySetUnlimitedPropellant(false));
        Schedule(b,30,10,BurnType.Prograde);
        Schedule(b,60,10,BurnType.Prograde);
        Schedule(b,90,2,BurnType.Prograde);
        AddSite();
        ctx.BodyService.AdvancePhysics(18);

        var nodes=b.Onboard.ToArray();
        Assert.AreEqual(3,nodes.Length);
        Assert.AreSame(nodes[0],manager.CurrentNode);
        for (int i=1;i<nodes.Length;i++)
        {
            Assert.True(nodes[i].hasPredictionSeed);
            Assert.AreEqual(nodes[i-1].predictedBurnEndTime,nodes[i].predictionSeedTime);
            Assert.AreEqual(nodes[i-1].predictedPostBurnPosition,nodes[i].predictionSeedPosition);
            Assert.AreEqual(nodes[i-1].predictedPostBurnVelocity,nodes[i].predictionSeedVelocity);
            Assert.AreEqual(nodes[i-1].predictedPostBurnFuelKg,nodes[i].predictionSeedFuelKg);
        }
        Assert.AreEqual(100-22*b.FuelFlowKilogramsPerSecond,nodes[2].predictedPostBurnFuelKg,.0001);
        Assert.AreEqual(100,b.FuelMassKilograms);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void ManualForceSurvivesAnUploadBoundaryOnlyWhileInContact(bool loseContact)
    {
        PrepareNetwork(2);
        TrackFirst();
        var b=craft[0];
        Assert.True(b.TryConfigurePropulsion(10000,300));
        ctx.CameraController.TrackBody(b);
        Schedule(craft[1],30,1,BurnType.Prograde);
        AddSite();
        if (loseContact)
            EditSite(0,s=>{s.offlineFrom=6; s.offlineUntil=20;});
        ctx.BodyService.AdvancePhysics(5.875f);
        string notice = null;
        ctx.Notify = message => notice = message;
        ctx.ThrustController.StartForwardThrust();
        Assert.True(ctx.ThrustController.IsPresentingThrust);
        b.AddForce(Vector3.forward*SimulationUnits.ForceNewtonsToWorld(b.EffectiveThrustNewtons));
        ctx.BodyService.AdvancePhysics(.6f);
        Assert.AreEqual(loseContact ? 1.25 : 6,b.DeliveredDeltaVMetersPerSecond,.00001);
        Assert.AreEqual(!loseContact,ctx.ThrustController.IsPresentingThrust);
        if (loseContact) StringAssert.Contains("No ground contact", notice);
        else Assert.IsNull(notice);
        Assert.AreEqual(Vector3.zero,b.state.force);
        ctx.ThrustController.StopManualThrustAndEffects();
        ctx.BodyService.AdvancePhysics(.6f);
        Assert.AreEqual(loseContact ? 1.25 : 6,b.DeliveredDeltaVMetersPerSecond,.00001);
    }

    [Test]
    public void ConsecutiveBurnUploadsStayOrderedAcrossAcknowledgements()
    {
        PrepareNetwork(1);
        var b=craft[0];
        Schedule(b,30,1,BurnType.Prograde);
        Schedule(b,50,1,BurnType.Retrograde);
        AddSite();
        ctx.BodyService.AdvancePhysics(6);
        Assert.AreEqual(1,b.Onboard.Count);
        ctx.BodyService.AdvancePhysics(6);
        Assert.AreEqual(2,b.Onboard.Count);
        Assert.AreEqual(30,b.NextCommand.burnTime);
        ctx.BodyService.AdvancePhysics(22);
        Assert.AreEqual(50,b.NextCommand.burnTime);
    }

    private FleetCommand QueueRelative(NBody b,FleetTiming mode,double delay=0,double lifetime=0)
    {
        var cmd=new FleetCommand { Timing=mode,Delay=delay,Amount=1,ByDuration=true,Direction=BurnType.Prograde,
            Lifetime=lifetime,Batch=System.Guid.NewGuid().ToString("N") };
        var review=cmd.Preview(ctx,b);
        Assert.IsNull(review.Error);
        Assert.IsTrue(cmd.Apply(ctx,review));
        return cmd;
    }

    [Test]
    public void DefaultGroundBurnWaitsForReceiptAndSurvivesReload()
    {
        PrepareNetwork(1);
        var b=craft[0];
        map.OpenFleet();
        Click("Choose command");
        Click("Schedule maneuver");
        Click("Prograde");
        Click("Queue 1 for upload");
        Click("Close   [F]");
        ctx.BodyService.AdvancePhysics(120);
        var saved=CaptureSettings();
        Assert.AreEqual(FleetState.Waiting,saved.operations.Single().results.Single().state);
        Assert.AreEqual((int)FleetTiming.Receipt,saved.outbox.Single().timing);
        Assert.AreEqual(GroundUplinks.Never,saved.outbox[0].deadline);
        LoadSettings(saved,craft.ToDictionary(x=>x.ScenarioId));
        AddSite();
        ctx.BodyService.AdvancePhysics(5);
        Assert.IsNull(b.NextCommand);
        var row=ctx.Journal.Records.Single().results.Single();
        Assert.AreEqual(FleetState.Uploading,row.state);
        ctx.BodyService.AdvancePhysics(3);
        Assert.AreEqual(FleetState.Verified,row.state);
        Assert.AreEqual(1,row.station);
        Assert.AreEqual(FleetState.Waiting,saved.operations.Single().results.Single().state);
        Assert.IsNull(b.NextCommand);
        Assert.AreEqual(1,b.DeliveredDeltaVMetersPerSecond,.001);
        Assert.AreEqual(1,ctx.Journal.Delivered);
        Assert.AreEqual(1,ctx.Journal.Completed);
    }

    [Test]
    public void DelayRunsFromAcknowledgementAndExpiryOnlyAppliesToDelivery()
    {
        PrepareNetwork(2);
        QueueRelative(craft[0],FleetTiming.AfterReceipt,35,140);
        QueueRelative(craft[1],FleetTiming.Receipt,0,100);
        ctx.BodyService.AdvancePhysics(120);
        AddSite();
        ctx.BodyService.AdvancePhysics(8);
        Assert.AreEqual(161,craft[0].NextCommand.burnTime,.0001);
        Assert.IsNull(ctx.Uplinks.First(craft[1]));
        Assert.IsTrue(craft[1].Onboard.History.Any(s=>s.Contains("expired")));
        ctx.BodyService.AdvancePhysics(40);
        Assert.Greater(craft[0].DeliveredDeltaVMetersPerSecond,0);
        Assert.Zero(craft[1].DeliveredDeltaVMetersPerSecond);
    }

    [Test]
    public void LateReceiptFindsNextOrbitalPositionInsteadOfUsingOldPreview()
    {
        PrepareNetwork(1);
        var b=craft[0];
        Circular(b,700,-.05);
        QueueRelative(b,FleetTiming.Position);
        double preview=ctx.Uplinks.First(b).Data.burns[0].start;
        Assert.Less(preview,120);
        ctx.BodyService.AdvancePhysics(120);
        AddSite();
        ctx.BodyService.AdvancePhysics(7);
        Assert.Greater(b.NextCommand.burnTime,preview+4000);
    }

    [Test]
    public void CoordinationAccountsForContentionAndNeverRecallsDeliveredOrders()
    {
        PrepareNetwork(2);
        AddSite();
        var forecast=new UplinkForecast(ctx.Uplinks,craft.Take(2).ToArray());
        while (forecast.Step()) { }
        Assert.AreEqual(0,forecast.Missing);
        Assert.AreEqual(12,forecast.Completion);
        var cmd=new FleetCommand { Timing=FleetTiming.Coordinated,CoordinatedDelay=forecast.Completion+20,
            Amount=1,ByDuration=true,Direction=BurnType.Prograde };
        foreach (var b in craft.Take(2)) Assert.IsTrue(cmd.Apply(ctx,cmd.Preview(ctx,b)));
        ctx.BodyService.AdvancePhysics(6);
        ClearSites();
        ctx.BodyService.AdvancePhysics(30);
        Assert.Greater(craft[0].DeliveredDeltaVMetersPerSecond,0);
        Assert.Zero(craft[1].DeliveredDeltaVMetersPerSecond);
        Assert.IsTrue(craft[1].Onboard.History.Any(s=>s.Contains("expired")));
    }

    [Test]
    public void CustomExpiryAndSimultaneousControlsSubmitDifferentPolicies()
    {
        PrepareNetwork(2);
        AddSite();
        map.OpenFleet();
        Click("Choose command");
        Click("Schedule maneuver");
        Click("Prograde");
        Click("Expires   /   Never");
        Click("Custom seconds");
        var field=root.GetComponentsInChildren<TMP_InputField>().Single(f=>f.name=="Command input 3");
        field.text="125";
        field.onEndEdit.Invoke("125");
        Click("Queue 1 for upload");
        var t=ctx.Uplinks.Pending.Single();
        Assert.AreEqual(125,t.Data.deadline);
        ctx.Uplinks.Withdraw(t);
        Click("Select matches");
        Click("Choose command (2)");
        Click("Schedule maneuver");
        Click("Prograde");
        Click("Burn timing   /   Upon receipt");
        Click("Simultaneous");
        for(int i=0;i<20;i++) map.TickFleet();
        Click("Queue 2 for upload");
        Assert.AreEqual(2,ctx.Uplinks.Pending.Count);
        Assert.IsTrue(ctx.Uplinks.Pending.All(x=>x.Data.deadline==312 && !x.Data.Flexible));
    }

    [Test]
    public void ReceiptForecastModelsOneChannelAndActualOrderCanChange()
    {
        PrepareNetwork(2);
        AddSite();
        var plan=new UplinkForecast(ctx.Uplinks,craft.Take(2).ToArray());
        while (plan.Step()) { }
        var cmd=new FleetCommand {Timing=FleetTiming.Receipt,Amount=1,ByDuration=true,
            Direction=BurnType.Prograde,EstimatedReceipts=plan.Receipts};
        Assert.AreEqual(6,cmd.Preview(ctx,craft[0]).Node.burnTime);
        var second=cmd.Preview(ctx,craft[1]);
        Assert.AreEqual(12,second.Node.burnTime);
        Assert.IsTrue(cmd.Apply(ctx,second));
        ctx.BodyService.AdvancePhysics(8);
        Assert.IsNull(craft[1].NextCommand);
        Assert.Greater(craft[1].DeliveredDeltaVMetersPerSecond,0);
    }

    [Test]
    public void FlexibleQueueRebasesAfterOutage()
    {
        PrepareNetwork(1);
        var b=craft[0];
        QueueRelative(b,FleetTiming.AfterReceipt,30);
        QueueRelative(b,FleetTiming.AfterReceipt,50);
        ctx.BodyService.AdvancePhysics(120);
        AddSite();
        ctx.BodyService.AdvancePhysics(13);
        CollectionAssert.AreEqual(new double[]{156,182},b.Onboard.Select(n=>n.burnTime));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void CommunicationsPresetLocksOnlyElevationAndReturnsFromNetwork(bool inFlight)
    {
        PrepareNetwork(2);
        ctx.CameraController.TrackBody(craft[0]);
        var bodies=craft.ToDictionary(b=>b.ScenarioId);
        var stations=GroundNetwork.Preset(4);
        LoadSettings(new ScenarioData.Communications {
            stations=stations,focus=2,nextId=4,elevationDeg=89
        },bodies);
        if (inFlight) map.ToggleFlightCommunications();
        else { map.Toggle(); Click("Communications"); map.Tick(); }

        Slider Control(string name) => root.GetComponentsInChildren<Slider>().SingleOrDefault(s=>s.name==name);
        bool Locked(string angle) => root.GetComponentsInChildren<TMP_Text>().Any(t=>
            t.text.Contains(angle+"°") && t.text.Contains("Locked"));
        Assert.IsNull(Control("Minimum elevation"));
        Assert.True(Locked("10"));
        Assert.AreEqual(10,map.FootprintMask.Elevation);
        Control("Beam width").value=20;
        Assert.AreEqual(20,ctx.Uplinks.Stations.Mask.Width);
        Assert.AreEqual(89,ctx.Uplinks.Stations.Mask.Elevation);
        Click("Reset");
        Assert.AreEqual(89,ctx.Uplinks.Stations.Mask.Elevation);
        Assert.AreEqual(10,map.FootprintMask.Elevation);
        string shortcut="Edit in Network    /    "+stations[1].name;
        TMP_InputField Elevation() => root.GetComponentsInChildren<TMP_InputField>()
            .Single(f=>f.name.StartsWith("Min elevation"));
        void Return(string action)
        {
            Click(action);
            Assert.False(ctx.TimeController.IsPlanningHeld);
            Assert.AreEqual(!inFlight,map.IsOpen);
            if (!inFlight) map.Tick();
        }
        Click(shortcut);
        Assert.True(ctx.TimeController.IsPlanningHeld);
        Elevation().text="25.5";
        Return("Discard");
        Assert.True(Locked("10"));
        Click(shortcut);
        Elevation().text="25.5";
        Return("Apply network");
        Assert.True(Locked("25.5"));
        Assert.AreEqual(25.5f,map.FootprintMask.Elevation);
        Assert.AreEqual(10,ctx.Uplinks.Rule(0).Mask.Elevation);
        Control("Beam width").value=20;
        var saved=CaptureSettings();
        Assert.AreEqual(20,saved.beamDeg);
        Assert.AreEqual(89,saved.elevationDeg);
        Assert.AreEqual(25.5f,saved.stations[1].elevation);
        Click("Done");
        LoadSettings(saved,bodies);
        Assert.AreEqual(25.5f,map.FootprintMask.Elevation);
        Assert.AreEqual(89,ctx.Uplinks.Stations.Mask.Elevation);
        if (!inFlight) map.Toggle();
    }

    [Test]
    public void CommunicationsFootprintFollowsSelectedRuleAndClearingTheOverrideUnlocksTheSlider()
    {
        PrepareNetwork(2);
        var sites=GroundNetwork.Preset(4);
        sites[1].localMask=false;
        LoadSettings(new ScenarioData.Communications {
            stations=sites,focus=1,nextId=4,elevationDeg=70
        },craft.ToDictionary(b=>b.ScenarioId));
        map.Toggle();
        Click("Communications");
        map.Tick();
        var plot=root.GetComponentsInChildren<GroundTrackPlot>().Single(p=>p.name=="Tracks");
        float Limit(float angle) => new CoverageMask(180,angle).Limit(plot.Caps[plot.Selected].magnitude,plot.Radius);
        Assert.AreEqual(Limit(10),plot.Limits[plot.Selected]);
        plot.StationClicked(1,false);
        map.Tick();
        Assert.AreEqual(Limit(70),plot.Limits[plot.Selected]);
        Assert.True(root.GetComponentsInChildren<TMP_Text>().Any(t=>t.text.Contains("1 of 3 stations")));
        Slider Minimum() => root.GetComponentsInChildren<Slider>().Single(s=>s.name=="Minimum elevation");
        Minimum().value=45;
        Assert.AreEqual(45,ctx.Uplinks.Rule(1).Mask.Elevation);
        Assert.AreEqual(10,ctx.Uplinks.Rule(0).Mask.Elevation);
        plot.StationClicked(0,false);
        map.Tick();
        Click("Edit in Network    /    "+sites[0].name);
        root.GetComponentsInChildren<TMP_InputField>().Single(f=>f.name.StartsWith("Min elevation")).text="";
        Click("Apply network");
        map.Tick();
        Assert.AreEqual(45,Minimum().value);
        Assert.AreEqual(Limit(45),plot.Limits[plot.Selected]);
        Assert.False(ctx.Uplinks.Stations.HasLocalMask(0));
        Assert.AreEqual(10,ctx.Uplinks.Rule(2).Mask.Elevation);
        map.Toggle();
    }

    [TestCase(false)]
    [TestCase(true)]
    public void FitOrbitKeepsViewSelectionAndRotation(bool earth)
    {
        PrepareNetwork(1);
        var rig=new GameObject("Camera pivot");
        rig.transform.SetParent(root.transform);
        var camera=new GameObject("Camera").AddComponent<Camera>();
        camera.transform.SetParent(rig.transform);
        var movement=ctx.CameraMovement=rig.AddComponent<CameraMovement>();
        movement.cameraPivotTransform=rig.transform;
        movement.cameraTransform=camera.transform;
        movement.Initialize(ctx);
        ctx.CameraController.Initialize(ctx);
        ctx.CameraController.TrackBody(craft[0]);
        if (earth) ctx.CameraController.TrackEarth(ctx.BodyService.CentralBody);
        var mode=ctx.CameraController.Mode;
        var rotation=rig.transform.rotation=Quaternion.Euler(27,42,0);
        movement.distance=100;
        movement.FitSelectedOrbit();
        Assert.AreSame(craft[0],ctx.CameraController.CurrentBody);
        Assert.AreEqual(mode,ctx.CameraController.Mode);
        Assert.Less(Quaternion.Angle(rotation,rig.transform.rotation),.1f);
        Assert.Greater(movement.distance,700);
        Assert.GreaterOrEqual(movement.maxCameraDistance,movement.distance);

        // A long transfer extends left, where the maneuver panel would hide apogee.
        camera.aspect = 16f / 9;
        var axis = rotation * Vector3.right;
        var transfer = new OrbitalParameters(true)
        {
            semiMajorAxis = 2100, apogeeRadius = 3500, perigeeRadius = 700,
            apogeePosition = -axis * 3500, perigeePosition = axis * 700
        };
        movement.FitSelectedOrbit(planned: transfer);
        float unobstructed = movement.distance;
        var viewport = Rect.MinMaxRect(.275f, .08f, .85f, .8f);
        movement.FitSelectedOrbit(viewport, transfer);
        Assert.Greater(movement.distance, unobstructed);
        rig.transform.position = earth ? Vector3.zero : craft[0].state.position.ToVector3();
        camera.transform.localPosition = Vector3.back * movement.distance;
        Assert.IsTrue(viewport.Contains(camera.WorldToViewportPoint(transfer.apogeePosition)));
        Assert.IsTrue(viewport.Contains(camera.WorldToViewportPoint(transfer.perigeePosition)));
        Assert.AreEqual(mode, ctx.CameraController.Mode);
        Assert.Less(Quaternion.Angle(rotation, rig.transform.rotation), .1f);
    }

    [Test]
    public void SceneFuelStartsFullAndKeepsItsReferenceAfterBurnAndReregistration()
    {
        var body=craft[0];
        ctx.BodyService.Deregister(body);
        JsonUtility.FromJsonOverwrite("{\"fuelMassKg\":200}",body);
        ctx.BodyService.Register(body);
        Assert.True(body.TrySetUnlimitedPropellant(false));
        Assert.AreEqual(200,body.FuelReferenceKg);
        body.CommitFuelFromPhysics(120);
        Assert.True(body.TrySetUnlimitedPropellant(true));
        Assert.True(body.TrySetUnlimitedPropellant(false));
        ctx.BodyService.Deregister(body);
        ctx.BodyService.Register(body);
        Assert.AreEqual(120,body.FuelMassKilograms);
        Assert.AreEqual(200,body.FuelReferenceKg);
    }

    [Test]
    public void FleetSliderAcceptsClicksAcrossTheRailAndCaption()
    {
        float oldScale=Time.timeScale, oldStep=Time.fixedDeltaTime;
        try
        {
            PrepareNetwork(1);
            root.GetComponent<Canvas>().renderMode=RenderMode.ScreenSpaceOverlay;
            Canvas.ForceUpdateCanvases();
            map.OpenFleet();
            Canvas.ForceUpdateCanvases();
            var slider=root.GetComponentsInChildren<Slider>().Single(s=>s.name=="Fleet time scale");
            var rail=(RectTransform)slider.fillRect.parent;
            var hit=(RectTransform)slider.transform;
            Assert.True(slider.GetComponent<Image>().raycastTarget);
            foreach(float y in new[]{0f,26f,-18f})
            foreach(float fraction in new[]{.05f,.25f,.5f,.75f,.95f})
            {
                var position=(Vector2)rail.TransformPoint(new Vector3((fraction-.5f)*rail.rect.width,y));
                Assert.True(RectTransformUtility.RectangleContainsScreenPoint(hit,position));
                var pointer=new PointerEventData(EventSystem.current)
                {
                    position=position,
                    pointerPressRaycast=new RaycastResult { screenPosition=position },
                    button=PointerEventData.InputButton.Left
                };
                slider.OnPointerDown(pointer);
                slider.OnPointerUp(pointer);
                // At a half step either adjacent tick is equally close after the screen transform.
                float positionOnScale=Mathf.Lerp(slider.minValue,slider.maxValue,fraction);
                Assert.That(slider.value,Is.EqualTo(positionOnScale).Within(.5001f));
                Assert.AreEqual(TimeUI.WarpAt(slider.value),ctx.TimeController.ActiveTimeScale);
            }
        }
        finally { Time.timeScale=oldScale; Time.fixedDeltaTime=oldStep; }
    }

    [Test]
    public void FleetSliderUsesFlightWarpStepsAndRespectsPauseAndThrustLimit()
    {
        float oldScale=Time.timeScale, oldStep=Time.fixedDeltaTime;
        try
        {
            PrepareNetwork(1);
            ctx.TimeController.SetTimeScale(500);
            map.OpenFleet();
            var slider=root.GetComponentsInChildren<Slider>().Single(s=>s.name=="Fleet time scale");
            Assert.AreEqual(TimeUI.SliderPosition(500),slider.value);
            slider.value=TimeUI.SliderPosition(150);
            Assert.AreEqual(150,ctx.TimeController.ActiveTimeScale);
            Click("Pause");
            Assert.False(slider.interactable);
            Assert.Zero(ctx.TimeController.ActiveTimeScale);
            Click("Resume");
            Assert.AreEqual(150,ctx.TimeController.ActiveTimeScale);
            ctx.TimeController.BeginTemporaryMaxTimeScale(10);
            Click("Activity");
            Assert.AreEqual(10,slider.maxValue);
            ctx.TimeController.EndTemporaryMaxTimeScale();
            Assert.AreEqual(150,ctx.TimeController.ActiveTimeScale);
        }
        finally { Time.timeScale=oldScale; Time.fixedDeltaTime=oldStep; }
    }

    [Test]
    public void NetworkPlannerCoversTimeControlsUntilReturningToGroundTrack()
    {
        PrepareNetwork(2);
        int flightIndex=timePanel.GetSiblingIndex();
        map.OpenFleet();
        Click("Ground Track");
        var mapRoot=timePanel.parent;
        Assert.AreNotSame(root.transform,mapRoot);
        Click("Network setup");
        Click("Results");
        Assert.IsTrue(ctx.TimeController.IsPlanningHeld);
        Assert.AreSame(root.transform,timePanel.parent);
        Assert.Less(timePanel.GetSiblingIndex(),mapRoot.GetSiblingIndex());
        Click("Discard");
        Assert.AreSame(mapRoot,timePanel.parent);
        Assert.IsFalse(ctx.TimeController.IsPlanningHeld);
        Click("Network setup");
        map.Toggle();
        Assert.AreSame(root.transform,timePanel.parent);
        Assert.AreEqual(flightIndex,timePanel.GetSiblingIndex());
        Assert.IsFalse(ctx.TimeController.IsPlanningHeld);
    }

    [Test]
    public void ForecastSelectionStaysSeparateFromComparisonAndStationLimitAppliesWithDraft()
    {
        PrepareNetwork(2);
        map.OpenFleet();
        Click("Ground Track");
        Click("Network setup");
        TMP_Text Find(string prefix) => root.GetComponentsInChildren<TMP_Text>().Single(t=>t.text.StartsWith(prefix));
        Click(Find("Test group   /").text);
        Click(Find("Selected   /").text);
        Assert.IsNotNull(Find("Spacecraft in forecast"));
        Click("View results");
        Assert.IsNotNull(Find("Live network"));
        Assert.IsFalse(root.GetComponentsInChildren<TMP_Text>().Any(t=>t.text=="Draft"));
        var limit=root.GetComponentsInChildren<TMP_InputField>().Single(f=>f.name.StartsWith("Station limit"));
        limit.text="3";
        Assert.Zero(ctx.Uplinks.Stations.Budget);
        Click("Apply network");
        Assert.AreEqual(3,ctx.Uplinks.Stations.Budget);
        Assert.IsFalse(ctx.TimeController.IsPlanningHeld);
        map.Toggle();
    }

    [Test]
    public void Station_pages_stop_at_each_end_and_maintenance_fields_keep_the_scheduled_window()
    {
        PrepareNetwork(2);
        map.OpenFleet();
        Click("Ground Track");
        Click("Network setup");
        Click("Global");
        Click("Replace draft");

        Button Control(string caption) => root.GetComponentsInChildren<Button>()
            .Single(b => b.name == caption && b.transform.parent.name == "Network planner");
        TMP_InputField Field(string title) => root.GetComponentsInChildren<TMP_InputField>().Single(f => f.name == title);
        Assert.False(Control("Previous").interactable);
        Click("Next");
        Assert.False(Control("Next").interactable);
        Click("Previous");
        Click("View stations");
        Field("Starts in (minutes)").text = "10";
        Field("Duration (minutes)").text = "20";
        Click("Schedule outage");
        Assert.AreEqual("10", Field("Starts in (minutes)").text);
        Assert.AreEqual("20", Field("Duration (minutes)").text);
        Assert.Zero(map.Stations.Count);
        Click("Apply network");
        var applied = ctx.Uplinks.Stations.Capture().First();
        Assert.AreEqual(1200, applied.offlineUntil - applied.offlineFrom);
        Click("Network setup");
        Assert.AreEqual("10", Field("Starts in (minutes)").text);
        Assert.AreEqual("20", Field("Duration (minutes)").text);
        Click("Clear outage");
        Click("Discard");
        Assert.AreEqual(applied.offlineUntil, ctx.Uplinks.Stations.Capture().First().offlineUntil);
        Click("Back to Fleet");
    }

    [Test]
    public void NetworkPresetsStayInDraftUntilAppliedAndMergeDoesNotDuplicateSites()
    {
        PrepareNetwork(2);
        map.OpenFleet();
        Click("Ground Track");
        Click("Network setup");
        Click("ESA Estrack near Earth");
        Click("Replace draft");
        Assert.AreEqual(0,map.Stations.Count);
        Click("Apply network");
        Assert.AreEqual(3,map.Stations.Count);
        Assert.IsFalse(ctx.TimeController.IsPlanningHeld);
        var ids=ctx.Uplinks.Stations.Capture().Select(s=>s.id).ToArray();
        Click("Network setup");
        Click("Presets");
        Click("ESA Estrack near Earth");
        Click("Merge into draft");
        Click("Apply network");
        CollectionAssert.AreEqual(ids,ctx.Uplinks.Stations.Capture().Select(s=>s.id));
        Click("Network setup");
        Click("Presets");
        Click("Empty network");
        Click("Replace draft");
        Click("Discard");
        Assert.AreEqual(3,map.Stations.Count);
        Click("Network setup");
        Click("Disable station");
        Click("Apply network");
        Assert.AreEqual(2,ctx.Uplinks.Channels);
        Click("Back to Fleet");
    }

    [Test]
    public void TwoChannelsTransmitAtOnceAndMaintenanceHoldsProgress()
    {
        PrepareNetwork(3);
        AddSite();
        EditSite(0,s=>{s.channels=2; s.offlineFrom=3; s.offlineUntil=10;});
        foreach(var b in craft.Take(3)) Schedule(b,50,1,BurnType.Prograde);
        var plan=new UplinkForecast(ctx.Uplinks,System.Array.Empty<NBody>());
        Assert.Zero(plan.Missing);
        ctx.BodyService.AdvancePhysics(2);
        Assert.AreEqual(2,ctx.Uplinks.Pending.Count(x=>x.Data.station==1));
        ctx.BodyService.AdvancePhysics(5);
        Assert.Zero(ctx.Uplinks.Contact(craft[0]).Site);
        Assert.Zero(ctx.Uplinks.Channels);
        Assert.AreEqual(3,ctx.Uplinks.First(craft[0]).Data.progress);
        ctx.BodyService.AdvancePhysics(7);
        Assert.AreEqual(1,ctx.Uplinks.Pending.Count);
        Assert.AreEqual(2,ctx.Uplinks.Channels);
        EditSite(0,s=>s.disabled=true);
        Assert.Zero(ctx.Uplinks.Contact(craft[0]).Site);
        EditSite(0,s=>{s.disabled=false; s.localMask=true; s.elevation=89;});
        Assert.Zero(ctx.Uplinks.Contact(craft[2]).Site);
    }

    [Test]
    public void StationComparisonCountsOverlappingContactOnceAndRespectsCapacity()
    {
        PrepareNetwork(2);
        var site=GroundNetwork.Make("Alpha",0,180);
        var more=site.Copy();
        more.channels=2;
        var earth=ctx.BodyService.CentralBody;
        double mu=PhysicsConstants.GDouble*earth.TotalMassKilograms;
        CoastPath[] Paths() => craft.Take(2).Select(b=>new CoastPath(b.state.position,b.state.velocity,b)).ToArray();
        var stats=NetworkForecast.Compare(Paths(),new[]{site},new[]{more},ctx.Uplinks.Stations.Mask,earth.radius,mu,0,default,60);
        Assert.AreEqual(2,stats[0].Reached);
        Assert.Zero(stats[0].AllReachedAt);
        Assert.Zero(stats[0].AverageFirstAt);
        Assert.AreEqual(12,stats[0].Last);
        Assert.AreEqual(6,stats[0].Uploads[0].DeliveredAt);
        Assert.AreEqual(12,stats[0].Uploads[1].DeliveredAt);
        Assert.AreSame(site,stats[0].Uploads[1].Station);
        Assert.False(stats[0].Uploads[1].Busy);
        Assert.AreEqual(6,stats[1].Last);
        Assert.AreEqual(stats[0].Mean,stats[1].Mean);
        var overlap=NetworkForecast.Compare(Paths(),new[]{site},new[]{site,more},ctx.Uplinks.Stations.Mask,earth.radius,mu,0,default);
        Assert.AreEqual(overlap[0].Mean,overlap[1].Mean);
        Assert.Greater(overlap[1].Redundant,0);
        Assert.AreEqual(overlap[1].Redundant,overlap[1].Mean);
    }

    [Test]
    public void ForecastShowsTheFirstLinkEvenWhenItIsTooLateToUpload()
    {
        PrepareNetwork(1);
        Circular(craft[0],4216);
        var earth=ctx.BodyService.CentralBody;
        var paths=new[]{new CoastPath(craft[0].state.position,craft[0].state.velocity,craft[0])};
        var station=GroundNetwork.Make("Test",0,180);
        station.id=4;
        station.offlineUntil=1794;
        var later=station.Copy();
        later.offlineUntil=3600;
        var result=NetworkForecast.Compare(paths,new[]{station},new[]{later},ctx.Uplinks.Stations.Mask,
            earth.radius,PhysicsConstants.GDouble*earth.TotalMassKilograms,0,default,1800);
        Assert.AreEqual(1794,result[0].FirstAt[0],"Contact starts six seconds before the test deadline.");
        Assert.Zero(result[0].Delivered,"Finishing exactly at ignition misses the order.");
        Assert.AreEqual(3600,result[1].FirstAt[0]);
        Assert.AreSame(later,result[1].FirstStation[0]);
        Assert.AreEqual(1,result[1].Reached);
        Assert.AreEqual(3600,result[1].AllReachedAt);
        Assert.AreEqual(3600,result[1].AverageFirstAt);
        Assert.Greater(result[1].Contact[0],0);
        Assert.Zero(result[1].Delivered);
    }

    [Test]
    public void ForecastReportsMissingSpacecraftWithinOneDayAndOnlyTestsUploadsOnRequest()
    {
        PrepareNetwork(2);
        Circular(craft[0],4216);
        Circular(craft[1],4216,math.PI);
        var earth=ctx.BodyService.CentralBody;
        var paths=craft.Take(2).Select(b=>new CoastPath(b.state.position,b.state.velocity,b)).ToArray();
        var station=GroundNetwork.Make("Alpha",0,180);
        station.offlineUntil=3600;
        var hidden=station.Copy();
        hidden.offlineUntil=NetworkForecast.HorizonSeconds;
        NetworkForecast.Result[] Compare(int deadline=0) => NetworkForecast.Compare(paths,new[]{station},new[]{hidden},
            ctx.Uplinks.Stations.Mask,earth.radius,PhysicsConstants.GDouble*earth.TotalMassKilograms,0,default,deadline);

        var coverage=Compare();
        Assert.AreEqual(1,coverage[0].Reached);
        Assert.AreEqual(-1,coverage[0].AllReachedAt);
        Assert.AreEqual(3600,coverage[0].AverageFirstAt);
        Assert.AreEqual(3600,coverage[0].FirstAt[0]);
        Assert.AreEqual(-1,coverage[0].FirstAt[1]);
        Assert.IsNull(coverage[0].FirstStation[1]);
        Assert.Zero(coverage[0].Contact[1]);
        Assert.AreEqual(86400,coverage[0].Longest[1]);
        Assert.Zero(coverage[0].Delivered);
        Assert.Zero(coverage[1].Reached);
        Assert.AreEqual(-1,coverage[1].AverageFirstAt);
        Assert.AreEqual(-1,coverage[1].AllReachedAt);
        Assert.AreEqual(86400,coverage[1].Gap);
        var optional=Compare(7200);
        Assert.AreEqual(1,optional[0].Delivered);
        Assert.AreEqual(coverage[0].FirstAt[0]+6,optional[0].Uploads[0].DeliveredAt);
        CollectionAssert.AreEqual(coverage[0].FirstAt,optional[0].FirstAt);
        CollectionAssert.AreEqual(coverage[0].Contact,optional[0].Contact);
        Assert.Throws<System.ArgumentOutOfRangeException>(()=>Compare(86401));
    }

    [Test]
    public void ForecastKeepsLastStationAndUploadPriorityAcrossBatches()
    {
        PrepareNetwork(2);
        Circular(craft[0],4216);
        Circular(craft[1],4216,.01);
        var earth=ctx.BodyService.CentralBody;
        var paths=craft.Take(2).Select(b=>new CoastPath(b.state.position,b.state.velocity,b)).ToArray();
        var sites=Enumerable.Range(1,64).Select(i=>{
            var site=GroundNetwork.Make("Station "+i,0,180,disabled:i!=64);
            site.id=i;
            site.offlineUntil=714;
            return site;
        }).ToArray();
        var result=NetworkForecast.Compare(paths,sites,sites,ctx.Uplinks.Stations.Mask,earth.radius,
            PhysicsConstants.GDouble*earth.TotalMassKilograms,0,default,900)[0];
        Assert.AreEqual(714,result.AllReachedAt);
        Assert.AreEqual(714,result.First[63]);
        Assert.AreSame(sites[63],result.FirstStation[0]);
        Assert.AreEqual(720,result.Uploads[0].DeliveredAt);
        Assert.AreEqual(726,result.Uploads[1].DeliveredAt);
        Assert.AreEqual(1,result.Contended);
    }

    [Test]
    public void ForecastOnlyComparesChangesThatAffectStationService()
    {
        var live=GroundNetwork.Make("Alpha",0,180);
        var draft=live.Copy();
        draft.name="Renamed";
        Assert.True(NetworkForecast.SameLayout(new[]{live},new[]{draft}));
        draft.channels=2;
        Assert.False(NetworkForecast.SameLayout(new[]{live},new[]{draft}));
        draft.channels=1;
        draft.disabled=true;
        Assert.False(NetworkForecast.SameLayout(new[]{live},new[]{draft}));
        draft.disabled=false;
        draft.offlineUntil=3000;
        Assert.False(NetworkForecast.SameLayout(new[]{live},new[]{draft}));
    }

    [Test]
    public void ForecastDistinguishesShortLinksBusyChannelsAndMissingContact()
    {
        PrepareNetwork(2);
        var earth=ctx.BodyService.CentralBody;
        var paths=craft.Take(2).Select(b=>new CoastPath(b.state.position,b.state.velocity,b)).ToArray();
        var site=GroundNetwork.Make("Alpha",0,180);
        site.offlineFrom=7;
        site.offlineUntil=3600;
        var partial=site.Copy();
        partial.offlineFrom=3;
        NetworkForecast.Result[] Test(ScenarioData.Site a,ScenarioData.Site b) =>
            NetworkForecast.Compare(paths,new[]{a},new[]{b},ctx.Uplinks.Stations.Mask,earth.radius,
                PhysicsConstants.GDouble*earth.TotalMassKilograms,0,default,600);
        var results=Test(site,partial);
        Assert.AreEqual(1,results[0].Delivered);
        Assert.True(results[0].Uploads[1].Busy);
        Assert.AreSame(site,results[0].Uploads[1].Station);
        Assert.Zero(results[1].Delivered);
        Assert.False(results[1].Uploads[1].Busy);
        Assert.AreSame(partial,results[1].Uploads[1].Station);
        var unavailable=Test(GroundNetwork.Make("Polar",90,0),GroundNetwork.Make("Offline",0,180,disabled:true));
        Assert.True(unavailable[0].AnyOnline);
        Assert.IsNull(unavailable[0].Uploads[0].Station);
        Assert.False(unavailable[1].AnyOnline);
    }

    [Test]
    public void ApplyingNewLayoutPreservesPartialTransferAndEditedChannels()
    {
        PrepareNetwork(2);
        LoadSettings(new ScenarioData.Communications {
            requireUplink=true,stations=new[]{new ScenarioData.Site {id=8,normal=new float[]{1,0,0}}},focus=8,nextId=9
        },craft.ToDictionary(x=>x.ScenarioId));
        Schedule(craft[0],60,1,BurnType.Prograde);
        ctx.BodyService.AdvancePhysics(2);
        map.OpenFleet();
        Click("Ground Track");
        Click("Network setup");
        var field=root.GetComponentsInChildren<TMP_InputField>().Single(f=>f.name=="Channels (1-16)");
        field.text="3";
        Click("Apply network");
        Assert.AreEqual(3,ctx.Uplinks.Channels);
        Assert.AreEqual(2,ctx.Uplinks.First(craft[0]).Data.progress);
        Assert.Zero(ctx.Uplinks.First(craft[0]).Data.station);
        Click("Back to Fleet");
        Click("Close   [F]");
        ctx.BodyService.AdvancePhysics(4);
        Assert.AreEqual(1,craft[0].Onboard.Count);
    }

    [Test]
    public void PolarAndAntimeridianSitesProjectToTheCorrectHemisphere()
    {
        var polar=GroundNetwork.Make("Arctic",78,16);
        var p=GroundTrackPlot.Project(ScenarioSnapshot.Vec(polar.normal))*(360f/1536);
        Assert.AreEqual(78,p.y,.0001f);
        Assert.AreEqual(16,p.x,.0001f);
        var west=GroundNetwork.Make("West",0,-180);
        var east=GroundNetwork.Make("East",0,180);
        west.id=1; east.id=2;
        Assert.Throws<System.IO.InvalidDataException>(()=>GroundNetwork.Validate(new[]{west,east}));
    }

    [Test]
    public void ActivityFiltersExceptionsAndNeverResubmitsAPartialBurn()
    {
        PrepareNetwork(3);
        var cmd=new FleetCommand {Timing=FleetTiming.Simultaneous,Delay=60,Amount=1,Direction=BurnType.Prograde};
        var journal=ctx.Journal;
        Assert.AreEqual(3,cmd.Submit(ctx, craft.Take(3).Select(b=>cmd.Preview(ctx,b)).ToArray()));
        var tickets=ctx.Uplinks.Pending.ToArray();
        journal.Transfer(tickets[0].Data,FleetState.Onboard,6);
        var r=journal.Records.Single().results[0];
        journal.Finish(new ManeuverNode {batch=cmd.Batch,deliveredMps=r.first*.5},r.body);
        Assert.AreEqual(FleetState.Partial,r.state);
        ctx.Uplinks.Withdraw(tickets[0]);
        ctx.Uplinks.Withdraw(tickets[1]);
        ctx.BodyService.AdvancePhysics(70);
        Assert.AreEqual(FleetState.Expired,journal.Records.Single().results[2].state);
        map.OpenFleet();
        Click("Activity");
        Click("All recipients");
        Click("Needs attention (2)");
        Click("Actions for 2 craft");
        Click("Review missed burns (1)");
        Assert.IsTrue(ctx.TimeController.IsPlanningHeld);
        Assert.IsTrue(root.GetComponentsInChildren<TMP_Text>().Any(t=>t.text.Contains("1 spacecraft") && t.text.Contains("Clock held")));
        Assert.AreEqual(0,ctx.Uplinks.Pending.Count);
        Assert.AreEqual(1,journal.Records.Count);
    }

    [Test]
    public void ActivityWithdrawalDoesNotChangeAnAcknowledgedPlan()
    {
        PrepareNetwork(2);
        var cmd=new FleetCommand {Timing=FleetTiming.Simultaneous,Delay=40,Amount=1,Direction=BurnType.Prograde};
        var journal=ctx.Journal;
        Assert.AreEqual(2,cmd.Submit(ctx, craft.Take(2).Select(b=>cmd.Preview(ctx,b)).ToArray()));
        AddSite();
        ctx.BodyService.AdvancePhysics(7);
        map.OpenFleet();
        Click("Activity");
        Click("Actions for 2 craft");
        Click("Withdraw uploads (1)");
        Click("Withdraw pending uploads (1)");
        var op=journal.Records.Single();
        Assert.AreEqual(1,op.results.Count(r=>r.state==FleetState.Withdrawn));
        Assert.AreEqual(1,op.results.Count(r=>r.state==FleetState.Onboard));
        Assert.AreEqual(0,ctx.Uplinks.Pending.Count);
        ctx.BodyService.AdvancePhysics(40);
        Assert.AreEqual(1,op.results.Count(r=>r.state==FleetState.Verified));
    }

    [Test]
    public void TransferChecksEachLegAndSurvivesAnInterveningSave()
    {
        Circular(craft[0],710);
        Circular(craft[1],700);
        var cmd=new FleetCommand {Timing=FleetTiming.Reference,Reference=craft[0],Delay=1};
        var journal=ctx.Journal;
        Assert.AreEqual(1,cmd.Submit(ctx, new[]{cmd.Preview(ctx,craft[0]),cmd.Preview(ctx,craft[1])}));
        var b=craft[1];
        var result=journal.Records.Single().results.Single();
        var first=b.NextCommand;
        first.deliveredMps=result.first-.1;
        b.Onboard.Complete(first);
        Assert.AreEqual(FleetState.Onboard,result.state);
        Assert.AreEqual(1,result.completed);
        var saved=journal.Capture();
        var orders = ScenarioSnapshot.CaptureOrders(b);
        b.Onboard.CancelAll();
        journal.Restore(saved);
        ScenarioSnapshot.RestoreOrders(b, orders);
        var second = b.NextCommand;
        second.deliveredMps=result.second+.1;
        b.Onboard.Complete(second);
        b.Onboard.Complete(second);
        var actual=journal.Find(cmd.Batch,b.ScenarioId);
        Assert.AreEqual(FleetState.Partial,actual.state);
        Assert.AreEqual(2,actual.completed);
        Assert.AreEqual(result.Expected,actual.actual,.00001);
        Assert.AreEqual(FleetState.Onboard,saved.Single().results[0].state);
    }

    [Test]
    public void LiveMatrixSelectsAcrossPagesAndCancellationEndsAllBatches()
    {
        for(int i=0;i<craft.Count;i++) Circular(craft[i],700,i*.1);
        map.OpenFleet();
        Click("Activity");
        Click("View   /   Fuel");
        Click("Contact");
        Click("Actions for 50 craft");
        Click("Select in fleet (50)");
        Click("Choose command (50)");
        Click("Schedule maneuver");
        Click("Prograde");
        for(int i=0;i<60;i++) map.TickFleet();
        Click("Confirm for 50 ready spacecraft");
        var b=craft[0];
        var journal=ctx.Journal;
        var cmd=new FleetCommand {Delay=180,Amount=1,Direction=BurnType.Prograde};
        Assert.AreEqual(1,cmd.Submit(ctx, new[]{cmd.Preview(ctx,b)}));
        ctx.ManeuverNodeManager.CancelFor(b);
        Assert.AreEqual(2,journal.Records.Count);
        Assert.IsTrue(journal.Records.All(op=>journal.Find(op.id,b.ScenarioId).state==FleetState.Canceled));
        Assert.AreEqual(49,journal.Records[1].results.Count(r=>r.state==FleetState.Onboard));
    }

    private FleetCommand.Review[] SubmitBurn(FleetCommand order,int count)
    {
        order.Epoch=ctx.BodyRuntimeCoordinator.SimulationTimeSeconds;
        var reviews=craft.Take(count).Select(b=>order.Preview(ctx,b)).ToArray();
        foreach(var r in reviews) Assert.IsNull(r.Error,r.Body.name);
        Assert.AreEqual(count,order.Submit(ctx, reviews));
        return reviews;
    }

    private void TrackFirst()
    {
        var renderer=root.AddComponent<TrajectoryRenderer>();
        renderer.trackedBody=craft[0];
        ctx.ManeuverNodeManager.trajectoryRenderer=renderer;
        ctx.ThrustController.thrustParticles=root.AddComponent<ParticleSystem>();
        ctx.ThrustController.Initialize(ctx);
    }

    [TestCase(false, false)]
    [TestCase(true, false)]
    [TestCase(false, true)]
    public void ThreeBurnFleetMatchesPredictedOrbitsAtCutoff(bool singleTick,bool unevenSteps)
    {
        ctx.EnableJ2=true;
        TrackFirst();
        for(int i=0;i<craft.Count;i++)
        {
            var b=craft[i];
            Circular(b,700+5*(i/10),.62831853*(i%10));
            double angle=.2+.24*(i/10);
            double3 Tilt(double3 v)=>new(v.x,v.z*math.sin(angle),v.z*math.cos(angle));
            b.state.position=Tilt(b.state.position);
            b.state.velocity=Tilt(b.state.velocity);
            b.radius=.0001f;
            Assert.IsTrue(b.TrySetUnlimitedPropellant(false));
        }
        var sequence=new[] {
            SubmitBurn(new FleetCommand {Delay=45.125,Direction=BurnType.Prograde,Amount=3.875,ByDuration=true},50),
            SubmitBurn(new FleetCommand {Delay=256.25,Direction=BurnType.Normal,Amount=1.75,ByDuration=true},50),
            SubmitBurn(new FleetCommand {Delay=1023.625,Direction=BurnType.Retrograde,Amount=.375,ByDuration=true},50)
        };
        var earth=ctx.BodyService.CentralBody;
        double maxPosition=0,maxAltitude=0,maxInc=0,maxDv=0,maxFuel=0;
        for(int k=singleTick ? 2 : 0;k<sequence.Length;k++)
        {
            var batch=sequence[k];
            double cutoff=batch[0].Node.predictedBurnEndTime;
            if (unevenSteps)
            {
                // Cross ignition and split powered flight at a non-integral step.
                ctx.BodyService.AdvancePhysics((float)(batch[0].Node.burnTime-ctx.BodyRuntimeCoordinator.SimulationTimeSeconds+.0625));
                ctx.BodyService.AdvancePhysics(.125f);
            }
            ctx.BodyService.AdvancePhysics((float)(cutoff-ctx.BodyRuntimeCoordinator.SimulationTimeSeconds));
            Assert.AreEqual(cutoff,ctx.BodyRuntimeCoordinator.SimulationTimeSeconds,1e-9);
            for(int i=0;i<batch.Length;i++)
            {
                var review=batch[i];
                var b=review.Body;
                var n=review.Node;
                var expected=OrbitalCalculations.CalculateOrbitalParameters(earth.TotalMassKilograms,earth.state.position,
                    n.predictedPostBurnPosition,n.predictedPostBurnVelocity);
                var actual=BodyOrbit.Parameters(b,ctx.BodyService);
                Assert.IsTrue(expected.isValid && actual.isValid,b.name);
                maxPosition=math.max(maxPosition,math.distance(n.predictedPostBurnPosition,b.state.position)*SimulationUnits.MetersPerUnit);
                maxAltitude=math.max(maxAltitude,SimulationUnits.MetersPerUnit*math.max(
                    math.abs(actual.perigeeRadius-expected.perigeeRadius),math.abs(actual.apogeeRadius-expected.apogeeRadius)));
                maxInc=math.max(maxInc,math.abs(actual.inclination-expected.inclination));
                maxFuel=math.max(maxFuel,math.abs(n.predictedPostBurnFuelKg-b.FuelMassKilograms));
                maxDv=math.max(maxDv,math.abs(sequence.Take(k+1).Sum(r=>r[i].Cost)-b.DeliveredDeltaVMetersPerSecond));
            }
        }
        TestContext.WriteLine($"Max errors: {maxPosition:G5} m position, {maxAltitude:G5} m apsides, {maxInc:G5} deg, {maxDv:G5} m/s, {maxFuel:G5} kg");
        Assert.Less(maxPosition,2);
        Assert.Less(maxAltitude,3);
        Assert.Less(maxInc,.0001);
        Assert.Less(maxDv,.0001);
        Assert.Less(maxFuel,.00001);
        Assert.AreEqual(150,ctx.Journal.Records.SelectMany(x=>x.results).Count(r=>r.state==FleetState.Verified));
        Assert.IsTrue(craft.All(b=>!b.isThrusting && b.NextCommand==null));
    }

    [Test]
    public void ReloadBetweenBurnsRetainsBothSpacecraftPlansAndExecutesOnce()
    {
        PrepareNetwork(2);
        ctx.GroundControl=false;
        TrackFirst();
        foreach(var b in craft.Take(2)) b.TrySetUnlimitedPropellant(false);
        SubmitBurn(new FleetCommand {Delay=1,Amount=.5,Direction=BurnType.Prograde},2);
        var last=SubmitBurn(new FleetCommand {Delay=300,Amount=3.25,Direction=BurnType.RadialOut},2);
        ctx.BodyService.AdvancePhysics(5);
        var manager=ctx.ManeuverNodeManager;
        var plan=ScenarioPlan.Capture(manager);
        Assert.IsNull(ScenarioSnapshot.CaptureOrders(craft[0],plan));
        var onboard=ScenarioSnapshot.CaptureOrders(craft[1],plan);
        var saved=CaptureSettings();
        manager.CancelFor(craft[0]);
        manager.CancelFor(craft[1]);
        var bodies=craft.ToDictionary(b=>b.ScenarioId);
        LoadSettings(saved,bodies);
        ScenarioSnapshot.RestorePlan(plan, ctx, bodies);
        ScenarioSnapshot.RestoreOrders(craft[1], onboard);
        Assert.AreSame(craft[0].NextCommand,manager.CurrentNode);
        Assert.AreEqual(1,manager.ManualNodeCount);
        foreach(var review in last)
        {
            var restored=review.Body.Onboard.Single();
            Assert.AreEqual(review.Cost,restored.predictedPropulsiveDeltaVMetersPerSecond,1e-8);
            Assert.AreEqual(review.Node.burnTime,restored.burnTime);
        }
        ctx.BodyService.AdvancePhysics(350);
        foreach(var review in last)
        {
            Assert.AreEqual(3.75,review.Body.DeliveredDeltaVMetersPerSecond,.0001);
            Assert.AreEqual(review.Node.predictedPostBurnFuelKg,review.Body.FuelMassKilograms,.00001);
        }
        Assert.AreEqual(4,ctx.Journal.Records.SelectMany(x=>x.results).Count(r=>r.state==FleetState.Verified));
    }

    [Test]
    public void InterruptedUploadsReloadAndExecuteInOrderWithOneRadio()
    {
        PrepareNetwork(5);
        AddSite();
        foreach(var type in new[]{BurnType.Prograde,BurnType.Normal,BurnType.Retrograde})
            SubmitBurn(new FleetCommand {Timing=FleetTiming.AfterReceipt,Delay=12,Direction=type,Amount=1},5);
        ctx.BodyService.AdvancePhysics(2.5f);
        EditSite(0,s=>{s.disabled=true; s.channels=1;});
        ctx.BodyService.AdvancePhysics(25);
        var saved=CaptureSettings();
        Assert.AreEqual(15,saved.outbox.Length);
        Assert.AreEqual(2.5,saved.outbox.Sum(p=>p.progress),.0001);
        LoadSettings(saved,craft.ToDictionary(b=>b.ScenarioId));
        EditSite(0,s=>s.disabled=false);
        ctx.BodyService.AdvancePhysics(125);
        Assert.IsFalse(ctx.Uplinks.Active);
        foreach(var b in craft.Take(5))
        {
            var rows=ctx.Journal.Records.Reverse().Select(x=>x.results.Single(r=>r.body==b.ScenarioId)).ToList();
            Assert.AreEqual(3,rows.Count);
            Assert.IsTrue(rows.All(r=>r.state==FleetState.Verified),string.Join(", ",rows.Select(r=>r.state+" "+r.reason)));
            Assert.IsTrue(rows[0].ended<rows[1].ended && rows[1].ended<rows[2].ended);
            Assert.AreEqual(3,b.DeliveredDeltaVMetersPerSecond,.0001);
            Assert.IsNull(b.NextCommand);
        }
        Assert.AreEqual(31,ctx.Journal.Records.Last().results.Min(r=>r.acknowledged),.0001);
    }

    [TestCase(9000.0006)]
    [TestCase(60.0000021)]
    public void LongWarpDoesNotRoundPastShortIgnition(double ignition)
    {
        PrepareNetwork(1);
        ctx.GroundControl=false;
        var b=craft[0];
        b.TryConfigurePropulsion(50000,350);
        b.TrySetUnlimitedPropellant(false);
        var review=SubmitBurn(new FleetCommand {Delay=ignition,Amount=.024,ByDuration=true,Direction=BurnType.Prograde},1)[0];
        ctx.BodyService.AdvancePhysics((float)(ignition+1));
        Assert.AreEqual(review.Cost,b.DeliveredDeltaVMetersPerSecond,.00001);
        Assert.AreEqual(review.Node.predictedPostBurnFuelKg,b.FuelMassKilograms,.00001);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void FlexibleAcknowledgementDuringEarlierBurnWaitsForCutoff(bool tracked)
    {
        PrepareNetwork(1);
        AddSite();
        if (tracked) TrackFirst();
        var b=craft[0];
        // First receipt at 6 s. Ignition at 11.5 s straddles the next ACK at 12 s.
        SubmitBurn(new FleetCommand {Timing=FleetTiming.AfterReceipt,Delay=5.5,Direction=BurnType.Prograde,Amount=3,ByDuration=true},1);
        SubmitBurn(new FleetCommand {Timing=FleetTiming.Receipt,Direction=BurnType.Retrograde,Amount=1,ByDuration=true},1);
        ctx.BodyService.AdvancePhysics(12);
        Assert.IsTrue(b.isThrusting);
        var network=ctx.Uplinks;
        Assert.IsNotNull(network.First(b),"The second order must survive the first burn.");
        Assert.AreEqual(FleetState.Interrupted,ctx.Journal.Records.First().results.Single().state);
        Assert.AreEqual(5,network.First(b).Data.progress,.00001);
        ctx.BodyService.AdvancePhysics(20);
        Assert.IsFalse(network.Active);
        Assert.AreEqual(2,ctx.Journal.Records.Count(r=>r.results.Single().state==FleetState.Verified));
        Assert.AreEqual(4,b.DeliveredDeltaVMetersPerSecond,.0001);
    }

    [Test]
    public void ReviewSteppersRespectTimingUnitsAndKeepTheDraftUnscheduled()
    {
        map.OpenFleet();
        Click("Choose command");
        Click("Schedule maneuver");
        Click("Prograde");
        TMP_InputField Field(int slot)=>root.GetComponentsInChildren<TMP_InputField>().Single(f=>f.name=="Command input "+slot);
        void Step(string name)=>root.GetComponentsInChildren<HoldRepeatButton>().Single(b=>b.name==name).OnPointerClick(null);
        Step("Increase command 0");
        Assert.AreEqual("61",Field(0).text);
        Step("Increase command 1");
        Assert.AreEqual("1.1",Field(1).text);
        Click("Use seconds");
        Step("Decrease command 1");
        Assert.AreEqual("1.099",Field(1).text);
        Field(1).onEndEdit.Invoke(Field(1).text);
        for(int i=0;i<5;i++) map.TickFleet();
        Assert.IsTrue(root.GetComponentsInChildren<TMP_Text>().Any(t=>t.text=="1.099 s"));
        Assert.IsFalse(root.GetComponentsInChildren<Button>().Any(b=>b.name=="Next page" && b.transform.parent.name=="Review"));
        Assert.IsNull(craft[0].NextCommand);
    }

    private void PrepareNetwork(int count)
    {
        foreach(var b in craft.Skip(count)) ctx.BodyService.Deregister(b);
        for(int i=0;i<count;i++)
        {
            Circular(craft[i],700,.02*i);
            craft[i].radius=.0001f;
        }
        ctx.GroundControl=true;
    }

    [Test]
    public void GroundLogKeepsExpiredOrderSeparateFromLaterContact()
    {
        PrepareNetwork(1);
        AddSite(Vector3.left);
        var b=craft[0];
        var command=new FleetCommand {Timing=FleetTiming.Simultaneous,Delay=18,Amount=1,Direction=BurnType.Prograde};
        var radio=ctx.Uplinks;
        Assert.AreEqual(1,command.Submit(ctx, new[]{command.Preview(ctx,b)}));
        bool Shows(string text) => root.GetComponentsInChildren<TMP_Text>().Any(t=>t.text.Contains(text));
        map.OpenFleet();
        Click("Ground log");
        Click("Pending uploads (1)");
        Assert.True(Shows("No station in range"));
        Click("Activity");
        Assert.True(Shows("No acknowledgement yet"));
        Click("Review 1 pending");
        Click("Close   [F]");
        ctx.BodyService.AdvancePhysics(19);
        var row=ctx.Journal.Records.Single().results.Single();
        Assert.AreEqual(FleetState.Expired,row.state);
        Assert.Zero(row.acknowledged);
        Assert.IsEmpty(b.Onboard);
        Assert.IsTrue(radio.LastReport(b.ScenarioId).Missed);
        StringAssert.Contains("No station in range at expiry",row.reason);
        AddSite();
        ctx.BodyService.AdvancePhysics(7);
        Assert.Positive(radio.Contact(b).Site);
        Assert.IsEmpty(b.Onboard);
        map.OpenFleet();
        Click("Ground log");
        Click("Missed uploads (1)");
        Assert.True(Shows("No station in range at expiry"));
        Assert.True(Shows("No acknowledgement"));
        Click("Activity");
        Assert.True(Shows("1 missed"));
        Assert.True(Shows("Ground   /   Expired"));
        Click("Close   [F]");
        var legacy=CommunicationsSnapshot.Capture(ctx);
        legacy.lastReports=null;
        CommunicationsSnapshot.Restore(ctx,legacy,new Dictionary<string,NBody>{{b.ScenarioId,b}});
        Assert.IsTrue(radio.LastReport(b.ScenarioId).Missed);
        Assert.IsEmpty(radio.Pending);
    }

    [Test]
    public void GroundLogForSingleOrdersRemembersInterruptedStationAfterRestore()
    {
        PrepareNetwork(1);
        AddSite();
        var b=craft[0];
        var radio=ctx.Uplinks;
        Schedule(b,12,1,BurnType.Prograde);
        ctx.BodyService.AdvancePhysics(2);
        ClearSites();
        var saved=CommunicationsSnapshot.Capture(ctx);
        var bodies=new Dictionary<string,NBody>{{b.ScenarioId,b}};
        CommunicationsSnapshot.Restore(ctx,saved,bodies);
        ctx.BodyService.AdvancePhysics(11);
        var report=radio.LastReport(b.ScenarioId);
        Assert.AreEqual(FleetState.Expired,report.state);
        Assert.AreEqual(1,report.station);
        StringAssert.Contains("of 6 s sent",report.reason);
        var prior=CommunicationsSnapshot.Capture(ctx);
        AddSite();
        var retry=new FleetCommand {Epoch=ctx.BodyRuntimeCoordinator.SimulationTimeSeconds,
            Delay=30,Amount=1,ByDuration=true,Direction=BurnType.Prograde};
        Assert.True(retry.Apply(ctx,retry.Preview(ctx,b)));
        ctx.BodyService.AdvancePhysics(7);
        Assert.False(radio.LastReport(b.ScenarioId).Missed);
        Assert.AreEqual(FleetState.Onboard,radio.LastReport(b.ScenarioId).state);
        Assert.IsTrue(prior.lastReports.Single().Missed);
        CommunicationsSnapshot.Restore(ctx,prior,bodies);
        prior.lastReports[0].station=17;
        Assert.AreEqual(1,radio.LastReport(b.ScenarioId).station);
    }

    [Test]
    public void GroundLogDoesNotCountWithdrawnOrAcknowledgedOrdersAsMisses()
    {
        PrepareNetwork(3);
        AddSite();
        var radio=ctx.Uplinks;
        var command=new FleetCommand {Timing=FleetTiming.Simultaneous,Delay=30,Amount=1,Direction=BurnType.Prograde};
        Assert.AreEqual(3,command.Submit(ctx, craft.Take(3).Select(b=>command.Preview(ctx,b)).ToArray()));
        radio.Withdraw(radio.First(craft[2]));
        ctx.BodyService.AdvancePhysics(6);
        map.OpenFleet();
        Click("Ground log");
        Click("Pending uploads (1)");
        Click("Activity");
        Assert.True(root.GetComponentsInChildren<TMP_Text>().Any(t=>t.text.Contains("1 acknowledged") &&
            t.text.Contains("1 pending") && t.text.Contains("0 missed")));
        Assert.AreEqual(FleetState.Withdrawn,radio.LastReport(craft[2].ScenarioId).state);
        Assert.False(radio.LastReport(craft[2].ScenarioId).Missed);
        Click("Close   [F]");
    }

    [Test]
    public void SelectedOrderForecastDistinguishesLateContactFromNoContactInADay()
    {
        PrepareNetwork(1);
        AddSite();
        var earth=ctx.BodyService.CentralBody;
        var b=craft[0];
        var path=new CoastPath(b.state.position,b.state.velocity,b);
        ContactStrip Forecast(bool detail) => ContactStrip.Predict(path,PhysicsConstants.GDouble*earth.TotalMassKilograms,
            0,ctx.Uplinks.Stations.SampleAt(0,earth.radius),default,detail);
        EditSite(0,s=>s.offlineUntil=7200);
        Assert.IsNull(Forecast(false).FirstAt);
        var late=Forecast(true);
        Assert.GreaterOrEqual(late.FirstAt.Value,7200);
        Assert.Less(late.FirstAt.Value,86400);
        Assert.AreEqual(0,late.FirstSiteIndex);
        EditSite(0,s=>s.offlineUntil=86400);
        Assert.AreEqual(double.PositiveInfinity,Forecast(true).FirstAt);
    }

    [Test]
    public void RadioStateSurvivesSaveAndRestoreBeforeAnyMapExists()
    {
        PrepareNetwork(1);
        var b=craft[0];
        var bodies=new Dictionary<string,NBody> { [b.ScenarioId]=b };
        var input=new ScenarioData.Communications {
            requireUplink=true, beamDeg=90, elevationDeg=8, stationBudget=1, nextId=23,
            stations=new[]{new ScenarioData.Site {id=9,normal=new float[]{1,0,0},channels=2}},
            lastBatch=System.Guid.NewGuid().ToString("N"), batchSize=3, batchDelivered=2, batchCompleted=1,
            outbox=new[]{new UplinkPacket {id=System.Guid.NewGuid().ToString("N"),
                body=b.ScenarioId, kind=(int)FleetCommand.Kind.Point, station=9, progress=2, deadline=60}}
        };
        SimContext NewRadio() => new() { BodyService=ctx.BodyService, BodyRuntimeCoordinator=ctx.BodyRuntimeCoordinator };
        var first=NewRadio();
        CommunicationsSnapshot.Restore(first,input,bodies);
        var saved=CommunicationsSnapshot.Capture(first);
        var next=NewRadio();
        CommunicationsSnapshot.Restore(next,saved,bodies);
        var radio=next.Uplinks;
        saved.stations[0].normal[0]=-1;
        saved.outbox[0].progress=0;
        Assert.True(next.GroundControl);
        Assert.AreEqual(9,radio.Contact(b).Site);
        Assert.AreEqual(2,radio.Channels);
        Assert.AreEqual(2,radio.First(b).Data.progress);
        Assert.AreEqual(9,radio.First(b).Data.station);
        Assert.AreEqual(input.lastBatch, next.Journal.LastBatch);
        Assert.AreEqual(2, next.Journal.Delivered);
        Assert.AreEqual(1, next.Journal.Completed);
        Assert.IsNull(ctx.Journal.LastBatch, "Restoring a different flight must leave this one alone.");
        Assert.AreEqual(90,radio.Stations.Mask.Width);
        Assert.AreEqual(8,radio.Stations.Mask.Elevation);
        Assert.False(radio.Stations.TryPlace(Vector3.up));
        radio.Stations.RemoveAt(0);
        Assert.Zero(radio.First(b).Data.station);
        Assert.AreEqual(2,radio.First(b).Data.progress);
        Assert.True(radio.Stations.TryPlace(Vector3.up));
        Assert.AreEqual(23,radio.Stations.Id(0));
        Assert.False(radio.Stations.TryPlace(Vector3.up));
        Assert.AreEqual(9,first.Uplinks.Contact(b).Site);
    }

    [Test]
    public void ContactForecastKeepsTheStationRulesFromItsStartTime()
    {
        PrepareNetwork(1);
        var stations=ctx.Uplinks.Stations;
        Assert.True(stations.TryPlace(Vector3.right));
        var earth=ctx.BodyService.CentralBody;
        var b=craft[0];
        var path=new CoastPath(b.state.position,b.state.velocity,b);
        var snapshot=stations.SampleAt(0,earth.radius);
        stations.RemoveAt(0);
        var forecast=ContactStrip.Predict(path,PhysicsConstants.GDouble*earth.TotalMassKilograms,0,snapshot,default);
        Assert.True(forecast.Samples[0]);
        Assert.AreEqual(0,forecast.NextWindow(0));
        Assert.Zero(ctx.Uplinks.Contact(b).Site);
    }

    [Test]
    public void NetworkEditValidatesBeforeInterruptingLiveUploads()
    {
        PrepareNetwork(1);
        var stations=ctx.Uplinks.Stations;
        Assert.True(stations.TryPlace(Vector3.right));
        Assert.True(stations.TryPlace(Vector3.up));
        Assert.False(stations.TryPlace(Vector3.right));
        Schedule(craft[0],40,1,BurnType.Prograde);
        ctx.BodyService.AdvancePhysics(2);
        var packet=ctx.Uplinks.First(craft[0]).Data;
        Assert.AreEqual(1,packet.station);
        var draft=stations.Capture();
        draft[0].disabled=true;
        draft[1].id=1;
        Assert.Throws<System.IO.InvalidDataException>(()=>stations.Apply(draft,0,3,2));
        Assert.AreEqual(1,packet.station);
        Assert.AreEqual(2,ctx.Uplinks.Channels);
        stations.Apply(stations.Capture().Reverse().ToArray(),0,3,2);
        Assert.AreEqual(1,packet.station);
        Assert.AreEqual(1,stations.IndexOf(1));
        stations.RemoveAt(1);
        Assert.Zero(packet.station);
        Assert.AreEqual(2,packet.progress);
        Assert.AreEqual(1,map.Stations.Count);
        Assert.AreEqual(Vector3.up,map.Stations[0]);
    }

    private ScenarioData.Communications CaptureSettings()
    {
        var data=CommunicationsSnapshot.Capture(ctx);
        map.CaptureView(data);
        return data;
    }

    private void LoadSettings(ScenarioData.Communications data,Dictionary<string,NBody> bodies)
    {
        CommunicationsSnapshot.Restore(ctx,data,bodies);
        map.RestoreView(data,bodies);
    }

    private void ClearSites() => ctx.Uplinks.Stations.Restore(System.Array.Empty<ScenarioData.Site>(),0,1);

    // Synthetic fleets can have co-located radios or change visibility mid-upload.
    private void AddSite(Vector3? direction=null)
    {
        var stations=ctx.Uplinks.Stations;
        var next=new ScenarioData.Site {id=stations.NextId,normal=ScenarioSnapshot.Vec(direction ?? Vector3.right)};
        stations.Restore(stations.Capture().Append(next).ToArray(),stations.Budget,next.id+1);
    }

    private void EditSite(int index,System.Action<ScenarioData.Site> edit)
    {
        var stations=ctx.Uplinks.Stations;
        var sites=stations.Capture();
        edit(sites[index]);
        stations.Restore(sites,stations.Budget,stations.NextId);
    }

    [Test]
    public void UplinksCompeteByDeadlineAndExpireAtHighWarp()
    {
        PrepareNetwork(3);
        AddSite();
        Schedule(craft[0],30,1,BurnType.Prograde);
        Schedule(craft[1],10,1,BurnType.Prograde);
        Schedule(craft[2],11,1,BurnType.Prograde);
        ctx.BodyService.AdvancePhysics(6);
        Assert.IsNotNull(craft[1].NextCommand);
        Assert.IsNull(craft[0].NextCommand);
        ctx.BodyService.AdvancePhysics(28);
        Assert.IsEmpty(ctx.Uplinks.Pending);
        Assert.IsTrue(craft[2].Onboard.History.Any(s=>s.Contains("expired")));
        Assert.Zero(craft[2].DeliveredDeltaVMetersPerSecond);
        Assert.Greater(craft[0].DeliveredDeltaVMetersPerSecond,0);
        Assert.Greater(craft[1].DeliveredDeltaVMetersPerSecond,0);
    }

    [Test]
    public void ParallelStationsAndSandboxHoldPreservePendingWork()
    {
        PrepareNetwork(2);
        AddSite();
        AddSite();
        var a=craft[0];
        Schedule(a,50,1,BurnType.Prograde);
        Schedule(craft[1],51,1,BurnType.Prograde);
        ctx.BodyService.AdvancePhysics(2);
        Assert.AreNotEqual(ctx.Uplinks.First(a).Data.station,ctx.Uplinks.First(craft[1]).Data.station);
        ctx.GroundControl=false;
        ctx.BodyService.AdvancePhysics(10);
        Assert.AreEqual(2,ctx.Uplinks.First(a).Data.progress);
        Assert.IsNull(a.NextCommand);
        ctx.GroundControl=true;
        EditSite(0,s=>s.normal=ScenarioSnapshot.Vec(Vector3.left));
        EditSite(1,s=>s.normal=ScenarioSnapshot.Vec(Vector3.left));
        ctx.BodyService.AdvancePhysics(3);
        Assert.AreEqual(2,ctx.Uplinks.First(a).Data.progress);
        EditSite(0,s=>s.normal=ScenarioSnapshot.Vec(Vector3.right));
        ctx.Uplinks.Withdraw(ctx.Uplinks.First(craft[1]));
        ctx.BodyService.AdvancePhysics(4);
        Assert.IsNotNull(a.NextCommand);
        Assert.IsNull(craft[1].NextCommand);
        var cancel=new FleetCommand {Epoch=19,Action=FleetCommand.Kind.Cancel};
        Assert.IsTrue(cancel.Apply(ctx,cancel.Preview(ctx,a)));
        Assert.IsNotNull(a.NextCommand);
        ctx.BodyService.AdvancePhysics(6);
        Assert.IsNull(a.NextCommand);
    }

    [Test]
    public void NetworkUsesVisibleStationEvenIfAnotherStationIsFocused()
    {
        Assert.Zero(ctx.Uplinks.Contact(craft[0]).Site);
        LoadSettings(new ScenarioData.Communications {
            stations=new[]{
                new ScenarioData.Site { id=1, normal=new float[]{-1,0,0} },
                new ScenarioData.Site { id=2, normal=new float[]{1,0,0} }
            }, focus=1, nextId=3
        },new Dictionary<string,NBody>());
        Assert.AreEqual(2,ctx.Uplinks.Contact(craft[0]).Site);
        craft[0].state.position=new double3(0,700,0);
        Assert.Zero(ctx.Uplinks.Contact(craft[0]).Site);
    }
}
