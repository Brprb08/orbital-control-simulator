using System;
using System.Collections;
using Unity.Mathematics;
using UnityEngine;

// Exercise the actual scene, managed assembly and native solver in a packaged player.
internal static class PlayerSmokeTest
{
    internal static bool Requested => !Application.isEditor && Application.isBatchMode &&
        Array.IndexOf(Environment.GetCommandLineArgs(), "-orbitSmokeTest") >= 0;

    internal static IEnumerator Run(BodyService bodies, BodyRuntimeCoordinator runtime)
    {
        // ScenarioMenu starts before the scene bodies initialize their physical state.
        // Sampling sooner can mistake initialization itself for orbital motion.
        yield return null;
        var craft = bodies.Satellites;
        if (craft.Count == 0 || !NativePhysics.SupportsOrbitalSteering)
        {
            Debug.LogError("Smoke test requires the starting satellites and current physics plugin.");
            Application.Quit(1);
            yield break;
        }

        var satellite = craft[0];
        var position = satellite.state.position;
        double speed = math.length(satellite.state.velocity);
        double start = runtime.SimulationTimeSeconds;
        double timeout = Time.realtimeSinceStartupAsDouble + 15;
        while (runtime.SimulationTimeSeconds - start < 1 &&
               Time.realtimeSinceStartupAsDouble < timeout)
            yield return null;

        double elapsed = runtime.SimulationTimeSeconds - start;
        double distance = math.distance(position, satellite.state.position);
        if (Advanced(elapsed, speed, distance))
        {
            Debug.Log($"ORBIT_SMOKE_PASS {craft.Count} satellites, {elapsed:F2} s simulated");
            Application.Quit(0);
        }
        else
        {
            Debug.LogError($"Smoke test failed. Flight moved {distance:G5} units in {elapsed:G5} s from {speed:G5} units/s.");
            Application.Quit(1);
        }
    }

    // The initial orbit should travel about speed × time over one simulated second.
    internal static bool Advanced(double elapsed, double speed, double distance)
    {
        double expected = speed * elapsed;
        return elapsed >= 1 && expected > 0 && double.IsFinite(expected) &&
            distance > .5 * expected && distance < 1.5 * expected;
    }
}
