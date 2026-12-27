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
    public TMP_Text previewCountdown;

    private int lastSecond = -1;

    private RectTransform panel;

    private void Awake()
    {
        if (previewHeading && previewHeading.transform.parent is RectTransform group)
        {
            // The preview has a separate origin from the editable rows below it.
            panel = FlightPanelStyle.Background(group, "Orbit preview background");
            FlightPanelStyle.Place(panel, -595, 421, 488, 236);
            panel.GetComponent<UnityEngine.UI.Image>().raycastTarget = false;
            void Row(TMP_Text label, float y)
            {
                if (!label) return;
                FlightPanelStyle.Place(label, -595, y, 440, 30);
                label.fontSize = 19;
                label.raycastTarget = false;
            }
            Row(previewHeading, 510);
            Row(previewPeriapsisLabel, 475);
            Row(previewApoapsisLabel, 443);
            Row(previewInclinationLabel, 411);
            Row(previewPeriodLabel, 379);
            Row(previewCountdown, 335);
        }
        Clear();
    }

    public void Show(OrbitalParameters before, OrbitalParameters after, float radius, double? fuelLimitSeconds = null, bool queued = false)
    {
        if (!after.isValid)
        {
            Clear();
            return;
        }

        if (panel) UIHelpers.SetActive(panel.gameObject, true);
        if (queued && previewCountdown)
        {
            previewCountdown.text = string.Empty;
            lastSecond = -1;
        }

        bool bound = after.orbitalPeriod > 0;
        bool wasBound = before.isValid && before.orbitalPeriod > 0;
        if (previewHeading != null)
            previewHeading.text = fuelLimitSeconds.HasValue
                ? $"<b><color=#FF916E>FUEL EMPTY AT {fuelLimitSeconds.Value:0.00} s</color><pos=272>CHANGE</b>"
                : queued ? "<b><color=#74DFFF>FINAL ORBIT</color><pos=272>LAST BURN Δ</b>"
                : "<b><color=#FFD166>AFTER BURN</color><pos=272>CHANGE</b>";

        Altitude(previewPeriapsisLabel, "Perigee", after.perigeeRadius, before.perigeeRadius, before.isValid);
        if (bound)
            Altitude(previewApoapsisLabel, "Apogee", after.apogeeRadius, before.apogeeRadius, wasBound);
        else if (previewApoapsisLabel != null)
            previewApoapsisLabel.text = "Escape trajectory";

        if (previewInclinationLabel != null)
            previewInclinationLabel.text = Row("Inclination", $"{after.inclination:0.0}\u00b0",
                before.isValid ? Change(after.inclination - before.inclination, "\u00b0") : "");
        if (previewPeriodLabel != null)
            previewPeriodLabel.text = bound ? Row("Period", Duration(after.orbitalPeriod),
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
        $"{name}<pos=124>{value}<pos=272><color=#C2D6E3>{change}</color>";

    private static string Distance(float km) => km >= 1000000
        ? $"{km / 1000000:0.###}M km" : $"{km:N0} km";

    private static string Duration(float seconds)
    {
        if (seconds >= 86400 * 10) return $"{seconds / 86400:0.##} d";
        if (seconds >= 3600) return $"{(int)(seconds / 3600)}h {(int)(seconds / 60) % 60:00}m";
        return $"{(int)(seconds / 60)}m {(int)seconds % 60:00}s";
    }

    private static string Change(float value, string unit)
    {
        float amount = Mathf.Abs(value);
        if (amount < .05f) return "\u2014";
        string sign = value > 0 ? "+" : "-";
        if (unit == " s" && amount >= 60) return sign + Duration(amount);
        if (unit == " km" && amount >= 100) return sign + Distance(amount);
        return sign + amount.ToString("0.#") + unit;
    }

    public void UpdateCountdown(float seconds)
    {
        if (previewCountdown == null || !float.IsFinite(seconds)) return;
        int remaining = Mathf.Max(0, Mathf.CeilToInt(seconds));
        if (remaining == lastSecond) return;
        lastSecond = remaining;
        previewCountdown.text = $"<color=#74DFFF>Draft in</color><pos=124>{UIHelpers.FormatCountdown(remaining)}";
    }

    public void Clear()
    {
        if (panel) UIHelpers.SetActive(panel.gameObject, false);
        lastSecond = -1;
        if (previewHeading != null) previewHeading.text = "";
        if (previewPeriapsisLabel != null) previewPeriapsisLabel.text = "";
        if (previewApoapsisLabel != null) previewApoapsisLabel.text = "";
        if (previewPeriodLabel != null) previewPeriodLabel.text = "";
        if (previewInclinationLabel != null) previewInclinationLabel.text = "";
        if (previewCountdown != null) previewCountdown.text = "";
    }
}
