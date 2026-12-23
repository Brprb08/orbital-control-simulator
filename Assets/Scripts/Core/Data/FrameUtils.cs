using UnityEngine;
using System;

/// <summary>
/// Provides utility methods for converting vectors between
/// Earth-Centered Inertial (ECI) coordinates and Unity's coordinate system.
/// Ensures consistent axis mapping and scaling between simulation and Unity units.
/// </summary>
static class FrameUtils
{
    /// <summary>
    /// Converts an ECI position vector (in meters) to Unity world space coordinates.
    /// </summary>
    /// <param name="rEci_m">Position in ECI frame, in meters.</param>
    /// <param name="metersPerUnit">Conversion factor between meters and Unity units.</param>
    /// <returns>Converted position vector in Unity space.</returns>
    public static Vector3 EciToUnity(Vector3d rEci_m, double metersPerUnit)
    {
        return EciToSimulation(rEci_m, metersPerUnit).ToVector3();
    }

    // Preserve double precision when inserting a propagated TEME state.
    internal static Unity.Mathematics.double3 EciToSimulation(Vector3d value, double metersPerUnit) =>
        new Unity.Mathematics.double3(value.x, value.z, value.y) * (1.0 / Math.Max(1e-9, metersPerUnit));

    /// <summary>
    /// Converts an ECI velocity vector (in meters per second) to Unity world space coordinates.
    /// </summary>
    /// <param name="vEci_mps">Velocity in ECI frame, in meters per second.</param>
    /// <param name="metersPerUnit">Conversion factor between meters and Unity units.</param>
    /// <returns>Converted velocity vector in Unity space.</returns>
    public static Vector3 VelEciToUnity(Vector3d vEci_mps, double metersPerUnit)
        => EciToUnity(vEci_mps, metersPerUnit);
}
