using System;
using Unity.Mathematics;
using UnityEngine;

// State of the thrust axis. A prediction owns a copy, including for a queued
// reversal. Roll about this axis has no effect on the engine force.
internal struct BurnAxis
{
    // The last valid orbital frame belongs to this propagation. Copies used
    // by preview and closest-approach bisection cannot steer another burn.
    private Vector3 velocityDirection, angularMomentum;
    private double3 forward;
    private double rate;
    private bool limited, following, lagging;

    internal static BurnAxis Capture(AttitudeController attitude, double3 velocity)
    {
        if (!attitude || attitude.snapAttitude) return default;
        return new BurnAxis
        {
            limited = true,
            forward = attitude.InitialForward(velocity),
            rate = math.radians(Math.Max(0d, attitude.maxSlewRateDegPerSec))
        };
    }

    internal readonly double HalfTurnSeconds => !limited ? 0 : rate > 0 ? Math.PI / rate : double.PositiveInfinity;
    internal readonly bool Turning => limited && !following;
    internal readonly double3 Direction(double3 target) => Turning ? forward : target;

    // Map the solver's orbital axes to an inertial unit vector. The project's
    // positive normal is opposite r cross v. Steer in double precision so a
    // small pre-ignition error is independent of the number of Unity frames.
    internal static double3 Target(BurnType type, bool vector, double3 direction, double3 r, double3 v)
    {
        double3 axis = vector ? direction : type switch
        {
            BurnType.Retrograde => -v,
            BurnType.RadialIn => -r,
            BurnType.RadialOut => r,
            BurnType.Normal => math.cross(v, r),
            BurnType.AntiNormal => math.cross(r, v),
            _ => v
        };
        return math.normalizesafe(axis, new double3(0, 0, 1));
    }

    internal static double3 Target(ManeuverNode node, double3 r, double3 v) =>
        Target(node.burnType, node.usesVectorDirection, node.vectorDirectionWorld.ToDouble3(), r, v);

    internal void StartFrom(double3 direction)
    {
        if (!limited || math.lengthsq(direction) < .5) return;
        forward = math.normalize(direction);
        following = false;
        lagging = false;
    }

    private readonly double Angle(double3 target) =>
        math.atan2(math.length(math.cross(forward, target)), math.dot(forward, target));

    // The shortest arc has no unique sign at exactly 180 degrees. Pick one
    // stable axis there, including when a saved float quaternion is restored.
    private readonly double3 Turn(double3 target, double angle)
    {
        double dot = math.dot(forward, target);
        double3 side = target - forward * dot;
        if (dot > 0 && math.lengthsq(side) < 1e-26) return forward;
        if (dot <= 0 && math.lengthsq(side) < 1e-12)
        {
            var reference = math.abs(forward.y) < .9 ? new double3(0, 1, 0) : new double3(1, 0, 0);
            side = math.cross(reference, forward);
        }
        math.sincos(angle, out double sine, out double cosine);
        return math.normalize(cosine * forward + sine * math.normalize(side));
    }

    internal double Prepare(double3 target, double seconds)
    {
        if (!Turning) return 0;
        double left = Angle(target);
        double available = Math.Max(0, seconds) * rate;
        if (left <= available + 1e-10)
        {
            following = true;
            forward = target;
            return 0;
        }
        forward = Turn(target, available);
        return math.degrees(left - available);
    }

    // Aligned spacecraft retain stage-by-stage steering in the native solver.
    // A reversing engine or a slow actuator can lose the moving reference.
    internal void CheckTracking(BurnType type, bool vector, double3 r, double3 v, double mu,
        float thrust, double mass)
    {
        if (!limited || vector) return;
        double rr = math.lengthsq(r), vv = math.lengthsq(v);
        if (!(rr > 0 && vv > 0)) return;
        double h2 = math.lengthsq(math.cross(r, v));
        double angularRate = type switch
        {
            BurnType.RadialIn or BurnType.RadialOut => math.sqrt(h2) / rr,
            BurnType.Normal or BurnType.AntiNormal => thrust / (mass * SimulationUnits.MetersPerUnit) *
                math.sqrt(rr / Math.Max(1e-24, h2)),
            _ => mu * math.sqrt(h2 / rr) / (rr * vv)
        };
        if (following && angularRate > rate) StartFrom(Target(type, false, default, r, v));
        lagging = angularRate > rate;
    }

    // A quarter degree bounds the midpoint force error during a turn.
    // Preserve the ordinary 20 ms ceiling even at very slow slew rates.
    internal readonly double StepLimit => !Turning ? double.PositiveInfinity :
        Math.Min(BodyRuntimeCoordinator.BaseSimulationStep, math.radians(.25) / rate);

    internal bool TryCommand(BurnType type, bool vector, Vector3 direction, double3 position, double3 velocity,
        double3 center, float thrust, double seconds, out Vector3 force, out sbyte sign)
    {
        if (Turning)
        {
            double3 target = Target(type, vector, direction.ToDouble3(), position - center, velocity);
            double left = Angle(target);
            double turn = rate * seconds;
            // Integrate the mean angular progress over the powered interval,
            // including a turn which finishes partway through this step.
            double mid = turn <= left ? .5 * turn : left * (1 - .5 * left / turn);
            direction = Turn(target, mid).ToVector3();
            vector = true;
            Prepare(target, seconds);
            if (lagging) following = false;
        }
        return ManeuverBurnMath.TryBuildIntegrationCommand(type, vector, direction,
            position.ToVector3(), velocity.ToVector3(), center.ToVector3(), thrust,
            ref velocityDirection, ref angularMomentum, out force, out sign);
    }
}
