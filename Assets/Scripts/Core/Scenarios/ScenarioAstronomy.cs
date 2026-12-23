using System;
using System.Globalization;
using TMPro;
using UnityEngine;

public sealed partial class ScenarioMenu
{
    private const string UtcFormat = "yyyy-MM-dd HH:mm:ss";
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
    private TMP_Text utcLabel;
    private long lastSecond = -1;
    private float nextUtcRefresh;

    private string UtcText() => ctx.Sky.Utc.ToString(UtcFormat, Invariant) + " UTC";

    private void BuildAstronomyControls()
    {
        var refs = ctx.UIRoot.References;
        utcLabel = Label(refs.timeControls.timeSlider.transform, UtcText(), 16, -39, 300, 24, 17, true);
        utcLabel.color = new Color32(154, 218, 234, 255);
        var placement = refs.placement;
        MakeButton(placement.placeKeplerPanel.transform, "Sun-synchronous", -106, -271, 222, 46,
            () => OpenSunSync(false), teal);
        MakeButton(placement.placeConstellationPanel.transform, "Sun-synchronous", 121, -213, 222, 46,
            () => OpenSunSync(true), teal);
    }

    private void RefreshUtcLabel()
    {
        if (!utcLabel || Time.unscaledTime < nextUtcRefresh) return;
        nextUtcRefresh = Time.unscaledTime + .1f;
        long second = ctx.Sky.Utc.Ticks / TimeSpan.TicksPerSecond;
        if (second == lastSecond) return;
        lastSecond = second;
        utcLabel.text = UtcText();
    }

    private void AstronomyPage()
    {
        var sky = ctx.Sky;
        Page("Earth & Sun", "Simulation time    /    " + UtcText(),
            "Set the UTC date at this instant. Existing satellites stay in their inertial positions. " +
            "The clock follows simulation speed and stops when paused.\n\n" +
            "With alignment off, Earth keeps spinning from its current orientation. " +
            "With dynamic lighting off, the original scene light is used.", PhysicsPage);
        void Apply(DateTime utc, bool align, bool dynamicSun)
        {
            sky.Set(utc, align, dynamicSun);
            ctx.UIRoot.InvalidateForecast();
            Modified();
            AstronomyPage();
        }
        Option("Sync to current UTC and align Earth & Sun", () => Apply(DateTime.UtcNow, true, true));
        Label(content, "Custom UTC     /     YYYY-MM-DD HH:MM:SS", 0, Y(), 690, 40, 20);
        var input = TextEntry("UTC", sky.Utc.ToString(UtcFormat, Invariant));
        Option("Apply custom UTC and align Earth & Sun", () =>
        {
            if (!DateTime.TryParseExact(input.text.Trim(), UtcFormat, Invariant,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var date) ||
                date.Year < 1800 || date.Year > 2200)
            {
                details.text = "Enter a valid UTC date from 1800 through 2200, for example 2026-06-21 12:00:00.";
                return;
            }
            Apply(date, true, true);
        });
        Option("Sidereal alignment     /     " + (sky.Sidereal ? "On" : "Off"),
            () => Apply(sky.Utc, !sky.Sidereal, sky.DynamicSun));
        Option("Dynamic sunlight     /     " + (sky.DynamicSun ? "On" : "Off"),
            () => Apply(sky.Utc, sky.Sidereal, !sky.DynamicSun));
        Option("Back", PhysicsPage);
    }

    private void OpenSunSync(bool constellation)
    {
        if (!CanEnter()) return;
        Enter();
        var fields = ctx.UIRoot.References.placement;
        var axis = constellation ? fields.constellationSemiMajorAxisInputField : fields.kepADegOrMetersInputField;
        var eccentricity = constellation ? fields.constellationEccInputField : fields.kepEccInputField;
        var inclination = constellation ? fields.constellationIncDegInputField : fields.kepIncDegInputField;
        var node = constellation ? fields.constellationRAANStartDegInputField : fields.kepRAANDegInputField;
        var sky = ctx.Sky;
        Page("Sun-synchronous orbit", UtcText() + (constellation ? "    /    First plane" : "    /    Kepler"),
            "Uses the semi-major axis and eccentricity in your form. Empty fields default to a circular 600 km orbit. " +
            "The calculated inclination targets mean J2 drift. RAAN sets the northbound crossing time." +
            (constellation ? " Other planes retain their RAAN spacing." : "") +
            (ctx.EnableJ2 ? "" : "\nJ2 is off. Enable it in Physics for orbital precession.") +
            (sky.DynamicSun ? "" : "\nDynamic sunlight is off. The calculation uses the astronomical Sun."), Close);
        Label(content, "Local mean solar time at ascending node    /    HH:MM", 0, Y(), 690, 46, 21);
        var time = TextEntry("LTAN", "06:00");
        Pair("06:00    Dawn", () => time.text = "06:00", "18:00    Dusk", () => time.text = "18:00");
        Pair("10:30    Morning", () => time.text = "10:30", "13:30    Afternoon", () => time.text = "13:30");
        var result = Label(content, "", 0, Y(), 690, 54, 21, true);
        result.color = new Color32(102, 225, 234, 255);
        double a = PhysicsConstants.EarthRadiusMeters + 600000, e = 0, inc = 0, raan = 0;
        bool blankAxis = string.IsNullOrWhiteSpace(axis.text);
        bool blankEcc = string.IsNullOrWhiteSpace(eccentricity.text);
        bool Calculate()
        {
            if (!DateTime.TryParseExact(time.text.Trim(), "HH:mm", Invariant, DateTimeStyles.None, out var ltan))
            {
                result.text = "Enter a time from 00:00 to 23:59.";
                return false;
            }
            if ((!blankAxis && !PlacementValidators.TryGetDouble(axis, out a)) ||
                (!blankEcc && !PlacementValidators.TryGetDouble(eccentricity, out e)) ||
                !PlacementSafety.TryValidateOrbit(a, e, PhysicsConstants.EarthRadiusMeters, SimulationUnits.MetersPerUnit, out _) ||
                !SimulationSky.TryInclination(a, e, out inc))
            {
                result.text = "Check the orbit. No valid Sun-synchronous solution for these inputs.";
                return false;
            }
            raan = SimulationSky.NodeLongitude(sky.Utc, ltan.TimeOfDay.TotalHours);
            result.text = $"Inclination    {inc:F4}°         /         RAAN    {raan:F4}°";
            return true;
        }
        var apply = Option("Apply to placement", () =>
        {
            if (!Calculate()) return;
            if (blankAxis) axis.text = a.ToString("F0", Invariant);
            if (blankEcc) eccentricity.text = "0";
            inclination.text = inc.ToString("F6", Invariant);
            node.text = raan.ToString("F6", Invariant);
            Close();
        });
        apply.interactable = Calculate();
        time.onValueChanged.AddListener(_ => apply.interactable = Calculate());
        Option("Cancel", Close);
    }
}
