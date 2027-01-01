using System;
using Unity.Mathematics;
using UnityEngine;

// Integrates one already-bounded slice and commits its propulsion telemetry.
// Tick boundaries, contact resolution and clock advancement belong to the stepper.
internal sealed class FleetIntegrator
{
    private readonly FlightBatch fleet;

    internal FleetIntegrator(FlightBatch fleet) => this.fleet = fleet;

    // Rounding a coast up to the next float can consume the start of a short burn.
    // Leave the remainder for the next slice, including back-to-back orders.
    internal static float BoundedStep(double seconds)
    {
        float dt = (float)seconds;
        return dt > seconds && dt > float.Epsilon ? math.asfloat(math.asint(dt) - 1) : dt;
    }

    internal void Coast(int i, double duration) =>
        NativePhysics.CoastEarth(ref fleet.Positions[i], ref fleet.Velocities[i], fleet.Mu,
            duration, fleet.Mass[i], fleet.Drag[i], fleet.DragArea[i], fleet.J2Scale);

    // Dense, reusable native inputs for just the firing spacecraft. The full fleet
    // remains in registration order for collision detection and command ownership.
    private sealed class BurnBatch
    {
        internal readonly ScheduledBurn[] commands;
        internal readonly double3[] position, velocity;
        internal readonly double[] mass, fuel, dry, isp, deltaV, delivered;
        internal readonly float[] drag, area;
        internal readonly byte[] finite, firing;
        internal readonly sbyte[] sign, parity;
        internal readonly Vector3[] force;

        internal BurnBatch(int size)
        {
            commands = new ScheduledBurn[size];
            position = new double3[size];
            velocity = new double3[size];
            mass = new double[size];
            fuel = new double[size];
            dry = new double[size];
            isp = new double[size];
            deltaV = new double[size];
            delivered = new double[size];
            drag = new float[size];
            area = new float[size];
            finite = new byte[size];
            firing = new byte[size];
            sign = new sbyte[size];
            parity = new sbyte[size];
            force = new Vector3[size];
        }
    }

    private BurnBatch firingBatch;

    internal void IntegrateFleetWindow(double duration, double3 center, double epoch, ConstellationRegistry registry)
    {
        int n = fleet.Bodies.Count;
        int count = fleet.Powered.Count;
        if (firingBatch == null || firingBatch.position.Length < count)
            firingBatch = new BurnBatch(Mathf.NextPowerOfTwo(count));
        var batch = firingBatch;
        double j2 = fleet.J2Scale;
        // Powered indices are in registration order. Non-firing bodies use the same
        // adaptive gravity and drag solver over the uninterrupted coast.
        for (int i = 0, k = 0; i < n; i++)
        {
            if (k == count || fleet.Powered[k] != i)
            {
                Coast(i, duration);
                continue;
            }
            var body = fleet.Bodies[i];
            batch.commands[k] = body.NextCommand.guidance;
            batch.position[k] = fleet.Positions[i];
            batch.velocity[k] = fleet.Velocities[i];
            batch.mass[k] = fleet.Mass[i];
            batch.dry[k] = fleet.DryMass[i];
            batch.fuel[k] = fleet.FuelMass[i];
            batch.isp[k] = fleet.Isp[i];
            batch.finite[k] = fleet.FiniteFuel[i];
            batch.drag[k] = fleet.Drag[i];
            batch.area[k] = fleet.DragArea[i];
            batch.parity[k] = fleet.Parity[i];
            batch.delivered[k] = 0;
            k++;
        }

        // The current native solver follows the orbital axes at every RK stage.
        // Amortize managed calls only in a cleared window, retaining exact event
        // boundaries and the original cadence for older steering implementations.
        const float baseStep = BodyRuntimeCoordinator.BaseSimulationStep;
        float commandStep = NativePhysics.SupportsOrbitalSteering ? .25f : baseStep;
        double gravity = fleet.SurfaceGravity(fleet.Earth ? fleet.Earth.radius : PhysicsConstants.EarthRadiusUnits);
        double remaining = duration;
        while (remaining > 0)
        {
            double slice = Math.Min(remaining, commandStep);
            for (int k = 0; k < count; k++)
                slice = Math.Min(slice, batch.commands[k].StepLimit(batch.position[k] - center,
                    batch.velocity[k], fleet.Mu, batch.mass[k]));
            float dt = BoundedStep(slice);
            for (int k = 0; k < count; k++)
            {
                int i = fleet.Powered[k];
                batch.commands[k].TryBuildCommand(batch.position[k], batch.velocity[k],
                    center, dt,
                    out batch.force[k], out batch.sign[k]);
                batch.firing[k] = batch.force[k].sqrMagnitude > 1e-12f ? (byte)1 : (byte)0;

                // A normal command uses the supplied vector to choose the side
                // of the plane. Refresh rapidly if thrust could turn that plane
                // appreciably, or the transverse velocity is nearly zero.
                if (dt > baseStep && Math.Abs((int)batch.sign[k]) == 1)
                {
                    var r = batch.position[k];
                    double speedMargin = 8 * dt * fleet.AccelerationBound(i, gravity, out _);
                    if (math.lengthsq(math.cross(r, batch.velocity[k])) <= math.lengthsq(r) * speedMargin * speedMargin)
                        dt = baseStep;
                }
            }
            NativePhysics.BatchTwoBodyIntegrateMuExWithFuel(
                batch.position, batch.velocity, batch.mass, batch.force, batch.drag, batch.area,
                batch.sign, batch.firing, batch.parity, count, fleet.Mu, dt, 1,
                batch.deltaV, batch.dry, batch.fuel, batch.isp, batch.finite, j2);
            for (int k = 0; k < count; k++)
            {
                batch.delivered[k] += batch.deltaV[k];
                batch.mass[k] = batch.dry[k] + batch.fuel[k];
            }
            remaining -= dt;
        }

        for (int k = 0; k < count; k++)
        {
            int i = fleet.Powered[k];
            fleet.StartPositions[i] = fleet.Positions[i];
            fleet.StartVelocities[i] = fleet.Velocities[i];
            fleet.Positions[i] = batch.position[k];
            fleet.Velocities[i] = batch.velocity[k];
            fleet.Parity[i] = batch.parity[k];
            fleet.FuelMass[i] = batch.fuel[k];
            var body = fleet.Bodies[i];
            if (batch.delivered[k] > 0) registry?.MarkDepartedIdeal(body);
            CommitImpulse(i, body, batch.commands[k].SourceNode, batch.delivered[k], epoch, duration);
            batch.commands[k] = default;
        }
    }

    internal void IntegrateSlice(float chunkDt, double3 center, double epoch, ConstellationRegistry registry)
    {
        int n = fleet.Bodies.Count;
        if (chunkDt <= 0f)
            return;

        Array.Copy(fleet.ExternalForce, fleet.Thrust, n);
        // Manual force already follows the nozzle, even mid-slew. Only a scheduled
        // command below may ask the solver to steer along an orbital axis.
        Array.Clear(fleet.NormalSign, 0, n);

        foreach (int index in fleet.Powered)
        {
            var body=fleet.Bodies[index];
            var command = body.NextCommand.guidance;
            if (command.TryBuildCommand(fleet.Positions[index], fleet.Velocities[index],
                center, chunkDt, out var force, out var sign))
            {
                fleet.Thrust[index]=force;
                fleet.NormalSign[index]=sign;
                registry?.MarkDepartedIdeal(body);
            }
        }

        for (int i = 0; i < n; i++)
        {
            fleet.Firing[i] = fleet.Thrust[i].sqrMagnitude > 1e-12f ? (byte)1 : (byte)0;
            if (fleet.Firing[i] != 0)
            {
                fleet.StartPositions[i] = fleet.Positions[i];
                fleet.StartVelocities[i] = fleet.Velocities[i];
            }
        }

        // The adaptive solver respects this slice's endpoints. Older plugins
        // still need the original fixed subdivision count.
        const float dtMax = BodyRuntimeCoordinator.BaseSimulationStep;
        int substeps = Mathf.Max(1, Mathf.CeilToInt(chunkDt / dtMax));

        NativePhysics.BatchTwoBodyIntegrateMuExWithFuel(
            fleet.Positions, fleet.Velocities, fleet.Mass, fleet.Thrust,
            fleet.Drag, fleet.DragArea, fleet.NormalSign,
            fleet.Firing, fleet.Parity,
            n, fleet.Mu, chunkDt, substeps, fleet.DeltaV,
            fleet.DryMass, fleet.FuelMass, fleet.Isp, fleet.FiniteFuel, fleet.J2Scale
        );

        // Native telemetry integrates only applied thrust acceleration (world units/s).
        // Keep the existing UI contract of km/s, with double precision across long runs.
        for (int i = 0; i < n; i++)
        {
            if (fleet.DeltaV[i] == 0 && fleet.FiniteFuel[i] == 0)
                continue;
            NBody body = fleet.Bodies[i];
            if (body != null)
                CommitImpulse(i, body, body.NextCommand, fleet.DeltaV[i], epoch, chunkDt);
        }
    }

    private void CommitImpulse(int i, NBody body, ManeuverNode source, double deltaV, double epoch, double duration)
    {
        // The native solver can consume the last fuel and coast through the rest
        // of this window. Recover the cutoff from the pre-step fuel and flow.
        if (source != null && epoch >= source.burnTime && !body.UnlimitedPropellant &&
            fleet.FuelMass[i] == 0 && body.HasUsableThrust)
        {
            double poweredSeconds = body.FuelMassKilograms / body.FuelFlowKilogramsPerSecond;
            source.earlyCutoff = epoch + Math.Min(duration, poweredSeconds);
        }
        body.CommitFuelFromPhysics(fleet.FuelMass[i]);
        fleet.Mass[i] = body.TotalMassKilograms;
        if (body.isThrusting && !body.UnlimitedPropellant && body.FuelMassKilograms <= 0.0)
            body.StopThrust();
        if (!(deltaV > 0.0) || !double.IsFinite(deltaV)) return;
        body.RecordImpulse(deltaV, fleet.StartPositions[i], fleet.StartVelocities[i], source);
    }
}
