using System;
using System.Reflection;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;

public class PhysicsBatchTests
{
    [TestCase(200, 0, false, 0)]
    [TestCase(300, 0, true, 0)]
    [TestCase(400, 0, true, 1)]
    [TestCase(120, -0.03, true, 0)]
    [TestCase(600, 0, true, 2)]
    public void AdaptiveFlightMatchesFixedReference(int altitude, double inward, bool j2, int burn)
    {
        const double mu = 398.6004418;
        double scale = j2 ? PhysicsConstants.EarthJ2Scale : 0;
        double radius = PhysicsConstants.EarthRadiusUnits + altitude / 10.0;
        var p = new[] { new double3(radius, 0, 0) };
        var v = new[] { new double3(inward, 0, Math.Sqrt(mu / radius)) };
        var referenceP = (double3[])p.Clone();
        var referenceV = (double3[])v.Clone();
        var dry = new[] { 500d };
        var fuel = new[] { burn == 1 ? 1d : 100d };
        var tank = (double[])fuel.Clone();
        var mass = new[] { dry[0] + fuel[0] };
        var thrust = new[] { burn == 0 ? Vector3.zero : burn == 1 ? Vector3.forward : Vector3.up };
        var cd = new[] { 2.2f };
        var area = new[] { 2e-8f };
        var sign = new sbyte[] { (sbyte)(burn == 2 ? 1 : 0) };
        var active = new byte[] { (byte)(burn == 0 ? 0 : 1) };
        var latch = new sbyte[1];
        var isp = new[] { 300d };
        var finite = new byte[] { 1 };
        var dv = new double[1];
        var referenceDv = new double[1];
        double worst = 0;
        int ticks = altitude == 120 ? 70 : burn == 0 ? 1200 : 12;
        for (int i = 0; i < ticks; ++i)
        {
            NativePhysics.BatchTwoBodyIntegrateMuExWithFuel(p, v, mass, thrust, cd, area, sign,
                active, latch, 1, mu, 5f, 250, dv, dry, fuel, isp, finite, scale);
            NativePhysics.IntegrateEarthFixed(referenceP, referenceV, mass, thrust, cd, area, sign,
                active, latch, 1, mu, 5f, 250, referenceDv, dry, tank, isp, finite, scale);
            worst = Math.Max(worst, math.distance(p[0], referenceP[0]) * SimulationUnits.MetersPerUnit);
            Assert.AreEqual(tank[0], fuel[0], 1e-8);
            Assert.AreEqual(referenceDv[0], dv[0], 1e-10);
            Assert.Less(math.distance(v[0], referenceV[0]) * SimulationUnits.MetersPerUnit, .001);
        }
        TestContext.WriteLine($"Maximum position difference {worst:G6} m");
        Assert.Less(worst, .05);
        if (burn != 0) Assert.AreEqual(0, fuel[0]);
    }

    [Test]
    public void SweptEarthGraze([Values(5f, 10f, 20f, 50f)] float seconds, [Values(40, 120)] int clearanceMetres)
    {
        using var rig = SimTestBootstrap.CreateBasic(1);
        var runtime = rig.Root.AddComponent<BodyRuntimeCoordinator>();
        rig.Ctx.BodyRuntimeCoordinator = runtime;
        runtime.Initialize(rig.Ctx);
        rig.Earth.trueMass = 5.972e24;
        rig.Earth.radius = (float)PhysicsConstants.EarthRadiusUnits;
        var sat = rig.Satellites[0];
        sat.trueMass = 100;
        sat.radius = .002f;
        sat.dragCoefficient = 0;
        sat.state = new NBody.OrbitalState(new double3(rig.Earth.radius + sat.radius + clearanceMetres / 10000.0,0,0),
            new double3(-.003,0,1), (float)rig.Earth.trueMass, 100, sat.radius, 0, Vector3.zero);
        var stepper = typeof(BodyService).GetField("physicsStepper", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(rig.BodyService);
        var step = (Action<float>)Delegate.CreateDelegate(typeof(Action<float>), stepper, "Step");
        step(seconds);
        // Closest approach is about 77 m below the starting radius, near t=5 s.
        Assert.AreEqual(clearanceMetres == 40 ? 0 : 1, rig.BodyService.SatelliteCount);
        Assert.IsTrue(rig.Earth != null);
    }

    [Test]
    public void MixedBatchMatchesSingleBodyIntegrationExactly()
    {
        const int count = 137;
        const double mu = 398.6004418;
        var p = new double3[count];
        var v = new double3[count];
        var mass = new double[count];
        var thrust = new Vector3[count];
        var cd = new float[count];
        var area = new float[count];
        var sign = new sbyte[count];
        var firing = new byte[count];
        var parity = new sbyte[count];
        var dv = new double[count];
        var dry = new double[count];
        var fuel = new double[count];
        var isp = new double[count];
        var finite = new byte[count];
        for (int i = 0; i < count; i++)
        {
            p[i] = new double3(645 + i, 0, 0);
            v[i] = new double3(0, 0, 0.75);
            dry[i] = 100;
            fuel[i] = 0.1;
            mass[i] = dry[i] + fuel[i];
            isp[i] = 200;
            cd[i] = 2.2f;
            area[i] = 2e-7f;
            sign[i] = (sbyte)(i % 3 - 1);
            finite[i] = (byte)(i % 2);
            firing[i] = (byte)(i % 5 == 0 ? 0 : 1);
            thrust[i] = Vector3.up * (0.05f * firing[i]);
        }
        var initial = (double3[])p.Clone();
        NativePhysics.BatchTwoBodyIntegrateMuExWithFuel(p, v, mass, thrust, cd, area, sign,
            firing, parity, count, mu, 1f, 50, dv, dry, fuel, isp, finite);
        for (int i = 0; i < count; i++)
        {
            var pos = new[] { initial[i] };
            var vel = new[] { new double3(0, 0, 0.75) };
            var tank = new[] { 0.1 };
            var delta = new double[1];
            var latch = new sbyte[1];
            NativePhysics.BatchTwoBodyIntegrateMuExWithFuel(pos, vel, new[] { mass[i] },
                new[] { thrust[i] }, new[] { cd[i] }, new[] { area[i] }, new[] { sign[i] },
                new[] { firing[i] }, latch, 1, mu, 1f, 50, delta,
                new[] { dry[i] }, tank, new[] { isp[i] }, new[] { finite[i] });
            Assert.AreEqual(pos[0], p[i]);
            Assert.AreEqual(vel[0], v[i]);
            Assert.AreEqual(tank[0], fuel[i]);
            Assert.AreEqual(delta[0], dv[i]);
            Assert.AreEqual(latch[0], parity[i]);
        }
    }

    [TestCase(0.0, 1, false)]
    [TestCase(0.005, 0, false)]
    [TestCase(0.0, 1, true)]
    [TestCase(0.0, 1, true, true)]
    [TestCase(0.005, 0, true, true)]
    public void FastCrossingResolvesFirstEntryAndRejectsNearMiss(double offset, int expected, bool accelerated, bool scheduled = false)
    {
        using var rig = SimTestBootstrap.CreateBasic(2);
        var runtime = rig.Root.AddComponent<BodyRuntimeCoordinator>();
        rig.Ctx.BodyRuntimeCoordinator = runtime;
        runtime.Initialize(rig.Ctx);
        rig.Earth.trueMass = 5.972e24;
        int events = 0;
        double3 contact = default;
        runtime.SatellitesCollided += (a, b, position) => { events++; contact = position; };
        for (int i = 0; i < 2; i++)
        {
            var body = rig.Satellites[i];
            body.radius = 0.002f;
            body.dragCoefficient = 0;
            body.state.position = new double3(800, i * offset, i == 0 ? -0.57 : 0.57);
            body.state.velocity = new double3(0, 0, i == 0 ? 1 : -1);
            if (accelerated)
            {
                // Both start stationary. Thrust must be included in the broad phase.
                body.trueMass = 100;
                body.state.velocity = double3.zero;
                body.state.force = scheduled && i == 0 ? Vector3.zero : Vector3.forward * (i == 0 ? 100f : -100f);
            }
            body.state.mass = body.DryMassKilograms;
        }
        // Stop before end-of-frame destruction, which requires Play Mode.
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var stepper = typeof(BodyService).GetField("physicsStepper", flags).GetValue(rig.BodyService);
        void Call(string method, params object[] args) => stepper.GetType().GetMethod(method, flags).Invoke(stepper, args);
        Call("UpdateGravitationalParameter");
        object burn = null;
        if (scheduled)
        {
            var first = rig.Satellites[0];
            Assert.IsTrue(first.TryConfigurePropulsion(1000000, 350));
            var manager = rig.Ctx.ManeuverNodeManager = rig.Root.AddComponent<ManeuverNodeManager>();
            var node = new ManeuverNode { targetBody = first, isFinalized = true, duration = 2,
                usesVectorDirection = true, vectorDirectionWorld = Vector3.forward };
            typeof(ManeuverNodeManager).GetProperty("CurrentNode").SetValue(manager, node);
            var commandType = stepper.GetType().Assembly.GetType("ScheduledBurn");
            burn = Activator.CreateInstance(commandType, node, first.EffectiveThrustNewtons);
        }
        Call("PrepareBodyBuffers", 2, burn);
        // At 1.25 s the second body alone cannot close the gap.
        Call("IntegrateChunk", 2, scheduled ? 1.25f : 2f, burn, scheduled ? 0 : -1, Vector3.zero);
        Assert.AreEqual(expected, events);
        if (expected > 0) Assert.AreEqual(0.002, Math.Abs(contact.z), 1e-7);
    }

    [Explicit("Measures wall time in the editor. Run separately on an idle machine.")]
    [TestCase(250, 5f, false)]
    [TestCase(500, 3f, false)]
    [TestCase(750, 2f, false)]
    [TestCase(1000, 1.5f, false)]
    [TestCase(1000, 1.5f, true)]
    [TestCase(1, 0.02f, false)]
    [TestCase(100, 0.02f, false)]
    [TestCase(500, 0.2f, false)]
    [TestCase(1000, 2f, false)]
    [TestCase(1000, 20f, false)]
    [TestCase(500, 2f, true)]
    [TestCase(100, 20f, true)]
    public void MeasurePhysicsStep(int count, float seconds, bool dense)
    {
        using var rig = SimTestBootstrap.CreateBasic(count);
        var runtime = rig.Root.AddComponent<BodyRuntimeCoordinator>();
        rig.Ctx.BodyRuntimeCoordinator = runtime;
        runtime.Initialize(rig.Ctx);
        rig.Earth.trueMass = 5.972e24;
        double speed = Math.Sqrt(PhysicsConstants.GDouble * rig.Earth.TotalMassKilograms / 700);
        var stepper = typeof(BodyService).GetField("physicsStepper",
            BindingFlags.NonPublic | BindingFlags.Instance).GetValue(rig.BodyService);
        var step = (Action<float>)Delegate.CreateDelegate(typeof(Action<float>), stepper, "Step");
        for (int i = 0; i < count; i++)
        {
            var body = rig.Satellites[i];
            body.trueMass = 100;
            body.radius = 0.002f;
            // A full ring or a convoy with 2.5 km between satellites.
            double angle = i * (dense ? 0.25 / 700 : 2 * Math.PI / count);
            var radial = new double3(Math.Cos(angle), 0, Math.Sin(angle));
            body.state = new NBody.OrbitalState(radial * 700, new double3(-radial.z, 0, radial.x) * speed,
                (float)rig.Earth.trueMass, 100, body.radius, 2.2f, Vector3.zero);
        }
        var samples = new double[9];
        var timer = new System.Diagnostics.Stopwatch();
        for (int i = -2; i < samples.Length; i++)
        {
            timer.Restart();
            step(seconds);
            timer.Stop();
            if (i >= 0) samples[i] = timer.Elapsed.TotalMilliseconds;
        }
        Array.Sort(samples);
        TestContext.WriteLine($"Median step {samples[4]:F4} ms");
        Assert.AreEqual(count + 1, rig.BodyService.Bodies.Count);
    }
}
