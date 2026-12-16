using UnityEngine;
using System.Collections.Generic;
using Unity.Mathematics;

public partial class ManeuverNodeManager
{
    private void RequestSingleOrbitNodeSnapshot(
        NBody body,
        System.Action<List<Vector3>, double, float> onComplete)
    {
        if (body == null)
        {
            onComplete?.Invoke(new List<Vector3>(), 0f, 1f);
            return;
        }

        ResolveSingleOrbitNodePredictionSettings(body, out int steps, out float dt);
        body.ComputePredictionForNodes(steps, dt, onComplete);
    }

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
        float baseDt = trajectoryRenderer != null && trajectoryRenderer.predictionDeltaTime > 0f
            ? trajectoryRenderer.predictionDeltaTime : 2f;
        float horizon = orbit.isValid && orbit.eccentricity < 1f && orbit.orbitalPeriod > 0f
            ? Mathf.Min(orbit.orbitalPeriod, 12000f) : 12000f;
        int steps = Mathf.Clamp(Mathf.CeilToInt(horizon / baseDt),
            minNodeOrbitSamples, maxNodeOrbitSamples);
        float dt = horizon / steps;
        if (precedingNode.targetBody != null && precedingNode.targetBody.dragCoefficient > 0f &&
            precedingNode.targetBody.DragAreaSquareUnits > 0)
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

        var points = new List<Vector3>(steps + 1);
        for (int i = 0; i <= steps; i++)
        {
            if (!KeplerPropagator.TryPropagateUniversal(startPos, startVel, mu,
                i * (double)dt, out double3 position, out _))
            {
                onComplete?.Invoke(new List<Vector3>(), 0f, 1f);
                return;
            }
            points.Add(position.ToVector3());
        }
        onComplete?.Invoke(points, precedingNode.predictedBurnEndTime, dt);
    }

    private void ResolveSingleOrbitNodePredictionSettings(NBody body, out int steps, out float dt)
    {
        dt = trajectoryRenderer != null && trajectoryRenderer.predictionDeltaTime > 0f
            ? trajectoryRenderer.predictionDeltaTime
            : 2f;
        steps = Mathf.Max(maxNodeOrbitSamples, minNodeOrbitSamples);

        if (body == null || bodyService == null || bodyService.CentralBody == null)
            return;

        NBody central = bodyService.CentralBody;
        OrbitalParameters orbit = OrbitalCalculations.CalculateOrbitalParameters(
            central.TotalMassKilograms,
            central.state.position,
            body.state.position,
            body.state.velocity
        );

        if (!orbit.isValid || orbit.eccentricity >= 1f || orbit.orbitalPeriod <= 0f)
            return;

        int targetSamples = Mathf.CeilToInt(orbit.orbitalPeriod / Mathf.Max(1e-5f, dt));
        targetSamples = Mathf.Clamp(targetSamples, minNodeOrbitSamples, maxNodeOrbitSamples);

        steps = Mathf.Max(2, targetSamples);
        dt = orbit.orbitalPeriod / steps;
    }

    private void ApplySnapshotToNode(
        ManeuverNode node,
        List<Vector3> snapshot,
        double startTime,
        float sampleDt,
        bool rebuildPreview)
    {
        if (node == null || snapshot == null || snapshot.Count < 2)
            return;

        node.trajectorySnapshot = new List<Vector3>(snapshot);
        node.snapshotStartTime = startTime;
        node.snapshotDeltaTime = Mathf.Max(1e-5f, sampleDt);
        ResolveNodeBurnTimeIntoFuture(node);
        node.burnTime = System.Math.Max(node.burnTime, node.snapshotStartTime);
        if (node == draftNode)
            node.burnTime = System.Math.Max(node.burnTime, GetLastManualBurnEnd() + 1f);

        UpdateManeuverPrediction(node);

        if (node.marker != null)
            node.marker.transform.position = node.position;

        uiController?.SetupNodeSlider(node);

        if (rebuildPreview)
            previewController?.RequestPreview(node, interactionActive: false);
    }

}
