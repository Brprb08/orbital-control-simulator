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
    private TMP_Text layoutHint, layoutCount;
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

    public PlacementFieldsUI(UIReferences.Placement refs, UIRoot uiRoot, TutorialController tutorialController, Camera mainCamera)
    {
        this.refs = refs;
        this.uiRoot = uiRoot;
        this.tutorialController = tutorialController;
        this.mainCamera = mainCamera;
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
            BuildConstellationCard();
    }

    private void BuildConstellationCard()
    {
        var panel = refs.placeConstellationPanel.transform;
        var card = new GameObject("Constellation layout", typeof(RectTransform), typeof(UnityEngine.UI.Image));
        card.transform.SetParent(panel, false);
        card.transform.SetAsFirstSibling();
        var rect = (RectTransform)card.transform;
        rect.anchoredPosition = new Vector2(0, 42);
        rect.sizeDelta = new Vector2(958, 612);
        card.GetComponent<UnityEngine.UI.Image>().color = new Color32(8, 23, 38, 249);

        TMP_Text Label(string title, int x, int y, int width, int size, Color32 color)
        {
            var text = new GameObject(title, typeof(RectTransform), typeof(TextMeshProUGUI)).GetComponent<TMP_Text>();
            text.transform.SetParent(rect, false);
            text.rectTransform.anchoredPosition = new Vector2(x, y);
            text.rectTransform.sizeDelta = new Vector2(width, 68);
            text.text = title;
            text.fontSize = size;
            text.alignment = TextAlignmentOptions.MidlineLeft;
            text.color = color;
            text.richText = text.raycastTarget = false;
            return text;
        }

        var accent = new Color32(94, 226, 236, 255);
        Label("Walker constellation", -242, 265, 412, 30, accent);
        layoutCount = Label("Fleet size", 212, 265, 466, 22, accent);
        layoutCount.alignment = TextAlignmentOptions.MidlineRight;
        layoutHint = Label("Phase help", -110, -255, 674, 19, Color.white);
        layoutHint.enableAutoSizing = true;
        layoutHint.fontSizeMin = 15;
        layoutHint.fontSizeMax = 19;
        void Rename(string id, string value)
        {
            var label = panel.Find(id)?.GetComponent<TMP_Text>();
            if (label) label.text = value;
        }
        Rename("Txt_ConstName", "Name prefix");
        Rename("Txt_ConstMass", "Dry mass (kg)");
        Rename("Txt_FuelMass", "Fuel per craft (kg)");
        Rename("Txt_NumSatellites", "Satellites per plane");
        Rename("Txt_NumPlanes", "Orbital planes");
        Rename("Txt_WalkerPhase", "Phase (integer)");
        Rename("Txt_TrueAnomalyOffset", "Anomaly offset (°)");
        if (ConstellationWalkerPhaseInputField.placeholder is TMP_Text hint) hint.text = "1 (default)";
        if (ConstellationNamePrefixInputField.placeholder is TMP_Text name) name.text = "e.g. Aurora";
        var axis = panel.Find("Txt_ConstSemiMajor")?.GetComponent<TMP_Text>();
        if (axis)
        {
            axis.text = "Semi-major axis (m)";
            var units = Label("Switch to km", 80, 207, 166, 18, accent);
            units.alignment = TextAlignmentOptions.MidlineRight;
            units.rectTransform.sizeDelta = new Vector2(166, 32);
            units.raycastTarget = true;
            var button = units.gameObject.AddComponent<UnityEngine.UI.Button>();
            button.targetGraphic = units;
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

    private void ShowSeparation(string _)
    {
        if (PreviewConstellation == null || !layoutHint.isActiveAndEnabled) return;
        var preview = PreviewConstellation();
        if (preview.text == null) return;
        layoutHint.text = preview.text;
        layoutHint.color = preview.warning ? new Color32(255, 188, 116, 255) : new Color32(94, 226, 236, 255);
    }

    private void RefreshLayout(string _)
    {
        bool positive = int.TryParse(ConstellationPlanesInputField.text, out int planes) && planes > 0;
        long total = int.TryParse(ConstellationSatellitesPerPlaneInputField.text, out int slots) && slots > 0 && positive
            ? (long)planes * slots : 0;
        layoutCount.text = total > 0 ? $"{planes} × {slots} = {total:N0} spacecraft" : "Planes × satellites per plane";
        string phase = ConstellationWalkerPhaseInputField.text;
        bool valid = int.TryParse(string.IsNullOrWhiteSpace(phase) ? "1" : phase, out int shift);
        bool stacked = planes > 1 && shift % planes == 0 && refs.constellationRAANSpreadDegInputField &&
            PlacementValidators.TryGetDouble(refs.constellationRAANSpreadDegInputField, out double spread) && spread == 0;
        string warning = !valid ? "Phase must be a whole number, for example 1." :
            total > SimulationLimits.MaxSatellites ? $"Fleet limit is {SimulationLimits.MaxSatellites:N0} spacecraft." :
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
            UIHelpers.SetText(refs.feedbackText, "");
            return;
        }
        UIHelpers.SetText(refs.feedbackText, msg);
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
