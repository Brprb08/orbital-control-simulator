using UnityEngine;
using System.Collections.Generic;
using Unity.Mathematics;

public partial class ManeuverNodeManager
{
    private void RequestSingleOrbitNodeSnapshot(
        NBody body,
        System.Action<List<Vector3>, double, float> onComplete)
    {
        var central = bodyService?.CentralBody;
        var orbit = central == null ? default : OrbitalCalculations.CalculateOrbitalParameters(
            central.TotalMassKilograms, central.state.position, body.state.position, body.state.velocity);
        ResolveOrbitSamples(orbit, revolutions: 1, fallbackSeconds: 0f, out int steps, out float dt);
        // The gravity-only GPU snapshot cannot place a marker on a decaying orbit.
        if (central != null && (trajectoryRenderer.ShowingKeplerOrbit || RequiresNumericalCoast(body)))
        {
            var points = SampleOrbit(new CoastPath(body.state.position, body.state.velocity, body),
                PhysicsConstants.GDouble * central.TotalMassKilograms, steps, dt);
            onComplete(points, bodyRuntimeCoordinator?.SimulationTimeSeconds ?? 0, dt);
            return;
        }

        double epoch = bodyRuntimeCoordinator?.SimulationTimeSeconds ?? 0;
        float sampleInterval = dt * TrajectoryPredictionPlanner.GpuSampleStride(steps);
        TrajectoryPredictionRunner.RequestGpu(body, bodyService?.PredictionSources, compute,
            steps, dt, "ManeuverNodeSnapshot", points => onComplete?.Invoke(new List<Vector3>(points), epoch, sampleInterval));
    }

    private static bool RequiresNumericalCoast(NBody body) =>
        body != null && (body.J2Scale != 0 || (body.EffectiveDrag > 0f && body.DragAreaSquareUnits > 0));

    private void RequestPostBurnNodeSnapshot(
        ManeuverNode precedingNode,
        System.Action<List<Vector3>, double, float> onComplete)
    {
        var central = bodyService != null ? bodyService.CentralBody : null;
        if (precedingNode == null || !precedingNode.hasPredictedPostBurnState || central == null)
        {
            onComplete?.Invoke(new List<Vector3>(), 0f, 1f);
            return;
        }

        // Later nodes coast from the preceding burn's predicted state, not the live body state.
        double3 startPos = precedingNode.predictedPostBurnPosition;
        double3 startVel = precedingNode.predictedPostBurnVelocity;
        double mu = PhysicsConstants.GDouble * central.TotalMassKilograms;
        OrbitalParameters orbit = OrbitalCalculations.CalculateOrbitalParameters(
            central.TotalMassKilograms, central.state.position, startPos, startVel);
        // A queued ignition has a fixed wait. Keep the second lap available for phasing,
        // including any further drift from drag or J2 during that lap.
        ResolveOrbitSamples(orbit, revolutions: 2, fallbackSeconds: 12000f, out int steps, out float dt);
        var path = new CoastPath(startPos, startVel, precedingNode.targetBody, precedingNode.predictedPostBurnMassKg);
        onComplete?.Invoke(SampleOrbit(path, mu, steps, dt), precedingNode.predictedBurnEndTime, dt);
    }

    private static List<Vector3> SampleOrbit(CoastPath path, double mu, int steps, float dt)
    {
        var points = new List<Vector3>(steps + 1);
        for (int i = 0; i <= steps; i++)
        {
            if (!path.At(mu, i * (double)dt, out var position)) return null;
            points.Add(position.ToVector3());
        }
        return points;
    }

    private void ResolveOrbitSamples(OrbitalParameters orbit, int revolutions, float fallbackSeconds,
        out int steps, out float dt)
    {
        float baseDt = trajectoryRenderer != null && trajectoryRenderer.predictionDeltaTime > 0f
            ? trajectoryRenderer.predictionDeltaTime : 2f;
        int limit = Mathf.Max(maxNodeOrbitSamples, minNodeOrbitSamples);
        float horizon = orbit.isValid && orbit.eccentricity < 1f &&
            float.IsFinite(orbit.orbitalPeriod) && orbit.orbitalPeriod > 0f
            ? revolutions * orbit.orbitalPeriod : fallbackSeconds;

        // Cap the sample count, never the fraction of a bound orbit available to the slider.
        steps = horizon > 0f
            ? Mathf.Clamp(Mathf.CeilToInt(Mathf.Min(limit, horizon / baseDt)), minNodeOrbitSamples, limit)
            : limit;
        dt = horizon > 0f ? horizon / steps : baseDt;
    }
}
