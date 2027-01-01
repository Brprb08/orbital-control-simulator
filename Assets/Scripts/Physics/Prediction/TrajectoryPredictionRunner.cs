using System;
using System.Collections.Generic;
using UnityEngine;

public readonly struct TrajectoryPredictionResult
{
    public NBody Body { get; }
    public Vector3[] Points { get; }
    public Vector3[] DisplayPoints { get; }
    public TrajectoryPredictionRequest Request { get; }
    public float SampleDeltaTime { get; }

    public TrajectoryPredictionResult(
        NBody body,
        Vector3[] points,
        TrajectoryPredictionRequest request,
        float sampleDeltaTime, Vector3[] displayPoints = null)
    {
        Body = body;
        Points = points ?? Array.Empty<Vector3>();
        DisplayPoints = displayPoints;
        Request = request;
        SampleDeltaTime = sampleDeltaTime;
    }
}

public sealed class TrajectoryPredictionRunner
{
    private uint generation;
    private readonly ForecastJob<TrajectoryMatchedPredictionResult> matched = new();
    private NBody matchedTaskBody;
    private TrajectoryPredictionRequest matchedTaskRequest;

    private TrajectoryPredictionResult? bufferedResult;

    public bool IsComputing { get; private set; }
    public bool HasBufferedResult => bufferedResult.HasValue;

    public bool Begin(
        NBody body,
        BodyService bodyService,
        TrajectoryComputeController gpu,
        TrajectoryPredictionRequest request,
        Func<bool> ownerIsAlive)
    {
        Invalidate();
        if (body == null) return false;

        IsComputing = true;
        uint requestGeneration = generation;

        if (request.Backend == TrajectoryPredictionBackend.NativeMatched)
        {
            if (!TrajectoryInitialState.TryCapture(body, bodyService?.CentralBody, out var state))
            {
                IsComputing = false;
                return false;
            }

            matchedTaskBody = body;
            matchedTaskRequest = request;
            matched.Start(token => TrajectoryMatchedPredictor.Predict(state,
                request.Steps, request.DeltaTime, request.MaxOutputPoints, token));
            return true;
        }

        RequestGpu(body, bodyService?.PredictionSources, gpu, request.Steps, request.DeltaTime,
            "TrackedOrbitPrediction",
            onComplete: resultArray =>
            {
                if (requestGeneration != generation) return;
                if (ownerIsAlive != null && !ownerIsAlive())
                {
                    IsComputing = false;
                    return;
                }

                bufferedResult = new TrajectoryPredictionResult(
                    body,
                    resultArray,
                    request,
                    request.DeltaTime * TrajectoryPredictionPlanner.GpuSampleStride(request.Steps)
                );
            }
        );

        return true;
    }

    // Capture the current attractors on the main thread. Bodies can be registered
    // or removed after this spacecraft was spawned, including while the clock is paused.
    internal static void RequestGpu(NBody body, IReadOnlyList<NBody> sources, TrajectoryComputeController gpu,
        int steps, float deltaTime, string key, Action<Vector3[]> onComplete)
    {
        int count = 0;
        if (sources != null)
            for (int i = 0; i < sources.Count; i++)
                if (sources[i] && sources[i] != body) count++;

        if (count == 0 || !gpu)
        {
            if (count != 0) Debug.LogError("Trajectory prediction requires a compute controller.");
            onComplete?.Invoke(Array.Empty<Vector3>());
            return;
        }

        var positions = new Vector3[count];
        var masses = new float[count];
        int index = 0;
        for (int i = 0; i < sources.Count; i++)
        {
            var source = sources[i];
            if (!source || source == body) continue;
            positions[index] = source.state.position.ToVector3();
            masses[index++] = (float)source.TotalMassKilograms;
        }

        gpu.CalculateTrajectoryGPU_Async(
            startPos: body.state.position.ToVector3(), startVel: body.state.velocity.ToVector3(),
            bodyMass: (float)body.TotalMassKilograms, otherBodyPositions: positions, otherBodyMasses: masses,
            dt: deltaTime, steps: steps, coalesceKey: key, j2Scale: (float)body.J2Scale,
            onComplete: points => onComplete?.Invoke(points ?? Array.Empty<Vector3>()));
    }

    public void Invalidate()
    {
        generation++;
        matched.Cancel();
        matchedTaskBody = null;
        matchedTaskRequest = default;
        bufferedResult = null;
        IsComputing = false;
    }

    public void PumpCompletedWork()
    {
        if (!matched.TryTake(out var result, out var error)) return;
        if (error != null)
        {
            Debug.LogException(error);
            IsComputing = false;
        }
        else bufferedResult = new TrajectoryPredictionResult(matchedTaskBody, result.Points,
            matchedTaskRequest, result.SampleDeltaTime, result.DisplayPoints);
        matchedTaskBody = null;
        matchedTaskRequest = default;
    }

    public bool TryTakeCompletedResult(out TrajectoryPredictionResult result)
    {
        result = bufferedResult.GetValueOrDefault();
        if (!bufferedResult.HasValue) return false;
        bufferedResult = null;
        IsComputing = false;
        return true;
    }
}
