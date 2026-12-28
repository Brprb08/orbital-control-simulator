using System;
using TMPro;

public class TrajectoryUI
{
    private readonly UIReferences.Trajectory refs;

    public event Action ClearPreManeuverClicked;

    public TrajectoryUI(UIReferences.Trajectory refs)
    {
        this.refs = refs;
    }

    public void Initialize()
    {
        if (refs.removePreManeuverLineButton != null)
        {
            refs.removePreManeuverLineButton.onClick.RemoveListener(OnClearPreManeuverPressed);
            refs.removePreManeuverLineButton.onClick.AddListener(OnClearPreManeuverPressed);
            refs.removePreManeuverLineButton.gameObject.SetActive(false);
        }

        SetApogeePerigeePanelVisible(false);
        UpdateDeltaV(0f);
    }

    public void Dispose()
    {
        if (refs.removePreManeuverLineButton != null)
            refs.removePreManeuverLineButton.onClick.RemoveListener(OnClearPreManeuverPressed);
    }

    public void SetApogeePerigeePanelVisible(bool visible)
    {
        if (refs.apogeePerigeePanel != null)
            refs.apogeePerigeePanel.SetActive(visible);
    }

    public void SetRemovePreManeuverButtonVisible(bool visible)
    {
        if (refs.removePreManeuverLineButton != null)
            refs.removePreManeuverLineButton.gameObject.SetActive(visible);
    }

    public void UpdateDeltaV(double deltaVMetersPerSecond)
    {
        if (refs.deltaVText == null) return;

        if (deltaVMetersPerSecond != 0f)
            refs.deltaVText.text = $"DeltaV: {deltaVMetersPerSecond:F3} m/s";
        else
            refs.deltaVText.text = "";
    }

    public void UpdateOrbitUI(
        float apogee,
        float perigee,
        float semiMajorAxis,
        float eccentricity,
        float orbitalPeriod,
        float inclination,
        float raan,
        float meanAnomaly,
        float timeToPerigee,
        float timeToApogee,
        bool showApsisTimes = true)
    {
        // Open orbits use a negative apogee and zero placeholders for unavailable elements.
        bool escape = orbitalPeriod <= 0 && apogee < 0;
        if (escape && refs.apogeeText) refs.apogeeText.text = "Apogee:<pos=49%><color=#F1F8FF>Escape</color>";
        else SetText(refs.apogeeText, "Apogee <size=75%>(eq. ref.)</size>", apogee, signed: true);
        SetText(refs.perigeeText, "Perigee <size=75%>(eq. ref.)</size>", perigee, signed: true);
        SetText(refs.eccentricityText, "Eccentricity", eccentricity, "", eccentricity < .01f ? "F5" : "F3");
        SetText(refs.inclinationText, "Inclination", inclination, "°", "F1");
        if (!OrbitalCalculations.HasAscendingNode(inclination)) SetUnavailable(refs.raanText, "RAAN");
        else SetText(refs.raanText, "RAAN", raan, "°", "F1");
        if (escape)
        {
            SetUnavailable(refs.semiMajorAxisText, "Semi-Major Axis");
            SetUnavailable(refs.orbitalPeriodText, "Orbital Period");
            SetUnavailable(refs.meanAnomalyText, "Mean Anomaly");
            SetUnavailable(refs.timeToPerigeeText, "Time to Perigee");
            SetUnavailable(refs.timeToApogeeText, "Time to Apogee");
            return;
        }
        SetText(refs.semiMajorAxisText, "Semi-Major Axis", semiMajorAxis * SimulationUnits.KilometersPerUnit);
        SetText(refs.orbitalPeriodText, "Orbital Period", orbitalPeriod, "s");
        if (eccentricity < OrbitalCalculations.SmallEccentricity)
        {
            SetUnavailable(refs.meanAnomalyText, "Mean Anomaly");
            showApsisTimes = false;
        }
        else SetText(refs.meanAnomalyText, "Mean Anomaly", meanAnomaly, "rad", "F2");

        if (!showApsisTimes)
        {
            SetUnavailable(refs.timeToPerigeeText, "Time to Perigee");
            SetUnavailable(refs.timeToApogeeText, "Time to Apogee");
            return;
        }

        var (valPeri, unitPeri) = TimeFormatUtils.GetBestTimeUnit(timeToPerigee);
        var (valApo, unitApo) = TimeFormatUtils.GetBestTimeUnit(timeToApogee);

        SetText(refs.timeToPerigeeText, "Time to Perigee", valPeri, unitPeri, "F2");
        SetText(refs.timeToApogeeText, "Time to Apogee", valApo, unitApo, "F2");
    }

    private void OnClearPreManeuverPressed()
    {
        ClearPreManeuverClicked?.Invoke();
    }

    // Prediction may finish several frames after the camera changes satellites.
    internal void ClearOrbitalElements()
    {
        SetUnavailable(refs.perigeeText,"Perigee");
        SetUnavailable(refs.apogeeText,"Apogee");
        SetUnavailable(refs.inclinationText,"Inclination");
        SetUnavailable(refs.timeToPerigeeText,"Time to Perigee");
        SetUnavailable(refs.timeToApogeeText,"Time to Apogee");
        SetUnavailable(refs.semiMajorAxisText,"Semi-Major Axis");
        SetUnavailable(refs.eccentricityText,"Eccentricity");
        SetUnavailable(refs.orbitalPeriodText,"Orbital Period");
        SetUnavailable(refs.raanText,"RAAN");
        SetUnavailable(refs.meanAnomalyText,"Mean Anomaly");
    }

    private static void SetUnavailable(TextMeshProUGUI field, string label)
    {
        if (field) field.text = $"{label}:<pos=49%><color=#F1F8FF>N/A</color>";
    }

    private static void SetText(TextMeshProUGUI textElement, string label, float value, string unit = "km", string format = "F0", bool signed = false)
    {
        if (textElement != null)
            textElement.text = float.IsFinite(value) && (signed || value >= 0) ? $"{label}:<pos=49%><color=#F1F8FF>{value.ToString(format)} {unit}</color>" : string.Empty;
    }
}
