using System;
using System.Collections.Generic;
using System.Globalization;
using TMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.EventSystems;

/// <summary>
/// Presents the selected satellite's propulsion settings. NBody validates and owns
/// configuration; this helper owns panel state, input binding, and readouts only.
/// Created by FlightUIController; no component needs attaching to the Canvas.
/// </summary>
public sealed class EnginePanelUIController : IDisposable
{
    // Illustrative simulator presets, not specifications for particular real engines.
    private static readonly (string Name, float Thrust, float Isp)[] Presets =
    {
        ("Low thrust (1 N)", 1f, 3000f),
        ("Standard (10 kN)", 10000f, 300f),
        ("High thrust (50 kN)", 50000f, 300f)
    };
    private static readonly CultureInfo Numbers = CultureInfo.InvariantCulture;
    private readonly UIReferences.Engine refs;
    private readonly ICameraTracker tracker;
    private readonly ManeuverNodeManager maneuvers;
    private readonly List<Action> unbind = new();
    private NBody body;
    private bool open;
    public bool IsOpen => open;

    public void Close()
    {
        if (!open) return;
        open = false;
        ApplyVisibility();
    }

    private bool gameplayVisible;
    private bool refreshing;
    private float nextReadoutTime;
    private string validationMessage = "";

    public EnginePanelUIController(UIReferences.Engine refs, ICameraTracker tracker, ManeuverNodeManager maneuvers = null)
    {
        this.refs = refs;
        this.tracker = tracker;
        this.maneuvers = maneuvers;
    }

    public void Initialize()
    {
        FlightPanelStyle.Engine(refs);
        if (refs.enginePanelButton != null)
            refs.enginePanelButton.onClick.AddListener(Toggle);
        if (refs.enginePresetDropdown != null)
        {
            var options = new List<string> { "Custom" };
            foreach (var preset in Presets) options.Add(preset.Name);
            refs.enginePresetDropdown.ClearOptions();
            refs.enginePresetDropdown.AddOptions(options);
            refs.enginePresetDropdown.onValueChanged.AddListener(SelectPreset);
        }
        BindInput(refs.engineThrustInputField, ApplyThrust, $"Thrust must be 0 to {NBody.MaxThrustNewtons:N0} N including scale.");
        BindInput(refs.engineIspInputField, ApplyIsp, "Enter 0.0001 to 1e10 s of specific impulse.");
        BindInput(refs.engineMassInputField, ApplyMass, "Enter 0.00001 to 1e12 kg of dry mass.");
        BindInput(refs.engineFuelMassInputField, ApplyFuel, "Enter 0 to 1e12 kg of fuel.");
        if (refs.engineUnlimitedFuelToggle != null)
            refs.engineUnlimitedFuelToggle.onValueChanged.AddListener(SetUnlimitedFuel);
        RefreshSelection();
    }

    public void Dispose()
    {
        if (refs.engineUnlimitedFuelToggle != null)
            refs.engineUnlimitedFuelToggle.onValueChanged.RemoveListener(SetUnlimitedFuel);
        if (body != null) body.FlightConfigurationChanged -= OnConfigurationChanged;
        if (refs.enginePanelButton != null) refs.enginePanelButton.onClick.RemoveListener(Toggle);
        if (refs.enginePresetDropdown != null) refs.enginePresetDropdown.onValueChanged.RemoveListener(SelectPreset);
        foreach (var remove in unbind) remove();
        unbind.Clear();
    }

    private NBody SelectedSatellite()
    {
        NBody selected = CameraVisibilityPolicy.SelectedBody(tracker);
        return selected != null && !selected.isCentralBody && !selected.isReferenceOrbit ? selected : null;
    }

    public void RefreshSelection()
    {
        NBody selected = SelectedSatellite();
        if (selected != body)
        {
            // Cancel unfinished edits/dropdown choices before binding a different ship.
            refreshing = true;
            if (refs.enginePresetDropdown != null) refs.enginePresetDropdown.Hide();
            refs.engineThrustInputField?.DeactivateInputField();
            refs.engineIspInputField?.DeactivateInputField();
            refs.engineMassInputField?.DeactivateInputField();
            refs.engineFuelMassInputField?.DeactivateInputField();
            if (body != null) body.FlightConfigurationChanged -= OnConfigurationChanged;
            body = selected;
            if (body != null) body.FlightConfigurationChanged += OnConfigurationChanged;
            validationMessage = "";
            RefreshFields(force: true);
            refreshing = false;
        }
        if (body == null) open = false;
        ApplyVisibility();
        RefreshReadouts();
    }

    public void Apply(UIRoot.Visibility view)
    {
        if (view.Gameplay && !view.Flight) Close();
        if (gameplayVisible == view.FlightTabs && SelectedSatellite() == body) return;
        gameplayVisible = view.FlightTabs;
        RefreshSelection();
    }

    public void Tick()
    {
        if (SelectedSatellite() != body || (open && body == null)) RefreshSelection();
        if (!open || !gameplayVisible || Time.unscaledTime < nextReadoutTime) return;
        nextReadoutTime = Time.unscaledTime + 0.1f;
        RefreshReadouts();
    }

    internal void RestoreOpen()
    {
        open = SelectedSatellite() != null;
        RefreshSelection();
    }

    private void Toggle()
    {
        RefreshSelection();
        if (body == null || !gameplayVisible || refs.enginePanel == null) return;
        open = !open;
        validationMessage = "";
        ApplyVisibility();
        RefreshFields(force: true);
        RefreshReadouts();
        EventSystem.current?.SetSelectedGameObject(null);
    }

    private void ApplyVisibility()
    {
        bool available = gameplayVisible && body != null;
        UIHelpers.SetActive(refs.enginePanelButton != null ? refs.enginePanelButton.gameObject : null, available);
        UIHelpers.SetActive(refs.enginePanel, available && open);
        if (refs.enginePanelButton != null)
        {
            refs.enginePanelButton.interactable = refs.enginePanel != null;
            FlightHud.Disclosure(refs.enginePanelButton,"Engine",available && open);
        }
    }

    private bool CanEdit() => !refreshing && open && gameplayVisible && body != null &&
        body == SelectedSatellite() && !body.MissionEngineLocked && body.CanEditFlightConfiguration;

    private void BindInput(TMP_InputField field, Func<double, bool> apply, string error)
    {
        if (field == null) return;
        NBody editingBody = null;
        UnityAction<string> select = _ => editingBody = body;
        UnityAction<string> finish = text =>
        {
            if (refreshing) return;
            if (editingBody != body || !CanEdit())
            {
                RefreshFields(force: true);
                return;
            }
            bool valid = double.TryParse(text, NumberStyles.Float, Numbers, out double value) &&
                double.IsFinite(value) && apply(value);
            validationMessage = valid ? "" : error;
            RefreshFields(force: true);
            RefreshReadouts();
        };
        field.onSelect.AddListener(select);
        field.onEndEdit.AddListener(finish);
        unbind.Add(() =>
        {
            if (field == null) return;
            field.onSelect.RemoveListener(select);
            field.onEndEdit.RemoveListener(finish);
        });
    }

    private bool ApplyThrust(double value) => value >= 0 && value <= NBody.MaxThrustNewtons &&
        body.TryConfigurePropulsion((float)value, body.SpecificImpulseSeconds, body.ThrustScale);
    private bool ApplyIsp(double value) => value >= 0.0001 && value <= SimulationLimits.MaxIspSeconds &&
        body.TryConfigurePropulsion(body.EngineThrustNewtons, (float)value, body.ThrustScale);
    private bool ApplyMass(double value) => SimulationLimits.ValidMasses(value, body.FuelMassKilograms) &&
        body.TrySetMassKilograms(value);
    private bool ApplyFuel(double value) => SimulationLimits.ValidMasses(body.DryMassKilograms, value) &&
        body.TrySetFuelMassKilograms(value);

    private void SetUnlimitedFuel(bool unlimited)
    {
        if (CanEdit())
        {
            body.TrySetUnlimitedPropellant(unlimited);
            validationMessage = "";
        }
        RefreshFields(force: false);
        RefreshReadouts();
    }

    private void SelectPreset(int index)
    {
        if (!CanEdit() || index <= 0 || index > Presets.Length)
        {
            RefreshFields(force: true);
            return;
        }
        var preset = Presets[index - 1];
        body.TryConfigurePropulsion(preset.Thrust, preset.Isp, body.ThrustScale);
        validationMessage = "";
        RefreshFields(force: true);
        RefreshReadouts();
    }

    private void OnConfigurationChanged(NBody _) => RefreshFields(force: false);

    private void RefreshFields(bool force)
    {
        if (body == null) return;
        if (refs.engineUnlimitedFuelToggle != null)
            refs.engineUnlimitedFuelToggle.SetIsOnWithoutNotify(body.UnlimitedPropellant);
        SetInput(refs.engineThrustInputField, body.EngineThrustNewtons.ToString("G9", Numbers), force);
        SetInput(refs.engineIspInputField, body.SpecificImpulseSeconds.ToString("R", Numbers), force);
        SetInput(refs.engineMassInputField, body.DryMassKilograms.ToString("G17", Numbers), force);
        SetInput(refs.engineFuelMassInputField, body.FuelMassKilograms.ToString("G17", Numbers), force);
        if (refs.enginePresetDropdown != null)
        {
            int match = 0;
            for (int i = 0; i < Presets.Length; i++)
                if (body.EngineThrustNewtons == Presets[i].Thrust && body.SpecificImpulseSeconds == Presets[i].Isp)
                    match = i + 1;
            refs.enginePresetDropdown.SetValueWithoutNotify(match);
        }
    }

    private static void SetInput(TMP_InputField field, string value, bool force)
    {
        if (field != null && (force || !field.isFocused)) field.SetTextWithoutNotify(value);
    }

    private void RefreshReadouts()
    {
        if (body == null) return;
        bool editable = !body.MissionEngineLocked && body.CanEditFlightConfiguration;
        UIHelpers.SetInteractable(refs.enginePresetDropdown, editable);
        UIHelpers.SetInteractable(refs.engineThrustInputField, editable);
        UIHelpers.SetInteractable(refs.engineIspInputField, editable);
        UIHelpers.SetInteractable(refs.engineMassInputField, editable);
        UIHelpers.SetInteractable(refs.engineFuelMassInputField, editable);
        UIHelpers.SetInteractable(refs.engineUnlimitedFuelToggle, editable);
        // Physics consumption intentionally emits no configuration-edit event.
        SetInput(refs.engineFuelMassInputField, body.FuelMassKilograms.ToString("G9", Numbers), force: false);
        if (refs.engineTargetText != null)
            refs.engineTargetText.text = $"<b><color=#6BDFF8>ENGINE</color></b><pos=130><noparse>{body.name}</noparse>";

        var node = maneuvers != null ? maneuvers.EditingNode : null;
        if (node?.targetBody != body) node = null;
        if (refs.engineReadoutText != null)
        {
            string available = body.UnlimitedPropellant ? "Unlimited" : Speed(body.AvailableDeltaVMetersPerSecond);
            int spacing = node == null ? 32 : 22;
            string readout = $"<line-height={spacing}><color=#6BDFF8><b>PERFORMANCE</b></color>" +
                Row("Total mass", $"{body.TotalMassKilograms:G7} kg") +
                Row($"Thrust ({body.ThrustScale:0.##}x)", $"{body.EffectiveThrustNewtons:G6} N") +
                Row("Acceleration", $"{body.FullThrustAccelerationMetersPerSecondSquared:G5} m/s\u00b2") +
                Row("Delivered \u0394v", Speed(body.DeliveredDeltaVMetersPerSecond)) +
                Row("Available \u0394v", available);
            if (node != null)
                readout += "<line-height=30>\n<line-height=22><color=#FFD166><b>PLANNED BURN</b></color>" +
                    Row("Burn \u0394v", Speed(node.predictedPropulsiveDeltaVMetersPerSecond)) +
                    Row("Fuel use", $"{node.predictedFuelUsedKg:G5} kg");
            refs.engineReadoutText.text = readout;
        }
        if (refs.engineStatusText != null)
        {
            string warning = !body.UnlimitedPropellant && body.FuelMassKilograms <= 0
                ? "Fuel empty. Thrust unavailable."
                : node != null && node.insufficientPropellant ? "Low fuel. Burn will cut off early." : "";
            string message = body.MissionEngineLocked ? "Engine and propellant are fixed for this mission."
                : !editable ? "Stop thrust and clear queued burns to edit."
                : validationMessage.Length > 0 ? validationMessage
                : warning.Length > 0 ? ""
                : body.UnlimitedPropellant ? "Fuel adds mass and stays constant during burns."
                : "Burns consume fuel. Available \u0394v is an ideal estimate.";
            refs.engineStatusText.text = warning.Length > 0
                ? $"<color=#FFD166>{warning}</color>\n{message}"
                : validationMessage.Length > 0 ? $"<color=#FFD166>{message}</color>" : $"<color=#C2D6E3>{message}</color>";
        }
    }

    private static string Speed(double value) => value.ToString("0.###", Numbers) + " m/s";

    private static string Row(string label, string value) =>
        $"\n<color=#C2D6E3>{label}</color><pos=228>{value}";
}
