using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

public class ScenarioStoreTests
{
    [TestCase("LEO <1>", false)]
    [TestCase("LEO\t1", false)]
    [TestCase("LEO 1", true)]
    public void PlacementNamesMatchScenarioRules(string input, bool accepted)
    {
        Assert.AreEqual(accepted, PlacementValidators.TryGetName(input, "Sat", 1, 15, out _, out _));
        Assert.AreEqual(accepted, ScenarioData.TextOK(input, 128));
    }

    [Test]
    public void AstronomyRoundTrip()
    {
        var data = Fixture();
        Assert.Zero(data.utcTicks);
        data.utcTicks = new DateTime(2026, 6, 21, 12, 30, 15, DateTimeKind.Utc).AddTicks(1234567).Ticks;
        data.sidereal = true;
        data.dynamicSun = false;
        ScenarioStore.Write(data, path);
        var saved = ScenarioStore.Read(path).Data;
        Assert.AreEqual(data.utcTicks, saved.utcTicks);
        Assert.IsTrue(saved.sidereal);
        Assert.IsFalse(saved.dynamicSun);
        saved.utcTicks = long.MaxValue;
        Assert.Throws<InvalidDataException>(() => saved.Validate());
    }

    [Test]
    public void SolarOrientationAndMeanNodeTime()
    {
        var noon = new DateTime(2000, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        Assert.That(SimulationSky.Greenwich(noon), Is.EqualTo(280.4606).Within(.001));
        var sun = SimulationSky.Direction(noon);
        Assert.AreEqual(1, sun.magnitude, 1e-6);
        Assert.That(Math.Asin(sun.y) * 180 / Math.PI, Is.EqualTo(-23.03).Within(.03));
        Assert.That(SimulationSky.NodeLongitude(noon, 6), Is.EqualTo(190.4606).Within(.001));
        Assert.That(SimulationSky.NodeLongitude(noon.AddHours(12), 6),
            Is.EqualTo(190.9534).Within(.001));
        Assert.IsTrue(SimulationSky.TryInclination(PhysicsConstants.EarthRadiusMeters + 600000, 0, out var inclination));
        Assert.AreEqual(97.7877, inclination, .001);
        Assert.IsFalse(SimulationSky.TryInclination(42164000, 0, out _));
    }

    [Test]
    public void EngineLimitsRoundTrip()
    {
        var data = Fixture();
        var craft = data.satellites[0];
        craft.dryKg = SimulationLimits.MinDryMassKg;
        craft.fuelKg = SimulationLimits.MaxMassKg;
        craft.ispS = SimulationLimits.MinIspSeconds;
        ScenarioStore.Write(data, path);
        var saved = ScenarioStore.Read(path).Data.satellites[0];
        Assert.AreEqual(craft.ispS, saved.ispS);
        Assert.AreEqual(craft.dryKg, saved.dryKg);
        Assert.AreEqual(craft.fuelKg, saved.fuelKg);
        Assert.IsFalse(SimulationLimits.ValidMasses(0.000009, 0));
        Assert.IsFalse(SimulationLimits.ValidMasses(1e12 + 1, 0));
        Assert.IsFalse(SimulationLimits.ValidMasses(500, 1e12 + 1));
    }

    [Test]
    public void MaximumWarpRoundTripsAndHigherValuesAreRejected()
    {
        var data = Fixture();
        data.warp = TimeController.MaxWarp;
        ScenarioStore.Write(data, path);
        Assert.AreEqual(2500f, ScenarioStore.Read(path).Data.warp);
        data.warp++;
        Assert.Throws<InvalidDataException>(() => ScenarioStore.Write(data, path));
    }

    private string directory, path;
    private ScenarioStore store;
    private static ScenarioData Fixture() => ScenarioStore.Read(Path.Combine(Application.dataPath,
        "Scripts/Core/Scenarios/Tests/BaselineV1.json"),true).Data;

    [SetUp]
    public void SetUp()
    {
        directory = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"))).FullName;
        store = new ScenarioStore(directory,true);
        store.Prepare();
        path = ScenarioStore.Named(store.Saves,"Test",".orbit");
    }

    [TearDown]
    public void TearDown() => Directory.Delete(directory,true);

    [Test]
    public void ScheduleRoundTripAndFinalCoast()
    {
        var data=Fixture();
        var when=data.simulationSeconds+10;
        var plan=data.plan=new ScenarioPlan {
            body=data.selectedId, burns=new[] {
                new ScenarioPlan.Command{start=when,duration=2,type=1,marker=new float[3]},
                new ScenarioPlan.Command{start=when+20,duration=3,type=3,marker=new float[3]}
            }
        };
        ScenarioStore.Write(data,path);
        Assert.AreEqual(when+20,ScenarioStore.Read(path).Data.plan.burns[1].start);
        plan.target=data.satellites.First(s=>s.id!=data.selectedId).id;
        plan.mode=(int)RendezvousPlanner.ArrivalMode.Intercept;
        plan.arrival=when+60;
        plan.arrivalM=200;
        plan.arrivalMps=.2;
        plan.flightM=10;
        plan.flightMps=.01;
        plan.burns[0].vector=new float[]{1,0,0};
        ScenarioStore.Write(data,path);
        Assert.AreEqual(1,ScenarioStore.Read(path).Data.plan.burns[0].vector[0]);
        plan.burns=Array.Empty<ScenarioPlan.Command>();
        ScenarioStore.Write(data,path);
        Assert.AreEqual(plan.target,ScenarioStore.Read(path).Data.plan.target);
        plan.target="missing";
        Assert.IsNotEmpty(data.Validate());
        Assert.IsNull(data.plan);
    }

    [Test]
    public void InvalidSequencesAreDroppedAsAUnit()
    {
        var data=Fixture();
        var when=data.simulationSeconds+10;
        data.plan=new ScenarioPlan {body=data.selectedId,burns=new[]{
            new ScenarioPlan.Command{start=when,duration=20,marker=new float[3]},
            new ScenarioPlan.Command{start=when+5,duration=5,marker=new float[3]}
        }};
        Assert.IsNotEmpty(data.Validate());
        Assert.IsNull(data.plan);
    }

    [Test]
    public void FrozenV1LoadsAndRoundTrips()
    {
        var input = Fixture();
        Assert.AreEqual(2,input.saveVersion);
        Assert.IsNull(input.plan);
        Assert.IsFalse(input.enableJ2);
        Assert.IsFalse(input.disableDrag);
        input.enableJ2 = input.disableDrag = true;
        Assert.AreEqual(195,input.step);
        Assert.AreEqual(3,input.satellites.Length);
        Assert.AreEqual("sat0",input.selectedId);
        Assert.AreEqual("atlas",input.satellites[2].group);
        Assert.AreEqual(15,input.communications.elevationDeg);
        Assert.AreEqual(2,input.communications.stations.Length);
        input.satellites[1].departed = true;
        input.satellites[0].velocityMps[0] = 123.45678901234567;
        ScenarioStore.Write(input,path);
        var check = ScenarioStore.Read(path);
        Assert.IsEmpty(check.Issues);
        Assert.IsTrue(check.Data.enableJ2);
        Assert.IsTrue(check.Data.disableDrag);
        Assert.IsTrue(check.Data.satellites[1].departed);
        CollectionAssert.AreEqual(input.satellites[0].velocityMps,check.Data.satellites[0].velocityMps);
        var export = Path.Combine(store.Exchange,"example.json");
        ScenarioStore.Write(check.Data,export,false,true);
        Assert.AreEqual(3,ScenarioStore.Read(export,true).Data.satellites.Length);
    }

    [Test]
    public void RepeatedOverwritesAndDamagedOriginalKeepOneGoodBackup()
    {
        var data = Fixture();
        for (int n=1;n<=4;n++)
        {
            data.step=n;
            ScenarioStore.Write(data,path);
        }
        Assert.AreEqual(3,ScenarioStore.Read(path+".bak").Data.step);
        var bytes=File.ReadAllBytes(path);
        File.WriteAllBytes(path,bytes.Take(bytes.Length-4).ToArray());
        Assert.Catch(()=>ScenarioStore.Read(path));
        ScenarioStore.Write(data,path);
        Assert.AreEqual(3,ScenarioStore.Read(path+".bak").Data.step);
        Assert.AreEqual(2,Directory.GetFiles(store.Saves).Length);
    }

    [Test]
    public void InvalidSaveDoesNotReplaceGoodFile()
    {
        var data=Fixture();
        ScenarioStore.Write(data,path);
        var before=File.ReadAllBytes(path);
        data.satellites[1].velocityMps[0]=double.NaN;
        Assert.Throws<InvalidDataException>(()=>ScenarioStore.Write(data,path));
        CollectionAssert.AreEqual(before,File.ReadAllBytes(path));
    }

    [Test]
    public void RecoversIndependentRecordsAndClearsMissingTarget()
    {
        var data=Fixture();
        data.satellites[1].dryKg=-1;
        data.communications.stations[0].normal=new float[3];
        var issues=data.Validate();
        Assert.AreEqual(3,issues.Count);
        Assert.AreEqual(2,data.satellites.Length);
        Assert.IsNull(data.selectedId);
        Assert.AreEqual(1,data.communications.stations.Length);
    }

    [Test]
    public void RejectsUnknownVersionAndUnsafeNames()
    {
        var data=Fixture();
        data.saveVersion=int.MaxValue;
        Assert.Throws<InvalidDataException>(()=>data.Validate());
        Assert.Throws<InvalidDataException>(()=>ScenarioStore.Named(store.Saves,"../outside",".orbit"));
    }

    [Test]
    public void AutosaveRotationIsBoundedAndSeparate()
    {
        var data=Fixture();
        for (int i=0;i<8;i++) ScenarioStore.Write(data,store.Automatic(3),false);
        Assert.AreEqual(3,Directory.GetFiles(store.Auto).Length);
        store.Trim(1);
        Assert.AreEqual(1,Directory.GetFiles(store.Auto).Length);
        Assert.AreNotEqual(store.Auto,new ScenarioStore(directory,false).Auto);
    }
}
