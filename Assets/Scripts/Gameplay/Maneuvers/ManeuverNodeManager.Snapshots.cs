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
        ResolveOrbitSamples(orbit, 0f, out int steps, out float dt);
        if (central != null && trajectoryRenderer.ShowingKeplerOrbit)
        {
            var points = SampleKeplerOrbit(body.state.position, body.state.velocity,
                PhysicsConstants.GDouble * central.TotalMassKilograms, steps, dt);
            if (points != null)
            {
                onComplete(points, bodyRuntimeCoordinator?.SimulationTimeSeconds ?? 0, dt);
                return;
            }
        }

        body.ComputePredictionForNodes(steps, dt, onComplete);
    }

    private static bool RequiresDragCoast(NBody body) =>
        body != null && body.dragCoefficient > 0f && body.DragAreaSquareUnits > 0;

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
        // Only open or invalid trajectories need a fixed prediction window.
        ResolveOrbitSamples(orbit, 12000f, out int steps, out float dt);
        if (RequiresDragCoast(precedingNode.targetBody))
        {
            var body = precedingNode.targetBody;
            var work = new TrajectoryMatchedPredictionWorkItem(startPos, startVel,
                precedingNode.predictedPostBurnMassKg, body.dragCoefficient,
                (float)body.DragAreaSquareUnits, mu, steps, dt, steps + 1);
            var prediction = TrajectoryMatchedPredictor.Predict(work);
            var coastPoints = new List<Vector3>(prediction.Points.Length + 1) { startPos.ToVector3() };
            coastPoints.AddRange(prediction.Points);
            onComplete?.Invoke(coastPoints, precedingNode.predictedBurnEndTime, prediction.SampleDeltaTime);
            return;
        }

        onComplete?.Invoke(SampleKeplerOrbit(startPos, startVel, mu, steps, dt),
            precedingNode.predictedBurnEndTime, dt);
    }

    private static List<Vector3> SampleKeplerOrbit(double3 startPos, double3 startVel, double mu,
        int steps, float dt)
    {
        var points = new List<Vector3>(steps + 1);
        for (int i = 0; i <= steps; i++)
        {
            if (!KeplerPropagator.TryPropagateUniversal(startPos, startVel, mu,
                i * (double)dt, out double3 position, out _))
                return null;
            points.Add(position.ToVector3());
        }
        return points;
    }

    private void ResolveOrbitSamples(OrbitalParameters orbit, float fallbackSeconds, out int steps, out float dt)
    {
        float baseDt = trajectoryRenderer != null && trajectoryRenderer.predictionDeltaTime > 0f
            ? trajectoryRenderer.predictionDeltaTime : 2f;
        int limit = Mathf.Max(maxNodeOrbitSamples, minNodeOrbitSamples);
        float horizon = orbit.isValid && orbit.eccentricity < 1f &&
            float.IsFinite(orbit.orbitalPeriod) && orbit.orbitalPeriod > 0f
            ? orbit.orbitalPeriod : fallbackSeconds;

        // Cap the sample count, never the fraction of a bound orbit available to the slider.
        steps = horizon > 0f
            ? Mathf.Clamp(Mathf.CeilToInt(Mathf.Min(limit, horizon / baseDt)), minNodeOrbitSamples, limit)
            : limit;
        dt = horizon > 0f ? horizon / steps : baseDt;
    }
}
