using System;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

internal sealed partial class GroundTrackMap
{
    internal CoverageMask Mask => stations.Mask;

    // A footprint illustrates the focused site's elevation rule. Other sites
    // still use their own rules for contact, forecasts and uploads.
    private int FootprintStation => stations.Count == 0 ? -1 : Math.Max(0, FocusStation);
    internal CoverageMask FootprintMask => FootprintStation < 0 ? Mask : StationRuleAt(FootprintStation).Mask;
    private bool HasLocalMinimum(int index) => index >= 0 &&
        stations.HasLocalMask(index);
    private enum ConeMode { Off, Single, Constellation }
    private ConeMode cones;
    internal bool ConeEnabled => cones != ConeMode.Off;
    internal bool ConstellationCones => cones == ConeMode.Constellation;
    internal NBody Selected => selected;
    private RectTransform panel;
    private Slider beam, minimum;
    private TMP_Text editMinimum;
    private TMP_Text beamValue, minimumValue, coneButton, outlineButton, radiusLabel;

    private Slider Range(string title, float y, int low, int high, int initial)
    {
        var rect = Box(panel, title, 0, y, 400, 48);
        rect.gameObject.AddComponent<Image>().color = Color.clear;
        Box(rect, "Rail", 0, 0, 380, 6).gameObject.AddComponent<Image>().color = FlightTheme.Line;
        var area = Box(rect, "Range", 0, 0, 380, 24);
        var fill = Box(area, "Fill", 0, 0, 0, -18);
        fill.gameObject.AddComponent<Image>().color = FlightTheme.Accent;
        var handle = Box(area, "Handle", 0, 0, 16, 4);
        var slider = rect.gameObject.AddComponent<Slider>();
        slider.targetGraphic = handle.gameObject.AddComponent<Image>();
        slider.targetGraphic.color = FlightTheme.Accent;
        slider.handleRect = handle;
        slider.fillRect = fill;
        slider.wholeNumbers = true;
        slider.minValue = low;
        slider.maxValue = high;
        slider.value = initial;
        slider.interactable = stations.Editable;
        slider.onValueChanged.AddListener(_ =>
        {
            ctx.Scenarios?.Modified();
            stations.SetMask(beam.value, minimum.value);
        });
        return slider;
    }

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

    internal TMP_Text GlobeDisplayLabel { get; private set; }
    internal Action GlobeDisplayChanged;
    private bool FlightCommunications => panel && panel.parent!=frame;
    private float nextCommsRefresh;

    internal void ToggleFlightCommunications()
    {
        if (FlightCommunications) { CloseFlightCommunications(); return; }
        if (IsOpen || Editing) return;
        panel.SetParent(root.parent,false);
        panel.anchoredPosition=new Vector2(395,65);
        panel.SetAsLastSibling();
        panel.gameObject.SetActive(true);
        nextCommsRefresh=0;
        TickFlightCommunications(true);
    }

    internal void CloseFlightCommunications()
    {
        if (!FlightCommunications) return;
        panel.gameObject.SetActive(false);
        panel.SetParent(frame,false);
        panel.anchoredPosition=new Vector2(-522,66);
    }

    internal void TickFlightCommunications(bool available)
    {
        if (!FlightCommunications) return;
        var body=ctx.CameraTracker.CurrentBody;
        var earth=ctx.BodyService.CentralBody;
        if (!available || !body || !earth || body==earth)
        {
            CloseFlightCommunications();
            return;
        }
        if (Time.unscaledTime<nextCommsRefresh) return;
        nextCommsRefresh=Time.unscaledTime+.1f;
        float distance = (float)(earth.radius + Wgs84.Height(body.state.position - earth.state.position, earth.radius));
        RefreshCommsLabels(distance, earth.radius, FootprintMask);
    }

    private void BuildCommunications()
    {
        Button("Communications", 275, 531, 178, () =>
        {
            CloseSurvey();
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
        panel = Box(frame, "Communications settings", -522, 66, 460, 674);
        panel.gameObject.AddComponent<Image>().color = FlightTheme.Surface;
        Text(panel, Cyan + "COMMUNICATIONS</color>    /    All satellites", 0, 254, 400, 23);
        beamValue = Text(panel, "", 0, 187, 400, 22);
        beam = Range("Beam width", 146, 1, 180, 180);
        minimumValue = Text(panel, "", 0, 87, 400, 22);
        minimum = Range("Minimum elevation", 46, 0, 89, 0);
        editMinimum = Button("Edit in Network", 0, 41, 400, EditStationMinimum, panel);
        editMinimum.richText = false;
        editMinimum.transform.parent.gameObject.SetActive(false);
        radiusLabel = Text(panel, "", 0, -24, 410, 20);
        coneButton = Button("Globe cone", 0, -105, 400, CycleCones, panel);
        outlineButton = Button("Map outlines", 0, -170, 400, () =>
        {
            plot.ShowBeam = !plot.ShowBeam;
            coverage = 1;
            nextRefresh = 0;
        }, panel);
        GlobeDisplayLabel=Button("Globe display",0,-234,400,()=>GlobeDisplayChanged?.Invoke(),panel);
        Button("Reset", -105, -300, 190, () =>
        {
            ctx.Scenarios?.Modified();
            if (stations.Editable)
            {
                beam.value = 180;
                if (!HasLocalMinimum(FootprintStation)) minimum.value = 0;
            }
            cones = ConeMode.Off;
            plot.ShowBeam = false;
            nextRefresh = 0;
        }, panel);
        Button("Done", 105, -300, 190, () =>
        {
            if (FlightCommunications) CloseFlightCommunications();
            else panel.gameObject.SetActive(false);
        }, panel);
        panel.gameObject.SetActive(false);
    }

    private void EditStationMinimum()
    {
        if (ctx.TimeController.IsPlanningHeld) return;
        bool fromFlight = FlightCommunications;
        if (fromFlight) Toggle();
        if (!IsOpen) return;
        OpenNetwork();
        if (network == null) return;
        network.OnReturn = () =>
        {
            if (fromFlight)
            {
                Toggle();
                ToggleFlightCommunications();
            }
            else panel.gameObject.SetActive(true);
        };
    }

    private void RefreshCommunications()
    {
        if (panel.gameObject.activeSelf)
            RefreshCommsLabels(plot.Caps[plot.Selected].magnitude, plot.Radius, plot.Mask);
    }

    private void RefreshCommsLabels(float distance, float radius, CoverageMask footprint)
    {
        double Reach(float limit) => distance <= radius ? 0 :
            Math.Acos(Math.Min(1, limit / (double)distance)) * radius * SimulationUnits.KilometersPerUnit;
        beamValue.text = $"Antenna beamwidth    {Cyan}{beam.value:F0}\u00b0</color>   /   Full angle";
        int focus = FootprintStation;
        bool locked = HasLocalMinimum(focus);
        minimum.gameObject.SetActive(!locked);
        editMinimum.transform.parent.gameObject.SetActive(locked && stations.Editable);
        if (locked)
        {
            minimumValue.text = $"Minimum elevation    {Cyan}{footprint.Elevation:0.##}°</color>    /    Locked";
            editMinimum.text = $"Edit in Network    /    {stations.Name(focus)}";
        }
        else
        {
            int inherited = stations.Count;
            for (int i = 0; i < stations.Count; i++)
                if (HasLocalMinimum(i)) inherited--;
            string scope = inherited == stations.Count ? "" : $"    /    {inherited} of {stations.Count} stations";
            minimumValue.text = $"Global minimum elevation    {Cyan}{minimum.value:F0}°</color>{scope}";
        }
        float beamLimit = footprint.Beam(distance, radius);
        float linkLimit = footprint.Limit(distance, radius);
        radiusLabel.text = $"Selected satellite   /   Ground radius\n{Cyan}Beam  {Reach(beamLimit):N0} km</color>     <color=#FFCD73>Link  {Reach(linkLimit):N0} km</color>";
        string shortcut = FlightCommunications ? "   [C]" : "";
        coneButton.text = (cones switch
        {
            ConeMode.Single => "3D cones   /   Single satellite",
            ConeMode.Constellation => "3D cones   /   Constellation",
            _ => "3D cones   /   Off"
        }) + shortcut;
        outlineButton.text = plot.ShowBeam ? "Map   /   Hide beam outline" : "Map   /   Show beam outline";
    }
}
