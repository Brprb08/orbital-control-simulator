using System;
using Unity.Mathematics;
using UnityEngine;

// Lives on one onboard order from the start of pointing through actual cutoff.
// Readouts and worker forecasts have their own BurnAxis copies.
internal sealed class ScheduledBurn
{
    private const double MinimumLead = 20;
    internal static double Lead(AttitudeController attitude) =>
        !attitude || attitude.snapAttitude || attitude.maxSlewRateDegPerSec <= 0
            ? MinimumLead : Math.Max(MinimumLead, 180d / attitude.maxSlewRateDegPerSec);

    internal static bool ControlsAttitude(ManeuverNode node, double now) =>
        node != null && now < node.CompletionTime && (node.guidance != null ||
            now >= node.burnTime - Lead(node.targetBody ? node.targetBody.GetComponent<AttitudeController>() : null));

    internal readonly ManeuverNode SourceNode;
    internal BurnAxis Axis;
    private readonly float thrustNewtons;
    private readonly double intercept;
    private readonly double3 aim;
    private double last;

    internal ScheduledBurn(ManeuverNode node, AttitudeController attitude, double now, double mu, double3 r, double3 v)
    {
        SourceNode = node;
        thrustNewtons = node.targetBody.EffectiveThrustNewtons;
        Axis = BurnAxis.Capture(attitude, v);
        last = now;
        // Turn towards a fixed future axis, then track it. Even the slowest
        // 180° turn finishes by this intercept if the order arrived in time.
        double ahead = Math.Min(Math.Max(0, node.burnTime - now), Axis.HalfTurnSeconds);
        intercept = now + ahead;
        if (ahead > 0 && new CoastPath(r, v, node.targetBody).At(mu, ahead, out var p, out var w))
            aim = BurnAxis.Target(node, p, w);
        else aim = BurnAxis.Target(node, r, v);
        // Fixed-time uploads carry no preview. Only receipt establishes how
        // much time is actually available before the first engine pulse.
        var atIgnition = Axis;
        node.ignitionErrorDegrees = atIgnition.Prepare(aim, ahead);
        UpdateAttitude(attitude, node, now);
    }

    internal Vector3 PointAt(double time, double3 r, double3 v)
    {
        if (last <= intercept)
        {
            Axis.Prepare(aim, Math.Min(time, intercept) - last);
            last = time;
        }
        return Axis.Direction(time < intercept ? aim : BurnAxis.Target(SourceNode, r, v)).ToVector3();
    }

    internal double StepLimit(double3 r, double3 v, double mu, double mass)
    {
        Axis.CheckTracking(SourceNode.burnType, SourceNode.usesVectorDirection, r, v, mu, thrustNewtons, mass);
        return Axis.StepLimit;
    }

    internal bool TryBuildCommand(double3 position, double3 velocity, double3 center, double seconds,
        ref Vector3 velocityCache, ref Vector3 normalCache, out Vector3 force, out sbyte normalSign) =>
        Axis.TryCommand(SourceNode.burnType, SourceNode.usesVectorDirection, SourceNode.vectorDirectionWorld,
            position, velocity, center, thrustNewtons, seconds, ref velocityCache, ref normalCache,
            out force, out normalSign);

    internal static void UpdateAttitude(
        AttitudeController attitude,
        ManeuverNode node,
        double simTime)
    {
        if (!attitude || !ControlsAttitude(node, simTime)) return;
        if (node.usesVectorDirection)
        {
            Vector3 direction = node.vectorDirectionWorld;
            if (float.IsFinite(direction.x) && float.IsFinite(direction.y) &&
                float.IsFinite(direction.z) && direction.sqrMagnitude > 1e-8f)
            {
                attitude.SetInertialDirection(direction);
                if (attitude.mode != AttitudeController.PointingMode.Inertial)
                    attitude.SetMode(AttitudeController.PointingMode.Inertial);
            }
            return;
        }
        AttitudeController.PointingMode desiredMode = MapBurnTypeToAttitude(node.burnType);
        if (attitude.mode != desiredMode)
            attitude.SetMode(desiredMode);
    }

    private static AttitudeController.PointingMode MapBurnTypeToAttitude(BurnType burnType)
    {
        switch (burnType)
        {
            case BurnType.Prograde:
                return AttitudeController.PointingMode.Velocity;

            case BurnType.Retrograde:
                return AttitudeController.PointingMode.Retrograde;

            case BurnType.RadialIn:
                return AttitudeController.PointingMode.Nadir;

            case BurnType.RadialOut:
                return AttitudeController.PointingMode.Zenith;

            case BurnType.Normal:
                return AttitudeController.PointingMode.Normal;

            case BurnType.AntiNormal:
                return AttitudeController.PointingMode.AntiNormal;

            default:
                return AttitudeController.PointingMode.Velocity;
        }
    }
}
