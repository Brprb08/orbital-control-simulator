using UnityEngine;

/// <summary>Steering inputs for one powered integration window.</summary>
internal readonly struct ScheduledBurn
{
    internal const float AttitudeLeadTime = 20f;
    public ManeuverNode SourceNode { get; }
    private readonly BurnType burnType;
    private readonly bool usesVectorDirection;
    private readonly Vector3 vectorDirectionWorld;
    private readonly float thrustNewtons;
    public ScheduledBurn(ManeuverNode node, float thrustNewtons)
    {
        SourceNode = node;
        burnType = node.burnType;
        usesVectorDirection = node.usesVectorDirection;
        vectorDirectionWorld = node.vectorDirectionWorld;
        this.thrustNewtons = thrustNewtons;
    }

    public bool TryBuildCommand(Vector3 position, Vector3 velocity, Vector3 center,
        ref Vector3 velocityCache, ref Vector3 normalCache,
        out Vector3 force, out sbyte normalSign)
    {
        return ManeuverBurnMath.TryBuildIntegrationCommand(burnType, usesVectorDirection, vectorDirectionWorld,
            position, velocity, center, thrustNewtons, ref velocityCache, ref normalCache,
            out force, out normalSign);
    }

    internal static void UpdateAttitude(
        AttitudeController attitude,
        ManeuverNode node,
        double simTime)
    {
        if (attitude == null || node == null)
            return;

        bool inBurnPhase =
            simTime >= node.burnTime - AttitudeLeadTime &&
            simTime < ManeuverBurnMath.GetBurnEndTime(node);

        if (inBurnPhase)
        {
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
                attitude.lockNormalParity = false;
                return;
            }
            AttitudeController.PointingMode desiredMode = MapBurnTypeToAttitude(node.burnType);
            if (attitude.mode != desiredMode)
                attitude.SetMode(desiredMode);

            attitude.lockNormalParity = true;
            return;
        }

        attitude.lockNormalParity = false;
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
