using System.Reflection;
using NUnit.Framework;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

public class ManeuverNodeUIController_EditModeTests
{
    private GameObject root;
    private ManeuverNodeUIController controller;

    [Test]
    public void Changing_direction_edits_only_the_active_draft_even_with_a_scheduled_burn()
    {
        BuildController();
        var manager = root.AddComponent<ManeuverNodeManager>();
        manager.uiController = controller;
        manager.Initialize(new SimContext());
        var body = root.AddComponent<NBody>();
        var first = new ManeuverNode { targetBody = body, isFinalized = true, burnType = BurnType.RadialOut };
        body.Onboard.Schedule(first);
        manager.AttachSchedule(body);
        var draft = new ManeuverNode { targetBody = body, burnType = BurnType.Prograde };
        typeof(ManeuverNodeManager).GetField("draftNode", BindingFlags.Instance | BindingFlags.NonPublic)
            .SetValue(manager, draft);
        foreach (BurnType choice in System.Enum.GetValues(typeof(BurnType)))
        {
            controller.burnDropdown.value = (int)choice;
            Assert.AreEqual(choice, draft.burnType);
            Assert.AreEqual(BurnType.RadialOut, first.burnType);
        }
        manager.RemoveFromEditor();
        controller.burnDropdown.value = (int)BurnType.Retrograde;
        Assert.AreEqual(BurnType.RadialOut, first.burnType);
        Assert.AreEqual(BurnType.Retrograde, manager.GetBurnChoice());
    }

    [Test]
    public void Discarding_a_draft_preserves_the_queue_until_explicitly_cleared()
    {
        root = new GameObject("Queue");
        var manager = root.AddComponent<ManeuverNodeManager>();
        var body = root.AddComponent<NBody>();
        var first = new ManeuverNode { targetBody = body, isFinalized = true };
        var second = new ManeuverNode { targetBody = body, isFinalized = true };
        body.Onboard.Schedule(first);
        body.Onboard.Schedule(second);
        manager.AttachSchedule(body);
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        typeof(ManeuverNodeManager).GetField("draftNode", flags).SetValue(manager, new ManeuverNode());

        manager.RemoveFromEditor();
        Assert.AreSame(first, manager.EditingNode);
        Assert.AreEqual(2, manager.ManualNodeCount);
        body.Onboard.Complete(first);
        Assert.AreSame(second, manager.CurrentNode);
        manager.RemoveFromEditor();
        Assert.IsFalse(manager.HasNode);
    }

    [TestCase(0f)]
    [TestCase(2.25f)]
    [TestCase(4f)]
    public void Restoring_satellite_thrust_scale_preserves_value_without_emitting_an_edit(float scale)
    {
        BuildController();
        controller.Initialize(defaultBurnDuration: 20f, defaultThrustScale: 1f, allowNodeSlider: true);
        int edits = 0;
        controller.ThrustScaleChanged += _ => edits++;
        controller.SetThrustScaleWithoutNotify(scale);
        Assert.AreEqual(scale, controller.ThrustScale);
        Assert.AreEqual(scale, controller.thrustScaleSlider.value);
        Assert.AreEqual(0, edits);
    }

    [TearDown]
    public void TearDown()
    {
        if (root != null)
            Object.DestroyImmediate(root);
    }

    [Test]
    public void BurnDurationInput_live_updates_slider_and_event()
    {
        BuildController();
        controller.Initialize(defaultBurnDuration: 20f, defaultThrustScale: 1f, allowNodeSlider: true);

        float observed = -1f;
        controller.BurnDurationChanged += value => observed = value;

        TMP_InputField input = GetPrivateField<TMP_InputField>(controller, "burnDurationInputField");
        input.onValueChanged.Invoke("42.5");

        float expected = Mathf.Ceil(42.5f / BodyRuntimeCoordinator.BaseSimulationStep) *
                         BodyRuntimeCoordinator.BaseSimulationStep;
        Assert.AreEqual(expected, controller.burnDurationSlider.value, 0.001f);
        Assert.AreEqual(expected, controller.BurnDuration, 0.001f);
        Assert.AreEqual(expected, observed, 0.001f);
    }

    [Test]
    public void ThrustScaleInput_live_updates_slider_and_event()
    {
        BuildController();
        controller.Initialize(defaultBurnDuration: 20f, defaultThrustScale: 1f, allowNodeSlider: true);

        float observed = -1f;
        controller.ThrustScaleChanged += value => observed = value;

        TMP_InputField input = GetPrivateField<TMP_InputField>(controller, "thrustScaleInputField");
        input.onValueChanged.Invoke("2.25");

        Assert.AreEqual(2.25f, controller.thrustScaleSlider.value, 0.001f);
        Assert.AreEqual(2.25f, controller.ThrustScale, 0.001f);
        Assert.AreEqual(2.25f, observed, 0.001f);
    }

    [Test]
    public void NodeTimeInput_live_updates_slider_and_event()
    {
        BuildController();
        controller.Initialize(defaultBurnDuration: 20f, defaultThrustScale: 1f, allowNodeSlider: true);

        float observedIndex = -1f;
        controller.NodeTimeSliderChanged += value => observedIndex = value;

        controller.SetupNodeSlider(new ManeuverNode
        {
            burnTime = 6f,
            snapshotStartTime = 0f,
            snapshotDeltaTime = 2f,
            trajectorySnapshot = new System.Collections.Generic.List<Vector3>
            {
                Vector3.zero,
                Vector3.right,
                Vector3.right * 2f,
                Vector3.right * 3f,
                Vector3.right * 4f,
                Vector3.right * 5f
            }
        });

        observedIndex = -1f;

        TMP_InputField input = GetPrivateField<TMP_InputField>(controller, "nodeTimeInputField");
        input.onValueChanged.Invoke("8.0");
        input.onValueChanged.Invoke("8.25");

        Assert.AreEqual(4.125f, controller.nodeTimeSlider.value, 0.001f);
        Assert.AreEqual(4.125f, observedIndex, 0.001f);
    }

    [Test]
    public void NodePlacement_UsesKeplerBetweenSamplesAndCanNudgeByOneSecond()
    {
        var root = new GameObject("Node placement");
        try
        {
            var manager = root.AddComponent<ManeuverNodeManager>();
            var node = new ManeuverNode
            {
                snapshotMu = 1,
                snapshotPosition = new Unity.Mathematics.double3(1, 0, 0),
                snapshotVelocity = new Unity.Mathematics.double3(0, 1, 0),
                snapshotStartTime = 100,
                snapshotDeltaTime = 4,
                trajectorySnapshot = new System.Collections.Generic.List<Vector3> { Vector3.right, Vector3.down }
            };
            typeof(ManeuverNodeManager).GetField("draftNode", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(manager, node);
            manager.SetNodeAtFloatIndex(0.125f);
            manager.NudgeNodeTime(1);
            Assert.AreEqual(101.5, node.burnTime);
            Assert.AreEqual(Mathf.Cos(1.5f), node.position.x, 1e-5f);
            Assert.AreEqual(Mathf.Sin(1.5f), node.position.y, 1e-5f);

            node.snapshotMu = 0;
            manager.NudgeNodeTime(10);
            Assert.AreEqual(104, node.burnTime);
            Assert.AreEqual(Vector3.down, node.position);
            manager.NudgeNodeTime(-1);
            Assert.AreEqual(Vector3.Lerp(Vector3.right, Vector3.down, 0.75f), node.position);
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(root);
        }
    }

    [TestCase(30)]
    [TestCase(60)]
    [TestCase(144)]
    public void NodeDrag_CoversSameDistancePerSecondAndStopsBetweenSamples(int fps)
    {
        var root = new GameObject("Drag camera");
        try
        {
            var camera = root.AddComponent<Camera>();
            camera.orthographic = true;
            camera.orthographicSize = 10;
            camera.pixelRect = new Rect(0, 0, 1000, 1000);
            var path = new System.Collections.Generic.List<Vector3>();
            for (int i = 0; i <= 2000; i++)
                path.Add(new Vector3(i * 0.01f - 10, 0, 10));
            Vector2 pointer = camera.WorldToScreenPoint(new Vector3(5.005f, 0, 10));
            var drag = typeof(NodeDragHandle).GetMethod("DragIndex",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            float index = 0;
            for (int frame = 0; frame < fps; frame++)
            {
                index = (float)drag.Invoke(null, new object[] { camera, path, pointer, index, 1f / fps, false });
                if (frame + 1 == fps / 2)
                    Assert.AreEqual(960, index, 0.01);
            }
            Assert.AreEqual(1500.5, index, 0.01);
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(root);
        }
    }

    [Test]
    public void Timeline_shows_propulsive_delta_v_and_advances_on_simulation_time()
    {
        BuildController();
        var label = CreateText(controller.nodeTimeSlider.transform, "BurnTimeline");
        SetPrivateField(controller, "burnTimeline", label);
        var first = new ManeuverNode { burnTime = 80, duration = 5.25, burnType = BurnType.RadialIn };
        var next = new ManeuverNode { isFinalized = true, burnTime = 100, burnType = BurnType.Retrograde };
        var queue = new System.Collections.Generic.Queue<ManeuverNode>();
        queue.Enqueue(first);
        controller.UpdateTimeline(queue.ToArray(), 60, false);
        Assert.IsTrue(string.IsNullOrEmpty(label.text));

        first.isFinalized = true;
        first.hasPredictedPostBurnState = true;
        first.predictedPropulsiveDeltaVMetersPerSecond = 123.4;
        queue.Enqueue(next);
        controller.UpdateTimeline(queue.ToArray(), 60.25, false);
        StringAssert.Contains("1  Radial In", label.text);
        StringAssert.Contains("00:00:20", label.text);
        StringAssert.Contains("5.25", label.text);
        StringAssert.Contains("123.4", label.text);
        StringAssert.Contains("2  Retrograde", label.text);
        controller.UpdateTimeline(queue.ToArray(), 81, true);
        StringAssert.Contains("FIRING", label.text);
        StringAssert.Contains("00:00:19", label.text);
        queue.Dequeue();
        controller.UpdateTimeline(queue.ToArray(), 86, false);
        StringAssert.Contains("1  Retrograde", label.text);
        StringAssert.DoesNotContain("Radial In", label.text);
        queue.Dequeue();
        controller.UpdateTimeline(queue.ToArray(), 110, false);
        Assert.IsEmpty(label.text);
    }

    [Test]
    public void Final_orbit_uses_the_timeline_instead_of_a_second_countdown()
    {
        BuildController();
        var preview = root.AddComponent<OrbitPreviewUI>();
        preview.previewHeading = CreateText(root.transform, "Heading");
        preview.previewCountdown = CreateText(root.transform, "Countdown");
        preview.UpdateCountdown(30);
        StringAssert.Contains("00:00:30", preview.previewCountdown.text);
        preview.Show(default, new OrbitalParameters(true), 0, queued: true);
        StringAssert.Contains("FINAL ORBIT", preview.previewHeading.text);
        Assert.IsEmpty(preview.previewCountdown.text);
        preview.Show(default, new OrbitalParameters(true), 0, queued: true, fuelRemainingKg: 3.25);
        StringAssert.Contains($"{3.25:N2} kg", preview.previewCountdown.text);
        preview.UpdateCountdown(30);
        StringAssert.Contains("00:00:30", preview.previewCountdown.text);
    }

    private void BuildController()
    {
        root = new GameObject("ManeuverNodeUIControllerTests");
        controller = root.AddComponent<ManeuverNodeUIController>();

        controller.nodeTimeSlider = CreateSlider(root.transform, "NodeTimeSlider");
        controller.burnDurationSlider = CreateSlider(root.transform, "BurnDurationSlider");
        controller.thrustScaleSlider = CreateSlider(root.transform, "ThrustScaleSlider");
        controller.burnDurationLabel = CreateText(root.transform, "BurnDurationLabel");
        controller.thrustScaleLabel = CreateText(root.transform, "ThrustScaleLabel");
        controller.burnDropdown = CreateDropdown(root.transform, "BurnDropdown");
        controller.placeNodeButton = CreateButton(root.transform, "PlaceButton");
        controller.removeNodeButton = CreateButton(root.transform, "RemoveButton");

        SetPrivateField(controller, "nodeTimeInputField", CreateInputField(root.transform, "NodeTimeInput"));
        SetPrivateField(controller, "burnDurationInputField", CreateInputField(root.transform, "BurnDurationInput"));
        SetPrivateField(controller, "thrustScaleInputField", CreateInputField(root.transform, "ThrustScaleInput"));
    }

    private static Button CreateButton(Transform parent, string name)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        go.AddComponent<RectTransform>();
        return go.AddComponent<Button>();
    }

    private static TMP_Dropdown CreateDropdown(Transform parent, string name)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        go.AddComponent<RectTransform>();
        return go.AddComponent<TMP_Dropdown>();
    }

    private static Slider CreateSlider(Transform parent, string name)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        go.AddComponent<RectTransform>();
        return go.AddComponent<Slider>();
    }

    private static TMP_Text CreateText(Transform parent, string name)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        go.AddComponent<RectTransform>();
        return go.AddComponent<TextMeshProUGUI>();
    }

    private static TMP_InputField CreateInputField(Transform parent, string name)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        go.AddComponent<RectTransform>();

        var input = go.AddComponent<TMP_InputField>();

        var textGo = new GameObject(name + "_Text");
        textGo.transform.SetParent(go.transform, false);
        textGo.AddComponent<RectTransform>();
        var text = textGo.AddComponent<TextMeshProUGUI>();
        input.textComponent = text;

        return input;
    }

    private static void SetPrivateField(object obj, string fieldName, object value)
    {
        FieldInfo field = obj.GetType().GetField(fieldName, BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.NotNull(field, $"Field '{fieldName}' not found.");
        field.SetValue(obj, value);
    }

    private static T GetPrivateField<T>(object obj, string fieldName)
    {
        FieldInfo field = obj.GetType().GetField(fieldName, BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.NotNull(field, $"Field '{fieldName}' not found.");
        return (T)field.GetValue(obj);
    }
}
