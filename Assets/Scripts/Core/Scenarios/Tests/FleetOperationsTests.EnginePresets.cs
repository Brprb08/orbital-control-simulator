using System.Linq;
using NUnit.Framework;
using TMPro;
using UnityEngine;

public sealed partial class FleetOperationsTests
{
    [Test]
    public void EnginePresetReflectsTrackedCraftAndPreservesFuelAndThrottle()
    {
        var body=craft[0];
        body.TrySetMassesKilograms(800,25);
        body.TrySetUnlimitedPropellant(false);
        body.TryConfigurePropulsion(10000,300,.5f);
        ctx.CameraController.TrackBody(body);
        var dropdown=new GameObject("Selector",typeof(RectTransform),typeof(TMP_Dropdown)).GetComponent<TMP_Dropdown>();
        dropdown.transform.SetParent(root.transform,false);
        var ui=new UIReferences.Engine {enginePresetDropdown=dropdown};
        using var panel=new EnginePanelUIController(ui,ctx.CameraController);
        panel.Initialize();
        panel.Apply(new UIRoot.Visibility(ctx.CameraController.Mode,false,true,false,false));
        panel.RestoreOpen();
        Assert.AreEqual("Standard (10 kN)",dropdown.options[dropdown.value].text);
        dropdown.value=dropdown.options.FindIndex(item=>item.text=="Ion (0.237 N)");
        Assert.AreEqual(.237f,body.EngineThrustNewtons);
        Assert.AreEqual(4190,body.SpecificImpulseSeconds);
        Assert.AreEqual(.5f,body.ThrustScale);
        Assert.AreEqual(800,body.DryMassKilograms);
        Assert.AreEqual(25,body.FuelMassKilograms);
        Assert.IsFalse(body.UnlimitedPropellant);

        craft[1].TryConfigurePropulsion(17,295);
        ctx.CameraController.TrackBody(craft[1]);
        panel.RefreshSelection();
        Assert.AreEqual("Custom",dropdown.options[dropdown.value].text);
        ctx.CameraController.TrackBody(body);
        panel.RefreshSelection();
        Assert.AreEqual("Ion (0.237 N)",dropdown.options[dropdown.value].text);
    }

    [Test]
    public void EnginePresetReviewsBeforeApplyingToReadyMembersOnly()
    {
        foreach(var body in craft) body.TryConfigurePropulsion(10000,300,.5f);
        craft[17].isThrusting=true;
        map.OpenFleet();
        Click("Select matches");
        Click("Choose command (50)");
        Click("Configure propulsion");
        Click("Standard (10 kN)");
        Click("Ion (0.237 N)");
        for(int i=0;i<50;i++) map.TickFleet(false);
        Assert.IsTrue(craft.All(b=>b.EngineThrustNewtons==10000));
        Assert.IsTrue(root.GetComponentsInChildren<TMP_Text>().Any(t=>t.text.Contains("0.1185 N")));
        Click("Confirm for 49 ready spacecraft");
        Assert.AreEqual(10000,craft[17].EngineThrustNewtons);
        Assert.AreEqual(49,craft.Count(b=>b.EngineThrustNewtons==.237f &&
            b.SpecificImpulseSeconds==4190 && b.ThrustScale==.5f));
    }

    [Test]
    public void EnginePresetIonFliesSmallFiniteFuelBurn()
    {
        var body=craft[0];
        foreach(var other in craft.Skip(1)) ctx.BodyService.Deregister(other);
        Circular(body,700);
        var ion=EnginePresets.Choices.Single(p=>p.Name=="Ion (0.237 N)");
        Assert.IsTrue(body.TryConfigurePropulsion(ion.Thrust,ion.Isp));
        Assert.IsTrue(body.TrySetUnlimitedPropellant(false));
        var burn=new FleetCommand {Delay=5,Amount=.1,Direction=BurnType.Prograde};
        var plan=burn.Preview(ctx,body);
        Assert.IsNull(plan.Error);
        Assert.AreEqual(421.94,plan.Node.duration,.01);
        Assert.IsTrue(burn.Apply(ctx,plan));
        using var runner=new BodyPhysicsStepper(ctx.BodyService,ctx);
        for(int i=0;i<110;i++) runner.Step(4);
        Assert.AreEqual(.1,body.DeliveredDeltaVMetersPerSecond,.00001);
        Assert.AreEqual(.002434,100-body.FuelMassKilograms,.000001);
        Assert.IsEmpty(body.Onboard);
    }

    [Test]
    public void EnginePresetAllowsManualEditsBeforeGroundUpload()
    {
        PrepareNetwork(1);
        map.OpenFleet();
        Click("Choose command");
        Click("Configure propulsion");
        Click("Custom");
        Click("Ion (0.237 N)");
        var thrust=root.GetComponentsInChildren<TMP_InputField>().Single(f=>f.name=="Command input 0");
        Assert.AreEqual("0.237",thrust.text);
        thrust.text="0.125";
        thrust.onEndEdit.Invoke(thrust.text);
        Assert.IsTrue(root.GetComponentsInChildren<TMP_Text>().Any(t=>t.text=="Custom"));
        Click("Queue 1 for upload");
        Assert.AreEqual(1000,craft[0].EngineThrustNewtons);
        AddSite();
        using var stepper=new BodyPhysicsStepper(ctx.BodyService,ctx);
        stepper.Step(6);
        Assert.AreEqual(.125f,craft[0].EngineThrustNewtons);
        Assert.AreEqual(4190,craft[0].SpecificImpulseSeconds);
    }
}
