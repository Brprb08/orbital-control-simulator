using UnityEngine;
using TMPro;

public class OrbitPreviewUI : MonoBehaviour
{
    [Header("Preview Orbit Readout (Optional)")]
    public TMP_Text previewHeading;
    public TMP_Text previewPeriapsisLabel;
    public TMP_Text previewApoapsisLabel;
    public TMP_Text previewPeriodLabel;
    public TMP_Text previewInclinationLabel;
    public TMP_Text previewEccentricityLabel;
    public TMP_Text previewCountdown;

    private double lastSecond = -1;
    private double? draftDeltaV;

    [SerializeField] private RectTransform panel;

    private void Awake() => Clear();

    public void Show(OrbitalParameters before, OrbitalParameters after, float radius,
        double? fuelLimitSeconds = null, bool queued = false, double? fuelRemainingKg = null,
        double? deltaVMps = null)
    {
        if (!after.isValid)
        {
            Clear();
            return;
        }

        if (panel) UIHelpers.SetActive(panel.gameObject, true);
        if (draftDeltaV != deltaVMps) lastSecond = -1;
        draftDeltaV = queued ? null : deltaVMps;
        if (queued && previewCountdown)
        {
            previewCountdown.text = fuelRemainingKg is double kg
                ? $"<color=#67D5F0>Fuel left</color><pos=124>{kg:N2} kg"
                : string.Empty;
            lastSecond = -1;
        }

        bool bound = after.orbitalPeriod > 0;
        bool wasBound = before.isValid && before.orbitalPeriod > 0;
        if (previewHeading != null)
            previewHeading.text = fuelLimitSeconds.HasValue
                ? $"<b><color=#FF978D>FUEL EMPTY AT {fuelLimitSeconds.Value:0.00} s</color><pos=272>CHANGE</b>"
                : queued ? "<b><color=#67D5F0>FINAL ORBIT</color><pos=272>LAST BURN Δ</b>"
                : "<b><color=#FFC166>AFTER BURN</color><pos=272>CHANGE</b>";

        Altitude(previewPeriapsisLabel, "Perigee", after.perigeeRadius, before.perigeeRadius, before.isValid);
        if (bound)
            Altitude(previewApoapsisLabel, "Apogee", after.apogeeRadius, before.apogeeRadius, wasBound);
        else if (previewApoapsisLabel != null)
            previewApoapsisLabel.text = "Escape trajectory";

        if (previewInclinationLabel != null)
            previewInclinationLabel.text = Row("Inclination", $"{after.inclination:0.00}\u00b0",
                before.isValid ? Change(after.inclination - before.inclination, "\u00b0") : "");
        if (previewEccentricityLabel != null)
            previewEccentricityLabel.text = Row("Eccentricity", $"{after.eccentricity:0.00000}",
                before.isValid ? (after.eccentricity - before.eccentricity).ToString("+0.00000;-0.00000;—") : "");
        if (previewPeriodLabel != null)
            previewPeriodLabel.text = bound ? Row("Period", after.orbitalPeriod < 86400
                    ? $"{after.orbitalPeriod:N1} s" : Duration(after.orbitalPeriod),
                wasBound ? Change(after.orbitalPeriod - before.orbitalPeriod, " s") : "") : "";

        void Altitude(TMP_Text label, string name, float next, float previous, bool compare)
        {
            if (label == null) return;
            float km = (float)OrbitalCalculations.RadialAltitudeKm(next, radius);
            float delta = (next - previous) * SimulationUnits.KilometersPerUnit;
            label.text = Row(name, Distance(km), compare ? Change(delta, " km") : "");
        }
    }

    private static string Row(string name, string value, string change) =>
        $"{name}<pos=124>{value}<pos=272><color=#A6BBCF>{change}</color>";

    private static string Distance(float km) => km >= 1000000
        ? $"{km / 1000000:0.###}M km" : Mathf.Abs(km) < 10000 ? $"{km:N1} km" : $"{km:N0} km";

    private static string Duration(float seconds)
    {
        if (seconds >= 86400 * 10) return $"{seconds / 86400:0.##} d";
        if (seconds >= 3600) return $"{(int)(seconds / 3600)}h {(int)(seconds / 60) % 60:00}m";
        return $"{(int)(seconds / 60)}m {(int)seconds % 60:00}s";
    }

    private static string Change(float value, string unit)
    {
        float amount = Mathf.Abs(value);
        if (unit == "\u00b0") return value.ToString("+0.00°;-0.00°;—");
        if (amount < .05f) return "\u2014";
        string sign = value > 0 ? "+" : "-";
        if (unit == " s" && amount >= 60) return sign + Duration(amount);
        if (unit == " km" && amount >= 100) return sign + Distance(amount);
        return sign + amount.ToString("0.#") + unit;
    }

    public void UpdateCountdown(double seconds)
    {
        if (previewCountdown == null || !double.IsFinite(seconds)) return;
        double remaining = System.Math.Max(0, UIHelpers.BurnCountdown(seconds));
        if (remaining == lastSecond) return;
        lastSecond = remaining;
        string cost = draftDeltaV is double dv
            ? dv < 10000 ? $"<pos=272>Δv {dv:0.00} m/s" : $"<pos=272>Δv {dv / 1000:0.00} km/s"
            : string.Empty;
        previewCountdown.text = $"<color=#67D5F0>Ignition in</color><pos=124>{UIHelpers.FormatCountdown(remaining)}{cost}";
    }

    public void Clear()
    {
        if (panel) UIHelpers.SetActive(panel.gameObject, false);
        lastSecond = -1;
        draftDeltaV = null;
        if (previewHeading != null) previewHeading.text = "";
        if (previewPeriapsisLabel != null) previewPeriapsisLabel.text = "";
        if (previewApoapsisLabel != null) previewApoapsisLabel.text = "";
        if (previewPeriodLabel != null) previewPeriodLabel.text = "";
        if (previewInclinationLabel != null) previewInclinationLabel.text = "";
        if (previewEccentricityLabel != null) previewEccentricityLabel.text = "";
        if (previewCountdown != null) previewCountdown.text = "";
    }
}
