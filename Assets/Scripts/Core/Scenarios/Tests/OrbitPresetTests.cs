using System;
using System.Linq;
using NUnit.Framework;
using TMPro;
using UnityEngine;

public sealed class OrbitPresetTests
{
    private GameObject root;
    private UIReferences.Placement fields;
    private PlacementSpawnBuilder builder;
    private (string Label, string Detail, Action Apply)[] choices;
    private bool openedCalculator;
    private const double Radius = PhysicsConstants.EarthRadiusMeters;
    private const double Mu = PhysicsConstants.EarthMuMeters;

    [SetUp]
    public void Build()
    {
        root = new GameObject("Placement");
        root.SetActive(false);
        TMP_InputField Input(string text = "")
        {
            var go = new GameObject("Input", typeof(RectTransform));
            go.transform.SetParent(root.transform, false);
            var field = go.AddComponent<TMP_InputField>();
            field.text = text;
            return field;
        }
        fields = new UIReferences.Placement
        {
            kepNameInputField = Input("Explorer"), kepMassInputField = Input("900"), kepFuelMassInputField = Input("75"),
            kepADegOrMetersInputField = Input(), kepEccInputField = Input(), kepIncDegInputField = Input(),
            kepRAANDegInputField = Input(), kepArgPDegInputField = Input(), kepTrueAnomDegInputField = Input(),
            constellationEccInputField = Input("0.1")
        };
        builder = new PlacementSpawnBuilder(new PlacementFieldsUI(fields, null, null, null), null,
            root.AddComponent<SatelliteSpawner>(), SimulationUnits.MetersPerUnit, Mu, Radius);
        openedCalculator = false;
        choices = OrbitPresets.Choices(fields, Radius, Mu, () => openedCalculator = true);
    }

    [TearDown]
    public void Cleanup() => UnityEngine.Object.DestroyImmediate(root);

    private void Select(string name) => choices.Single(c => c.Label == name).Apply();

    private static double Number(TMP_InputField field)
    {
        Assert.True(PlacementValidators.TryGetDouble(field, out double value));
        return value;
    }

    [TestCase("Low Earth", 400, 51.6)]
    [TestCase("Polar", 800, 90)]
    [TestCase("Medium Earth", 20200, 55)]
    public void CircularPresetsReplaceTheOrbitAndKeepSpacecraftSettings(string label, double km, double inclination)
    {
        Select("GEO transfer");
        Select(label);
        Assert.True(builder.TryBuildKeplerSpawn(out var spawn, out var error), error);
        Assert.AreEqual("Explorer", spawn.Name);
        Assert.AreEqual(900, spawn.Mass);
        Assert.AreEqual(75, spawn.FuelMassKg);
        Assert.AreEqual(Radius + km * 1000, Number(fields.kepADegOrMetersInputField));
        Assert.Zero(Number(fields.kepEccInputField));
        Assert.AreEqual(inclination, Number(fields.kepIncDegInputField));
        Assert.AreEqual("0.1", fields.constellationEccInputField.text);
        Assert.False(openedCalculator);
    }

    [Test]
    public void TransferApogeeMatchesTheOrbitThatRotatesWithEarth()
    {
        Select("Geostationary");
        Assert.True(builder.TryBuildKeplerSpawn(out _, out var error), error);
        double geo = Number(fields.kepADegOrMetersInputField);
        Assert.Zero(Number(fields.kepIncDegInputField));
        Assert.Zero(Number(fields.kepEccInputField));
        double period = 2 * Math.PI * Math.Sqrt(geo * geo * geo / Mu);
        Assert.AreEqual(360, period * SimulationSky.GreenwichDegreesPerDay / 86400, 1e-6);

        Select("GEO transfer");
        Assert.True(builder.TryBuildKeplerSpawn(out _, out error), error);
        double a = Number(fields.kepADegOrMetersInputField);
        double e = Number(fields.kepEccInputField);
        Assert.AreEqual(Radius + 300000, a * (1 - e), 1);
        Assert.AreEqual(geo, a * (1 + e), 1);
    }

    [Test]
    public void OpeningTheSunSynchronousCalculatorLeavesTheFormUntouched()
    {
        fields.kepADegOrMetersInputField.text = "7100000";
        fields.kepRAANDegInputField.text = "45";
        Select("Sun-synchronous");
        Assert.True(openedCalculator);
        Assert.AreEqual("7100000", fields.kepADegOrMetersInputField.text);
        Assert.AreEqual("45", fields.kepRAANDegInputField.text);
        Assert.IsEmpty(fields.kepIncDegInputField.text);
    }
}
