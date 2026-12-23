using System;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

// A circular nadir beam and a uniform station elevation mask on a spherical planet.
internal readonly struct CoverageMask
{
    private readonly double sinBeam, cosBeam, sinElevation, cosElevation;

    internal CoverageMask(float fullWidth, float elevation)
    {
        double half = fullWidth * Math.PI / 360;
        sinBeam = Math.Sin(half);
        cosBeam = Math.Cos(half);
        sinElevation = Math.Sin(elevation * Math.PI / 180);
        cosElevation = Math.Cos(elevation * Math.PI / 180);
    }

    // Compare satellite dot stationUp with distance * cos(geocentric coverage angle).
    // A beam wider than the apparent disc stops at the geometric horizon.
    internal float Beam(float distance, float radius)
    {
        double x = distance * sinBeam / radius;
        if (x >= 1 || distance <= radius) return radius;
        return (float)(distance * (cosBeam * Math.Sqrt(1 - x * x) + x * sinBeam));
    }

    internal float Limit(float distance, float radius)
    {
        float beam = Beam(distance, radius);
        if (sinElevation == 0 || distance <= radius) return beam;
        double adjacent = radius * cosElevation;
        double elevation = adjacent * cosElevation + sinElevation *
            Math.Sqrt((double)distance * distance - adjacent * adjacent);
        return Math.Max(beam, (float)elevation);
    }
}

internal sealed partial class GroundTrackMap
{
    internal CoverageMask Mask { get; private set; } = new(180, 0);
    private enum ConeMode { Off, Single, Constellation }
    private ConeMode cones;
    internal bool ConeEnabled => cones != ConeMode.Off;
    internal bool ConstellationCones => cones == ConeMode.Constellation;
    internal NBody Selected => selected;
    private RectTransform panel;
    private Slider beam, minimum;
    private TMP_Text beamValue, minimumValue, coneButton, outlineButton, radiusLabel;

    private Slider Range(string title, float y, int low, int high, int initial)
    {
        var rect = Box(panel, title, 0, y, 400, 48);
        rect.gameObject.AddComponent<Image>().color = Color.clear;
        Box(rect, "Rail", 0, 0, 380, 6).gameObject.AddComponent<Image>().color = new Color32(51, 84, 105, 255);
        var area = Box(rect, "Range", 0, 0, 380, 24);
        var fill = Box(area, "Fill", 0, 0, 0, -18);
        fill.gameObject.AddComponent<Image>().color = new Color32(44, 190, 229, 255);
        var handle = Box(area, "Handle", 0, 0, 16, 4);
        var slider = rect.gameObject.AddComponent<Slider>();
        slider.targetGraphic = handle.gameObject.AddComponent<Image>();
        slider.handleRect = handle;
        slider.fillRect = fill;
        slider.wholeNumbers = true;
        slider.minValue = low;
        slider.maxValue = high;
        slider.value = initial;
        slider.onValueChanged.AddListener(_ =>
        {
            ctx.Scenarios?.Modified();
            Mask = new CoverageMask(beam.value, minimum.value);
            nextRefresh = 0;
        });
        return slider;
    }

    internal string ConeCaption => cones switch
    {
        ConeMode.Single => "Cones: Single  [C]",
        ConeMode.Constellation => "Cones: Constellation  [C]",
        _ => "Cones: Off  [C]"
    };

    internal void CycleCones()
    {
        ctx.Scenarios?.Modified();
        cones = cones switch
        {
            ConeMode.Off => ConeMode.Single,
            ConeMode.Single => ConeMode.Constellation,
            _ => ConeMode.Off
        };
        nextRefresh = 0;
    }

    private void BuildCommunications()
    {
        Button("Communications", 67, 531, 202, () =>
        {
            CloseAnalysis();
            panel.gameObject.SetActive(!panel.gameObject.activeSelf);
            if (panel.gameObject.activeSelf && plot.Selected >= 0 && plot.Selected < plot.Positions.Count)
            {
                // Choose a side once so the controls never move during a drag.
                float x = GroundTrackPlot.Project(plot.Positions[plot.Selected]).x;
                panel.anchoredPosition = new Vector2(x < 0 ? 522 : -522, 66);
            }
            nextRefresh = 0;
        });
        panel = Box(frame, "Communications settings", -522, 66, 460, 604);
        panel.gameObject.AddComponent<Image>().color = new Color32(5, 22, 38, 255);
        Text(panel, Cyan + "COMMUNICATIONS</color>    /    All satellites", 0, 254, 400, 23);
        beamValue = Text(panel, "", 0, 187, 400, 22);
        beam = Range("Beam width", 146, 1, 180, 180);
        minimumValue = Text(panel, "", 0, 87, 400, 22);
        minimum = Range("Minimum elevation", 46, 0, 89, 0);
        radiusLabel = Text(panel, "", 0, -24, 410, 20);
        coneButton = Button("Globe cone", 0, -105, 400, CycleCones, panel);
        outlineButton = Button("Map outlines", 0, -170, 400, () =>
        {
            plot.ShowBeam = !plot.ShowBeam;
            coverage = 1;
            nextRefresh = 0;
        }, panel);
        Button("Reset", -105, -250, 190, () =>
        {
            beam.value = 180;
            minimum.value = 0;
            cones = ConeMode.Off;
            plot.ShowBeam = false;
            nextRefresh = 0;
        }, panel);
        Button("Done", 105, -250, 190, () => panel.gameObject.SetActive(false), panel);
        panel.gameObject.SetActive(false);
    }

    private void RefreshCommunications()
    {
        float distance = plot.Positions[plot.Selected].magnitude;
        plot.BeamLimit = Mask.Beam(distance, plot.Radius);
        if (!panel.gameObject.activeSelf) return;
        double Reach(float limit) => distance <= plot.Radius ? 0 :
            Math.Acos(Math.Min(1, limit / (double)distance)) * plot.Radius * SimulationUnits.KilometersPerUnit;
        beamValue.text = $"Antenna beamwidth    {Cyan}{beam.value:F0}\u00b0</color>   /   Full angle";
        minimumValue.text = $"Minimum station elevation    {Cyan}{minimum.value:F0}\u00b0</color>";
        radiusLabel.text = $"Selected satellite   /   Ground radius\n{Cyan}Beam  {Reach(plot.BeamLimit):N0} km</color>     <color=#FFCD73>Link  {Reach(plot.Limits[plot.Selected]):N0} km</color>";
        coneButton.text = cones switch
        {
            ConeMode.Single => "3D cones   /   Single satellite",
            ConeMode.Constellation => "3D cones   /   Constellation",
            _ => "3D cones   /   Off"
        };
        outlineButton.text = plot.ShowBeam ? "Hide extra antenna beam outline" : "Show antenna beam beyond link range";
    }
}
