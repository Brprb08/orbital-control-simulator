using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

public class TrajectoryGpuTests
{
    private static void Invoke(MonoBehaviour component, string method)
    {
        component.GetType().GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)
            .Invoke(component, null);
    }

    [TestCase(2500, 1)]
    [TestCase(2501, 2)]
    [TestCase(4999, 2)]
    [TestCase(7501, 4)]
    [TestCase(100000, 40)]
    public void GpuStrideCapsOutput(int steps, int expected)
    {
        int stride = TrajectoryPredictionPlanner.GpuSampleStride(steps);
        Assert.AreEqual(expected, stride);
        Assert.LessOrEqual(1 + (steps - 1) / stride, 2500);
    }

    [Test]
    public void MatchedSamplesCoverNonDivisibleHorizon()
    {
        var work = new TrajectoryInitialState(
            new Unity.Mathematics.double3(700, 0, 0), new Unity.Mathematics.double3(0, 0.75, 0),
            100, 0, 0, 398.6004418);
        var result = TrajectoryMatchedPredictor.Predict(work, 11, 0.02f, 4);
        Assert.AreEqual(4, result.Points.Length);
        Assert.AreEqual(0.22f, result.SampleDeltaTime * result.Points.Length, 1e-6f);
        Assert.AreEqual(0.165f, result.Points[3].y, 1e-5f);
    }

    [Test]
    public void ClippingCopiesOnlyWhenItCutsThePath()
    {
        var go = new GameObject();
        try
        {
            go.AddComponent<SphereCollider>().radius = 1;
            var cache = new TrajectoryCentralBodyCache(go.AddComponent<NBody>());
            var path = new[] { Vector3.right * 2, Vector3.right * 2, Vector3.up * 2 };
            Assert.AreSame(path, cache.ClipTrajectorySphere(path));
            Assert.AreSame(path, cache.ClipToSingleOrbit(path, 0.001f));
            path[2] = Vector3.zero;
            var clipped = cache.ClipTrajectorySphere(path);
            Assert.AreEqual(Vector3.right, clipped[2]);
            Assert.AreEqual(Vector3.zero, path[2]);
        }
        finally { Object.DestroyImmediate(go); }
    }

    [Test]
    public void ReadbackUsesActiveRangeAndStepZero()
    {
        if (!SystemInfo.supportsComputeShaders || !SystemInfo.supportsAsyncGPUReadback)
            Assert.Ignore("Requires compute and async readback.");
        var go = new GameObject();
        var controller = go.AddComponent<TrajectoryComputeController>();
        try
        {
            controller.trajectoryComputeShader = AssetDatabase.LoadAssetAtPath<ComputeShader>(
                "Assets/Scripts/Rendering/Trajectories/TrajectoryRenderShaderCompute.compute");
            Assert.IsNotNull(controller.trajectoryComputeShader, "Trajectory compute shader not found.");
            foreach (int count in new[] { 4999, 11 })
            {
                Vector3[] result = null;
                bool done = false;
                controller.CalculateTrajectoryGPU_Async(Vector3.up, Vector3.right, 100,
                    new Vector3[0], new float[0], 1f, count, points => { result = points; done = true; });

                // Edit Mode can idle between frames. Synchronize only in this data-contract test.
                AsyncGPUReadback.WaitAllRequests();
                Assert.IsTrue(done, $"Readback callback did not run for {count} steps.");
                Assert.IsNotNull(result, $"GPU returned no trajectory for {count} steps.");
                Assert.AreEqual(count == 4999 ? 2500 : 11, result.Length);
                Assert.AreEqual(Vector3.up, result[0]);
                Assert.AreEqual(new Vector3(count - 1, 1, 0), result[result.Length - 1]);
            }
        }
        finally
        {
            // EditMode objects may never receive the runtime destruction message.
            Invoke(controller, "OnDestroy");
            Object.DestroyImmediate(go);
        }
    }

    [Test]
    public void BillboardCanSwitchToMeshAndShrinkWithoutStaleSamples()
    {
        if (!SystemInfo.supportsComputeShaders) Assert.Ignore("Requires GPU rendering.");
        var go = new GameObject();
        try
        {
            var line = go.AddComponent<ProceduralLineRenderer>();
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var type = typeof(ProceduralLineRenderer);
            var tick = type.GetMethod("LateUpdate", flags);
            var buffer = type.GetField("pointBuffer", flags);
            if (!go.GetComponent<MeshFilter>().sharedMesh) type.GetMethod("Awake", flags).Invoke(line, null);
            var points = new[] { Vector3.zero, Vector3.right, Vector3.up, Vector3.zero };
            line.UpdateLine(points, true);
            tick.Invoke(line, null);
            var first = buffer.GetValue(line);
            Assert.IsNotNull(first);
            line.UpdateLine(points, 2);
            tick.Invoke(line, null);
            Assert.AreSame(first, buffer.GetValue(line));
            CollectionAssert.AreEqual(new[] { Vector3.zero, Vector3.right }, line.GetWorldPointsCopy());
            line.useGpuBufferRendering = false;
            tick.Invoke(line, null);
            Assert.IsNull(buffer.GetValue(line));
            Assert.Greater(go.GetComponent<MeshFilter>().sharedMesh.vertexCount, 0);
            line.useGpuBufferRendering = true;
            tick.Invoke(line, null);
            Assert.AreEqual(0, go.GetComponent<MeshFilter>().sharedMesh.vertexCount);
            line.Clear();
            Assert.IsNull(buffer.GetValue(line));
            Assert.IsFalse(line.HasPoints);
        }
        finally
        {
            Invoke(go.GetComponent<ProceduralLineRenderer>(), "OnDestroy");
            Object.DestroyImmediate(go);
        }
    }
    [Test]
    public void BillboardProducesVisiblePixels()
    {
        if (!SystemInfo.supportsComputeShaders) Assert.Ignore("Requires GPU rendering.");
        var go = new GameObject();
        var cameraObject = new GameObject();
        var rt = RenderTexture.GetTemporary(128, 128, 24);
        var old = RenderTexture.active;
        var tex = new Texture2D(128, 128);
        try
        {
            var cam = cameraObject.AddComponent<Camera>();
            cam.orthographic = true;
            cam.orthographicSize = 2;
            cam.transform.position = Vector3.back * 5;
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = Color.black;
            cam.targetTexture = rt;
            var line = go.AddComponent<ProceduralLineRenderer>();
            if (!go.GetComponent<MeshFilter>().sharedMesh) Invoke(go.GetComponent<ProceduralLineRenderer>(), "Awake");
            line.SetLineColor("#FF0000");
            line.UpdateLine(new[] {Vector3.left, Vector3.right});
            Invoke(go.GetComponent<ProceduralLineRenderer>(), "LateUpdate");
            cam.Render();
            RenderTexture.active = rt;
            tex.ReadPixels(new Rect(0,0,128,128),0,0);
            Assert.Greater(tex.GetPixel(64,64).r, 0.4f);
            Assert.Less(tex.GetPixel(64,80).r, 0.1f);
        }
        finally
        {
            RenderTexture.active = old;
            Object.DestroyImmediate(cameraObject);
            Invoke(go.GetComponent<ProceduralLineRenderer>(), "OnDestroy");
            Object.DestroyImmediate(go);
            Object.DestroyImmediate(tex);
            RenderTexture.ReleaseTemporary(rt);
        }
    }
    [TestCase(0.0)]
    [TestCase(0.000001)]
    [TestCase(0.98)]
    [TestCase(0.9999)]
    public void DisplayEllipsePreservesPeriapsisAndApoapsis(double eccentricity)
    {
        const double mass = 5.972e24, rp = 900;
        double mu = PhysicsConstants.GDouble * mass;
        double speed = System.Math.Sqrt(mu * (1 + eccentricity) / rp);
        var position = new Unity.Mathematics.double3(rp, 0, 0);
        var velocity = new Unity.Mathematics.double3(0, 0, speed);
        Assert.IsTrue(TrajectoryConicSampler.TrySampleBoundOrbit(position, velocity,
            Unity.Mathematics.double3.zero, mass, 512, out var points, 800));
        Assert.AreEqual(points[0], points[512]);
        double apoapsis = rp * (1 + eccentricity) / (1 - eccentricity);
        Assert.AreEqual(-apoapsis, points[256].x, apoapsis * 2e-7);
        foreach (Vector3 point in points)
        {
            double radius = System.Math.Sqrt((double)point.x * point.x + (double)point.z * point.z);
            Assert.AreEqual(rp * (1 + eccentricity), radius + eccentricity * point.x,
                0.0003, "Sample off the two-body conic");
        }
    }

    [Test]
    public void KeplerDisplayLeavesStateUntouchedAndRejectsDragThrustAndMoon()
    {
        using var rig = SimTestBootstrap.CreateBasic(1);
        rig.Earth.trueMass = 5.972e24;
        var body = rig.Satellites[0];
        var renderer = rig.Root.AddComponent<TrajectoryRenderer>();
        renderer.bodyService = rig.BodyService;
        renderer.trackedBody = body;
        body.dragCoefficient = 2.2f;
        var request = new TrajectoryPredictionRequest(5000, 7, 100, 0, false,
            TrajectoryPredictionBackend.GpuGravity, 2500);
        bool TryDisplay() => (bool)typeof(TrajectoryRenderer).GetMethod("TryDisplayKeplerOrbit",
            BindingFlags.Instance | BindingFlags.NonPublic).Invoke(renderer, new object[] { body, request });
        void SetRadius(double r)
        {
            body.state.position = new Unity.Mathematics.double3(r, 0, 0);
            body.state.velocity = new Unity.Mathematics.double3(0, 0,
                System.Math.Sqrt(PhysicsConstants.GDouble * rig.Earth.TotalMassKilograms / r));
        }
        SetRadius(680);
        Assert.IsFalse(TryDisplay());
        SetRadius(50000);
        var before = body.state;
        Assert.IsTrue(TryDisplay());
        Assert.AreEqual(before, body.state);
        Assert.AreEqual(0, renderer.latestPredictionDeltaTime);
        Assert.AreEqual(0, renderer.predictionSteps);
        body.isThrusting = true;
        Assert.IsFalse(TryDisplay());
        body.isThrusting = false;
        var satellite = new GameObject("Moon") { tag = "Satellite" };
        satellite.transform.SetParent(rig.Root.transform);
        var namedMoon = satellite.AddComponent<NBody>();
        rig.BodyService.Register(namedMoon);
        Assert.IsTrue(TryDisplay());
        CollectionAssert.AreEqual(new[] { rig.Earth }, rig.BodyService.PredictionSources);

        var moon = new GameObject("Moon") { tag = "Planet" };
        moon.transform.SetParent(rig.Root.transform);
        var lunarBody = moon.AddComponent<NBody>();
        rig.BodyService.Register(lunarBody);
        Assert.IsFalse(TryDisplay());
        CollectionAssert.AreEqual(new[] { rig.Earth, lunarBody }, rig.BodyService.PredictionSources);
        rig.BodyService.Deregister(lunarBody);
        CollectionAssert.AreEqual(new[] { rig.Earth }, rig.BodyService.PredictionSources);
        Assert.IsTrue(TryDisplay());
    }

    [Test]
    public void LargeOrbitTracksTheArcBetweenSamples()
    {
        if (!SystemInfo.supportsComputeShaders) Assert.Ignore("Requires GPU rendering.");
        const int width = 1024, height = 256, count = 192;
        const float radius = 100000, halfHeight = 600;
        var go = new GameObject();
        var cameraObject = new GameObject();
        var rt = RenderTexture.GetTemporary(width, height, 24);
        var old = RenderTexture.active;
        var tex = new Texture2D(width, height);
        try
        {
            var cam = cameraObject.AddComponent<Camera>();
            cam.orthographic = true;
            cam.orthographicSize = halfHeight;
            cam.transform.position = new Vector3(0, radius, -10);
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = Color.black;
            cam.targetTexture = rt;
            var line = go.AddComponent<ProceduralLineRenderer>();
            if (!go.GetComponent<MeshFilter>().sharedMesh) Invoke(line, "Awake");
            var points = new Vector3[count + 1];
            for (int i = 0; i < count; i++)
            {
                double angle = 2 * System.Math.PI * i / count;
                points[i] = new Vector3((float)(radius * System.Math.Sin(angle)),
                    (float)(radius * System.Math.Cos(angle)), 0);
            }
            points[count] = points[0];
            line.detailCamera = cam;
            line.SetLineColor("#FF0000");
            line.SetScreenSpaceLineWidth(2);
            line.UpdateLine(points, true);
            Invoke(line, "LateUpdate");
            cam.Render();
            RenderTexture.active = rt;
            tex.ReadPixels(new Rect(0, 0, width, height), 0, 0);
            float scale = 2 * halfHeight / height;
            double worst = 0;
            for (int x = 8; x < width - 8; x += 7)
            {
                double dx = (x + 0.5 - width / 2) * scale;
                double expected = height / 2 + (System.Math.Sqrt((double)radius * radius - dx * dx) - radius) / scale;
                double sum = 0, moment = 0;
                for (int y = height / 2 - 14; y < height / 2 + 6; y++)
                {
                    double red = tex.GetPixel(x, y).r;
                    sum += red;
                    moment += red * (y + 0.5);
                }
                Assert.Greater(sum, 0.2, "Missing orbit pixels");
                worst = System.Math.Max(worst, System.Math.Abs(moment / sum - expected));
            }
            TestContext.WriteLine("Maximum centerline error in pixels = " + worst);
            Assert.Less(worst, 0.5);
        }
        finally
        {
            RenderTexture.active = old;
            Object.DestroyImmediate(cameraObject);
            Invoke(go.GetComponent<ProceduralLineRenderer>(), "OnDestroy");
            Object.DestroyImmediate(go);
            Object.DestroyImmediate(tex);
            RenderTexture.ReleaseTemporary(rt);
        }
    }
}
