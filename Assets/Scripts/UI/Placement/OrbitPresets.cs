using System;
using System.Globalization;
using System.Linq;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

internal static class OrbitPresets
{
    internal static void Build(UIReferences ui, double radius, double mu, Action openSunSync)
    {
        var fields = ui.placement;
        var picker = UnityEngine.Object.Instantiate(ui.engine.enginePresetDropdown, fields.placeKeplerPanel.transform);
        picker.name = "Orbit presets";
        // Engine editing can be locked when no spacecraft is selected.
        picker.interactable = true;
        var rect = (RectTransform)picker.transform;
        rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(.5f, .5f);
        FlightPanelStyle.Place(picker, -106.5f, -271, 222, 46);
        var font = fields.placeKeplerObjectButton.GetComponentInChildren<TMP_Text>(true).font;
        FlightPanelStyle.Dropdown(picker, font);
        picker.itemText.font = font;
        picker.itemText.richText = true;
        picker.itemText.textWrappingMode = TextWrappingModes.NoWrap;

        // The control is an action menu. Keep it reusable after manual edits and canceled calculations.
        var caption = picker.captionText;
        picker.captionText = null;
        picker.placeholder = caption;
        caption.text = picker.name;
        var choices = Choices(fields, radius, mu, openSunSync);
        picker.ClearOptions();
        picker.AddOptions(choices.Select(c => $"{c.Label}<pos=196><color=#9ADAEA>{c.Detail}</color>").ToList());
        picker.onValueChanged.AddListener(index =>
        {
            if (index < 0) return;
            picker.SetValueWithoutNotify(-1);
            choices[index].Apply();
        });

        // Open upward across the two columns, leaving the placement button visible.
        var popup = picker.template;
        popup.anchorMin = popup.anchorMax = Vector2.up;
        popup.pivot = Vector2.zero;
        popup.anchoredPosition = new Vector2(0, 4);
        var list = popup.GetComponent<ScrollRect>();
        list.verticalScrollbar.gameObject.SetActive(false);
        list.verticalScrollbar = null;
        list.viewport.offsetMax = Vector2.zero;
        var item = (RectTransform)list.content.GetComponentInChildren<Toggle>(true).transform;
        popup.sizeDelta = new Vector2(443, list.content.rect.height + item.rect.height * (choices.Length - 1));
    }

    internal static (string Label, string Detail, Action Apply)[] Choices(
        UIReferences.Placement fields, double radius, double mu, Action openSunSync)
    {
        // Match the simulated Earth's rotation and the same gravitational parameter used for placement.
        double rate = SimulationSky.GreenwichDegreesPerDay * Math.PI / (180 * 86400);
        double geo = Math.Pow(mu / (rate * rate), 1.0 / 3);
        double perigee = radius + 300000;
        double transferAxis = (perigee + geo) / 2;
        return new (string, string, Action)[]
        {
            ("Sun-synchronous", "Set crossing time", openSunSync),
            ("Low Earth", "400 km, 51.6°", () => Fill(radius + 400000, 51.6)),
            ("Polar", "800 km, 90°", () => Fill(radius + 800000, 90)),
            ("Medium Earth", "20,200 km, 55°", () => Fill(radius + 20200000, 55)),
            ("Geostationary", "Equatorial", () => Fill(geo, 0)),
            ("GEO transfer", "300 km perigee", () => Fill(transferAxis, 28.5, (geo - perigee) / (geo + perigee)))
        };

        void Fill(double axis, double inclination, double eccentricity = 0)
        {
            fields.kepADegOrMetersInputField.text = axis.ToString("0.###", CultureInfo.InvariantCulture);
            fields.kepEccInputField.text = eccentricity.ToString("0.########", CultureInfo.InvariantCulture);
            fields.kepIncDegInputField.text = inclination.ToString(CultureInfo.InvariantCulture);
            fields.kepRAANDegInputField.text = "0";
            fields.kepArgPDegInputField.text = "0";
            fields.kepTrueAnomDegInputField.text = "0";
        }
    }
}
