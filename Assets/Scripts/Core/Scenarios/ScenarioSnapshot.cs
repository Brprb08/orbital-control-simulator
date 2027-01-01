using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Unity.Mathematics;
using UnityEngine;

internal static class ScenarioSnapshot
{
    private const double Unit = SimulationUnits.MetersPerUnit;
    internal static double[] SI(double3 v) => new[] { v.x*Unit, v.y*Unit, v.z*Unit };
    private static double3 World(double[] a) => new double3(a[0],a[1],a[2])/Unit;
    internal static float[] Vec(Vector3 v) => new[] { v.x,v.y,v.z };
    internal static Vector3 Vec(float[] a) => new(a[0],a[1],a[2]);
    internal static float[] Rot(Quaternion q) => new[] { q.x,q.y,q.z,q.w };
    private static Quaternion Rot(float[] a) => new Quaternion(a[0],a[1],a[2],a[3]).normalized;

    internal static ScenarioData.SpacingTimer CaptureSpacing(FormationSpacing.Reading reading)
    {
        if (reading.State is not (FormationSpacing.Status.Observing or FormationSpacing.Status.Drifting))
            return null;
        return new ScenarioData.SpacingTimer {
            since = reading.Since, ahead = reading.ErrorDegrees > 0,
            confirmed = reading.State == FormationSpacing.Status.Drifting
        };
    }

    internal static void RestoreSpacing(ScenarioData data, SimContext ctx, Dictionary<string, NBody> byId)
    {
        // Only the direction and latch are needed to resume the timer. Sample
        // again immediately, once the tracked and background plans are restored.
        foreach (var craft in data.satellites)
        {
            var timer = craft.spacing;
            if (!byId[craft.id].TryGetComponent<ConstellationMember>(out var member)) continue;
            member.SetMaintenanceExcluded(craft.maintenanceExcluded);
            if (timer == null || craft.maintenanceExcluded) continue;
            member.Spacing = new FormationSpacing.Reading(
                timer.confirmed ? FormationSpacing.Status.Drifting : FormationSpacing.Status.Observing,
                timer.ahead ? 1 : -1, timer.since);
        }
        ctx.ConstellationRegistry.Monitor?.Refresh();
    }

    // Version 2 stores the displayed plan separately. Emit each queue exactly once.
    internal static ScenarioPlan.Command[] CaptureOrders(NBody body, ScenarioPlan plan = null) =>
        body.Onboard.Count == 0 || body.ScenarioId == plan?.body ? null :
            body.Onboard.Select(ScenarioPlan.Command.FromOnboard).ToArray();

    internal static void RestoreOrders(NBody body, ScenarioPlan.Command[] orders)
    {
        if (orders == null) return;
        foreach (var command in orders)
            body.Onboard.Schedule(ScenarioPlan.ManualNode(body, command));
    }

    internal static void RestorePlan(ScenarioPlan plan, SimContext ctx, Dictionary<string, NBody> bodies)
    {
        var body = bodies[plan.body];
        if (ctx.CameraController.CurrentBody != body) ctx.CameraController.TrackBody(body);
        var manager = ctx.ManeuverNodeManager;
        if (plan.target == null)
        {
            RestoreOrders(body, plan.burns);
            manager.AttachSchedule(body);
            return;
        }

        var target = bodies[plan.target];
        double now = ctx.BodyRuntimeCoordinator.SimulationTimeSeconds;
        var result = plan.RebuildEncounter(body, target, ctx.BodyService, now);
        if (!manager.InstallSchedule(body, target, result, now, ManeuverNodeManager.ScheduleSource.Restore))
            throw new InvalidDataException("Could not restore the scheduled rendezvous burns.");
    }

    internal static ScenarioData Capture(SimContext ctx, string name, string created)
    {
        var clock = ctx.BodyRuntimeCoordinator;
        var cam = ctx.CameraMovement;
        var earth = ctx.BodyService.CentralBody;
        var now = DateTime.UtcNow.ToString("O");
        var plan = ScenarioPlan.Capture(ctx.ManeuverNodeManager);
        var craft = new List<ScenarioData.Craft>(ctx.BodyService.SatelliteCount);
        foreach (var b in ctx.BodyService.Satellites)
        {
            if (!b || b.isReferenceOrbit) continue;
            if (b.isThrusting || clock.IsPendingRemoval(b))
                throw new InvalidOperationException("Finish the burn or wait for impact cleanup first.");
            var att = b.GetComponent<AttitudeController>();
            var member = b.GetComponent<ConstellationMember>();
            craft.Add(new ScenarioData.Craft
            {
                id=b.ScenarioId, name=b.name,
                positionM=SI(b.state.position-earth.state.position), velocityMps=SI(b.state.velocity-earth.state.velocity),
                radiusM=b.radius*(float)Unit, dryKg=b.DryMassKilograms, fuelKg=b.FuelMassKilograms,
                fuelReferenceKg=b.FuelReferenceKg, orders=CaptureOrders(b,plan), history=b.Onboard.History.ToArray(),
                throttle=b.ThrustScale, thrustN=b.EngineThrustNewtons, ispS=b.SpecificImpulseSeconds,
                unlimited=b.UnlimitedPropellant, deltaVMps=b.DeliveredDeltaVMetersPerSecond,
                density=b.atmosphericDensity0, dragAreaM2=b.ConfiguredArea, dragCoefficient=b.dragCoefficient,
                rotation=Rot(b.transform.rotation), direction=Vec(att.inertialDirection), pointing=(int)att.mode,
                resumePointing=(int)att.ResumeMode,
                slew=att.maxSlewRateDegPerSec, roll=att.rollHold, snap=att.snapAttitude,
                group=member?.constellationId, plane=member?.planeIndex ?? 0, slot=member?.slotIndex ?? 0,
                departed=member && member.hasDepartedIdealSlot,
                maintenanceExcluded=member && member.MaintenanceExcluded,
                spacing=member ? CaptureSpacing(member.Spacing) : null
            });
        }
        var layouts = new List<ScenarioData.Layout>();
        foreach (var g in ctx.ConstellationRegistry.Constellations)
        {
            if (!g.Planes.Any(p => p.Members.Count > 0)) continue;
            layouts.Add(ScenarioData.Layout.FromDefinition(g.Id, g.Definition));
        }
        var communications = CommunicationsSnapshot.Capture(ctx);
        ctx.UIRoot.CaptureCommunicationsView(communications);
        var tracked = ctx.CameraController.CurrentBody;
        return new ScenarioData
        {
            enableJ2=ctx.EnableJ2, disableDrag=ctx.DisableDrag,
            utcTicks=ctx.Sky?.Utc.Ticks ?? 0, sidereal=ctx.Sky?.Sidereal == true, dynamicSun=ctx.Sky?.DynamicSun == true,
            saveVersion=2, workspace=ctx.UIRoot.CaptureWorkspace(), plan=plan, name=name, gameVersion=Application.version, createdUtc=created ?? now, modifiedUtc=now,
            simulationSeconds=clock.SimulationTimeSeconds, step=clock.simulationStep, earthRotation=Rot(earth.transform.rotation),
            paused=ctx.TimeController.Paused, warp=ctx.TimeController.SavedScale,
            cameraMode=(int)ctx.CameraController.Mode, selectedId=tracked && !tracked.isCentralBody ? tracked.ScenarioId : null,
            formation = ctx.Approaches?.CaptureFormation(clock.SimulationTimeSeconds),
            distance=cam.distance, pivotRotation=Rot(cam.cameraPivotTransform.rotation),
            cameraRotation=Rot(cam.cameraTransform.rotation), cameraPosition=Vec(cam.cameraTransform.position),
            satellites=craft.ToArray(), constellations=layouts.ToArray(), communications=communications
        };
    }

    internal static void Apply(ScenarioData data, SimContext ctx, SatelliteSpawner spawner)
    {
        var earth = ctx.BodyService.CentralBody;
        ctx.EnableJ2=data.enableJ2;
        ctx.DisableDrag=data.disableDrag;
        ctx.TutorialController.SkipTutorial();
        ctx.BodyRuntimeCoordinator.RestoreClock(data.step,data.simulationSeconds);
        earth.transform.rotation = Rot(data.earthRotation);
        ctx.Sky?.Set(data.utcTicks == 0 ? DateTime.UtcNow : new DateTime(data.utcTicks, DateTimeKind.Utc),
            data.utcTicks != 0 && data.sidereal, data.utcTicks != 0 && data.dynamicSun);
        var byId = new Dictionary<string,NBody>();
        var designs = data.constellations.ToDictionary(d => d.id);
        ctx.BodyService.BeginBulkRegistration();
        try
        {
            foreach (var c in data.satellites)
            {
                var pos = World(c.positionM) + earth.state.position;
                var vel = World(c.velocityMps) + earth.state.velocity;
                var b = spawner.SpawnSatellite(c.name,pos.ToVector3(),c.dryKg,vel.ToVector3(),false,fuelMassKg:c.fuelKg);
                if (!b || !b.TrySetMassesKilograms(c.dryKg,c.fuelKg) || !b.TrySetDragAreaSquareMeters(c.dragAreaM2) ||
                    !b.TryConfigurePropulsion(c.thrustN,c.ispS,c.throttle) || !b.TrySetUnlimitedPropellant(c.unlimited))
                    throw new InvalidOperationException("Unable to restore " + c.name);
                b.RestoreFuelReference(c.fuelReferenceKg);
                b.ScenarioId = c.id;
                b.RestoredState = true;
                b.radius = c.radiusM/(float)Unit;
                b.dragCoefficient = c.dragCoefficient;
                b.atmosphericDensity0 = c.density;
                b.cumulativeDeltaVUsed = c.deltaVMps/1000;
                b.state = new NBody.OrbitalState(pos, vel);
                b.SyncAfterBatch();
                b.Onboard.RestoreHistory(c.history);
                RestoreOrders(b, c.orders);
                SatelliteSizing.ApplyVisualScale(b);
                b.transform.rotation = Rot(c.rotation);
                var att = b.GetComponent<AttitudeController>();
                att.inertialDirection=Vec(c.direction);
                att.maxSlewRateDegPerSec=c.slew;
                att.rollHold=c.roll;
                att.snapAttitude=c.snap;
                att.RestoreMode((AttitudeController.PointingMode)c.pointing, (AttitudeController.PointingMode)c.resumePointing);
                byId.Add(c.id,b);
                if (string.IsNullOrEmpty(c.group)) continue;
                var d = designs[c.group];
                var meta = b.gameObject.AddComponent<ConstellationMember>();
                meta.Configure(d.id,d.name,c.plane,c.slot,c.plane*d.slots+c.slot+1);
                meta.hasDepartedIdealSlot=c.departed;
            }
            foreach (var group in data.satellites.Where(c => !string.IsNullOrEmpty(c.group)).GroupBy(c => c.group))
                ctx.ConstellationRegistry.RegisterConstellation(group.Key,designs[group.Key].Definition(),
                    group.OrderBy(c => c.plane).ThenBy(c => c.slot).Select(c => byId[c.id]).ToArray());
        }
        finally { ctx.BodyService.EndBulkRegistration(); }
        CommunicationsSnapshot.Restore(ctx, data.communications, byId);
        ctx.UIRoot.RestoreCommunicationsView(data.communications, byId);
        var cam=ctx.CameraMovement;
        if (data.cameraMode == (int)CameraMode.Free || byId.Count == 0)
        {
            ctx.CameraController.RestoreFreeView(Vec(data.cameraPosition), Rot(data.cameraRotation));
        }
        else
        {
            ctx.CameraController.TrackBody(data.selectedId != null ? byId[data.selectedId] : byId.Values.First());
            if (data.cameraMode == (int)CameraMode.Earth) ctx.CameraController.SwitchToEarthCam();
            cam.cameraPivotTransform.rotation = Rot(data.pivotRotation);
        }
        cam.distance = data.distance;
        ctx.TimeController.SetTimeScale(data.warp);
        if (!ctx.TimeController.Paused) ctx.TimeController.TogglePause();
        ctx.UIRoot.RefreshAllUi();
        if (data.plan != null) RestorePlan(data.plan, ctx, byId);
        RestoreSpacing(data,ctx,byId);
        ctx.Approaches?.RestoreFormation(data.formation, byId);
        NBody observed = null;
        if (data.workspace?.rendezvousTarget != null && ctx.CameraController.CurrentBody?.ScenarioId == data.selectedId)
            byId.TryGetValue(data.workspace.rendezvousTarget, out observed);
        ctx.UIRoot.RestoreWorkspace(data.workspace, observed);
    }
}
