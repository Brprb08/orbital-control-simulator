using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

public class ScenarioStoreTests
{
    [TestCase(1.1, .76, .83, true)]
    [TestCase(1.1, .76, 700, false)] // Initialization from an empty state.
    [TestCase(1.1, 0, 700, false)]
    [TestCase(1.1, .76, 0, false)]
    [TestCase(.1, .76, .076, false)]
    public void PlayerSmokeRequiresMotionConsistentWithTheInitialOrbit(double elapsed, double speed, double distance, bool expected)
    {
        Assert.AreEqual(expected, PlayerSmokeTest.Advanced(elapsed, speed, distance));
    }

    [TestCase("10000001", "360", "0", "0", "51", "RAAN start")]
    [TestCase("0", "-10000001", "0", "0", "51", "RAAN spread")]
    [TestCase("0", "360", "10000001", "0", "51", "argument of perigee")]
    [TestCase("0", "360", "0", "-10000001", "51", "true anomaly")]
    [TestCase("0", "360", "0", "0", "181", "inclination")]
    [TestCase("10000000", "360", "-10000000", "720", "51", null)]
    public void ConstellationInputRespectsSavedLayoutBounds(string start, string spread, string perigee,
        string anomaly, string inclination, string invalidField)
    {
        var root = new GameObject("Placement");
        root.SetActive(false);
        try
        {
            TMPro.TMP_InputField Input(string text)
            {
                var go = new GameObject("Field", typeof(RectTransform));
                go.transform.SetParent(root.transform, false);
                var input = go.AddComponent<TMPro.TMP_InputField>();
                input.text = text;
                return input;
            }
            var fields = new UIReferences.Placement {
                constellationNamePrefixInputField = Input("Atlas"), constellationMassInputField = Input("900"),
                constellationFuelMassInputField = Input("100"), constellationSemiMajorAxisInputField = Input("7000000"),
                constellationEccInputField = Input("0"), constellationIncDegInputField = Input(inclination),
                constellationArgPDegInputField = Input(perigee), constellationRAANStartDegInputField = Input(start),
                constellationRAANSpreadDegInputField = Input(spread), constellationPlanesInputField = Input("2"),
                constellationSatellitesPerPlaneInputField = Input("4"), constellationWalkerPhaseInputField = Input("1"),
                constellationTrueAnomalyOffsetDegInputField = Input(anomaly)
            };
            var builder = new PlacementSpawnBuilder(new PlacementFieldsUI(fields, null, null, null), null,
                root.AddComponent<SatelliteSpawner>(), SimulationUnits.MetersPerUnit,
                PhysicsConstants.EarthMuMeters, PhysicsConstants.EarthRadiusMeters);
            bool accepted = builder.TryBuildConstellationSpawn(50, out var spawn, out var error);
            if (invalidField != null)
            {
                Assert.False(accepted, invalidField);
                StringAssert.Contains(invalidField, error);
                Assert.IsNull(spawn.Members);
                return;
            }
            Assert.True(accepted, error);
            var data = Fixture();
            data.constellations[0] = ScenarioData.Layout.FromDefinition("atlas", spawn.Definition);
            ScenarioStore.Write(data, path);
            var saved = ScenarioStore.Read(path);
            Assert.IsEmpty(saved.Issues);
            Assert.AreEqual(360, saved.Data.constellations[0].spreadDeg);
        }
        finally { UnityEngine.Object.DestroyImmediate(root); }
    }

    [TestCase("LEO <1>", false)]
    [TestCase("LEO\t1", false)]
    [TestCase("LEO 1", true)]
    public void PlacementNamesMatchScenarioRules(string input, bool accepted)
    {
        Assert.AreEqual(accepted, PlacementValidators.TryGetName(input, "Sat", 1, 15, out _, out _));
        Assert.AreEqual(accepted, ScenarioData.TextOK(input, 128));
    }

    [Test]
    public void OnlyValidGroundReportsRoundTripWithoutRecreatingOrders()
    {
        var data = Fixture();
        string body = data.satellites[0].id;
        var report = new GroundReport {
            body = body, command = "Attitude", state = FleetState.Expired,
            reason = "No station in range at expiry.", ended = data.simulationSeconds
        };
        var future = report.Snapshot();
        future.ended++;
        data.communications.lastReports = new[] { null, future, report, report.Snapshot() };
        ScenarioStore.Write(data, path);
        var saved = ScenarioStore.Read(path);
        Assert.IsEmpty(saved.Issues);
        var last = saved.Data.communications.lastReports.Single();
        Assert.AreEqual(body, last.body);
        Assert.True(last.Missed);
        Assert.AreEqual(report.reason, last.reason);
        Assert.IsFalse(saved.Data.communications.outbox?.Any() == true);
    }

    [Test]
    public void MaintenanceArrivalRoundTripsWithoutInventingLegacyMeasurements()
    {
        var data = Fixture();
        data.communications.operations = new[] { new FleetOperation {
            id = Guid.NewGuid().ToString("N"), title = "Station keeping",
            timing = (int)FleetTiming.Formation, maintainSpacing = true,
            results = data.satellites.Take(3).Select((body, i) => new FleetOperation.Result {
                body = body.id, name = body.name, completed = 2, state = FleetState.Verified,
                arrivalRecorded = i != 0, arrivalMeters = i == 1 ? 4.25 : 0, arrivalMps = i == 1 ? .007 : 0
            }).ToArray()
        } };
        ScenarioStore.Write(data, path);
        var rows = ScenarioStore.Read(path).Data.communications.operations.Single().results;
        Assert.False(rows[0].arrivalRecorded);
        Assert.True(rows[1].arrivalRecorded);
        Assert.AreEqual(4.25, rows[1].arrivalMeters);
        Assert.AreEqual(.007, rows[1].arrivalMps);
        Assert.True(rows[2].arrivalRecorded);
        Assert.AreEqual(0, rows[2].arrivalMeters);
    }


    [TestCase(false)]
    [TestCase(true)]
    public void EllipticalSpacingAndLiveStateRoundTrip(bool timeSpaced)
    {
        var data = Fixture();
        var layout = data.constellations.Single();
        layout.eccentricity = .15;
        layout.anomalyDeg = 70;
        if (timeSpaced) layout.timeSpaced = true;
        var design = layout.Definition();
        Assert.AreEqual(!timeSpaced, design.LegacyAngleSpacing);
        var body = data.satellites.First(b => b.group == layout.id);
        var before = (double[])body.positionM.Clone();
        var velocity = (double[])body.velocityMps.Clone();

        data.constellations[0] = ScenarioData.Layout.FromDefinition(layout.id, design);
        ScenarioStore.Write(data, path);
        var restored = ScenarioStore.Read(path).Data;
        var savedDesign = restored.constellations.Single().Definition();
        Assert.AreEqual(design, savedDesign);
        var savedBody = restored.satellites.Single(b => b.id == body.id);
        CollectionAssert.AreEqual(before, savedBody.positionM);
        CollectionAssert.AreEqual(velocity, savedBody.velocityMps);
    }

    [Test]
    public void SpacingTimersRoundTripAndInvalidHistoryIsDiscarded()
    {
        var data = Fixture();
        Assert.IsTrue(data.satellites.All(b => b.spacing == null));
        Assert.IsTrue(data.satellites.All(b => !b.maintenanceExcluded));
        data.satellites[2].maintenanceExcluded = true;
        data.satellites[1].spacing = new ScenarioData.SpacingTimer { since = 1, ahead = true, confirmed = true };
        data.satellites[2].spacing = new ScenarioData.SpacingTimer { since = data.simulationSeconds + 1 };
        ScenarioStore.Write(data, path);
        var saved = ScenarioStore.Read(path).Data.satellites;
        Assert.AreEqual(1, saved[1].spacing.since);
        Assert.IsTrue(saved[1].spacing.ahead);
        Assert.IsTrue(saved[1].spacing.confirmed);
        Assert.IsNull(saved[2].spacing);
        Assert.IsTrue(saved[2].maintenanceExcluded);
    }

    [Test]
    public void FleetOperationsRoundTrip()
    {
        var data = Fixture();
        Assert.IsFalse(data.communications.requireUplink);
        Assert.IsNull(data.communications.fleet);
        data.communications.requireUplink = true;
        data.satellites[0].fuelReferenceKg=250;
        data.communications.operations=new[]{new FleetOperation {
            id=Guid.NewGuid().ToString("N"),title="Prograde burn",
            results=new[]{new FleetOperation.Result {body=data.satellites[0].id,name="Test",first=1,actual=.9,state=FleetState.Partial}}
        }};
        data.communications.fleet = new ScenarioData.FleetView {
            body=data.satellites[0].id, groupKey="solo", tab=6, filter=3, sort=2, descending=true,
            expanded=new[] { "solo", "g:test", "g:test:2" }
        };
        ScenarioStore.Write(data,path);
        var saved=ScenarioStore.Read(path).Data.communications;
        Assert.IsTrue(saved.requireUplink);
        Assert.AreEqual("solo",saved.fleet.groupKey);
        Assert.AreEqual(FleetState.Partial,saved.operations[0].results[0].state);
        Assert.AreEqual(.9,saved.operations[0].results[0].actual);
        Assert.AreEqual(250,ScenarioStore.Read(path).Data.satellites[0].fuelReferenceKg);
        Assert.AreEqual(data.satellites[0].id,saved.fleet.body);
        Assert.AreEqual(6,saved.fleet.tab);
        Assert.AreEqual(3,saved.fleet.filter);
        Assert.AreEqual(2,saved.fleet.sort);
        Assert.IsTrue(saved.fleet.descending);
        CollectionAssert.AreEqual(data.communications.fleet.expanded,saved.fleet.expanded);
    }

    [Test]
    public void DuplicateCannotDisplaceLastOrderFromFullOutbox()
    {
        var data = Fixture();
        var body = data.satellites[0].id;
        var orders = Enumerable.Range(0, GroundUplinks.MaxPending).Select(i => new UplinkPacket {
            id = Guid.NewGuid().ToString("N"), batch = Guid.NewGuid().ToString("N"), body = body,
            kind = (int)FleetCommand.Kind.Point, created = data.simulationSeconds, deadline = GroundUplinks.Never
        }).ToList();
        var replay = orders[0].Snapshot();
        replay.id = Guid.NewGuid().ToString("N");
        var secondRecipient = orders[0].Snapshot();
        secondRecipient.id = Guid.NewGuid().ToString("N");
        secondRecipient.body = data.satellites[1].id;
        orders.Add(secondRecipient);
        data.communications.outbox = orders.Take(1).Append(replay).Concat(orders.Skip(1)).ToArray();
        Assert.AreEqual(1, data.Validate().Count);
        CollectionAssert.AreEqual(orders, data.communications.outbox);
        Assert.IsEmpty(data.Validate());
    }

    [Test]
    public void FullFleetJsonExportKeepsEveryOrderWhenIndentationExceedsFileLimit()
    {
        var data = Fixture();
        var sample = data.satellites.First();
        data.selectedId = null;
        string Id() => Guid.NewGuid().ToString("N");
        const string history = "T+1234567.8s   Uplink 854a94 Station keeping / failed / Propulsion settings or available burn slots changed.";
        data.satellites = Enumerable.Range(0, SimulationLimits.MaxSatellites).Select(i => new ScenarioData.Craft {
            id = Id(), name = "Sample satellite in a long-running constellation with ground station telemetry, original catalog number #" + i,
            positionM = sample.positionM, velocityMps = sample.velocityMps, rotation = sample.rotation, direction = sample.direction,
            dryKg = 900, fuelKg = 100, radiusM = 10, ispS = 350, thrustN = 1000, throttle = 1,
            history = Enumerable.Repeat(history, 32).ToArray()
        }).ToArray();
        var radio = data.communications;
        double now = data.simulationSeconds;
        const int pending = GroundUplinks.MaxPending;
        radio.operations = Enumerable.Range(0, pending + 2).Select(j => new FleetOperation {
            id = Id(), title = "Prograde", created = now, ground = true,
            results = data.satellites.Select(s => new FleetOperation.Result {
                body = s.id, name = s.name, first = 1, state = j < pending ? FleetState.Waiting : FleetState.Verified
            }).ToArray()
        }).ToArray();
        ScenarioPlan.Command Burn(int n) => new() {
            start = now + 60 * (n + 1), duration = 1, marker = new float[] { 700, 2, 3 }, deltaVMps = 1
        };
        radio.outbox = radio.operations.Take(pending).SelectMany((op, k) => data.satellites.Select(s => new UplinkPacket {
            id = Id(), batch = op.id, body = s.id, created = now, deadline = Burn(k).start, scale = 1, isp = 350, thrust = 1000,
            burns = new[] { Burn(k) }, prior = k == 0 ? null : Enumerable.Range(0, k).Select(Burn).ToArray()
        })).ToArray();
        string export = ScenarioStore.Named(store.Exchange, "Fleet", ".json");
        ScenarioStore.Write(data, export, plain: true);
        var result = ScenarioStore.Read(export, plain: true);
        Assert.IsEmpty(result.Issues);
        CollectionAssert.AreEqual(radio.outbox.Select(p => p.id), result.Data.communications.outbox.Select(p => p.id));
        Assert.AreEqual(data.satellites.Length * 32, result.Data.satellites.Sum(b => b.history.Length));
    }

    [Test]
    public void RelativeUploadSurvivesItsPreviewTimeOnDisk()
    {
        var data=Fixture();
        var now=data.simulationSeconds;
        string batch=Guid.NewGuid().ToString("N");
        data.communications.lastBatch=batch;
        data.communications.batchSize=1;
        data.communications.outbox=new[]{new UplinkPacket {
            id=Guid.NewGuid().ToString("N"),body=data.satellites[0].id,batch=batch,
            created=now,deadline=GroundUplinks.Never,progress=2.5,delay=15,amount=2,byDuration=true,
            timing=(int)FleetTiming.AfterReceipt,thrust=200,isp=350,scale=1,
            burns=new[]{new ScenarioPlan.Command {start=now+21,duration=2,type=0,marker=new float[]{700,0,0}}}
        }};
        data.simulationSeconds+=500;
        ScenarioStore.Write(data,path);
        var saved=ScenarioStore.Read(path).Data.communications;
        var packet=saved.outbox.Single();
        Assert.AreEqual(batch,saved.lastBatch);
        Assert.AreEqual(batch,packet.batch);
        Assert.AreEqual(15,packet.delay);
        Assert.AreEqual(GroundUplinks.Never,packet.deadline);
        Assert.IsTrue(packet.Flexible && packet.byDuration);
    }

    [Test]
    public void StationKeepingUploadPreservesReferenceAndDeliveryRules()
    {
        var data=Fixture();
        var now=data.simulationSeconds;
        var b=data.satellites[0];
        var leader=data.satellites[1].id;
        var id=Guid.NewGuid().ToString("N");
        ScenarioPlan.Command Leg(int seconds) => new() {
            start=now+seconds,duration=1,marker=new float[]{700,0,0},vector=new float[]{0,0,1}
        };
        data.communications.outbox=new[]{new UplinkPacket {
            id=Guid.NewGuid().ToString("N"),body=b.id,batch=id,partner=leader,
            created=now,deadline=GroundUplinks.Never,progress=3,delay=60,thrust=200,isp=350,scale=1,
            timing=(int)FleetTiming.Formation,maintainSpacing=true,wholePlane=true,fuelLimit=3.25,
            burns=new[]{Leg(120),Leg(4000)}
        }};
        data.communications.operations=new[]{new FleetOperation {
            id=id,title="Station keeping",ground=true,maintainSpacing=true,timing=(int)FleetTiming.Formation,
            results=new[]{new FleetOperation.Result {body=b.id,name=b.name,reference=leader,state=FleetState.Waiting}}
        }};
        ScenarioStore.Write(data,path);
        var saved=ScenarioStore.Read(path).Data.communications;
        var operation=saved.operations.Single();
        var upload=saved.outbox.Single();
        Assert.True(operation.maintainSpacing && upload.maintainSpacing && upload.wholePlane);
        Assert.AreEqual(leader,operation.results.Single().reference);
        Assert.AreEqual(leader,upload.partner);
        Assert.AreEqual(3,upload.progress);
        Assert.AreEqual(FleetState.Waiting,operation.results.Single().state);
        Assert.AreEqual(3.25,upload.fuelLimit);

        data.communications.outbox=null;
        data.communications.operations.Single().results.Single().state=FleetState.Deferred;
        var objective=new ScenarioData.Maintenance { body=b.id,reference=leader,batch=id,
            nextAttempt=now+120,attempts=2,fuelLimit=upload.fuelLimit,wholePlane=true };
        data.communications.maintenance=new[]{objective};
        ScenarioStore.Write(data,path);
        saved=ScenarioStore.Read(path).Data.communications;
        Assert.AreEqual(FleetState.Deferred,saved.operations.Single().results.Single().state);
        var restored=saved.maintenance.Single();
        Assert.AreEqual(now+120,restored.nextAttempt);
        Assert.AreEqual(2,restored.attempts);
        Assert.AreEqual(3.25,restored.fuelLimit);
        Assert.True(restored.wholePlane);
        objective.reference=b.id;
        Assert.IsNotEmpty(data.Validate());
        Assert.IsEmpty(data.communications.maintenance);
        Assert.AreEqual(FleetState.Unverified,data.communications.operations.Single().results.Single().state);
    }

    [Test]
    public void UploadRoundTripPreservesPartialTransmissionAndRejectsDuplicates()
    {
        var data=Fixture();
        var when=data.simulationSeconds;
        var packet=new UplinkPacket { id=Guid.NewGuid().ToString("N"),body=data.satellites[0].id,
            created=when,deadline=when+60,progress=2.5,station=data.communications.stations[0].id,
            thrust=200,isp=350,scale=1,burns=new[]{new ScenarioPlan.Command {
                start=when+60,duration=1,type=0,marker=new float[]{700,0,0} }} };
        data.communications.outbox=new[]{packet};
        ScenarioStore.Write(data,path);
        var saved=ScenarioStore.Read(path).Data.communications.outbox.Single();
        Assert.AreEqual(packet.id,saved.id);
        Assert.AreEqual(packet.station,saved.station);
        Assert.AreEqual(2.5,saved.progress);
        data.communications.outbox=new[]{packet,packet};
        Assert.IsNotEmpty(data.Validate());
        Assert.AreEqual(1,data.communications.outbox.Length);
    }

    [TestCase(false, false)]
    [TestCase(false, true)]
    [TestCase(true, false)]
    [TestCase(true, true)]
    public void RestoreRejectsRepeatedOrCompletedLegsOnlyOnAffectedCraft(bool tracked, bool completed)
    {
        var data = Fixture();
        var body = data.satellites[0];
        var other = data.satellites[1];
        string batch = Guid.NewGuid().ToString("N");
        ScenarioPlan.Command Burn(int offset) => new() {
            batch = batch, start = data.simulationSeconds + offset, duration = 2, marker = new float[3]
        };
        var burns = completed ? new[] { Burn(60) } : new[] { Burn(60), Burn(120) };
        if (tracked) data.plan = new ScenarioPlan { body = body.id, burns = burns };
        else body.orders = burns;
        other.orders = new[] { Burn(60), Burn(120) };
        other.orders[0].moreInBatch = true;
        other.orders[1].leg = 1;
        data.communications.operations = new[] { new FleetOperation {
            id = batch, title = "Transfer", results = new[] {
                new FleetOperation.Result { body = body.id, name = body.name, completed = completed ? 1 : 0,
                    state = completed ? FleetState.Verified : FleetState.Onboard },
                new FleetOperation.Result { body = other.id, name = other.name, state = FleetState.Onboard }
            }
        } };
        Assert.IsNotEmpty(data.Validate());
        Assert.IsNull(data.plan);
        Assert.IsNull(body.orders);
        Assert.AreEqual(2, other.orders.Length);
        var rows = data.communications.operations.Single().results;
        Assert.AreEqual(completed ? FleetState.Verified : FleetState.Unverified, rows[0].state);
        Assert.AreEqual(FleetState.Onboard, rows[1].state);
        Assert.IsEmpty(data.Validate());
    }

    [Test]
    public void OnboardPlansRoundTripAndInvalidOrdersAreIsolated()
    {
        var data=Fixture();
        var b=data.satellites[0];
        b.orders=new[]{new ScenarioPlan.Command { start=data.simulationSeconds+10,duration=2,
            marker=new float[]{700,0,0},type=(int)BurnType.Retrograde }};
        b.history=new[]{"Scheduled"};
        b.orders[0].batch=Guid.NewGuid().ToString("N");
        b.orders[0].leg=1;
        b.orders[0].vector=new float[]{0,0.6f,-0.8f};
        b.orders[0].deltaVMps=1.23456789;
        data.communications.operations=new[]{new FleetOperation {
            id=b.orders[0].batch,title="Transfer",
            results=new[]{new FleetOperation.Result {body=b.id,name=b.name,completed=1,state=FleetState.Onboard}}
        }};
        ScenarioStore.Write(data,path);
        var read=ScenarioStore.Read(path).Data;
        Assert.AreEqual(b.orders[0].start,read.satellites[0].orders[0].start);
        CollectionAssert.AreEqual(b.orders[0].vector,read.satellites[0].orders[0].vector);
        Assert.AreEqual(b.orders[0].deltaVMps,read.satellites[0].orders[0].deltaVMps);
        Assert.AreEqual("Scheduled",read.satellites[0].history[0]);
        Assert.AreEqual(FleetState.Onboard,read.communications.operations[0].results[0].state);
        read.satellites[0].orders[0].duration=-1;
        Assert.IsNotEmpty(read.Validate());
        Assert.IsNull(read.satellites[0].orders);
        Assert.AreEqual(FleetState.Unverified,read.communications.operations[0].results[0].state);
        Assert.AreEqual(data.satellites.Length,read.satellites.Length);
    }

    [Test]
    public void NetworkPresetsRoundTripAndPortableLayoutsExcludeMaintenance()
    {
        for(int i=0;i<GroundNetwork.Names.Length;i++)
            GroundNetwork.Validate(GroundNetwork.Preset(i));
        Assert.IsTrue(GroundNetwork.Preset(5).All(s=>s.disabled));
        var data=Fixture();
        var network=GroundNetwork.Preset(3);
        network[0].channels=3;
        network[0].offlineFrom=10;
        network[0].offlineUntil=300;
        data.communications.stations=network;
        data.communications.stationBudget=12;
        ScenarioStore.Write(data,path);
        var saved=ScenarioStore.Read(path).Data.communications;
        Assert.AreEqual(12,saved.stationBudget);
        Assert.AreEqual(300,saved.stations[0].offlineUntil);
        GroundNetwork.Save(directory,"Network example",network);
        var imported=GroundNetwork.Read(Path.Combine(directory,"Network example.json"));
        Assert.AreEqual(3,imported[0].channels);
        Assert.AreEqual(0,imported[0].offlineUntil);
        Assert.AreEqual("Fairbanks",imported[0].name);
        Assert.AreEqual(300,network[0].offlineUntil);
        Assert.Throws<IOException>(()=>GroundNetwork.Save(directory,"Network example",network));
        Assert.Throws<InvalidDataException>(()=>GroundNetwork.Save(directory,"../path",network));
        var duplicate=network[0].Copy();
        duplicate.id=99;
        duplicate.name="Another";
        Assert.Throws<InvalidDataException>(()=>GroundNetwork.Validate(new[]{duplicate,network[0]}));
    }

    [Test]
    public void FleetForecastReportsNetworkTransitions()
    {
        var strip=new ContactStrip { Epoch=100, Valid=5 };
        strip.Samples[2]=strip.Samples[3]=true;
        Assert.AreEqual("AOS  00:00:50",FleetForecast.FormatContactTransition(strip,110,false));
        Assert.AreEqual("LOS  00:00:59",FleetForecast.FormatContactTransition(strip,161,true));
        Assert.AreEqual("Unavailable",FleetForecast.FormatContactTransition(strip,250,false));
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
        "Tests/EditMode/ScenarioTests/BaselineV1.json"),true).Data;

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
                new ScenarioPlan.Command{start=when+20,duration=3,type=3,marker=new float[3],deltaVMps=.0123456789}
            }
        };
        ScenarioStore.Write(data,path);
        var restored=ScenarioStore.Read(path).Data.plan.burns[1];
        Assert.AreEqual(when+20,restored.start);
        Assert.AreEqual(plan.burns[1].deltaVMps,restored.deltaVMps);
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
    public void SavingChangesBeforeRestorePreservesBothVersions()
    {
        var data = Fixture();
        data.step = 1;
        ScenarioStore.Write(data,path);
        data.step = 2;
        ScenarioStore.Write(data,path);
        data.step = 3;
        Assert.True(ScenarioMenu.NeedsSaveCopy(path,false,path));
        Assert.True(ScenarioMenu.NeedsSaveCopy(null,false,path));
        Assert.Throws<IOException>(() => store.NewSavePath("Test"));
        string copy = store.NewSavePath("Changes");
        Assert.True(ScenarioMenu.NeedsSaveCopy(copy,true,path));
        Assert.False(ScenarioMenu.NeedsSaveCopy(copy,false,path));
        Assert.False(ScenarioMenu.NeedsSaveCopy(path,false,null));
        ScenarioStore.Write(data,copy);
        Assert.AreEqual(1,ScenarioStore.Read(path+".bak").Data.step);
        Assert.AreEqual(2,ScenarioStore.Read(path).Data.step);
        Assert.AreEqual(3,ScenarioStore.Read(copy).Data.step);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void PolarFlightRoundTripsForManualAndAutomaticSaves(bool manual)
    {
        var data = Fixture();
        var body = data.satellites[0];
        body.radiusM = 300;
        body.positionM = new double[] { 0,6370000,0 };
        string target = manual ? path : store.Automatic(3);
        ScenarioStore.Write(data,target,manual);
        CollectionAssert.AreEqual(body.positionM,ScenarioStore.Read(target).Data.satellites[0].positionM);

        // The center is above the pole, but the spacecraft still intersects Earth.
        body.positionM[1] = PhysicsConstants.EarthRadiusMeters * Wgs84.AxisRatio + 150;
        Assert.Throws<InvalidDataException>(() => ScenarioStore.Write(data,target,manual));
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
