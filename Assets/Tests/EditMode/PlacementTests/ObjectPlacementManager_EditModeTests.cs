using NUnit.Framework;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.EventSystems;
using System.Reflection;
using System.Collections;
using UnityEngine.TestTools;

/// <summary>
/// Edit-mode tests for ObjectPlacementManager:
/// verifies initialization, field clearing, cancel/pending behavior,
/// placement gating, and manual position input / ghost preview behavior.
/// </summary>
public class ObjectPlacementManager_EditModeTests
{
    private SimTestRig rig;
    private ObjectPlacementManager mgr;
    private PendingVelocityPlacementController placementController;

    [TearDown]
    public void TearDown()
    {
        rig?.Dispose();
        rig = null;
    }

    private static void SetPrivateField(object obj, string fieldName, object value)
    {
        var f = obj.GetType().GetField(fieldName, BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.NotNull(f, $"Field '{fieldName}' not found.");
        f.SetValue(obj, value);
    }

    private static T GetPrivateField<T>(object obj, string fieldName)
    {
        var f = obj.GetType().GetField(fieldName, BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.NotNull(f, $"Field '{fieldName}' not found.");
        return (T)f.GetValue(obj);
    }

    private static void InvokePrivate(object obj, string methodName, params object[] args)
    {
        var mi = obj.GetType().GetMethod(methodName, BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.NotNull(mi, $"Method '{methodName}' not found.");
        mi.Invoke(obj, args);
    }

    private static TMP_InputField MakeInput(Transform parent, string name)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        go.AddComponent<RectTransform>();

        var textGo = new GameObject("Text");
        textGo.transform.SetParent(go.transform, false);
        var text = textGo.AddComponent<TextMeshProUGUI>();

        var placeholderGo = new GameObject("Placeholder");
        placeholderGo.transform.SetParent(go.transform, false);
        var placeholder = placeholderGo.AddComponent<TextMeshProUGUI>();

        var input = go.AddComponent<TMP_InputField>();
        input.textComponent = text;
        input.placeholder = placeholder;
        return input;
    }

    private static Button MakeButton(Transform parent, string name)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        go.AddComponent<RectTransform>();
        return go.AddComponent<Button>();
    }

    private static TextMeshProUGUI MakeText(Transform parent, string name)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        return go.AddComponent<TextMeshProUGUI>();
    }

    private static EventSystem MakeEventSystem(Transform parent)
    {
        var go = new GameObject("EventSystem");
        go.transform.SetParent(parent, false);
        var es = go.AddComponent<EventSystem>();
        go.AddComponent<StandaloneInputModule>();
        return es;
    }

    private void BuildManager(bool withUIRig = true)
    {
        rig = withUIRig ? SimTestBootstrap.CreateWithUI(1) : SimTestBootstrap.CreateBasic(1);

        if (EventSystem.current == null)
            MakeEventSystem(rig.Root.transform);

        mgr = new GameObject("ObjectPlacementManager").AddComponent<ObjectPlacementManager>();
        mgr.transform.SetParent(rig.Root.transform, false);

        SetPrivateField(mgr, "_mainCamera", rig.CamMove.MainCamera);
        SetPrivateField(mgr, "_tutorialController", rig.Ctx.TutorialController);

        // Minimal prefab for ghost preview
        var ghostPrefab = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        ghostPrefab.name = "GhostPrefab";
        ghostPrefab.SetActive(false);
        SetPrivateField(mgr, "_ghostPreviewPrefab", ghostPrefab);

        var spawner = new GameObject("Spawner").AddComponent<SatelliteSpawner>();
        spawner.transform.SetParent(rig.Root.transform, false);
        SetPrivateField(mgr, "_satelliteSpawner", spawner);

        placementController = new GameObject("PendingVelocityPlacementController").AddComponent<PendingVelocityPlacementController>();
        placementController.transform.SetParent(rig.Root.transform, false);

        rig.Ctx.ObjectPlacementManager = mgr;

        mgr.Initialize(rig.Ctx, placementController);
        placementController.Initialize(rig.Ctx, null);

        Object.DestroyImmediate(ghostPrefab);
    }

    [Test]
    public void Constellation_count_uses_the_current_launch_capacity()
    {
        var card = new GameObject("Constellation form", typeof(RectTransform));
        try
        {
            var fields = new UIReferences.Placement
            {
                placeConstellationPanel = card,
                layoutCount = MakeText(card.transform, "Count"),
                layoutHint = MakeText(card.transform, "Hint"),
                constellationPlanesInputField = MakeInput(card.transform, "Planes"),
                constellationSatellitesPerPlaneInputField = MakeInput(card.transform, "Slots"),
                constellationWalkerPhaseInputField = MakeInput(card.transform, "Phase")
            };
            int limit = 50;
            _ = new PlacementFieldsUI(fields, null, null, null, () => limit);
            fields.constellationPlanesInputField.text = "6";
            fields.constellationSatellitesPerPlaneInputField.text = "10";
            StringAssert.Contains("60 spacecraft", fields.layoutCount.text);
            StringAssert.Contains("Limit 50", fields.layoutHint.text);
            fields.constellationPlanesInputField.text = "5";
            StringAssert.DoesNotContain("Limit", fields.layoutHint.text);

            // An existing fleet can leave fewer slots than the per-launch limit.
            limit = 7;
            fields.constellationPlanesInputField.text = "1";
            StringAssert.Contains("Limit 7", fields.layoutHint.text);
            fields.constellationSatellitesPerPlaneInputField.text = "7";
            StringAssert.DoesNotContain("Limit", fields.layoutHint.text);
        }
        finally { Object.DestroyImmediate(card); }
    }

    [Test]
    public void Initialize_creates_hidden_ghost_instance()
    {
        BuildManager();

        var ghost = GetPrivateField<GameObject>(mgr, "_ghostInstance");
        Assert.NotNull(ghost);
        Assert.IsFalse(ghost.activeSelf);
    }

    [UnityTest]
    public IEnumerator ClearAllFields_empties_manual_kepler_and_tle_inputs()
    {
        BuildManager();

        yield return null; // let EventSystem.current initialize

        rig.UIRefs.placement.nameInputField.text = "Sat";
        rig.UIRefs.placement.massInputField.text = "5000";
        rig.UIRefs.placement.radiusInputField.text = "1,1,1";
        rig.UIRefs.placement.positionInputField.text = "700,0,0";

        rig.UIRefs.placement.kepNameInputField.text = "KSat";
        rig.UIRefs.placement.kepMassInputField.text = "5000";

        rig.UIRefs.placement.tleNameInputField.text = "TSat";
        rig.UIRefs.placement.tleMassInputField.text = "5000";
        rig.UIRefs.placement.tleLine1InputField.text = "L1";
        rig.UIRefs.placement.tleLine2InputField.text = "L2";

        rig.UIRefs.placement.constellationNamePrefixInputField.text = "Const";
        rig.UIRefs.placement.constellationMassInputField.text = "5000";
        rig.UIRefs.placement.constellationSemiMajorAxisInputField.text = "7000000";
        rig.UIRefs.placement.constellationEccInputField.text = "0";
        rig.UIRefs.placement.constellationIncDegInputField.text = "53";
        rig.UIRefs.placement.constellationArgPDegInputField.text = "0";
        rig.UIRefs.placement.constellationRAANStartDegInputField.text = "0";
        rig.UIRefs.placement.constellationRAANSpreadDegInputField.text = "360";
        rig.UIRefs.placement.constellationPlanesInputField.text = "3";
        rig.UIRefs.placement.constellationSatellitesPerPlaneInputField.text = "4";
        rig.UIRefs.placement.constellationWalkerPhaseInputField.text = "1";
        rig.UIRefs.placement.constellationTrueAnomalyOffsetDegInputField.text = "0";

        mgr.ClearAllFields();

        Assert.AreEqual("", rig.UIRefs.placement.nameInputField.text);
        Assert.AreEqual("", rig.UIRefs.placement.massInputField.text);
        Assert.AreEqual("", rig.UIRefs.placement.radiusInputField.text);
        Assert.AreEqual("", rig.UIRefs.placement.positionInputField.text);

        Assert.AreEqual("", rig.UIRefs.placement.kepNameInputField.text);
        Assert.AreEqual("", rig.UIRefs.placement.kepMassInputField.text);

        Assert.AreEqual("", rig.UIRefs.placement.tleNameInputField.text);
        Assert.AreEqual("", rig.UIRefs.placement.tleMassInputField.text);
        Assert.AreEqual("", rig.UIRefs.placement.tleLine1InputField.text);
        Assert.AreEqual("", rig.UIRefs.placement.tleLine2InputField.text);

        Assert.AreEqual("", rig.UIRefs.placement.constellationNamePrefixInputField.text);
        Assert.AreEqual("", rig.UIRefs.placement.constellationMassInputField.text);
        Assert.AreEqual("", rig.UIRefs.placement.constellationSemiMajorAxisInputField.text);
        Assert.AreEqual("", rig.UIRefs.placement.constellationEccInputField.text);
        Assert.AreEqual("", rig.UIRefs.placement.constellationIncDegInputField.text);
        Assert.AreEqual("", rig.UIRefs.placement.constellationArgPDegInputField.text);
        Assert.AreEqual("", rig.UIRefs.placement.constellationRAANStartDegInputField.text);
        Assert.AreEqual("", rig.UIRefs.placement.constellationRAANSpreadDegInputField.text);
        Assert.AreEqual("", rig.UIRefs.placement.constellationPlanesInputField.text);
        Assert.AreEqual("", rig.UIRefs.placement.constellationSatellitesPerPlaneInputField.text);
        Assert.AreEqual("", rig.UIRefs.placement.constellationWalkerPhaseInputField.text);
        Assert.AreEqual("", rig.UIRefs.placement.constellationTrueAnomalyOffsetDegInputField.text);
    }

    [Test]
    public void CancelPlacement_destroys_pending_satellite_and_clears_feedback()
    {
        BuildManager();

        var placed = new GameObject("Placed");
        placed.transform.SetParent(rig.Root.transform, false);
        placed.transform.position = new Vector3(700f, 0f, 0f);
        placementController.ConfigurePendingPlacement(placed, 1000f, Vector3.one * 20f);
        Assert.AreSame(placed, mgr.PendingBody);

        var feedback = rig.UIRefs.placement.feedbackText;
        feedback.text = "hello";

        mgr.CancelPlacement();

        Assert.IsNull(mgr.PendingBody);
        Assert.IsTrue(placed == null);
        mgr.CancelPlacement();
        Assert.AreEqual("", feedback.text);
    }

    [Test]
    public void CancelPlacement_after_launch_preserves_the_registered_satellite()
    {
        BuildManager();
        var placed = new GameObject("Pending");
        placed.transform.SetParent(rig.Root.transform, false);
        placed.transform.position = new Vector3(700f, 0f, 0f);
        placementController.ConfigurePendingPlacement(placed, 1000f, Vector3.one * 20f);
        Assert.AreSame(placed, mgr.PendingBody);
        var feedback = rig.UIRefs.placement.feedbackText;
        feedback.text = "pending";

        placementController.ApplyVelocityToPlanet(Vector3.forward);
        Assert.IsNull(mgr.PendingBody);
        Assert.AreEqual("", feedback.text);

        mgr.CancelPlacement();
        Assert.IsTrue(placed != null);
        Assert.IsTrue(rig.BodyService.IsRegistered(placed.GetComponent<NBody>()));
    }

    [Test]
    public void StartPlacement_fails_when_not_in_freecam()
    {
        BuildManager();

        rig.Controller.ReturnToTracking(); // should be Track
        var feedback = rig.UIRefs.placement.feedbackText;

        mgr.StartPlacement();

        Assert.That(feedback.text, Does.Contain("Switch to FreeCam"));
    }

    [Test]
    public void StartPlacement_fails_when_previous_placeholder_still_pending()
    {
        BuildManager();

        rig.Controller.BreakToFreeCam();
        var placed = new GameObject("PendingSat");
        placed.transform.SetParent(rig.Root.transform, false);
        placed.transform.position = new Vector3(700f, 0f, 0f);
        placementController.ConfigurePendingPlacement(placed, 1000f, Vector3.one * 20f);
        Assert.AreSame(placed, mgr.PendingBody);

        var feedback = rig.UIRefs.placement.feedbackText;
        mgr.StartPlacement();

        Assert.That(feedback.text, Does.Contain("Finish setting velocity"));
    }

    [Test]
    public void OnPositionInputChanged_with_invalid_text_hides_ghost_and_sets_feedback()
    {
        BuildManager();

        InvokePrivate(mgr, "OnPositionInputChanged", "not-a-vector");

        var ghost = GetPrivateField<GameObject>(mgr, "_ghostInstance");
        var feedback = rig.UIRefs.placement.feedbackText;

        Assert.IsFalse(ghost.activeSelf);
        Assert.That(feedback.text, Does.Contain("Invalid Position"));
    }

    [Test]
    public void OnPositionInputChanged_with_out_of_bounds_position_hides_ghost_and_sets_feedback()
    {
        BuildManager();

        InvokePrivate(mgr, "OnPositionInputChanged", "100,0,0"); // below 638

        var ghost = GetPrivateField<GameObject>(mgr, "_ghostInstance");
        var feedback = rig.UIRefs.placement.feedbackText;

        Assert.IsFalse(ghost.activeSelf);
        Assert.That(feedback.text, Does.Contain("Position magnitude must be between"));
    }

    [Test]
    public void OnPositionInputChanged_with_valid_position_shows_ghost_at_position()
    {
        BuildManager();

        InvokePrivate(mgr, "OnPositionInputChanged", "700,0,0");

        var ghost = GetPrivateField<GameObject>(mgr, "_ghostInstance");
        var feedback = rig.UIRefs.placement.feedbackText;
        var ghostPlaced = GetPrivateField<bool>(mgr, "_ghostObjectPlaced");

        Assert.IsTrue(ghost.activeSelf);
        Assert.IsTrue(ghostPlaced);
        Assert.AreEqual(new Vector3(700f, 0f, 0f), ghost.transform.position);
        Assert.AreEqual("", feedback.text);
    }

    [Test]
    public void OnPositionInputChanged_with_empty_input_hides_ghost_and_clears_feedback()
    {
        BuildManager();

        InvokePrivate(mgr, "OnPositionInputChanged", "700,0,0");
        InvokePrivate(mgr, "OnPositionInputChanged", "");

        var ghost = GetPrivateField<GameObject>(mgr, "_ghostInstance");
        var feedback = rig.UIRefs.placement.feedbackText;

        Assert.IsFalse(ghost.activeSelf);
        Assert.AreEqual("", feedback.text);
    }
}
