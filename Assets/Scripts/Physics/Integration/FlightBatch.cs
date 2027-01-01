using System;
using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;

// All arrays share the registration order of Bodies. They are reused across
// native calls, including radio slices and short burns within a single tick.
internal sealed class FlightBatch
{
    internal NBody Earth { get; private set; }
    internal double Mu { get; private set; }
    internal double J2Scale { get; private set; }
    internal readonly List<NBody> Bodies = new();
    internal readonly List<AttitudeController> Attitudes = new();
    internal double[] AttitudeEpoch { get; private set; }
    internal double3[] Positions { get; private set; }
    internal double3[] Velocities { get; private set; }
    internal double3[] StartPositions { get; private set; }
    internal double3[] StartVelocities { get; private set; }
    internal readonly List<int> Commanded = new();
    internal readonly List<int> Powered = new();
    internal double[] Mass { get; private set; }
    internal double[] DryMass { get; private set; }
    internal double[] FuelMass { get; private set; }
    internal double[] Isp { get; private set; }
    internal byte[] FiniteFuel { get; private set; }
    internal Vector3[] Thrust { get; private set; }
    internal Vector3[] ExternalForce { get; private set; }
    internal float[] Drag { get; private set; }
    internal float[] DragArea { get; private set; }
    internal double[] DeltaV { get; private set; }
    internal byte[] Firing { get; private set; }
    internal sbyte[] NormalSign { get; private set; }
    internal sbyte[] Parity { get; private set; } // −1/0/+1

    internal void Rebuild(IReadOnlyList<NBody> members)
    {
        Bodies.Clear();
        Attitudes.Clear();

        for (int i = 0; i < members.Count; i++)
        {
            var b = members[i];
            if (b && !b.isCentralBody)
            {
                Bodies.Add(b);
                Attitudes.Add(b.GetComponent<AttitudeController>());
            }
        }

        EnsureBufferCapacity(Bodies.Count);
    }

    private void EnsureBufferCapacity(int count)
    {
        if (Positions != null && Positions.Length >= count) return;
        int capacity = Mathf.NextPowerOfTwo(Math.Max(1, count));
        AttitudeEpoch = new double[capacity];
        Positions = new double3[capacity];
        Velocities = new double3[capacity];
        StartPositions = new double3[capacity];
        StartVelocities = new double3[capacity];
        Mass = new double[capacity];
        DryMass = new double[capacity];
        FuelMass = new double[capacity];
        Isp = new double[capacity];
        FiniteFuel = new byte[capacity];
        Thrust = new Vector3[capacity];
        ExternalForce = new Vector3[capacity];
        Drag = new float[capacity];
        DragArea = new float[capacity];
        DeltaV = new double[capacity];
        Firing = new byte[capacity];
        NormalSign = new sbyte[capacity];
        Parity = new sbyte[capacity];
    }

    // Populate one aligned buffer entry per satellite before native integration.
    internal bool Capture(NBody earth, double j2, double epoch, ConstellationRegistry registry)
    {
        Earth = earth;
        Mu = PhysicsConstants.GDouble * (earth ? earth.TotalMassKilograms : 5.972e24);
        J2Scale = j2;
        int n = Bodies.Count;
        bool coasting = true;
        Commanded.Clear();

        for (int i = 0; i < n; i++)
        {
            var b = Bodies[i];
            if (b == null)
            {
                Positions[i] = default;
                Velocities[i] = default;
                Mass[i] = 0.0;
                FiniteFuel[i] = 0;
                ExternalForce[i] = Vector3.zero;
                Drag[i] = 0f;
                DragArea[i] = 0f;
                // Native integration clears parity when this entry is not thrusting.
                continue;
            }

            // A render transform can still contain the last displayed frame
            // during warp. Check the actual integrator inputs instead.
            if (!math.all(math.isfinite(b.state.position)) || !math.all(math.isfinite(b.state.velocity)))
                Debug.LogError($"[NBODY]: {b.name} has a non-finite state at {epoch:R} s");

            Positions[i] = b.state.position;
            Velocities[i] = b.state.velocity;
            AttitudeEpoch[i] = epoch;
            Mass[i] = b.TotalMassKilograms;
            DryMass[i] = b.DryMassKilograms;
            FuelMass[i] = b.FuelMassKilograms;
            Isp[i] = b.SpecificImpulseSeconds;
            FiniteFuel[i] = (byte)(b.UnlimitedPropellant ? 0 : 1);

            // Manual input is held across radio slices until the end of the tick.
            ExternalForce[i] = b.state.force;

            if (b.NextCommand != null) Commanded.Add(i);

            if (ExternalForce[i].sqrMagnitude > 1e-12f)
            {
                coasting = false;
                registry?.MarkDepartedIdeal(b);
            }

            Parity[i] = 0;

            // Drag inputs
            Drag[i] = b.EffectiveDrag;

            DragArea[i] = (float)b.DragAreaSquareUnits;
        }
        return coasting && Commanded.Count == 0;
    }

    // Only skip native stage checks when the entire coast stays outside the
    // atmosphere. Before first entry gravity bounds the unpowered acceleration.
    internal void FilterDistantDrag(double duration)
    {
        var center = Earth != null ? Earth.state.position : double3.zero;
        const double cutoff = PhysicsConstants.AtmosphereRadius;
        double gravityTravel = .5 * SurfaceGravity(cutoff) * duration * duration;
        for (int i = 0; i < Bodies.Count; i++)
        {
            if (Drag[i] <= 0 || Bodies[i].Onboard.Count>0 ||
                ExternalForce[i].sqrMagnitude > 0) continue;
            var offset = Positions[i] - center;
            double r2 = math.lengthsq(offset);
            if (r2 <= cutoff * cutoff) continue;
            double reach = cutoff + gravityTravel + duration * math.length(Velocities[i]);
            if (r2 > reach * reach) Drag[i] = 0;
        }
    }

    internal double SurfaceGravity(double radius)
    {
        double r2 = radius * radius * Wgs84.AxisRatio * Wgs84.AxisRatio;
        return Mu / r2 * (1 + 2 * J2Scale / r2);
    }

    internal const double DragCap = .1 / SimulationUnits.KilometersPerUnit;

    internal double AccelerationBound(int i, double gravity, out double withoutDrag)
    {
        double thrust = ExternalForce[i].magnitude;
        if (Bodies[i].Onboard.Count > 0)
            thrust += Bodies[i].EffectiveThrustNewtons / SimulationUnits.MetersPerUnit;
        withoutDrag = gravity + thrust / Math.Max(1e-9, DryMass[i]);
        return Drag[i] > 0 && DragArea[i] > 0
            ? withoutDrag + DragCap : withoutDrag;
    }
}
