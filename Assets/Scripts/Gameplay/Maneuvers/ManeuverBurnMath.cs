using UnityEngine;

public static class ManeuverBurnMath
{
    // Solver-only encoding. Modes +/-2 track velocity and +/-3 track radius.
    // Pass magnitude on one axis so normalizing a float direction cannot bias
    // the throttle. Fixed inertial commands and manual attitude remain vectors.
    internal static bool TryBuildIntegrationCommand(BurnType type, bool vector, Vector3 direction,
        Vector3 position, Vector3 velocity, Vector3 center, float newtons,
        ref Vector3 vCache, ref Vector3 hCache, out Vector3 force, out sbyte mode)
    {
        if (!vector && NativePhysics.SupportsOrbitalSteering)
        {
            mode = type switch
            {
                BurnType.Prograde => (sbyte)2, BurnType.Retrograde => (sbyte)-2,
                BurnType.RadialOut => (sbyte)3, BurnType.RadialIn => (sbyte)-3,
                _ => (sbyte)0
            };
            if (mode != 0)
            {
                float magnitude = SimulationUnits.ForceNewtonsToWorld(newtons);
                force = new Vector3(magnitude, 0, 0);
                if (float.IsFinite(magnitude) && magnitude > 0) return true;
                force = Vector3.zero;
                return false;
            }
        }
        return TryBuildBurnCommand(type, vector, direction, position, velocity, center, newtons,
            ref vCache, ref hCache, out force, out mode);
    }

    public static bool DoesBurnOverlap(ManeuverNode node, NBody targetBody, double startTime, double endTime)
    {
        return node != null &&
               node.isFinalized &&
               node.targetBody == targetBody &&
               endTime > node.burnTime &&
               startTime < GetBurnEndTime(node);
    }

    public static double GetBurnEndTime(ManeuverNode node)
    {
        return node != null
            ? node.burnTime + System.Math.Max(0, node.duration)
            : 0f;
    }

    public static bool TryBuildBurnCommand(
        BurnType burnType,
        Vector3 worldPos,
        Vector3 worldVel,
        Vector3 center,
        float thrustNewtons,
        ref Vector3 vCache,
        ref Vector3 hCache,
        out Vector3 thrustForce,
        out sbyte normalSign)
    {
        return TryBuildBurnCommand(burnType, false, Vector3.zero, worldPos, worldVel, center,
            thrustNewtons, ref vCache, ref hCache, out thrustForce, out normalSign);
    }

    public static bool TryBuildBurnCommand(
        BurnType burnType,
        bool usesVectorDirection,
        Vector3 vectorDirectionWorld,
        Vector3 worldPos,
        Vector3 worldVel,
        Vector3 center,
        float thrustNewtons,
        ref Vector3 vCache,
        ref Vector3 hCache,
        out Vector3 thrustForce,
        out sbyte normalSign)
    {
        thrustForce = Vector3.zero;
        normalSign = usesVectorDirection ? (sbyte)0 : GetNormalSign(burnType);

        float scaledMagnitude = SimulationUnits.ForceNewtonsToWorld(thrustNewtons);
        if (!float.IsFinite(scaledMagnitude) || !(scaledMagnitude > 0f))
            return false;

        Vector3 burnDir = vectorDirectionWorld;
        if (!usesVectorDirection)
        {
            var frame = new OrbitalFrame(worldPos - center, worldVel, ref vCache, ref hCache);
            burnDir = burnType switch
            {
                BurnType.Retrograde => -frame.Prograde,
                BurnType.RadialIn => -frame.RadialOut,
                BurnType.RadialOut => frame.RadialOut,
                BurnType.Normal => frame.Normal,
                BurnType.AntiNormal => -frame.Normal,
                _ => frame.Prograde
            };
        }

        if (!float.IsFinite(burnDir.x) || !float.IsFinite(burnDir.y) || !float.IsFinite(burnDir.z) ||
            !float.IsFinite(burnDir.sqrMagnitude))
            return false;

        if (usesVectorDirection && burnDir.sqrMagnitude < 1e-8f)
            return false;

        if (burnDir.sqrMagnitude < 1e-8f)
            burnDir = worldVel.sqrMagnitude > 1e-8f ? worldVel.normalized : Vector3.forward;
        else
            burnDir.Normalize();

        if (!float.IsFinite(burnDir.x) || !float.IsFinite(burnDir.y) || !float.IsFinite(burnDir.z))
            return false;

        thrustForce = burnDir * scaledMagnitude;
        return true;
    }

    public static sbyte GetNormalSign(BurnType burnType)
    {
        return burnType switch
        {
            BurnType.Normal => (sbyte)1,
            BurnType.AntiNormal => (sbyte)-1,
            _ => (sbyte)0
        };
    }
}
