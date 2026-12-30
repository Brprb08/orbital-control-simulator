using TMPro;
using UnityEngine;

/// <summary>
/// Owns placement form fields: clearing input text, locking field interactivity,
/// feedback text, and tutorial field-entry hooks. It deliberately does not decide
/// which placement mode/panel is visible and does not spawn satellites.
/// </summary>
public class PlacementFieldsUI
{
    private readonly UIReferences.Placement refs;
    private readonly UIRoot uiRoot;
    private readonly TutorialController tutorialController;
    private readonly Camera mainCamera;
    private readonly GpPlacementUI gp;
    private readonly System.Func<int> constellationCapacity;
    private TMP_Text layoutHint, layoutCount;
    private RectTransform previewPanel;
    private ConstellationPreview preview;
    private TMP_Text previewTitle;
    private float previewDue = -1;
    internal System.Func<(string text, bool warning)> PreviewConstellation;
    internal bool AxisInKilometers { get; private set; }
    internal System.Collections.Generic.List<GpElements> ImportRecords() =>
        gp?.Records ?? GpImporter.Parse(TleLine1InputField.text + "\n" + TleLine2InputField.text);

    public TMP_InputField ObjectNameInputField => refs.nameInputField;
    public TMP_InputField MassInput => refs.massInputField;
    public TMP_InputField FuelMassInput => refs.fuelMassInputField;
    public TMP_InputField RadiusInput => refs.radiusInputField;
    public TMP_InputField PositionInput => refs.positionInputField;

    public TMP_InputField KepNameInputField => refs.kepNameInputField;
    public TMP_InputField KepMassInputField => refs.kepMassInputField;
    public TMP_InputField KepFuelMassInputField => refs.kepFuelMassInputField;
    public TMP_InputField KepADegOrMetersInputField => refs.kepADegOrMetersInputField;
    public TMP_InputField KepEccInputField => refs.kepEccInputField;
    public TMP_InputField KepIncDegInputField => refs.kepIncDegInputField;
    public TMP_InputField KepRAANDegInputField => refs.kepRAANDegInputField;
    public TMP_InputField KepArgPDegInputField => refs.kepArgPDegInputField;
    public TMP_InputField KepTrueAnomDegInputField => refs.kepTrueAnomDegInputField;

    public TMP_InputField TleNameInputField => refs.tleNameInputField;
    public TMP_InputField TleMassInputField => refs.tleMassInputField;
    public TMP_InputField TleFuelMassInputField => refs.tleFuelMassInputField;
    public TMP_InputField TleLine1InputField => refs.tleLine1InputField;
    public TMP_InputField TleLine2InputField => refs.tleLine2InputField;

    public TMP_InputField ConstellationNamePrefixInputField => refs.constellationNamePrefixInputField;
    public TMP_InputField ConstellationMassInputField => refs.constellationMassInputField;
    public TMP_InputField ConstellationFuelMassInputField => refs.constellationFuelMassInputField;
    public TMP_InputField ConstellationSemiMajorAxisInputField => refs.constellationSemiMajorAxisInputField;
    public TMP_InputField ConstellationEccInputField => refs.constellationEccInputField;
    public TMP_InputField ConstellationIncDegInputField => refs.constellationIncDegInputField;
    public TMP_InputField ConstellationArgPDegInputField => refs.constellationArgPDegInputField;
    public TMP_InputField ConstellationRAANStartDegInputField => refs.constellationRAANStartDegInputField;
    public TMP_InputField ConstellationRAANSpreadDegInputField => refs.constellationRAANSpreadDegInputField;
    public TMP_InputField ConstellationPlanesInputField => refs.constellationPlanesInputField;
    public TMP_InputField ConstellationSatellitesPerPlaneInputField => refs.constellationSatellitesPerPlaneInputField;
    public TMP_InputField ConstellationWalkerPhaseInputField => refs.constellationWalkerPhaseInputField;
    public TMP_InputField ConstellationTrueAnomalyOffsetDegInputField => refs.constellationTrueAnomalyOffsetDegInputField;

    public PlacementFieldsUI(UIReferences.Placement refs, UIRoot uiRoot, TutorialController tutorialController, Camera mainCamera,
        System.Func<int> constellationCapacity = null)
    {
        this.refs = refs;
        this.uiRoot = uiRoot;
        this.tutorialController = tutorialController;
        this.mainCamera = mainCamera;
        this.constellationCapacity = constellationCapacity;
        if (refs.feedbackText) refs.feedbackText.richText = false;
        UseLiteralName(refs.nameInputField);
        UseLiteralName(refs.kepNameInputField);
        UseLiteralName(refs.tleNameInputField);
        UseLiteralName(refs.tleLine1InputField);
        UseLiteralName(refs.tleLine2InputField);
        if (refs.placeTLEPanel && refs.placeTleObjectButton && refs.tleLine1InputField && refs.tleLine2InputField)
            gp = new GpPlacementUI(refs, SetFeedback);
        UseLiteralName(refs.constellationNamePrefixInputField);
        if (refs.placeConstellationPanel && refs.constellationWalkerPhaseInputField &&
            refs.constellationPlanesInputField && refs.constellationSatellitesPerPlaneInputField)
            BindConstellationCard();
    }

    private void BindConstellationCard()
    {
        var panel = refs.placeConstellationPanel.transform;
        layoutCount = refs.layoutCount;
        layoutHint = refs.layoutHint;
        if (!layoutCount || !layoutHint) return;
        var axis = refs.axisCaption;
        var button = refs.axisUnits;
        if (axis && button && button.GetComponentInChildren<TMP_Text>(true) is { } units)
        {
            button.onClick.AddListener(() =>
            {
                var field = ConstellationSemiMajorAxisInputField;
                AxisInKilometers = !AxisInKilometers;
                axis.text = AxisInKilometers ? "Semi-major axis (km)" : "Semi-major axis (m)";
                units.text = AxisInKilometers ? "Switch to m" : "Switch to km";
                if (field.placeholder is TMP_Text example) example.text = AxisInKilometers ? "e.g. 7000" : "e.g. 7000000";
                if (PlacementValidators.TryGetDouble(field, out double number))
                    field.text = (AxisInKilometers ? number / 1000 : number * 1000)
                        .ToString("G15", System.Globalization.CultureInfo.InvariantCulture);
                ShowSeparation(null);
            });
        }
        foreach (var input in panel.GetComponentsInChildren<TMP_InputField>(true))
        {
            input.onValueChanged.AddListener(RefreshLayout);
            input.onEndEdit.AddListener(ShowSeparation);
        }
        RefreshLayout(null);
    }

    // Debounce full placement validation for large fleets while typing.
    internal void TickConstellation()
    {
        if (previewDue >= 0 && Time.unscaledTime >= previewDue && layoutHint && layoutHint.isActiveAndEnabled)
            ShowSeparation(null);
    }

    internal void ShowConstellation(PlacementSpawnBuilder.ConstellationSpawnData layout, NBody earth)
    {
        if (!previewPanel)
        {
            previewPanel = (RectTransform)new GameObject("Launch preview", typeof(RectTransform)).transform;
            previewPanel.SetParent(refs.placeConstellationPanel.transform, false);
            FlightPanelStyle.Place(previewPanel, -804, 42, 596, 612);
            previewPanel.gameObject.AddComponent<UnityEngine.UI.Image>().color = FlightTheme.Surface;
            FlightTheme.Rule(previewPanel, FlightTheme.Accent, height: 3);
            var area = (RectTransform)new GameObject("Orbits", typeof(RectTransform)).transform;
            area.SetParent(previewPanel, false);
            FlightPanelStyle.Place(area, 0, 0, 568, 502);
            preview = ConstellationPreview.Create(area, earth);
            TMP_Text Label(float y, int size, Color32 color)
            {
                var label = new GameObject("Label", typeof(RectTransform)).AddComponent<TextMeshProUGUI>();
                label.transform.SetParent(previewPanel, false);
                FlightPanelStyle.Place(label, 0, y, 536, 36);
                label.font = layoutCount.font;
                label.fontSize = size;
                label.color = color;
                label.raycastTarget = false;
                label.alignment = TextAlignmentOptions.MidlineLeft;
                return label;
            }
            previewTitle = Label(265, 22, FlightTheme.Ink);
            Label(-269, 17, FlightTheme.Muted).text = "Drag to rotate     /     Hollow markers are behind Earth";
        }
        previewPanel.gameObject.SetActive(true);
        preview.Show(layout, earth.transform.rotation);
        preview.Select(0);
        void Identify(int index)
        {
            var member = layout.Members[index];
            previewTitle.text = $"At launch     /     Plane {member.PlaneIndex + 1}     /     Satellite {member.SlotIndex + 1}";
        }
        preview.Picked = Identify;
        Identify(0);
    }

    private void ShowSeparation(string _)
    {
        previewDue = -1;
        if (PreviewConstellation == null || !layoutHint.isActiveAndEnabled) return;
        var preview = PreviewConstellation();
        if (preview.text == null)
        {
            if (previewPanel) previewPanel.gameObject.SetActive(false);
            return;
        }
        layoutHint.text = preview.text;
        layoutHint.color = preview.warning ? new Color32(255, 188, 116, 255) : FlightTheme.Accent;
    }

    private void RefreshLayout(string _)
    {
        previewDue = Time.unscaledTime + .12f;
        bool positive = int.TryParse(ConstellationPlanesInputField.text, out int planes) && planes > 0;
        long total = int.TryParse(ConstellationSatellitesPerPlaneInputField.text, out int slots) && slots > 0 && positive
            ? (long)planes * slots : 0;
        layoutCount.text = total > 0 ? $"{planes} × {slots} = {total:N0} spacecraft" : "Planes × satellites per plane";
        string phase = ConstellationWalkerPhaseInputField.text;
        bool valid = int.TryParse(string.IsNullOrWhiteSpace(phase) ? "1" : phase, out int shift);
        bool stacked = planes > 1 && shift % planes == 0 && refs.constellationRAANSpreadDegInputField &&
            PlacementValidators.TryGetDouble(refs.constellationRAANSpreadDegInputField, out double spread) && spread == 0;
        int limit = constellationCapacity?.Invoke() ?? SimulationLimits.MaxSatellites;
        string warning = total > limit ? PlacementValidators.ConstellationLimitMessage(limit) :
            !valid ? "Phase must be a whole number, for example 1." :
            stacked ? "Zero spread and this phase repeat slots. Change the spread or phase." : null;
        layoutHint.color = warning == null ? new Color32(171, 205, 226, 255) : new Color32(255, 188, 116, 255);
        layoutHint.text = warning ?? (total > 0 ?
            $"Phase shifts adjacent planes by {360d * (shift % total) / total:0.###}° in mean anomaly. Initial overlaps will block placement." :
            "Phase 1 staggers adjacent planes. Use 360° spread for a full rotation of the orbital planes.");
    }

    private static void UseLiteralName(TMP_InputField field)
    {
        if (!field) return;
        field.richText = false;
        if (field.textComponent) field.textComponent.richText = false;
    }

    public void BindTutorialHooks()
    {
        if (tutorialController == null || !tutorialController.inTutorialMode)
            return;

        if (MassInput != null)
            MassInput.onValueChanged.AddListener(OnMassInputChanged);

        if (RadiusInput != null)
            RadiusInput.onValueChanged.AddListener(OnRadiusInputChanged);
    }

    public void UnbindTutorialHooks()
    {
        if (MassInput != null)
            MassInput.onValueChanged.RemoveListener(OnMassInputChanged);

        if (RadiusInput != null)
            RadiusInput.onValueChanged.RemoveListener(OnRadiusInputChanged);
    }

    public void LockManualInputs(bool locked)
    {
        UIHelpers.SetInteractable(
            !locked,
            ObjectNameInputField,
            PositionInput,
            MassInput,
            FuelMassInput,
            RadiusInput,
            refs.placeObjectButton
        );

        uiRoot?.SetPlacementButtonsLocked(locked);
        SetTrackCamButtonInteractable(false);
    }

    public void SetTrackCamButtonInteractable(bool state)
    {
        uiRoot?.SetTrackCamButtonInteractable(state);
    }

    public void SetFeedback(string msg)
    {
        if (layoutHint && refs.placeConstellationPanel.activeInHierarchy)
        {
            if (string.IsNullOrEmpty(msg)) RefreshLayout(null);
            else
            {
                layoutHint.color = new Color32(255, 188, 116, 255);
                layoutHint.text = msg;
            }
            msg = string.Empty;
        }
        UIHelpers.SetText(refs.feedbackText, msg);
        if (refs.feedbackPanel) UIHelpers.SetActive(refs.feedbackPanel.gameObject, !string.IsNullOrEmpty(msg));
    }

    public void ClearAllFields()
    {
        gp?.Reset();
        UIHelpers.ClearInputs(
            true,
            RadiusInput,
            PositionInput,
            ObjectNameInputField,
            MassInput,
            FuelMassInput,
            TleNameInputField,
            TleMassInputField,
            TleFuelMassInputField,
            TleLine1InputField,
            TleLine2InputField,
            KepNameInputField,
            KepMassInputField,
            KepFuelMassInputField,
            KepADegOrMetersInputField,
            KepEccInputField,
            KepIncDegInputField,
            KepRAANDegInputField,
            KepArgPDegInputField,
            KepTrueAnomDegInputField,
            ConstellationNamePrefixInputField,
            ConstellationMassInputField,
            ConstellationFuelMassInputField,
            ConstellationSemiMajorAxisInputField,
            ConstellationEccInputField,
            ConstellationIncDegInputField,
            ConstellationArgPDegInputField,
            ConstellationRAANStartDegInputField,
            ConstellationRAANSpreadDegInputField,
            ConstellationPlanesInputField,
            ConstellationSatellitesPerPlaneInputField,
            ConstellationWalkerPhaseInputField,
            ConstellationTrueAnomalyOffsetDegInputField
        );
    }

    private void OnMassInputChanged(string input)
    {
        if (mainCamera == null) return;

        if (string.IsNullOrWhiteSpace(input))
        {
            SetFeedback(string.Empty);
            return;
        }

        if (ParsingUtils.TryParseMass(input, out _))
        {
            if (tutorialController != null)
                tutorialController.hasMassBeenEnteredForSatellite = true;

            SetFeedback(string.Empty);
        }
        else
        {
            SetFeedback($"Invalid Mass: Should be between {SimulationLimits.MinSatelliteMassKg:N0}-{SimulationLimits.MaxSatelliteMassKg:N0}. Units are in kg by default.");
        }
    }

    private void OnRadiusInputChanged(string input)
    {
        if (mainCamera == null) return;

        if (string.IsNullOrWhiteSpace(input))
        {
            SetFeedback(string.Empty);
            return;
        }

        if (PlacementValidators.TryGetRadius(input, PlacementSpawnBuilder.RadiusClamp, out _, out string error))
        {
            if (tutorialController != null)
                tutorialController.hasRadiusBeenEnteredForSatellite = true;

            SetFeedback(string.Empty);
        }
        else
        {
            SetFeedback(error);
        }
    }
}
