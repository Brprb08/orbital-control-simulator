using UnityEngine;

/// <summary>Orbital axes shared by the attitude controller and burn commands.</summary>
public readonly struct OrbitalFrame
{
    public readonly Vector3 RadialOut, Prograde, Normal;
    public readonly bool HasNormal;

    // Retain the last reliable directions while stationary or moving radially.
    // The simulator calls the negative angular momentum direction Normal.
    public OrbitalFrame(Vector3 offset, Vector3 velocity, ref Vector3 velocityCache, ref Vector3 momentumCache)
    {
        const float minimumSpeed = 0.01f;
        const float minimumAngularMomentum = 1e-5f;
        RadialOut = UnitOr(offset, Vector3.up);
        if (velocity.magnitude > minimumSpeed)
        {
            Prograde = velocity.normalized;
            velocityCache = Prograde;
        }
        else Prograde = UnitOr(velocityCache, Vector3.right);

        var momentum = Vector3.Cross(offset, velocity);
        HasNormal = momentum.magnitude > minimumAngularMomentum;
        if (HasNormal)
        {
            momentumCache = momentum.normalized;
            Normal = -momentumCache;
        }
        else Normal = -UnitOr(momentumCache, Vector3.up);
    }

    private static Vector3 UnitOr(Vector3 value, Vector3 fallback)
    {
        float length = value.magnitude;
        return length > 1e-8f ? value / length : fallback;
    }
}
