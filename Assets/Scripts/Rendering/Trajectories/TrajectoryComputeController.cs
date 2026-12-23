using UnityEngine;
using UnityEngine.Rendering;
using System;
using System.Collections.Generic;

/// <summary>
/// Handles the computation of orbital trajectories using a compute shader. 
/// Enables GPU-accelerated calculations of body trajectories based on initial
/// conditions, masses, and other bodies' positions and masses. 
/// Results can be asynchronously retrieved using callbacks.
/// </summary>
public class TrajectoryComputeController : MonoBehaviour
{
    [Header("Compute Shader")]
    public ComputeShader trajectoryComputeShader;

    private const int PointBytes = sizeof(float) * 3;

    private int rungeKuttaKernelIndex = -1;

    // The GPU driver will happily queue every drag/slider update. Keeping only the
    // newest request for each consumer prevents stale previews from accumulating
    // VRAM allocations and readbacks behind the useful result.
    private readonly Dictionary<string, QueuedTrajectoryRequest> pendingRequests = new();
    private readonly Queue<string> pendingRequestOrder = new();
    private bool requestInFlight;
    private bool shuttingDown;

    // Requests are serialized, so these buffers can be retained and grown instead
    // of allocating new GPU resources for every preview refresh.
    private ComputeBuffer bodyPositionsBuffer;
    private ComputeBuffer bodyMassesBuffer;
    private ComputeBuffer outputTrajectoryBuffer;

    private static readonly Vector3[] EmptyBodyPositionData = { Vector3.zero };
    private static readonly float[] EmptyBodyMassData = { 0f };

    private sealed class QueuedTrajectoryRequest
    {
        public string Key;
        public Vector3 StartPos;
        public Vector3 StartVel;
        public float BodyMass, J2Scale;
        public Vector3[] OtherBodyPositions;
        public float[] OtherBodyMasses;
        public float DeltaTime;
        public int Steps;
        public Action<Vector3[]> OnComplete;
    }

    /// <summary>
    /// Calculates the trajectory of a body using a GPU compute shader, asynchronously.
    /// </summary>
    /// <param name="startPos">The initial position of the body.</param>
    /// <param name="startVel">The initial velocity of the body.</param>
    /// <param name="bodyMass">The mass of the body.</param>
    /// <param name="otherBodyPositions">Array of positions of other influencing bodies.</param>
    /// <param name="otherBodyMasses">Array of masses of other influencing bodies.</param>
    /// <param name="dt">The time step for the simulation.</param>
    /// <param name="steps">The total number of simulation steps.</param>
    /// <param name="onComplete">
    /// Callback function invoked when the trajectory calculation is complete. 
    /// Provides the trajectory as an array of Vector3.
    /// </param>
    public void CalculateTrajectoryGPU_Async(
        Vector3 startPos,
        Vector3 startVel,
        float bodyMass,
        Vector3[] otherBodyPositions,
        float[] otherBodyMasses,
        float dt,
        int steps,
        Action<Vector3[]> onComplete,  // callback once data is ready
        string coalesceKey = null, float j2Scale = 0
    )
    {
        if (shuttingDown)
        {
            onComplete?.Invoke(null);
            return;
        }

        if (steps <= 0 || !float.IsFinite(dt) || dt <= 0f)
        {
            onComplete?.Invoke(null);
            return;
        }

        if (trajectoryComputeShader == null)
        {
            Debug.LogError("[TrajectoryComputeController] Missing compute shader.");
            onComplete?.Invoke(null);
            return;
        }

        if (otherBodyPositions == null || otherBodyMasses == null || otherBodyPositions.Length != otherBodyMasses.Length)
        {
            Debug.LogError("[TrajectoryComputeController] Invalid other-body input buffers.");
            onComplete?.Invoke(null);
            return;
        }

        var queuedRequest = new QueuedTrajectoryRequest
        {
            Key = string.IsNullOrEmpty(coalesceKey) ? Guid.NewGuid().ToString("N") : coalesceKey,
            StartPos = startPos,
            StartVel = startVel,
            BodyMass = bodyMass, J2Scale = j2Scale,
            OtherBodyPositions = otherBodyPositions,
            OtherBodyMasses = otherBodyMasses,
            DeltaTime = dt,
            Steps = steps,
            OnComplete = onComplete
        };

        if (requestInFlight)
        {
            bool alreadyQueued = pendingRequests.ContainsKey(queuedRequest.Key);
            pendingRequests[queuedRequest.Key] = queuedRequest;
            if (!alreadyQueued)
                pendingRequestOrder.Enqueue(queuedRequest.Key);
            return;
        }

        StartRequest(queuedRequest);
    }

    private void OnDestroy()
    {
        shuttingDown = true;
        pendingRequests.Clear();
        pendingRequestOrder.Clear();
        // The readback owns the buffers until its callback finishes.
        if (!requestInFlight)
            ReleaseBuffers();
    }

    private void ReleaseBuffers()
    {
        ReleaseBuffer(ref bodyPositionsBuffer);
        ReleaseBuffer(ref bodyMassesBuffer);
        ReleaseBuffer(ref outputTrajectoryBuffer);
    }

    private void StartRequest(QueuedTrajectoryRequest queuedRequest)
    {
        if (shuttingDown)
            return;

        requestInFlight = true;
        try
        {
            DispatchRequest(queuedRequest);
        }
        catch (Exception exception)
        {
            Debug.LogException(exception);
            try
            {
                if (!shuttingDown)
                    queuedRequest.OnComplete?.Invoke(null);
            }
            finally
            {
                FinishRequest();
            }
        }
    }

    private void DispatchRequest(QueuedTrajectoryRequest queuedRequest)
    {
        Vector3 startPos = queuedRequest.StartPos;
        Vector3 startVel = queuedRequest.StartVel;
        float bodyMass = queuedRequest.BodyMass;
        Vector3[] otherBodyPositions = queuedRequest.OtherBodyPositions;
        float[] otherBodyMasses = queuedRequest.OtherBodyMasses;
        float dt = queuedRequest.DeltaTime;
        int steps = queuedRequest.Steps;
        Action<Vector3[]> onComplete = queuedRequest.OnComplete;

        int lodFactor = TrajectoryPredictionPlanner.GpuSampleStride(steps);
        int outputCount = 1 + (steps - 1) / lodFactor;
        AcquireBuffer(ref bodyPositionsBuffer, Mathf.Max(1, otherBodyPositions.Length), PointBytes);
        AcquireBuffer(ref bodyMassesBuffer, Mathf.Max(1, otherBodyMasses.Length), sizeof(float));
        AcquireBuffer(ref outputTrajectoryBuffer, outputCount, PointBytes);
        bodyPositionsBuffer.SetData(otherBodyPositions.Length > 0 ? otherBodyPositions : EmptyBodyPositionData);
        bodyMassesBuffer.SetData(otherBodyMasses.Length > 0 ? otherBodyMasses : EmptyBodyMassData);

        int kernelIndex = GetRungeKuttaKernelIndex();
        trajectoryComputeShader.SetVector("initialPosition", startPos);
        trajectoryComputeShader.SetVector("initialVelocity", startVel);
        trajectoryComputeShader.SetFloat("mass", bodyMass);
        trajectoryComputeShader.SetFloat("j2Scale", queuedRequest.J2Scale);
        trajectoryComputeShader.SetBuffer(kernelIndex, "bodyPositions", bodyPositionsBuffer);
        trajectoryComputeShader.SetBuffer(kernelIndex, "bodyMasses", bodyMassesBuffer);
        trajectoryComputeShader.SetBuffer(kernelIndex, "outTrajectory", outputTrajectoryBuffer);

        // Pass constants
        trajectoryComputeShader.SetFloat("deltaTime", dt);
        trajectoryComputeShader.SetInt("steps", steps);
        trajectoryComputeShader.SetFloat("gravitationalConstant", PhysicsConstants.G);
        trajectoryComputeShader.SetInt("numOtherBodies", otherBodyPositions.Length);

        trajectoryComputeShader.SetInt("lodFactor", lodFactor);

        trajectoryComputeShader.Dispatch(kernelIndex, 1, 1, 1);

        // Retained buffers may be larger than this request. Transfer only live samples.
        AsyncGPUReadback.Request(outputTrajectoryBuffer, outputCount * PointBytes, 0,
            request => OnAsyncReadbackComplete(request, onComplete));
    }

    private int GetRungeKuttaKernelIndex()
    {
        if (rungeKuttaKernelIndex < 0)
            rungeKuttaKernelIndex = trajectoryComputeShader.FindKernel("RungeKutta");

        return rungeKuttaKernelIndex;
    }

    /// <summary>
    /// Handles the completion of an asynchronous GPU readback request.
    /// </summary>
    private void OnAsyncReadbackComplete(AsyncGPUReadbackRequest request, Action<Vector3[]> onComplete)
    {
        try
        {
            if (shuttingDown)
                return;

            if (request.hasError)
            {
                Debug.LogError("AsyncGPUReadbackRequest error when reading trajectory buffer!");
                onComplete?.Invoke(null);
                return;
            }

            onComplete?.Invoke(request.GetData<Vector3>().ToArray());
        }
        finally
        {
            FinishRequest();
        }
    }

    private void FinishRequest()
    {
        requestInFlight = false;
        if (shuttingDown)
            ReleaseBuffers();
        else
            StartNextQueuedRequest();
    }

    private void StartNextQueuedRequest()
    {
        if (shuttingDown)
            return;

        while (pendingRequestOrder.Count > 0)
        {
            string key = pendingRequestOrder.Dequeue();
            if (!pendingRequests.TryGetValue(key, out QueuedTrajectoryRequest queuedRequest))
                continue;

            pendingRequests.Remove(key);
            StartRequest(queuedRequest);
            return;
        }
    }

    private static void AcquireBuffer(ref ComputeBuffer buffer, int count, int stride)
    {
        if (buffer == null || buffer.count < count || buffer.stride != stride)
        {
            ReleaseBuffer(ref buffer);
            buffer = new ComputeBuffer(Mathf.NextPowerOfTwo(count), stride);
        }

    }

    private static void ReleaseBuffer(ref ComputeBuffer buffer)
    {
        if (buffer == null)
            return;

        buffer.Release();
        buffer = null;
    }
}
