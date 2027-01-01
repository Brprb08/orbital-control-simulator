using System;
using Unity.Mathematics;
using UnityEngine;

/// <summary>Advances all bodies on a shared clock, splitting a tick at radio, command and contact boundaries.</summary>
internal sealed class BodyPhysicsStepper : IDisposable
{
    private static readonly Unity.Profiling.ProfilerMarker BatchMarker = new("Orbit.FlightBatch");
    private static readonly Unity.Profiling.ProfilerMarker CoastMarker = new("Orbit.Integration");
    private static readonly Unity.Profiling.ProfilerMarker SyncMarker = new("Orbit.PublishState");
    private static readonly Unity.Profiling.ProfilerMarker MaintenanceMarker = new("Orbit.Maintenance");
    private readonly BodyService bodyService;
    private readonly SimContext ctx;
    private readonly FlightBatch fleet = new();
    private readonly SweptContacts contacts;
    private readonly FleetIntegrator integrator;
    private double integrationTime;
    private bool refreshSpacing;

    public BodyPhysicsStepper(BodyService bodyService, SimContext ctx)
    {
        this.bodyService = bodyService;
        this.ctx = ctx;
        contacts = new SweptContacts(fleet);
        integrator = new FleetIntegrator(fleet);
        bodyService.MembershipChanged += RebuildSatelliteCache;
        RebuildSatelliteCache();
    }

    public void Dispose() => bodyService.MembershipChanged -= RebuildSatelliteCache;

    // Run complete ticks until the render budget expires or a forecast is pending.
    internal void AdvanceEventWarp()
    {
        double frameBudgetSeconds = bodyService.SatelliteCount >= 128 ? .012 : .009;
        var clock = ctx.TimeController;
        double until = Time.realtimeSinceStartupAsDouble + frameBudgetSeconds;
        do
        {
            if (clock.Destination == null || clock.ActiveTimeScale <= 0) return;
            if (ctx.Approaches != null && !ctx.Approaches.ReadyForWarp()) return;
            double step = clock.NextPhysicsStep();
            var stop = clock.Destination;
            if (stop == null) return;
            if (step > 0) Step(step, stop.StopAfterRadio);
            clock.CheckArrival(stop);
        } while (Time.realtimeSinceStartupAsDouble < until);
    }

    // During an event warp the caller may stop on a completed radio slice.
    // The entire fleet, sky and maintenance clock must end on the same epoch.
    internal void Step(double stepDt, Func<bool> stopAfterRadio = null)
    {
        if (!double.IsFinite(stepDt) || stepDt <= 0 || stepDt > float.MaxValue) return;
        // Radio boundaries can add batches. All spacecraft share the same burn
        // boundaries inside each batch, regardless of the current camera target.
        bool clearCoast = false;
        int membership = bodyService.MembershipVersion;
        bool eventWarp = ctx?.TimeController?.Destination != null;
        double remaining = stepDt;
        while (remaining > 0f)
        {
            if (fleet.Bodies.Count == 0)
            {
                // Keep UTC moving in an empty sandbox, including after the final removal.
                if (ctx?.Sky != null) ctx.BodyRuntimeCoordinator.AdvanceSimulation((float)remaining);
                break;
            }
            // A coast target is a double epoch. Integrate the representable
            // part first and carry its residual through the same physical path.
            float chunk = FleetIntegrator.BoundedStep(remaining);
            if (chunk <= 0) break;
            var observe = ctx?.BodyRuntimeCoordinator?.ObservationInterval;
            if (observe != null)
            {
                // A rounded float slice may land a few nanoseconds short of
                // cutoff. Resolve that tail without charging an extra 20 ms.
                const float minimumSlice = .00001f;
                double limit = observe();
                if (limit > 0 && limit < chunk && chunk > minimumSlice)
                    chunk = Math.Max(minimumSlice, (float)limit);
            }
            bool transmit=ctx?.GroundControl==true && ctx.Uplinks.Active;
            if (transmit) chunk = ctx.Uplinks.Begin(chunk);
            if (membership != bodyService.MembershipVersion) clearCoast = false;
            chunk = StepAllBodiesBatch(chunk, remaining, remaining == stepDt, ref clearCoast);
            if (ctx?.Sky==null && fleet.Earth) RotateCentralBodyVisual(fleet.Earth,chunk);
            if (transmit)
            {
                ctx.Sky?.Refresh();
                ctx.Uplinks.Finish(chunk, moreSlices: chunk < remaining);
            }
            remaining -= chunk;
            bool interrupted = eventWarp && membership != bodyService.MembershipVersion;
            if (interrupted) ctx.TimeController.SetTimeScale(1);
            if (remaining > 0 && (interrupted || ctx?.BodyRuntimeCoordinator?.EndTickRequested == true ||
                (transmit && stopAfterRadio?.Invoke() == true)))
            {
                // Intermediate slices publish velocities but normally defer
                // transforms and force clearing to the end of the tick.
                foreach (var body in fleet.Bodies)
                    if (body) body.SyncAfterBatch();
                stepDt -= remaining;
                break;
            }
        }
        ctx?.Sky?.Refresh();
        if (refreshSpacing)
        {
            refreshSpacing=false;
            ctx.ConstellationRegistry?.Monitor?.Refresh();
        }
        // Planning is independent of radio availability and the transmission
        // substeps inside a physics tick.
        using (MaintenanceMarker.Auto()) ctx?.Maintenance.Tick((float)stepDt);
    }

    private static void RotateCentralBodyVisual(NBody body, float stepDt)
    {
        float deltaAngle = -SimulationSky.EarthRotationRate * stepDt;
        body.transform.Rotate(Vector3.up, deltaAngle);
    }

    private float StepAllBodiesBatch(float stepDt, double remaining, bool firstBatch, ref bool clearCoast)
    {
        using var sample = BatchMarker.Auto();
        int n = fleet.Bodies.Count;

        BodyRuntimeCoordinator runtime = ctx?.BodyRuntimeCoordinator;
        double simulationTime = runtime != null ? runtime.SimulationTimeSeconds : 0;

        integrationTime = simulationTime;
        bool coasting = fleet.Capture(bodyService.CentralBody, ctx?.J2Scale ?? 0, simulationTime, ctx?.ConstellationRegistry);
        double3 center = fleet.Earth != null ? fleet.Earth.state.position : double3.zero;
        // Test the entire coast before suppressing distant drag. The same swept
        // bounds cover every radio slice until a command, force or new member
        // invalidates them. A possible approach still takes the full narrow path.
        if (!coasting) clearCoast = false;
        else if (firstBatch && stepDt < remaining)
            clearCoast = !contacts.MayReachEarth(remaining, runtime) && !contacts.MayContact(remaining, runtime);
        fleet.FilterDistantDrag(stepDt);
        using (CoastMarker.Auto())
        {
            if (clearCoast && ctx?.ManeuverNodeManager?.HasRendezvousPlan != true)
            {
                fleet.Powered.Clear();
                integrator.IntegrateSlice(stepDt, center, integrationTime, ctx?.ConstellationRegistry);
                integrationTime += stepDt;
            }
            else stepDt = (float)IntegrateChunk(n, stepDt, center);
        }

        foreach (int index in fleet.Commanded)
            FinishOnboard(index,simulationTime+stepDt);
        using (SyncMarker.Auto()) ApplyIntegratedBodyStates(n, runtime, stepDt >= remaining, firstBatch, simulationTime + stepDt);

        runtime?.AdvanceSimulation(stepDt);
        runtime?.FlushPendingRemovals();
        return stepDt;
    }

    private void ApplyIntegratedBodyStates(int n, BodyRuntimeCoordinator runtime, bool endOfTick, bool firstBatch, double time)
    {
        var earth = fleet.Earth;
        bool checkRemoval = runtime && earth;
        for (int i = 0; i < n; i++)
        {
            var b = fleet.Bodies[i];
            if (b == null)
                continue;
            AdvanceAttitude(i, time);
            double3 previousPosition = b.state.position;
            b.state.position = fleet.Positions[i];
            b.state.velocity = fleet.Velocities[i];

            b.SyncAfterBatch(previousPosition, endOfTick, firstBatch);
            if (checkRemoval && !runtime.IsPendingRemoval(b)) runtime.CheckSatellitePosition(b, earth);
        }
    }

    // A single tick can enter the pointing lead, complete an ignition and
    // start preparing for another. Charge only the elapsed time to each slew.
    // The last integrated state is authoritative even between radio slices.
    private void AdvanceAttitude(int index, double time)
    {
        var attitude = fleet.Attitudes[index];
        double from = fleet.AttitudeEpoch[index];
        if (time < from) return;
        fleet.AttitudeEpoch[index] = time;
        var center = fleet.Earth ? fleet.Earth.state.position : default;
        var node = fleet.Bodies[index].NextCommand;
        var r = fleet.Positions[index] - center;
        var v = fleet.Velocities[index];
        var nozzle = node?.guidance?.PointAt(time, r, v);
        if (attitude) attitude.Advance((float)(time - from), r.ToVector3(), v.ToVector3(), nozzle);
        if (node != null && node.guidance == null && time >= node.burnTime - ScheduledBurn.Lead(attitude))
            node.guidance = new ScheduledBurn(node, attitude, time, fleet.Mu, r, v);
    }

    private void FinishOnboard(int index,double time)
    {
        var body=fleet.Bodies[index];
        var node=body.NextCommand;
        if (node==null || time<node.burnTime) return;
        // A dry engine cannot resume while there are onboard orders. Retire only
        // the due command, leaving later commands at their original ignition times.
        if (!body.HasUsableThrust)
            node.earlyCutoff = Math.Min(time, node.earlyCutoff ?? node.burnTime);
        else if (time<ManeuverBurnMath.GetBurnEndTime(node)) return;
        AdvanceAttitude(index, time);
        refreshSpacing |= TransferProgress.RecordArrival(ctx,node,time,index,fleet.Bodies,fleet.Positions,fleet.Velocities);
        body.Onboard.Complete(node);
    }

    // One shared slice ends at the next event on any spacecraft. No individual
    // satellite advances the simulation clock or bypasses the swept collision check.
    private double LimitForCommands(double slice)
    {
        fleet.Powered.Clear();
        foreach (int index in fleet.Commanded)
        {
            var body=fleet.Bodies[index];
            FinishOnboard(index,integrationTime);
            var node=body.NextCommand;
            if (node==null || ctx.BodyRuntimeCoordinator.IsPendingRemoval(body)) continue;
            if (node.guidance == null)
            {
                double untilTurn = node.burnTime - ScheduledBurn.Lead(fleet.Attitudes[index]) - integrationTime;
                if (untilTurn > 0)
                {
                    slice = Math.Min(slice, untilTurn);
                    continue;
                }
                AdvanceAttitude(index, integrationTime);
            }
            double lead=node.burnTime-integrationTime;
            if (lead>0)
            {
                slice=Math.Min(slice,lead);
                continue;
            }
            slice=Math.Min(slice,ManeuverBurnMath.GetBurnEndTime(node)-integrationTime);
            if (!body.isThrusting) AdvanceAttitude(index, integrationTime);
            body.isThrusting=body.HasUsableThrust;
            if (body.isThrusting) fleet.Powered.Add(index);
        }
        return slice;
    }

    private double IntegrateChunk(int n, double chunkDt, double3 center)
    {
        double remaining = chunkDt;
        var manager = ctx?.ManeuverNodeManager;
        var runtime = ctx?.BodyRuntimeCoordinator;
        const float burnStep = BodyRuntimeCoordinator.BaseSimulationStep;
        bool canSeparate = n > 1 && fleet.Commanded.Count > 0 && manager?.HasRendezvousPlan != true;
        bool cleared = false;
        // Tiny burn tails still deliver impulse. Discarding them makes the
        // result depend on how warp splits a command across ticks.
        while (remaining > 0)
        {
            manager?.ValidateRendezvousFlight(integrationTime, fleet.Bodies, fleet.Positions, fleet.Velocities);
            double slice = LimitForCommands(remaining);
            // A single bound through the end of the batch also covers every
            // smaller guidance slice. AccelerationBound assumes full thrust
            // at dry mass for every craft with an order, even before ignition.
            if (canSeparate && remaining == chunkDt && slice < remaining)
                cleared = CanSeparateFlight(n, remaining);
            if (fleet.Powered.Count > 0 && slice > burnStep)
            {
                if (canSeparate && slice >= 2 * burnStep)
                {
                    canSeparate = cleared || CanSeparateFlight(n, slice);
                    if (canSeparate)
                    {
                        integrator.IntegrateFleetWindow(slice, center, integrationTime, ctx?.ConstellationRegistry);
                        integrationTime += slice;
                        remaining -= slice;
                        continue;
                    }
                }
                slice = burnStep;
            }
            foreach (int i in fleet.Powered)
                slice = Math.Min(slice, fleet.Bodies[i].NextCommand.guidance.StepLimit(
                    fleet.Positions[i] - center, fleet.Velocities[i], fleet.Mu, fleet.Mass[i]));
            if (manager != null && manager.HasRendezvousPlan)
            {
                double toArrival = manager.RendezvousArrivalTime - integrationTime;
                if (toArrival > 0)
                    slice = Math.Min(slice, toArrival);
                if (slice > 1 && fleet.Powered.Count == 0 && CanSeparateFlight(n, slice))
                {
                    double window = FleetIntegrator.BoundedStep(slice);
                    IntegrateRendezvousCoast(manager, n, window);
                    integrationTime += window;
                    remaining -= window;
                    continue;
                }
                slice = Math.Min(slice, 1.0);
            }
            // Test the exact float duration that native integration will receive.
            float dt = FleetIntegrator.BoundedStep(slice);
            bool contact = !cleared && contacts.MayContact(dt, runtime);
            while (contact && dt > BodyRuntimeCoordinator.BaseSimulationStep)
            {
                dt = Math.Max(BodyRuntimeCoordinator.BaseSimulationStep, dt * .5f);
                contact = contacts.MayContact(dt, runtime);
            }
            // Limit interpolation near the surface without forcing every orbit
            // to run at the close-contact cadence. Always sweep the last slice.
            bool earthContact = !cleared && contacts.MayReachEarth(dt, runtime);
            while (earthContact && dt > .25f)
            {
                dt *= .5f;
                earthContact = contacts.MayReachEarth(dt, runtime);
            }
            if (!(dt > 0))
                break;
            if (contact || earthContact)
            {
                Array.Copy(fleet.Positions, fleet.StartPositions, n);
                Array.Copy(fleet.Velocities, fleet.StartVelocities, n);
            }
            integrator.IntegrateSlice(dt, center, integrationTime, ctx?.ConstellationRegistry);
            if (contact || earthContact)
            {
                // Publish the complete fleet at this substep boundary. Removal
                // must precede any later ignition or sensor update in this tick.
                if (contacts.Resolve(runtime, integrationTime, dt, contact, earthContact))
                    return chunkDt - remaining + dt;
            }
            integrationTime += dt;
            remaining -= dt;
            manager?.ValidateRendezvousFlight(integrationTime, fleet.Bodies, fleet.Positions, fleet.Velocities);
        }
        return chunkDt;
    }

    private bool CanSeparateFlight(int n, double duration)
    {
        for (int i = 0; i < n; i++)
            if (fleet.ExternalForce[i].sqrMagnitude > 0 || ctx.BodyRuntimeCoordinator.IsPendingRemoval(fleet.Bodies[i]))
                return false;
        var runtime = ctx.BodyRuntimeCoordinator;
        return !contacts.MayReachEarth(duration, runtime) && !contacts.MayContact(duration, runtime);
    }

    // The full fleet has passed the swept bounds through this window, which
    // ends no later than the next ignition or arrival. Only the rendezvous
    // pair needs a state at each one-second guidance check.
    private void IntegrateRendezvousCoast(ManeuverNodeManager manager, int n, double duration)
    {
        int first = -1, second = -1;
        for (int i = 0; i < n; i++)
        {
            if (!manager.RendezvousUses(fleet.Bodies[i])) integrator.Coast(i, duration);
            else if (first < 0) first = i;
            else second = i;
        }
        double elapsed = 0;
        while (elapsed < duration)
        {
            double dt = Math.Min(1, duration - elapsed);
            integrator.Coast(first, dt);
            integrator.Coast(second, dt);
            elapsed += dt;
            manager.ValidateRendezvousFlight(integrationTime + elapsed, fleet.Bodies, fleet.Positions, fleet.Velocities);
        }
    }

    private void RebuildSatelliteCache() => fleet.Rebuild(bodyService.Bodies);
}
