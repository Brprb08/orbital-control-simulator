using System;
using TMPro;
using UnityEngine;

public sealed class ManualOrbitReadout
{
    private const string UnavailableText = "--";

    private readonly References refs;
    private (double mass, Vector3 center, Vector3 position, Vector3 velocity)? lastInputs;
    private OrbitalParameters orbit;

    public ManualOrbitReadout(References refs)
    {
        this.refs = refs ?? new References();
    }

    public void SetVisible(bool visible)
    {
        if (refs.Panel != null && refs.Panel.activeSelf != visible)
            refs.Panel.SetActive(visible);
    }

    public string Refresh(GameObject pendingBody, Vector3 currentVelocity, NBody centralBody, float kilometersPerUnit,
        float craftRadius = SatelliteSizing.DefaultPhysicalRadiusMeters / SimulationUnits.MetersPerUnit)
    {
        if (pendingBody == null || centralBody == null || !(centralBody.TotalMassKilograms > 0.0) ||
            currentVelocity.sqrMagnitude <= 1e-12f)
        {
            Clear();
            return null;
        }

        var inputs = (mass: centralBody.TotalMassKilograms, center: centralBody.transform.position,
            position: pendingBody.transform.position, velocity: currentVelocity);
        if (!lastInputs.HasValue || !lastInputs.Value.Equals(inputs))
        {
            orbit = OrbitalCalculations.CalculateOrbitalParameters(
                inputs.mass, inputs.center.ToDouble3(), inputs.position.ToDouble3(), inputs.velocity.ToDouble3());
            lastInputs = inputs;
        }

        if (!orbit.isValid)
        {
            Clear();
            return null;
        }

        float centralRadius = (float)centralBody.radius;
        float perigeeKm = (float)OrbitalCalculations.RadialAltitudeKm(orbit.perigeeRadius, centralRadius, kilometersPerUnit);
        float? apogeeKm = orbit.apogeeRadius >= 0f
            ? (float)OrbitalCalculations.RadialAltitudeKm(orbit.apogeeRadius, centralRadius, kilometersPerUnit)
            : null;
        float? semiMajorKm = orbit.semiMajorAxis > 0f ? orbit.semiMajorAxis * kilometersPerUnit : null;
        float? periodSeconds = orbit.orbitalPeriod > 0f ? orbit.orbitalPeriod : null;
        float? timeToApogeeSeconds = orbit.timeToApogee > 0f ? orbit.timeToApogee : null;

        SetOrbitText(refs.PerigeeText, "Perigee", perigeeKm, "km", "F1");
        SetOrbitText(refs.ApogeeText, "Apogee", apogeeKm, "km", "F1");
        SetOrbitText(refs.InclinationText, "Inclination", orbit.inclination, "\u00b0", "F1");
        SetOrbitText(refs.EccentricityText, "Ecc", orbit.eccentricity, string.Empty, "F4");
        SetOrbitText(refs.SemiMajorAxisText, "Semi-major axis", semiMajorKm, "km", "F1");
        SetOrbitText(refs.OrbitalPeriodText, "Period", periodSeconds, "s", "F1");
        bool inclined = OrbitalCalculations.HasAscendingNode(orbit.inclination);
        bool apsides = !orbit.isCircular && apogeeKm.HasValue;
        string phase = !orbit.isCircular ? "True anomaly" : inclined ? "Arg. of latitude" : "True longitude";
        SetOrbitText(refs.RaanText, "RAAN", inclined ? orbit.RAAN : null, "\u00b0", "F1");
        SetOrbitText(refs.TrueAnomalyText, phase, orbit.trueAnomaly * Mathf.Rad2Deg, "\u00b0", "F1");
        SetOrbitText(refs.TimeToPerigeeText, "Time to perigee", apsides ? orbit.timeToPerigee : null, "s", "F1");
        SetOrbitText(refs.TimeToApogeeText, "Time to apogee", apsides ? timeToApogeeSeconds : null, "s", "F1");
        return currentVelocity.sqrMagnitude > SimulationLimits.MinPlacementSpeedSquared
            ? BuildLaunchPreviewText(orbit, inputs.position - inputs.center, currentVelocity, centralRadius, craftRadius)
            : null;
    }

    private static string BuildLaunchPreviewText(OrbitalParameters orbit, Vector3 offset, Vector3 velocity,
        float radius, float craftRadius)
    {
        bool open = orbit.apogeeRadius < 0f;
        if (Wgs84.Inside(offset.ToDouble3(), radius, craftRadius))
            return "<color=#FF916E>Spacecraft touches Earth</color>\nChoose a higher launch point.";
        if (open && Vector3.Dot(offset, velocity) >= 0)
            return "<color=#FFD166>Escape orbit</color>\nOutbound with no future perigee.";
        if (Wgs84.Inside(orbit.perigeePosition.ToDouble3(), radius, craftRadius))
            return "<color=#FF916E>Path intersects Earth</color>\nCheck your speed and direction.";
        if (orbit.perigeeRadius <= radius + craftRadius)
            return "<color=#FFD166>Possible surface contact</color>\nCheck clearance along the path.";
        if (open)
            return "<color=#FFD166>Inbound escape orbit</color>\nNo apogee or orbital period.";
        string shape = orbit.eccentricity < 0.05f ? "Near-circular orbit" : "Elliptical orbit";
        return $"<color=#60E8CD>{shape}</color>\nSet Velocity to launch and track.";
    }

    public void Clear()
    {
        lastInputs = null;
        orbit = default;
        SetTextDirect(refs.ApogeeText, $"Apogee:<pos=210>{UnavailableText}");
        SetTextDirect(refs.PerigeeText, $"Perigee:<pos=210>{UnavailableText}");
        SetTextDirect(refs.InclinationText, $"Inclination:<pos=210>{UnavailableText}");
        SetTextDirect(refs.EccentricityText, $"Ecc:<pos=210>{UnavailableText}");
        SetTextDirect(refs.SemiMajorAxisText, $"Semi-major axis:<pos=210>{UnavailableText}");
        SetTextDirect(refs.OrbitalPeriodText, $"Period:<pos=210>{UnavailableText}");
        SetTextDirect(refs.RaanText, $"RAAN:<pos=210>{UnavailableText}");
        SetTextDirect(refs.TrueAnomalyText, $"True anomaly:<pos=210>{UnavailableText}");
        SetTextDirect(refs.TimeToPerigeeText, $"Time to perigee:<pos=210>{UnavailableText}");
        SetTextDirect(refs.TimeToApogeeText, $"Time to apogee:<pos=210>{UnavailableText}");
    }

    private static void SetOrbitText(
        TextMeshProUGUI text,
        string label,
        float? value,
        string unit,
        string format)
    {
        if (text == null)
            return;

        if (!value.HasValue || !float.IsFinite(value.Value))
        {
            text.text = $"{label}:<pos=210>{UnavailableText}";
            return;
        }

        string suffix = unit == "km" ? " km" : unit;
        string display = unit == "s"
            ? value.Value >= 864000 ? $"{value.Value / 86400:0.##} days" : UIHelpers.FormatCountdown(Math.Ceiling(value.Value))
            : value.Value.ToString(format) + suffix;
        text.text = $"{label}:<pos=210>{display}";
    }

    private static void SetTextDirect(TextMeshProUGUI text, string value)
    {
        if (text != null)
            text.text = value;
    }

    [Serializable]
    public sealed class References
    {
        [SerializeField] private GameObject panel;
        [SerializeField] private TextMeshProUGUI apogeeText;
        [SerializeField] private TextMeshProUGUI perigeeText;
        [SerializeField] private TextMeshProUGUI inclinationText;
        [SerializeField] private TextMeshProUGUI eccentricityText;
        [SerializeField] private TextMeshProUGUI semiMajorAxisText;
        [SerializeField] private TextMeshProUGUI orbitalPeriodText;
        [SerializeField] private TextMeshProUGUI raanText;
        [SerializeField] private TextMeshProUGUI trueAnomalyText;
        [SerializeField] private TextMeshProUGUI timeToPerigeeText;
        [SerializeField] private TextMeshProUGUI timeToApogeeText;

        public GameObject Panel => panel;
        public TextMeshProUGUI ApogeeText => apogeeText;
        public TextMeshProUGUI PerigeeText => perigeeText;
        public TextMeshProUGUI InclinationText => inclinationText;
        public TextMeshProUGUI EccentricityText => eccentricityText;
        public TextMeshProUGUI SemiMajorAxisText => semiMajorAxisText;
        public TextMeshProUGUI OrbitalPeriodText => orbitalPeriodText;
        public TextMeshProUGUI RaanText => raanText;
        public TextMeshProUGUI TrueAnomalyText => trueAnomalyText;
        public TextMeshProUGUI TimeToPerigeeText => timeToPerigeeText;
        public TextMeshProUGUI TimeToApogeeText => timeToApogeeText;
    }
}
