using NUnit.Framework;
using TMPro;
using Unity.Mathematics;
using UnityEngine;

public sealed class DetailedTelemetryTests
{
    private GameObject root;
    private UIReferences.Trajectory fields;
    private TrajectoryUI ui;

    [SetUp]
    public void SetUp()
    {
        root = new GameObject("Telemetry");
        root.SetActive(false);
        TextMeshProUGUI Readout(string name)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(root.transform, false);
            return go.AddComponent<TextMeshProUGUI>();
        }
        fields = new UIReferences.Trajectory
        {
            argumentOfPerigeeText = Readout("Argument of perigee"),
            trueAnomalyText = Readout("True anomaly"),
            radialSpeedText = Readout("Radial speed"),
            raanText = Readout("RAAN"),
            meanAnomalyText = Readout("Mean anomaly")
        };
        ui = new TrajectoryUI(fields);
    }

    [TearDown]
    public void TearDown() => Object.DestroyImmediate(root);

    [Test]
    public void InactiveLineButtonsUseTheRestoredVisibilityAndMarkTheScenarioChanged()
    {
        var changes = new ScenarioChanges();
        var lines = root.AddComponent<LineVisibilityController>();
        lines.Initialize(root.AddComponent<TrajectoryRenderer>());
        fields.toggleOptionsPanel = root;
        var toggle = root.AddComponent<ToggleButton>();
        toggle.lineType = LineVisibilityController.LineType.Origin;
        ui.Initialize(lines, changes);

        lines.SetLineVisibility(toggle.lineType, false);
        ui.RefreshVisibility();
        Assert.That(changes.Unsaved, Is.False);
        toggle.ToggleState();

        Assert.That(lines.IsVisible(toggle.lineType), Is.True);
        Assert.That(changes.Revision, Is.EqualTo(1));
    }

    private void Show(double eccentricity, double inclination, double argument, double anomaly)
    {
        const double unit = SimulationUnits.MetersPerUnit;
        const double mu = PhysicsConstants.EarthMuMeters;
        var (position, velocity) = KeplerUtils.FromElements(
            12000000, eccentricity, inclination, 234, argument, anomaly, mu);
        var r = FrameUtils.EciToSimulation(position, unit);
        var v = FrameUtils.EciToSimulation(velocity, unit);
        var orbit = OrbitalCalculations.CalculateOrbitalParameters(
            mu / (unit * unit * unit * PhysicsConstants.GDouble), double3.zero, r, v);
        Assert.IsTrue(orbit.isValid);
        ui.UpdateDetailedTelemetry(orbit, r, v);
    }

    [TestCase(52, 315, 90, 1)]
    [TestCase(121, 45, 270, -1)]
    public void Reads_angles_and_signed_radial_speed(double inclination, double argument, double anomaly, int direction)
    {
        Show(.2, inclination, argument, anomaly);
        Assert.AreEqual($"{argument:F1}°", fields.argumentOfPerigeeText.text);
        Assert.AreEqual($"{anomaly:F1}°", fields.trueAnomalyText.text);
        double speed = direction * .2 * math.sqrt(PhysicsConstants.EarthMuMeters / (12000000 * .96));
        Assert.AreEqual($"{speed:+0.0;-0.0;0.0} m/s", fields.radialSpeedText.text);
    }

    [Test]
    public void Orbital_angles_use_degrees_and_wrap_at_a_full_turn()
    {
        ui.UpdateOrbitUI(8000, 3000, 1200, .2f, 13000, 45, 359.99f, (float)math.PI, 120, 6600);
        StringAssert.Contains($"{0.0:F1}°", fields.raanText.text);
        StringAssert.DoesNotContain("360", fields.raanText.text);
        StringAssert.Contains($"{180.0:F1}°", fields.meanAnomalyText.text);
    }

    [TestCase(0)]
    [TestCase(180)]
    public void Equatorial_orbit_has_true_anomaly_but_no_ascending_node(double inclination)
    {
        Show(.2, inclination, 35, 145);
        Assert.AreEqual("N/A", fields.argumentOfPerigeeText.text);
        Assert.AreEqual($"{145.0:F1}°", fields.trueAnomalyText.text);
    }

    [Test]
    public void Circular_orbit_has_no_perigee_reference()
    {
        Show(0, 53, 90, 90);
        Assert.AreEqual("N/A", fields.argumentOfPerigeeText.text);
        Assert.AreEqual("N/A", fields.trueAnomalyText.text);
        Assert.AreEqual($"{0.0:F1} m/s", fields.radialSpeedText.text);
    }

    [Test]
    public void Changing_target_clears_all_three_readings()
    {
        Show(.1, 45, 80, 90);
        ui.ClearOrbitalElements();
        Assert.AreEqual("N/A", fields.argumentOfPerigeeText.text);
        Assert.AreEqual("N/A", fields.trueAnomalyText.text);
        Assert.AreEqual("N/A", fields.radialSpeedText.text);
    }
}
