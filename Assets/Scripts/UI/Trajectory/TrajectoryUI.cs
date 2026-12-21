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
        float timeToApogee)
    {
        // Open orbits use a negative apogee and zero placeholders for unavailable elements.
        bool escape = orbitalPeriod <= 0 && apogee < 0;
        if (escape && refs.apogeeText) refs.apogeeText.text = "Apogee: Escape";
        else SetText(refs.apogeeText, "Apogee", apogee);
        SetText(refs.perigeeText, "Perigee", perigee);
        SetText(refs.eccentricityText, "Eccentricity", eccentricity, "", "F3");
        SetText(refs.inclinationText, "Inclination", inclination, "°", "F1");
        SetText(refs.raanText, "RAAN", raan, "°", "F1");
        if (escape)
        {
            if (refs.semiMajorAxisText) refs.semiMajorAxisText.text = "Semi-Major Axis: N/A";
            if (refs.orbitalPeriodText) refs.orbitalPeriodText.text = "Orbital Period: N/A";
            if (refs.meanAnomalyText) refs.meanAnomalyText.text = "Mean Anomaly: N/A";
            if (refs.timeToPerigeeText) refs.timeToPerigeeText.text = "Time to Perigee: N/A";
            if (refs.timeToApogeeText) refs.timeToApogeeText.text = "Time to Apogee: N/A";
            return;
        }
        SetText(refs.semiMajorAxisText, "Semi-Major Axis", semiMajorAxis * SimulationUnits.KilometersPerUnit);
        SetText(refs.orbitalPeriodText, "Orbital Period", orbitalPeriod, "s");
        SetText(refs.meanAnomalyText, "Mean Anomaly", meanAnomaly, "rad", "F2");

        var (valPeri, unitPeri) = TimeFormatUtils.GetBestTimeUnit(timeToPerigee);
        var (valApo, unitApo) = TimeFormatUtils.GetBestTimeUnit(timeToApogee);

        SetText(refs.timeToPerigeeText, "Time to Perigee", valPeri, unitPeri, "F2");
        SetText(refs.timeToApogeeText, "Time to Apogee", valApo, unitApo, "F2");
    }

    private void OnClearPreManeuverPressed()
    {
        ClearPreManeuverClicked?.Invoke();
    }

    private void SetText(TextMeshProUGUI textElement, string label, float value, string unit = "km", string format = "F0")
    {
        if (textElement != null)
            textElement.text = value >= 0 ? $"{label}: {value.ToString(format)} {unit}".Trim() : string.Empty;
    }
}
