using UnityEngine;
using UnityEngine.Rendering;
using Unity.Profiling;
using System;
using System.Collections.Generic;

/// <summary>
/// World-space polylines. Default billboards expand a centerline on the GPU.
/// Other modes and custom materials use a local-space mesh.
/// </summary>
[RequireComponent(typeof(MeshFilter), typeof(MeshRenderer))]
[DefaultExecutionOrder(200)]
public class ProceduralLineRenderer : MonoBehaviour
{
    private static readonly ProfilerMarker UploadMarker = new ProfilerMarker("Trajectory.UploadCenterline");
    private static readonly ProfilerMarker DrawMarker = new ProfilerMarker("Trajectory.DrawCenterline");
    private static readonly ProfilerMarker MeshMarker = new ProfilerMarker("Trajectory.RebuildMesh");
    public enum LineFacingMode
    {
        GpuBillboard,
        StaticTube,
        StableRibbon,
        CameraBillboard
    }

    [Header("Line Settings")]
    [Tooltip("GpuBillboard keeps screen-space thickness in the shader without CPU rebuilds on camera movement.")]
    public LineFacingMode facingMode = LineFacingMode.GpuBillboard;
    public bool useGpuBufferRendering = true;

    [Tooltip("Base width in world units near the camera.")]
    [Min(0.0001f)]
    public float lineWidth = 0.003f;

    [Tooltip("If true, width scales with distance so the line stays readable when you zoom out.")]
    public bool approximateScreenSpaceWidth = true;

    [Tooltip("GpuBillboard width in screen pixels.")]
    [Min(0.1f)]
    public float screenSpaceLineWidthPixels = 3.5f;

    [Tooltip("Number of sides for StaticTube mode.")]
    [Range(3, 12)]
    public int tubeSides = 6;

    [Tooltip("StaticTube width as a fraction of the trajectory bounds. Keeps large orbits visible without camera rebuilds.")]
    [Min(0f)]
    public float staticTubeRelativeWidth = 0.001f;

    [Tooltip("Minimum world-space width for StaticTube mode.")]
    [Min(0.0001f)]
    public float staticTubeMinWidth = 0.25f;

    [Tooltip("Maximum world-space width for StaticTube mode.")]
    [Min(0.0001f)]
    public float staticTubeMaxWidth = 20f;

    [Tooltip("Safety limit for how many input points we will accept.")]
    public int maxPoints = 12000;

    [Header("Material")]
    [Tooltip("Optional material override. If left empty, a Sprites/Default material is created.")]
    [SerializeField] private Material lineMaterial;

    [Header("Appearance")]
    [Range(0f, 1f)]
    public float defaultAlpha = 0.78f;

    [Header("Smoothing")]
    [Tooltip("Subdivide long segments in the vertex shader or during fallback mesh preparation.")]
    public bool enableSmoothing = true;

    [Tooltip("If true, visual-only Catmull-Rom interpolation is used between sampled points. Original samples are preserved.")]
    public bool enableCurveInterpolation = true;

    [Tooltip("Desired maximum world-space length per segment after smoothing.")]
    [Min(0.01f)]
    public float targetSegmentLength = 1.5f;

    [Tooltip("Max allowed visual deviation from the original segment before falling back to linear interpolation. 0 disables the guard.")]
    [Min(0f)]
    public float maxCurveDeviation = 2f;

    [Tooltip("Hard cap on total smoothed points (for safety).")]
    public int maxSmoothedPoints = 8000;

    [Tooltip("Preferred cap for display points after smoothing. Keeps very large trajectories from becoming huge meshes.")]
    [Min(256)]
    public int targetRenderedPointBudget = 4000;

    [Tooltip("Skip rebuilding when incoming points only move by this many world units.")]
    [SerializeField, Min(0f)] private float noOpPointDistance = 0.001f;

    [Tooltip("Max number of subdivisions per segment.")]
    [Range(1, 16)]
    public int maxSubdivisionsPerSegment = 8;

    [Tooltip("If input point count exceeds this, smoothing is skipped to keep it fast.")]
    public int smoothingInputSoftLimit = 5000;

    private Mesh lineMesh;
    private MeshFilter meshFilter;
    private MeshRenderer meshRenderer;

    // Original world-space centerline points from the sim
    private Vector3[] worldPoints;
    private int pointCount;
    private Material ownedMaterial;
    private Material gpuMaterial;
    private ComputeBuffer pointBuffer;
    private Bounds gpuBounds;
    // One immutable strip topology shared by all visible lines. Two vertices per
    // sample instead of six independent vertex invocations per segment.
    private static GraphicsBuffer stripIndices;
    private static int stripUsers;
    private int subdivisionLimit;
    private int currentSubdivisions;
    private float maxChordError;
    private const int BlockSize = 16;
    private Bounds[] blocks;
    [Min(0.05f)] public float curveTolerancePixels = 0.22f;
    [Tooltip("Camera used to estimate screen-space curvature. Defaults to the main camera.")]
    public Camera detailCamera;
    private bool gpuActive;
    private bool uploadPending;
    private bool shaderUnavailable;

    // Smoothed world-space points actually used to build the mesh
    private Vector3[] smoothedWorldPoints;

    // Cached mesh buffers (to avoid per-frame allocations)
    private Vector3[] vertices;
    private Vector3[] normals;
    private Vector2[] uvs;
    private Vector4[] tangents;
    private int[] indices;
    private float[] segmentLengths;
    private bool meshDirty;
    private bool smoothClosedLoop;
    private Vector3 lastCameraPosition;
    private Quaternion lastCameraRotation;
    private Vector3 lastTransformPosition;
    private Quaternion lastTransformRotation;
    private Vector3 lastTransformScale;
    private bool hasBuiltMesh;
    private string lastColorHex;

    // Reusable list for smoothing to avoid per-UpdateLine allocs
    private readonly List<Vector3> smoothingBuffer = new List<Vector3>(1024);

    public bool HasPoints => pointCount > 1;

    void Awake()
    {
        meshFilter = GetComponent<MeshFilter>();
        meshRenderer = GetComponent<MeshRenderer>();

        if (lineMesh == null)
        {
            lineMesh = new Mesh
            {
                name = "OrbitLineMesh",
                indexFormat = IndexFormat.UInt32
            };
            lineMesh.MarkDynamic();
        }

        meshFilter.sharedMesh = lineMesh;

        if (lineMaterial != null)
        {
            meshRenderer.sharedMaterial = lineMaterial;
        }
        else if (!meshRenderer.sharedMaterial)
        {
            Shader shader = Shader.Find("Custom/ProceduralScreenSpaceLine");
            if (shader == null)
            {
                shader = Shader.Find("Sprites/Default");
                if (facingMode == LineFacingMode.GpuBillboard)
                    facingMode = LineFacingMode.StaticTube;
            }

            var mat = ownedMaterial = new Material(shader);
            if (!mat.shader)
                Debug.LogWarning("[ProceduralLineRenderer] No compatible line shader found.");
            meshRenderer.sharedMaterial = mat;
        }

        ConfigureMaterial(meshRenderer.sharedMaterial);
        ApplyMaterialWidth();

        meshRenderer.shadowCastingMode = ShadowCastingMode.Off;
        meshRenderer.receiveShadows = false;
        meshRenderer.motionVectorGenerationMode = MotionVectorGenerationMode.ForceNoMotion;
    }

    private void ConfigureMaterial(Material mat)
    {
        if (!mat) return;

        mat.SetInt("_SrcBlend", (int)BlendMode.SrcAlpha);
        mat.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
        mat.SetInt("_ZWrite", 0);
        mat.SetInt("_Cull", (int)CullMode.Off);
        mat.renderQueue = (int)RenderQueue.Transparent;

        if (mat.HasProperty("_LinePixelWidth"))
            mat.SetFloat("_LinePixelWidth", Mathf.Max(0.1f, screenSpaceLineWidthPixels));
    }

    /// <summary>
    /// Set line color via hex string (#RRGGBB or #RRGGBBAA).
    /// </summary>
    public void SetLineColor(string hexColor)
    {
        if (!meshRenderer) return;

        if (lastColorHex == hexColor && meshRenderer.sharedMaterial != null)
            return;

        if (ColorUtility.TryParseHtmlString(hexColor, out var color))
        {
            color.a = defaultAlpha;
            meshRenderer.sharedMaterial.color = color;
            ApplyMaterialWidth();
            lastColorHex = hexColor;
        }
        else
        {
            Debug.LogWarning($"[ProceduralLineRenderer] Invalid hex color string: {hexColor}");
        }
    }

    public void SetLineWidth(float width)
    {
        float nextWidth = Mathf.Max(0.0001f, width);
        if (Mathf.Abs(lineWidth - nextWidth) <= 1e-6f)
            return;

        lineWidth = nextWidth;

        ApplyMaterialWidth();
        meshDirty = true;
    }

    public void SetScreenSpaceLineWidth(float widthPixels)
    {
        screenSpaceLineWidthPixels = Mathf.Max(0.1f, widthPixels);
        ApplyMaterialWidth();
    }

    private void ApplyMaterialWidth()
    {
        if (meshRenderer == null || meshRenderer.sharedMaterial == null)
            return;

        if (meshRenderer.sharedMaterial.HasProperty("_LinePixelWidth"))
            meshRenderer.sharedMaterial.SetFloat("_LinePixelWidth", Mathf.Max(0.1f, screenSpaceLineWidthPixels));
    }

    public void Clear()
    {
        ReleasePoints();
        pointCount = 0;
        if (lineMesh != null)
            lineMesh.Clear();

        smoothedWorldPoints = null;
        meshDirty = false;
        hasBuiltMesh = false;
    }

    public Vector3[] GetWorldPointsCopy()
    {
        if (!HasPoints)
            return Array.Empty<Vector3>();

        var copy = new Vector3[pointCount];
        Array.Copy(worldPoints, copy, pointCount);
        return copy;
    }

    /// <summary>
    /// Copy world-space samples. GPU uploads are deferred until the line is visible.
    /// </summary>
    public void UpdateLine(Vector3[] points)
    {
        UpdateLine(points, points != null ? points.Length : 0, smoothClosedLoop: false);
    }

    public void UpdateLine(Vector3[] points, bool smoothClosedLoop)
    {
        UpdateLine(points, points != null ? points.Length : 0, smoothClosedLoop);
    }

    /// <summary>
    /// Updates a line from the prefix of a reusable array. This avoids allocating a
    /// new array every time a growing trace is rendered.
    /// </summary>
    public void UpdateLine(Vector3[] points, int pointCount)
    {
        UpdateLine(points, pointCount, smoothClosedLoop: false);
    }

    private void UpdateLine(Vector3[] points, int pointCount, bool smoothClosedLoop)
    {
        if (points == null || pointCount < 2)
        {
            Clear();
            return;
        }

        int baseCount = Mathf.Min(Mathf.Min(pointCount, points.Length), maxPoints);
        if (baseCount < 2)
        {
            Clear();
            return;
        }

        bool nextClosedLoop = smoothClosedLoop && IsClosedLoop(points, baseCount);
        if (IsSameInputLine(points, baseCount, nextClosedLoop))
            return;

        this.smoothClosedLoop = nextClosedLoop;

        if (worldPoints == null || worldPoints.Length < baseCount)
            worldPoints = new Vector3[Mathf.NextPowerOfTwo(baseCount)];

        Array.Copy(points, worldPoints, baseCount);
        this.pointCount = baseCount;
        PrepareGeometry(CanDrawProcedurally());
    }

    private void PrepareGeometry(bool procedural)
    {
        if (procedural)
        {
            if (hasBuiltMesh) lineMesh.Clear();
            hasBuiltMesh = false;
            gpuActive = true;
            uploadPending = true;
            return;
        }

        ReleasePoints();
        int baseCount = pointCount;

        bool doSmoothing = enableSmoothing && baseCount <= smoothingInputSoftLimit;

        if (doSmoothing)
        {
            int smoothCount = BuildSmoothedPoints(worldPoints, baseCount, this.smoothClosedLoop);

            if (smoothedWorldPoints == null || smoothedWorldPoints.Length != smoothCount)
                smoothedWorldPoints = new Vector3[smoothCount];

            for (int i = 0; i < smoothCount; i++)
                smoothedWorldPoints[i] = smoothingBuffer[i];
        }
        else
        {
            if (smoothedWorldPoints == null || smoothedWorldPoints.Length != baseCount)
                smoothedWorldPoints = new Vector3[baseCount];

            Array.Copy(worldPoints, smoothedWorldPoints, baseCount);
        }

        meshDirty = true;
    }

    private bool IsSameInputLine(Vector3[] points, int count, bool nextClosedLoop)
    {
        if (pointCount != count || smoothClosedLoop != nextClosedLoop)
            return false;

        float thresholdSq = noOpPointDistance * noOpPointDistance;
        for (int i = 0; i < count; i++)
        {
            if ((worldPoints[i] - points[i]).sqrMagnitude > thresholdSq)
                return false;
        }

        return true;
    }

    /// <summary>
    /// Subdivides long segments into smaller ones (once per UpdateLine).
    /// Uses a reusable List to avoid GC.
    /// Returns the smoothed point count in the smoothingBuffer.
    /// </summary>
    private int BuildSmoothedPoints(Vector3[] src, int count, bool closedLoop)
    {
        smoothingBuffer.Clear();

        if (count < 2 || targetSegmentLength <= 0f)
        {
            for (int i = 0; i < count; i++)
                smoothingBuffer.Add(src[i]);
            return smoothingBuffer.Count;
        }

        smoothingBuffer.Add(src[0]);
        int totalCount = 1;
        int pointBudget = Mathf.Max(count, Mathf.Min(maxSmoothedPoints, targetRenderedPointBudget));
        float segmentBudgetScale = Mathf.Clamp01((pointBudget - count) / Mathf.Max(1f, count * (maxSubdivisionsPerSegment - 1f)));

        bool useCurveInterpolation = enableCurveInterpolation && count >= 4;

        for (int i = 1; i < count; i++)
        {
            Vector3 p1 = src[i - 1];
            Vector3 p2 = src[i];
            float segLen = Vector3.Distance(p1, p2);

            int segmentMaxSubdivisions = Mathf.Max(1, Mathf.RoundToInt(Mathf.Lerp(1f, maxSubdivisionsPerSegment, segmentBudgetScale)));
            int steps = Mathf.Max(1, Mathf.FloorToInt(segLen / targetSegmentLength));
            steps = Mathf.Clamp(steps, 1, segmentMaxSubdivisions);

            // Reserve one output point for every remaining source segment.
            // The point budget may reduce visual subdivisions, but it must
            // never truncate the input path itself (especially a closed orbit
            // whose final point closes the loop back to its start).
            int remainingSegments = count - i;
            int remainingSubdivisionSlots = Mathf.Max(0, pointBudget - totalCount - remainingSegments);
            steps = Mathf.Min(steps, 1 + remainingSubdivisionSlots);

            for (int s = 1; s <= steps; s++)
            {
                float t = s / (float)steps;
                Vector3 p = Vector3.Lerp(p1, p2, t);

                if (useCurveInterpolation && s < steps)
                {
                    Vector3 p0 = GetCurvePoint(src, count, i - 2, closedLoop);
                    Vector3 p3 = GetCurvePoint(src, count, i + 1, closedLoop);
                    Vector3 curved = CatmullRom(p0, p1, p2, p3, t);

                    if (maxCurveDeviation <= 0f ||
                        DistanceFromSegment(curved, p1, p2) <= maxCurveDeviation)
                    {
                        p = curved;
                    }
                }

                smoothingBuffer.Add(p);
                totalCount++;
            }
        }

        return smoothingBuffer.Count;
    }

    private static bool IsClosedLoop(Vector3[] points, int count)
    {
        return count >= 4 && (points[count - 1] - points[0]).sqrMagnitude <= 1e-6f;
    }

    private static Vector3 GetCurvePoint(Vector3[] src, int count, int index, bool closedLoop)
    {
        if (!closedLoop)
            return src[Mathf.Clamp(index, 0, count - 1)];

        int uniqueCount = count - 1;
        int wrapped = ((index % uniqueCount) + uniqueCount) % uniqueCount;
        return src[wrapped];
    }

    private static Vector3 CatmullRom(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, float t)
    {
        float t2 = t * t;
        float t3 = t2 * t;

        return 0.5f * (
            (2f * p1) +
            (-p0 + p2) * t +
            (2f * p0 - 5f * p1 + 4f * p2 - p3) * t2 +
            (-p0 + 3f * p1 - 3f * p2 + p3) * t3
        );
    }

    private static float DistanceFromSegment(Vector3 point, Vector3 a, Vector3 b)
    {
        Vector3 ab = b - a;
        float denom = Vector3.Dot(ab, ab);
        if (denom < 1e-8f)
            return Vector3.Distance(point, a);

        float t = Mathf.Clamp01(Vector3.Dot(point - a, ab) / denom);
        return Vector3.Distance(point, a + ab * t);
    }

    public void SetVisibility(bool isVisible)
    {
        if (meshRenderer != null)
            meshRenderer.enabled = isVisible;
    }

    private bool CanDrawProcedurally()
    {
        if (!useGpuBufferRendering || facingMode != LineFacingMode.GpuBillboard ||
            !ownedMaterial || meshRenderer.sharedMaterial != ownedMaterial || shaderUnavailable)
            return false;
        if (gpuMaterial) return true;
        Shader shader = Resources.Load<Shader>("GpuTrajectoryLine");
        if (!SystemInfo.supportsComputeShaders || !shader || !shader.isSupported)
        {
            shaderUnavailable = true;
            return false;
        }
        gpuMaterial = new Material(shader);
        return true;
    }

    private void UploadCenterline()
    {
        using var profile = UploadMarker.Auto();
        if (pointBuffer == null || pointBuffer.count < pointCount)
        {
            if (pointBuffer == null) stripUsers++;
            else pointBuffer.Release();
            pointBuffer = new ComputeBuffer(worldPoints.Length, sizeof(float) * 3);
            gpuMaterial.SetBuffer("_LinePoints", pointBuffer);
        }
        pointBuffer.SetData(worldPoints, 0, 0, pointCount);
        int segments = pointCount - 1;
        int budget = Mathf.Min(maxSmoothedPoints, targetRenderedPointBudget);
        subdivisionLimit = enableSmoothing && enableCurveInterpolation && pointCount >= 4 &&
            pointCount <= smoothingInputSoftLimit && targetSegmentLength > 0
            ? Mathf.Clamp((budget - 1) / segments, 1, Mathf.Max(1, maxSubdivisionsPerSegment))
            : 1;
        EnsureStripIndices(segments * subdivisionLimit);
        gpuMaterial.SetInt("_PointCount", pointCount);
        gpuMaterial.SetInt("_ClosedLoop", smoothClosedLoop ? 1 : 0);
        // Closed orbital curves scale with the orbit. A fixed world-space
        // deviation guard flattens them at precisely the largest radii.
        gpuMaterial.SetFloat("_MaxCurveDeviation", smoothClosedLoop ? 0 : maxCurveDeviation);

        gpuBounds = new Bounds(worldPoints[0], Vector3.zero);
        int blockCount = (segments + BlockSize - 1) / BlockSize;
        if (blocks == null || blocks.Length < blockCount) blocks = new Bounds[Mathf.NextPowerOfTwo(blockCount)];
        float maxSecondDifferenceSq = 0;
        for (int i = 0; i < segments; i++)
        {
            int block = i / BlockSize;
            if (i % BlockSize == 0) blocks[block] = new Bounds(worldPoints[i], Vector3.zero);
            blocks[block].Encapsulate(worldPoints[i + 1]);
            gpuBounds.Encapsulate(worldPoints[i + 1]);
            if (i == 0 && !smoothClosedLoop) continue;
            Vector3 previous = worldPoints[i == 0 ? segments - 1 : i - 1];
            Vector3 difference = (worldPoints[i + 1] - worldPoints[i]) - (worldPoints[i] - previous);
            maxSecondDifferenceSq = Mathf.Max(maxSecondDifferenceSq, difference.sqrMagnitude);
        }
        // For a circular arc, midpoint sagitta is approximately |second difference|/8.
        maxChordError = Mathf.Sqrt(maxSecondDifferenceSq) * 0.125f;
        float span = gpuBounds.size.magnitude;
        float overshoot = subdivisionLimit > 1 ? span * 0.125f : 0f;
        if (!smoothClosedLoop && maxCurveDeviation > 0) overshoot = Mathf.Min(overshoot, maxCurveDeviation);
        gpuBounds.Expand(2f * (overshoot + Mathf.Max(1f, span * 0.02f)));
        uploadPending = false;
    }

    private static void EnsureStripIndices(int segments)
    {
        if (stripIndices != null && stripIndices.count >= 6 * segments) return;
        var data = new int[6 * Mathf.NextPowerOfTwo(Mathf.Max(4096, segments))];
        for (int i = 0, v = 0; i < data.Length; i += 6, v += 2)
        {
            data[i] = v;
            data[i + 1] = v + 1;
            data[i + 2] = data[i + 3] = v + 2;
            data[i + 4] = v + 3;
            data[i + 5] = v + 1;
        }
        stripIndices?.Release();
        stripIndices = new GraphicsBuffer(GraphicsBuffer.Target.Index, data.Length, sizeof(int));
        stripIndices.SetData(data);
    }

    private int ResolveSubdivisions(Camera camera)
    {
        if (subdivisionLimit <= 1 || !camera || camera.pixelHeight <= 0) return subdivisionLimit;
        float pixels = 0.5f * camera.pixelHeight * Mathf.Abs(camera.projectionMatrix.m11) * maxChordError;
        if (!camera.orthographic)
        {
            // Small local bounds keep the empty interior of a ring from forcing
            // maximum detail. Only the draw count changes when zooming.
            Vector3 eye = camera.transform.position;
            float distanceSq = float.PositiveInfinity;
            for (int i = 0; i * BlockSize < pointCount - 1; i++)
                distanceSq = Mathf.Min(distanceSq, blocks[i].SqrDistance(eye));
            pixels /= Mathf.Max(camera.nearClipPlane, Mathf.Sqrt(distanceSq));
        }
        return Mathf.Clamp(Mathf.CeilToInt(Mathf.Sqrt(pixels / Mathf.Max(0.05f, curveTolerancePixels))),
            1, subdivisionLimit);
    }

    private void DrawCenterline()
    {
        using var profile = DrawMarker.Auto();
        if (uploadPending) UploadCenterline();
        int subdivisions = subdivisionLimit > 1 ? ResolveSubdivisions(detailCamera ? detailCamera : Camera.main) : 1;
        if (currentSubdivisions != subdivisions)
        {
            gpuMaterial.SetInt("_Subdivisions", subdivisions);
            currentSubdivisions = subdivisions;
        }
        int queue = (int)RenderQueue.Transparent + Mathf.Clamp(meshRenderer.sortingOrder, -499, 1000);
        if (gpuMaterial.renderQueue != queue) gpuMaterial.renderQueue = queue;
        gpuMaterial.color = ownedMaterial.color;
        gpuMaterial.SetFloat("_LinePixelWidth", Mathf.Max(0.1f, screenSpaceLineWidthPixels));
        var parameters = new RenderParams(gpuMaterial)
        {
            worldBounds = gpuBounds,
            layer = gameObject.layer,
            shadowCastingMode = ShadowCastingMode.Off,
            receiveShadows = false
        };
        Graphics.RenderPrimitivesIndexed(parameters, MeshTopology.Triangles, stripIndices,
            6 * (pointCount - 1) * subdivisions);
    }

    private void ReleasePoints()
    {
        if (pointBuffer != null && --stripUsers == 0)
        {
            stripIndices?.Release();
            stripIndices = null;
        }
        pointBuffer?.Release();
        pointBuffer = null;
        gpuActive = false;
    }

    private void OnDisable() => ReleasePoints();

    private void OnDestroy()
    {
        ReleasePoints();
        DestroyOwned(lineMesh);
        DestroyOwned(ownedMaterial);
        DestroyOwned(gpuMaterial);
    }

    private static void DestroyOwned(UnityEngine.Object resource)
    {
        if (!resource) return;
        if (Application.isPlaying) Destroy(resource);
        else DestroyImmediate(resource);
    }

    void LateUpdate()
    {
        if (!HasPoints)
            return;

        if (!meshRenderer || !meshRenderer.enabled || meshRenderer.forceRenderingOff)
            return;

        bool procedural = CanDrawProcedurally();
        if (procedural != gpuActive) PrepareGeometry(procedural);
        if (gpuActive)
        {
            DrawCenterline();
            return;
        }

        Camera cam = null;
        if (facingMode == LineFacingMode.CameraBillboard)
        {
            cam = Camera.main;
            if (!cam) return;

            if (!meshDirty && hasBuiltMesh && !HasCameraOrTransformChanged(cam))
                return;
        }
        else if (!meshDirty && hasBuiltMesh && !HasTransformChanged())
        {
            return;
        }

        RebuildMesh(cam);
    }

    private void RebuildMesh(Camera cam)
    {
        using var profile = MeshMarker.Auto();
        int count = smoothedWorldPoints.Length;
        if (count < 2)
        {
            Clear();
            return;
        }

        int sides = facingMode == LineFacingMode.StaticTube ? Mathf.Clamp(tubeSides, 3, 12) : 2;
        int vertCount = count * sides;
        int indexCount = facingMode == LineFacingMode.StaticTube
            ? (count - 1) * sides * 6
            : (count - 1) * 6;

        if (vertices == null || vertices.Length != vertCount)
            vertices = new Vector3[vertCount];

        if (facingMode == LineFacingMode.GpuBillboard && (normals == null || normals.Length != vertCount))
            normals = new Vector3[vertCount];

        if (uvs == null || uvs.Length != vertCount)
            uvs = new Vector2[vertCount];

        if (facingMode == LineFacingMode.GpuBillboard && (tangents == null || tangents.Length != vertCount))
            tangents = new Vector4[vertCount];

        if (indices == null || indices.Length != indexCount)
            indices = new int[indexCount];

        if (segmentLengths == null || segmentLengths.Length != count)
            segmentLengths = new float[count];

        Vector3 camPos = cam != null ? cam.transform.position : Vector3.zero;
        Vector3 stableNormal = facingMode != LineFacingMode.CameraBillboard
            ? ComputeStableNormal(smoothedWorldPoints)
            : Vector3.up;

        float totalLength = 0f;
        segmentLengths[0] = 0f;
        for (int i = 1; i < count; i++)
        {
            float segLen = Vector3.Distance(smoothedWorldPoints[i - 1], smoothedWorldPoints[i]);
            totalLength += segLen;
            segmentLengths[i] = totalLength;
        }

        float invTotalLength = totalLength > 1e-5f ? 1f / totalLength : 0f;

        Bounds localMeshBounds = new Bounds();
        bool hasLocalMeshBounds = false;

        bool closedLoop = smoothClosedLoop && IsClosedLoop(smoothedWorldPoints, count);

        if (facingMode == LineFacingMode.GpuBillboard)
            BuildGpuBillboardVertices(count, invTotalLength, closedLoop, ref localMeshBounds, ref hasLocalMeshBounds);
        else if (facingMode == LineFacingMode.StaticTube)
            BuildTubeVertices(count, sides, stableNormal, ResolveStaticTubeWidth(), invTotalLength, ref localMeshBounds, ref hasLocalMeshBounds);
        else
            BuildRibbonVertices(count, cam, camPos, stableNormal, totalLength, invTotalLength, ref localMeshBounds, ref hasLocalMeshBounds);

        int idx = 0;
        if (facingMode == LineFacingMode.StaticTube)
        {
            for (int i = 0; i < count - 1; i++)
            {
                int ring0 = i * sides;
                int ring1 = (i + 1) * sides;

                for (int s = 0; s < sides; s++)
                {
                    int next = (s + 1) % sides;

                    indices[idx++] = ring0 + s;
                    indices[idx++] = ring1 + s;
                    indices[idx++] = ring0 + next;

                    indices[idx++] = ring0 + next;
                    indices[idx++] = ring1 + s;
                    indices[idx++] = ring1 + next;
                }
            }
        }
        else
        {
            for (int i = 0; i < count - 1; i++)
            {
                int v0 = i * 2;
                int v1 = v0 + 1;
                int v2 = (i + 1) * 2;
                int v3 = v2 + 1;

                indices[idx++] = v0;
                indices[idx++] = v2;
                indices[idx++] = v1;

                indices[idx++] = v2;
                indices[idx++] = v3;
                indices[idx++] = v1;
            }
        }

        lineMesh.Clear();
        lineMesh.vertices = vertices;
        if (facingMode == LineFacingMode.GpuBillboard)
        {
            lineMesh.normals = normals;
            lineMesh.tangents = tangents;
        }
        lineMesh.uv = uvs;
        lineMesh.triangles = indices;
        lineMesh.bounds = localMeshBounds;

        if (cam != null)
        {
            lastCameraPosition = cam.transform.position;
            lastCameraRotation = cam.transform.rotation;
        }

        lastTransformPosition = transform.position;
        lastTransformRotation = transform.rotation;
        lastTransformScale = transform.lossyScale;
        meshDirty = false;
        hasBuiltMesh = true;
    }

    private void BuildGpuBillboardVertices(
        int count,
        float invTotalLength,
        bool closedLoop,
        ref Bounds localMeshBounds,
        ref bool hasLocalMeshBounds)
    {
        for (int i = 0; i < count; i++)
        {
            Vector3 pWorld = smoothedWorldPoints[i];
            Vector3 previousWorld = GetLineNeighbor(smoothedWorldPoints, count, i - 1, closedLoop, pWorld);
            Vector3 nextWorld = GetLineNeighbor(smoothedWorldPoints, count, i + 1, closedLoop, pWorld);

            Vector3 pLocal = transform.InverseTransformPoint(pWorld);
            Vector3 previousLocal = transform.InverseTransformPoint(previousWorld);
            Vector3 nextLocal = transform.InverseTransformPoint(nextWorld);

            int v0 = i * 2;
            int v1 = v0 + 1;
            float t = segmentLengths[i] * invTotalLength;

            vertices[v0] = pLocal;
            vertices[v1] = pLocal;
            normals[v0] = previousLocal;
            normals[v1] = previousLocal;
            tangents[v0] = new Vector4(nextLocal.x, nextLocal.y, nextLocal.z, -1f);
            tangents[v1] = new Vector4(nextLocal.x, nextLocal.y, nextLocal.z, 1f);
            uvs[v0] = new Vector2(0f, t);
            uvs[v1] = new Vector2(1f, t);

            if (!hasLocalMeshBounds)
            {
                localMeshBounds = new Bounds(pLocal, Vector3.zero);
                hasLocalMeshBounds = true;
            }

            localMeshBounds.Encapsulate(pLocal);
        }

        float localPadding = Mathf.Max(lineWidth, staticTubeMaxWidth);
        localMeshBounds.Expand(localPadding);
    }

    private static Vector3 GetLineNeighbor(Vector3[] points, int count, int index, bool closedLoop, Vector3 fallback)
    {
        if (!closedLoop)
            return index >= 0 && index < count ? points[index] : fallback;

        int uniqueCount = count - 1;
        int wrapped = ((index % uniqueCount) + uniqueCount) % uniqueCount;
        return points[wrapped];
    }

    private void BuildRibbonVertices(
        int count,
        Camera cam,
        Vector3 camPos,
        Vector3 stableNormal,
        float totalLength,
        float invTotalLength,
        ref Bounds localMeshBounds,
        ref bool hasLocalMeshBounds)
    {
        for (int i = 0; i < count; i++)
        {
            Vector3 pWorld = smoothedWorldPoints[i];

            Vector3 dir;
            if (i == 0)
                dir = smoothedWorldPoints[1] - pWorld;
            else if (i == count - 1)
                dir = pWorld - smoothedWorldPoints[i - 1];
            else
                dir = (smoothedWorldPoints[i + 1] - smoothedWorldPoints[i - 1]) * 0.5f;

            if (dir.sqrMagnitude < 1e-8f)
                dir = Vector3.forward;
            dir.Normalize();

            Vector3 side;
            if (facingMode == LineFacingMode.CameraBillboard)
            {
                Vector3 viewDir = camPos - pWorld;
                if (viewDir.sqrMagnitude < 1e-8f)
                    viewDir = -cam.transform.forward;
                viewDir.Normalize();

                side = Vector3.Cross(dir, viewDir);
            }

            else
            {
                side = Vector3.Cross(stableNormal, dir);
            }

            if (side.sqrMagnitude < 1e-6f)
                side = ComputeFallbackSide(dir);

            side.Normalize();

            float width = lineWidth;
            if (approximateScreenSpaceWidth && facingMode == LineFacingMode.CameraBillboard)
            {
                float dist = Vector3.Distance(camPos, pWorld);
                width = Mathf.Max(0.0001f, lineWidth * dist * 0.04f);
            }

            Vector3 offsetWorld = side * (width * 0.5f);

            int v0 = i * 2;
            int v1 = v0 + 1;

            vertices[v0] = transform.InverseTransformPoint(pWorld - offsetWorld);
            vertices[v1] = transform.InverseTransformPoint(pWorld + offsetWorld);

            if (!hasLocalMeshBounds)
            {
                localMeshBounds = new Bounds(vertices[v0], Vector3.zero);
                hasLocalMeshBounds = true;
            }

            localMeshBounds.Encapsulate(vertices[v0]);
            localMeshBounds.Encapsulate(vertices[v1]);

            float t = segmentLengths[i] * invTotalLength;
            uvs[v0] = new Vector2(0f, t);
            uvs[v1] = new Vector2(1f, t);
        }
    }

    private void BuildTubeVertices(
        int count,
        int sides,
        Vector3 stableNormal,
        float tubeWidth,
        float invTotalLength,
        ref Bounds localMeshBounds,
        ref bool hasLocalMeshBounds)
    {
        Vector3 previousSide = Vector3.zero;
        float radius = tubeWidth * 0.5f;

        for (int i = 0; i < count; i++)
        {
            Vector3 pWorld = smoothedWorldPoints[i];

            Vector3 dir;
            if (i == 0)
                dir = smoothedWorldPoints[1] - pWorld;
            else if (i == count - 1)
                dir = pWorld - smoothedWorldPoints[i - 1];
            else
                dir = (smoothedWorldPoints[i + 1] - smoothedWorldPoints[i - 1]) * 0.5f;

            if (dir.sqrMagnitude < 1e-8f)
                dir = Vector3.forward;
            dir.Normalize();

            Vector3 side = i == 0
                ? Vector3.Cross(stableNormal, dir)
                : previousSide - Vector3.Dot(previousSide, dir) * dir;

            if (side.sqrMagnitude < 1e-6f)
                side = ComputeFallbackSide(dir);

            side.Normalize();
            previousSide = side;

            Vector3 up = Vector3.Cross(dir, side);
            if (up.sqrMagnitude < 1e-6f)
                up = stableNormal;
            up.Normalize();

            float v = segmentLengths[i] * invTotalLength;
            int ringStart = i * sides;

            for (int s = 0; s < sides; s++)
            {
                float angle = (Mathf.PI * 2f * s) / sides;
                Vector3 radial = (Mathf.Cos(angle) * side + Mathf.Sin(angle) * up) * radius;
                Vector3 localVertex = transform.InverseTransformPoint(pWorld + radial);
                int vertexIndex = ringStart + s;

                vertices[vertexIndex] = localVertex;
                uvs[vertexIndex] = new Vector2(s / (float)sides, v);

                if (!hasLocalMeshBounds)
                {
                    localMeshBounds = new Bounds(localVertex, Vector3.zero);
                    hasLocalMeshBounds = true;
                }

                localMeshBounds.Encapsulate(localVertex);
            }
        }
    }

    private float ResolveStaticTubeWidth()
    {
        float width = lineWidth;

        if (staticTubeRelativeWidth > 0f && smoothedWorldPoints != null && smoothedWorldPoints.Length > 1)
        {
            Bounds bounds = new Bounds(smoothedWorldPoints[0], Vector3.zero);
            for (int i = 1; i < smoothedWorldPoints.Length; i++)
                bounds.Encapsulate(smoothedWorldPoints[i]);

            width = Mathf.Max(width, bounds.extents.magnitude * staticTubeRelativeWidth);
        }

        float minWidth = Mathf.Max(0.0001f, staticTubeMinWidth);
        float maxWidth = Mathf.Max(minWidth, staticTubeMaxWidth);
        return Mathf.Clamp(width, minWidth, maxWidth);
    }

    private static Vector3 ComputeStableNormal(Vector3[] points)
    {
        if (points == null || points.Length < 3)
            return Vector3.up;

        Vector3 origin = points[0];
        Vector3 normal = Vector3.zero;

        for (int i = 1; i < points.Length - 1; i++)
        {
            Vector3 a = points[i] - origin;
            Vector3 b = points[i + 1] - origin;
            Vector3 cross = Vector3.Cross(a, b);

            if (cross.sqrMagnitude > 1e-10f)
                normal += cross.normalized;
        }

        if (normal.sqrMagnitude < 1e-8f)
        {
            Vector3 dir = points[points.Length - 1] - points[0];
            return ComputeFallbackSide(dir);
        }

        return normal.normalized;
    }

    private static Vector3 ComputeFallbackSide(Vector3 dir)
    {
        Vector3 alt = Mathf.Abs(dir.y) < 0.99f ? Vector3.up : Vector3.right;
        Vector3 side = Vector3.Cross(dir, alt);

        if (side.sqrMagnitude < 1e-8f)
            side = Vector3.right;

        return side.normalized;
    }

    private bool HasCameraOrTransformChanged(Camera cam)
    {
        Transform camTransform = cam.transform;
        if ((camTransform.position - lastCameraPosition).sqrMagnitude > 1e-6f)
            return true;

        if (Quaternion.Angle(camTransform.rotation, lastCameraRotation) > 0.01f)
            return true;

        if ((transform.position - lastTransformPosition).sqrMagnitude > 1e-8f)
            return true;

        if (Quaternion.Angle(transform.rotation, lastTransformRotation) > 0.01f)
            return true;

        if ((transform.lossyScale - lastTransformScale).sqrMagnitude > 1e-8f)
            return true;

        return false;
    }

    private bool HasTransformChanged()
    {
        if ((transform.position - lastTransformPosition).sqrMagnitude > 1e-8f)
            return true;

        if (Quaternion.Angle(transform.rotation, lastTransformRotation) > 0.01f)
            return true;

        if ((transform.lossyScale - lastTransformScale).sqrMagnitude > 1e-8f)
            return true;

        return false;
    }

}
