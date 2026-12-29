using System;
using System.Collections;
using Unity.Mathematics;
using UnityEngine;

// Exercise the actual scene, managed assembly and native solver in a packaged player.
internal static class PlayerSmokeTest
{
    internal static bool Requested => !Application.isEditor && Application.isBatchMode &&
        Array.IndexOf(Environment.GetCommandLineArgs(), "-orbitSmokeTest") >= 0;

    internal static IEnumerator Run(SimContext ctx)
    {
        var craft = ctx.BodyService.GetSatellites();
        if (craft.Count == 0 || !NativePhysics.SupportsOrbitalSteering)
        {
            Debug.LogError("Smoke test requires the starting satellites and current physics plugin.");
            Application.Quit(1);
            yield break;
        }

        var satellite = craft[0];
        var position = satellite.state.position;
        double start = ctx.BodyRuntimeCoordinator.SimulationTimeSeconds;
        double timeout = Time.realtimeSinceStartupAsDouble + 15;
        while (ctx.BodyRuntimeCoordinator.SimulationTimeSeconds - start < 1 &&
               Time.realtimeSinceStartupAsDouble < timeout)
            yield return null;

        double elapsed = ctx.BodyRuntimeCoordinator.SimulationTimeSeconds - start;
        double distance = math.distance(position, satellite.state.position);
        if (elapsed >= 1 && double.IsFinite(distance) && distance > 0)
        {
            Debug.Log($"ORBIT_SMOKE_PASS {craft.Count} satellites, {elapsed:F2} s simulated");
            Application.Quit(0);
        }
        else
        {
            Debug.LogError("Smoke test failed. Flight did not advance.");
            Application.Quit(1);
        }
    }
}
