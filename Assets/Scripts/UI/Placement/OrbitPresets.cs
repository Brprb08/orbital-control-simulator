using System;
using System.Globalization;
using System.Linq;

internal static class OrbitPresets
{
    internal static void Bind(UIReferences.Placement fields, double radius, double mu, Action openSunSync)
    {
        var picker = fields.orbitPresets;
        if (!picker) return;
        var choices = Choices(fields, radius, mu, openSunSync);
        picker.ClearOptions();
        picker.AddOptions(choices.Select(c => $"{c.Label}<pos=196><color=#9ADAEA>{c.Detail}</color>").ToList());
        // Keep the menu reusable after manual edits and canceled calculations.
        picker.SetValueWithoutNotify(-1);
        picker.onValueChanged.AddListener(index =>
        {
            if (index < 0) return;
            picker.SetValueWithoutNotify(-1);
            choices[index].Apply();
        });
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
