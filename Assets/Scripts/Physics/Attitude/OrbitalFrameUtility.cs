using UnityEngine;

public static class OrbitalFrameUtility
{
    private const float NormalizationTolerance = 1e-8f;
    private const float MinimumSpeed = 0.01f;
    private const float MinimumAngularMomentum = 1e-5f;

    public static OrbitalFrame Build(
        Vector3 worldPos,
        Vector3 worldVel,
        Vector3 center,
        ref Vector3 vCache,
        ref Vector3 hCache)
    {
        Vector3 radialOffset = worldPos - center;

        Vector3 radialOut = SafeNorm(radialOffset, Vector3.up);
        Vector3 radialIn = -radialOut;

        bool hasVelocity = worldVel.magnitude > MinimumSpeed;
        Vector3 prograde = hasVelocity ? worldVel.normalized : SafeNorm(vCache, Vector3.right);
        Vector3 retrograde = -prograde;

        Vector3 angularMomentum = Vector3.Cross(radialOffset, worldVel);
        bool hasNormal = angularMomentum.magnitude > MinimumAngularMomentum;

        Vector3 normal;
        Vector3 antiNormal;

        if (hasNormal)
        {
            Vector3 angularMomentumDirection = angularMomentum.normalized;

            // Project convention: normal = -(radialOffset × v).normalized
            normal = -angularMomentumDirection;
            antiNormal = angularMomentumDirection;

            hCache = angularMomentumDirection;
        }
        else
        {
            Vector3 fallbackMomentumDirection = SafeNorm(hCache, Vector3.up);
            normal = -fallbackMomentumDirection;
            antiNormal = fallbackMomentumDirection;
        }

        if (hasVelocity)
            vCache = prograde;

        return new OrbitalFrame
        {
            radialOut = radialOut,
            radialIn = radialIn,
            prograde = prograde,
            retrograde = retrograde,
            normal = normal,
            antiNormal = antiNormal,
            hasVelocity = hasVelocity,
            hasNormal = hasNormal
        };
    }

    private static Vector3 SafeNorm(Vector3 v, Vector3 fallback)
    {
        float m = v.magnitude;
        if (m > NormalizationTolerance)
            return v / m;

        float fb = fallback.magnitude;
        if (fb > NormalizationTolerance)
            return fallback / fb;

        return Vector3.forward;
    }
}
