using System;
using System.IO;
using System.Runtime.InteropServices;
using UnityEngine;
using Unity.Mathematics;

public static class NativePhysics
{
    [DllImport("PhysicsPlugin", CallingConvention = CallingConvention.Cdecl)]
    private static extern int OrbitalSteeringVersion();

    // Older loaded plugins interpret every nonzero mode as normal thrust.
    internal static readonly bool SupportsOrbitalSteering;

    /// <summary>Shared live/preview finite-burn integration. Previews supply copied fuel buffers.
    /// Only finite entries consume fuel; returned delta-v is in world units/s.</summary>
    public static void BatchTwoBodyIntegrateMuExWithFuel(
        double3[] positions, double3[] velocities,
        double[] masses, Vector3[] thrusts,
        float[] dragCoeffs, float[] areasUU,
        sbyte[] normalSign, byte[] isThrusting, sbyte[] latchedParityIO,
        int count, double muUnity, float totalDt, int substeps, double[] deltaVOut,
        double[] dryMasses, double[] fuelMasses,
        double[] ispSeconds, byte[] finiteFuel, double j2Scale = 0)
    {
        if (!legacyPlugin)
        {
            try
            {
                IntegrateEarthAdaptive(positions, velocities, masses, thrusts, dragCoeffs, areasUU,
                    normalSign, isThrusting, latchedParityIO, count, muUnity, totalDt, substeps,
                    deltaVOut, dryMasses, fuelMasses, ispSeconds, finiteFuel, j2Scale);
                return;
            }
            catch (EntryPointNotFoundException)
            {
                // A Unity editor that already loaded the old DLL needs a restart.
                legacyPlugin = true;
            }
        }
        IntegrateEarthFixed(positions, velocities, masses, thrusts, dragCoeffs, areasUU,
            normalSign, isThrusting, latchedParityIO, count, muUnity, totalDt, substeps,
            deltaVOut, dryMasses, fuelMasses, ispSeconds, finiteFuel, j2Scale);
    }

    private static volatile bool legacyPlugin;

    [DllImport("PhysicsPlugin", EntryPoint = "IntegrateEarthAdaptive", CallingConvention = CallingConvention.Cdecl)]
    private static extern void IntegrateEarthAdaptive(
        [In, Out] double3[] positions, [In, Out] double3[] velocities,
        [In] double[] masses, [In] Vector3[] thrusts,
        [In] float[] dragCoeffs, [In] float[] areasUU,
        [In] sbyte[] normalSign, [In] byte[] isThrusting, [In, Out] sbyte[] latchedParityIO,
        int count, double muUnity, float totalDt, int substeps, [Out] double[] deltaVOut,
        [In] double[] dryMasses, [In, Out] double[] fuelMasses,
        [In] double[] ispSeconds, [In] byte[] finiteFuel, double j2Scale = 0);

    [DllImport("PhysicsPlugin", EntryPoint = "IntegrateEarth", CallingConvention = CallingConvention.Cdecl)]
    internal static extern void IntegrateEarthFixed(
        [In, Out] double3[] positions, [In, Out] double3[] velocities,
        [In] double[] masses, [In] Vector3[] thrusts,
        [In] float[] dragCoeffs, [In] float[] areasUU,
        [In] sbyte[] normalSign, [In] byte[] isThrusting, [In, Out] sbyte[] latchedParityIO,
        int count, double muUnity, float totalDt, int substeps, [Out] double[] deltaVOut,
        [In] double[] dryMasses, [In, Out] double[] fuelMasses,
        [In] double[] ispSeconds, [In] byte[] finiteFuel, double j2Scale = 0);

    [DllImport("PhysicsPlugin", CallingConvention = CallingConvention.Cdecl)]
    internal static extern void CoastEarth(ref double3 position, ref double3 velocity, double mu,
        double seconds, double mass, float cd, float area, double j2Scale);

    // Returns the suggested next step, or zero if the interval was not committed.
    [DllImport("PhysicsPlugin", CallingConvention = CallingConvention.Cdecl)]
    internal static extern double PreviewDragCoast(ref double3 position, ref double3 velocity,
        double mu, double seconds, double mass, float cd, float area, double j2Scale, double nextStep);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr LoadLibrary(string dllToLoad);

    static NativePhysics()
    {
        string unityPluginsPath = Path.Combine(Application.dataPath, "Plugins/x86_64/PhysicsPlugin.dll");
        Debug.Log("[NATIVE PHYSICS]: Checking for DLL");
        if (File.Exists(unityPluginsPath))
            Debug.Log("[NATIVE PHYSICS]: DLL exists at expected path!");
        else
            Debug.LogError("[NATIVE PHYSICS]: DLL NOT FOUND! Check file path.");

        IntPtr handle = LoadLibrary(unityPluginsPath);
        if (handle != IntPtr.Zero)
        {
            try { SupportsOrbitalSteering = OrbitalSteeringVersion() >= 1; }
            catch (EntryPointNotFoundException) { Debug.LogWarning("Restart Unity to enable continuous orbital steering."); }
        }
        if (handle == IntPtr.Zero)
            Debug.LogError($"[NATIVE PHYSICS]: DLL load failed! Error Code: {Marshal.GetLastWin32Error()}");
        else
            Debug.Log("[NATIVE PHYSICS]: DLL loaded successfully");
    }

    /// <summary>Explicit fixed-step reference and fallback for display integration.</summary>
    public static void BatchTwoBodyIntegrateMuEx(
        [In, Out] double3[] positions,
        [In, Out] double3[] velocities,
        [In] double[] masses,
        [In] Vector3[] thrusts,
        [In] float[] dragCoeffs,
        [In] float[] areasUU,
        [In] sbyte[] normalSign,      // 0 free, +1 Normal, -1 AntiNormal
        [In] byte[] isThrusting,
        [In, Out] sbyte[] latchedParityIO,
        int count,
        double muUnity,
        float totalDt,
        int substeps, double j2Scale = 0) =>
        IntegrateEarthFixed(positions, velocities, masses, thrusts, dragCoeffs, areasUU,
            normalSign, isThrusting, latchedParityIO, count, muUnity, totalDt, substeps,
            null, null, null, null, null, j2Scale);

    /// <summary>Returns applied thrust delta-v in world units/s, excluding gravity and drag.</summary>
    [DllImport("PhysicsPlugin", EntryPoint = "BatchTwoBodyIntegrateMuExWithDeltaV", CallingConvention = CallingConvention.Cdecl)]
    public static extern void BatchTwoBodyIntegrateMuExWithDeltaV(
        [In, Out] double3[] positions,
        [In, Out] double3[] velocities,
        [In] double[] masses,
        [In] Vector3[] thrusts,
        [In] float[] dragCoeffs,
        [In] float[] areasUU,
        [In] sbyte[] normalSign,
        [In] byte[] isThrusting,
        [In, Out] sbyte[] latchedParityIO,
        int count,
        double muUnity,
        float totalDt,
        int substeps,
        [Out] double[] deltaVOut);

}

