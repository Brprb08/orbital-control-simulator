using System;
using System.Globalization;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using Object = UnityEngine.Object;
using static FlightControls;

internal sealed partial class OrbitEditor
{
    private readonly SimContext ctx;
    private readonly RawImage earth;
    private readonly UnityEngine.Events.UnityAction toggleAnalysis;
    private readonly Action<NBody> closed;
    private GroundTrackPlot livePlot;
    private bool OnMap => livePlot != null;
    private OrbitEdit edit;

    internal bool NeedsReview => dirty;
    internal bool HasChanges => changed;
    internal OrbitEdit ValidDraft => ready ? edit : null;
    internal RectTransform PreviewFrame => previewFrame;
    internal GroundTrackPlot PreviewPlot => previewPlot;

    internal OrbitEditor(SimContext context, Transform parent, RawImage earth,
        UnityEngine.Events.UnityAction toggleAnalysis, Action<NBody> closed)
    {
        ctx = context;
        this.earth = earth;
        this.toggleAnalysis = toggleAnalysis;
        this.closed = closed;
        BuildEditor(parent);
    }

    private RectTransform shield, card, layoutFields;
    private TMP_Text phaseCaption, heading, scopeLabel, message, applyText, warning, compareButton;
    private RectTransform comparison;
    private TMP_Text currentStats, proposedStats;
    private bool compare, changed, replacement;
    internal bool HideCurrentOrbit => Editing && !OnMap && ready && changed && !compare;
    private readonly double[] original = new double[12];
    private readonly double[] exact = new double[12];
    private readonly string[] formatted = new string[12];
    private Button applyOrbit;
    private readonly TMP_InputField[] inputs = new TMP_InputField[13];
    private readonly string[] titles = { "Semi-major axis (km)", "Eccentricity", "Perigee (eq. ref. km)", "Apogee (eq. ref. km)",
        "Inclination (deg)", "RAAN (deg)", "Arg. of perigee (deg)", "True anomaly (deg)",
        "Planes", "Satellites / plane", "Walker phase", "RAAN spacing (deg)", "Constellation name" };
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
    private bool ready, confirming, dirty, spacingEdited;
    private readonly double[] numbers = new double[12];
    private ConstellationDefinition initial;
    internal bool Editing => edit != null;

    private void BuildEditor(Transform host)
    {
        shield = Box(host, "Orbit editor", 0, 0, 0, 0);
        shield.anchorMin = Vector2.zero;
        shield.anchorMax = Vector2.one;
        shield.gameObject.AddComponent<Image>();
        card = Box(shield, "Orbit parameters", 0, 0, 526, 1000);
        card.gameObject.AddComponent<Image>().color = FlightTheme.Surface;
        heading = Text(card, "", -90, 457, 292, 24, TextAlignmentOptions.MidlineLeft);
        heading.richText = false;
        compareButton = MakeButton("Show current", 153, 456, 166, () =>
        {
            compare = !compare;
            compareButton.text = compare ? "Hide current" : "Show current";
            if (OnMap) UpdateMapPreview();
        }, card);
        scopeLabel = MakeButton("Edit scope", 0, 397, 472, () => StartDraft(edit.Group == null ? ctx.ConstellationRegistry?.GroupOf(edit.Target) : null), card);
        layoutFields = Box(card, "Walker layout", 0, 0, 526, 1000);
        for (int i = 0; i < inputs.Length; i++)
        {
            var parent = i < 8 ? card : layoutFields;
            float x = i == 12 ? 0 : i % 2 == 0 ? -122 : 122;
            float y = 300 - 80 * (i / 2);
            float width = i == 12 ? 472 : 228;
            var caption = Text(parent, titles[i], x, y + 34, width, 18, TextAlignmentOptions.MidlineLeft);
            if (i == 7) phaseCaption = caption;
            caption.color = FlightTheme.Muted;
            var field = Box(parent, titles[i], x, y, width, 44);
            var background = field.gameObject.AddComponent<Image>();
            background.color = FlightTheme.Field;
            var viewport = Box(field, "Viewport", 0, 0, width - 20, 40);
            viewport.gameObject.AddComponent<RectMask2D>();
            var label = Text(viewport, "", 0, 0, width - 20, 22, TextAlignmentOptions.MidlineLeft);
            label.richText = label.enableAutoSizing = false;
            label.fontSize = 22;
            label.overflowMode = TextOverflowModes.Overflow;
            label.rectTransform.sizeDelta = new Vector2(width - 20, 40);
            var input = inputs[i] = CreateInput(field, viewport, background, label);
            input.characterLimit = i == 12 ? 32 : 20;
            int index = i;
            input.onValueChanged.AddListener(_ => Changed(index));
        }
        comparison = Box(card, "Orbit comparison", 0, -257, 472, 100);
        Text(comparison, Cyan + "ORBIT</color>\nWGS84 alt. (km)\nPeriod (min)\nSpeed (m/s)", -160, 0, 152, 19,
            TextAlignmentOptions.MidlineLeft).rectTransform.sizeDelta = new Vector2(152, 100);
        currentStats = Text(comparison, "", 2, 0, 148, 19, TextAlignmentOptions.MidlineRight);
        proposedStats = Text(comparison, "", 162, 0, 148, 19, TextAlignmentOptions.MidlineRight);
        currentStats.rectTransform.sizeDelta = proposedStats.rectTransform.sizeDelta = new Vector2(148, 100);
        warning = Text(card, "", 0, -344, 472, 18, TextAlignmentOptions.MidlineLeft);
        warning.color = FlightTheme.Amber;
        warning.rectTransform.sizeDelta = new Vector2(472, 68);
        message = Text(card, "", 0, -396, 472, 18, TextAlignmentOptions.MidlineLeft);
        message.textWrappingMode = TextWrappingModes.Normal;
        MakeButton("Cancel", -172, -452, 128, Close, card);
        MakeButton("Reset", -36, -452, 122, () => StartDraft(edit.Group), card);
        applyText = MakeButton("Apply changes", 138, -452, 196, ApplyEdit, card);
        applyOrbit = applyText.GetComponentInParent<Button>();
        applyOrbit.image.color = FlightTheme.Primary;
        foreach (RectTransform child in card)
        {
            var pos = child.anchoredPosition;
            bool bottom = child == comparison.transform || child == warning.transform || child == message.transform ||
                child.name == "Cancel" || child.name == "Reset" || child.name == "Apply changes";
            child.anchorMin = child.anchorMax = new Vector2(.5f, bottom ? 0 : 1);
            child.anchoredPosition = pos + Vector2.up * (bottom ? 500 : -500);
        }
        BuildMapPreview();
    }

    internal void Open(NBody body, GroundTrackPlot map)
    {
        livePlot = map;
        ctx.TimeController.BeginPlanningHold();
        shield.SetAsLastSibling();
        shield.gameObject.SetActive(true);
        shield.GetComponent<Image>().color = OnMap ? FlightTheme.Canvas : new Color32(1, 7, 15, 65);
        previewFrame.gameObject.SetActive(OnMap);
        StartDraft(null, body);
        Tick();
    }

    private void StartDraft(ConstellationRecord group, NBody target = null)
    {
        edit = new OrbitEdit(ctx, target ?? edit.Target, group);
        bool layout = group != null;
        layoutFields.gameObject.SetActive(layout);
        spacingEdited = false;
        compare = !layout;
        compareButton.text = compare ? "Hide current" : "Show current";
        phaseCaption.text = layout ? "First true anomaly (deg)" : titles[7];
        // Collapse the panel when the three Walker rows are absent.
        card.sizeDelta = new Vector2(526, layout ? 1000 : 760);
        heading.text = "EDIT ORBIT    /    " + (layout ? group.Name : edit.Target.name);
        scopeLabel.text = layout ? "Constellation design   /   Switch to single" :
            ctx.ConstellationRegistry?.GroupOf(edit.Target) != null ? "Single satellite   /   Switch to constellation" : "Single satellite    /    Paused";
        scopeLabel.GetComponentInParent<Button>().interactable = ctx.ConstellationRegistry?.GroupOf(edit.Target) != null;
        replacement = !edit.Read(out initial);
        if (replacement)
        {
            initial = new ConstellationDefinition(edit.Target.name, edit.Target.DryMassKilograms, (edit.RadiusKm + 500) * 1000,
                0, 0, 0, 0, 360, 1, 1, 0, 0, edit.Target.FuelMassKilograms);
            heading.text = "UNBOUND    /    New circular orbit";
        }
        Put(0, initial.SemiMajorAxisMeters / 1000);
        Put(1, initial.Eccentricity);
        Put(4, initial.InclinationDeg);
        Put(5, Wrap(initial.RaanStartDeg));
        Put(6, Wrap(initial.ArgumentOfPerigeeDeg));
        Put(7, Wrap(initial.TrueAnomalyOffsetDeg));
        Put(8, initial.Planes);
        Put(9, initial.SatellitesPerPlane);
        Put(10, initial.WalkerPhase);
        Put(11, initial.RaanSpreadDeg / initial.Planes);
        inputs[12].SetTextWithoutNotify(initial.NamePrefix);
        Changed(0);
        Array.Copy(exact, original, exact.Length);
    }

    private static double Wrap(double value) => (value % 360 + 360) % 360;
    // Short labels must not round untouched elements when another field changes.
    private void Put(int i, double value)
    {
        exact[i] = value;
        formatted[i] = value.ToString(i == 1 ? "0.#####" : "0.##", Invariant);
        inputs[i].SetTextWithoutNotify(formatted[i]);
    }

    private bool ReadNumber(int i)
    {
        if (inputs[i].text == formatted[i]) numbers[i] = exact[i];
        else if (!double.TryParse(inputs[i].text, NumberStyles.Float, Invariant, out numbers[i])) return false;
        return double.IsFinite(numbers[i]);
    }

    private void Changed(int i)
    {
        confirming = ready = false;
        applyText.text = "Apply changes";
        applyOrbit.interactable = false;
        dirty = true;
        if (i == 11) spacingEdited = true;
        if (i == 8 && !spacingEdited && ReadNumber(8) && numbers[8] >= 1)
            Put(11, initial.RaanSpreadDeg / numbers[8]);
        if (i <= 1 && ReadNumber(0) && ReadNumber(1))
        {
            Put(2, numbers[0] * (1 - numbers[1]) - edit.RadiusKm);
            Put(3, numbers[0] * (1 + numbers[1]) - edit.RadiusKm);
        }
        if ((i == 2 || i == 3) && ReadNumber(2) && ReadNumber(3))
        {
            double axis = edit.RadiusKm + (numbers[2] + numbers[3]) / 2;
            Put(0, axis);
            Put(1, (numbers[3] - numbers[2]) / (2 * axis));
        }
    }

    private string ValidateEdit()
    {
        bool layout = edit.Group != null;
        var v = numbers;
        for (int i = 0; i < (layout ? 12 : 8); i++)
            if (!ReadNumber(i)) return "Enter a finite number for " + titles[i] + ".";
        if (v[2] > v[3]) return "Perigee must be at or below apogee.";
        if (v[4] < 0 || v[4] > 180) return "Inclination must be between 0 and 180 degrees.";
        for (int i = 5; i <= 7; i++)
            if (v[i] < 0 || v[i] > 360) return titles[i] + " must be between 0 and 360.";
        string name = inputs[12].text.Trim();
        if (layout)
        {
            if (!SimulationLimits.ValidText(name, 100))
                return "Enter a plain text constellation name.";
            if (v[8] < 1 || v[9] < 1 || v[8] % 1 != 0 || v[9] % 1 != 0 || v[8] * v[9] > edit.Limit)
                return $"Use positive whole counts with at most {edit.Limit} satellites total.";
            if (v[10] < 0 || v[10] % 1 != 0 || v[10] >= v[8] * v[9])
                return "Walker phase must be a whole number from 0 to total satellites minus one.";
            if (v[11] < 0 || v[11] * v[8] > 360.000001 || (v[8] > 1 && v[11] == 0))
                return $"Use positive RAAN spacing up to {360 / v[8]:0.######} degrees per plane.";
        }
        var design = new ConstellationDefinition(name, initial.Mass, v[0] * 1000, v[1], v[4], v[6], v[5],
            layout ? v[11] * v[8] : 360, layout ? (int)v[8] : 1, layout ? (int)v[9] : 1,
            layout ? (int)v[10] : 0, v[7], initial.FuelMassKg);
        if (!edit.Prepare(design, out var error) || !edit.CanApply(out error)) return error;
        return null;
    }

    private void Review()
    {
        dirty = false;
        string error = ValidateEdit();
        ready = error == null;
        changed = replacement || initial.LegacyAngleSpacing ||
            (edit.Group != null && inputs[12].text.Trim() != initial.NamePrefix);
        for (int i = 0; i < (edit.Group == null ? 8 : 12); i++)
            if (i != 2 && i != 3 && Math.Abs(numbers[i] - original[i]) > 1e-11) changed = true;
        applyOrbit.interactable = ready && changed;
        compareButton.transform.parent.gameObject.SetActive(ready && changed);
        ClearGhost();
        previewPlot.gameObject.SetActive(ready);
        previewHeat.enabled = ready && edit.Group != null;
        warning.text = "";
        comparison.gameObject.SetActive(ready);
        if (!ready)
        {
            previewTitle.text = "GROUND TRACK    /    Waiting for valid elements";
            previewStatus.text = "";
            message.text = "<color=#FFAD99>" + error + "</color>";
            return;
        }
        var current = edit.Target.state;
        var before = current.position - edit.Earth.state.position;
        var speed = (current.velocity - edit.Earth.state.velocity) * edit.Unit;
        double distance = Unity.Mathematics.math.length(before) * edit.Unit;
        double a = 1 / (2 / distance - Unity.Mathematics.math.lengthsq(speed) / edit.Mu);
        string Period(double axis) => axis > 0 ? $"{2 * Math.PI * Math.Sqrt(axis * axis * axis / edit.Mu) / 60:N1}" : "Unbound";
        var after = edit.Draft[edit.Focus].Spawn;
        currentStats.text = $"{Cyan}CURRENT</color>\n{Wgs84.Height(before) * SimulationUnits.KilometersPerUnit:N1}\n{Period(a)}\n{Unity.Mathematics.math.length(speed):N1}";
        proposedStats.text = changed
            ? $"<color=#FFCE83>PROPOSED</color>\n{Wgs84.Height(after.Position.ToDouble3()) * SimulationUnits.KilometersPerUnit:N1}\n{Period(edit.Design.SemiMajorAxisMeters)}\n{after.Velocity.magnitude * edit.Unit:N1}"
            : $"{Cyan}PROPOSED</color>\n-\n-\n-";
        if (edit.Group != null)
        {
            string count = edit.Delta > 0 ? $"Add {edit.Delta} satellites" : edit.Delta < 0
                ? $"Remove {-edit.Delta} satellites" : $"Keep all {edit.Members.Count} satellites";
            string action = initial.LegacyAngleSpacing ? "Move all to equal time slots." : "Reposition all members.";
            warning.text = changed ? $"{count}. {action}\nExisting members keep fuel but lose orbit edits."
                : "Editing the saved design. Apply moves every member.";
        }
        else if (ctx.ConstellationRegistry?.GroupOf(edit.Target) != null)
            warning.text = "Only this satellite moves. Other members stay in place.";
        if (changed && edit.ClearsPlan)
            warning.text += (warning.text.Length > 0 ? "\n" : "") + "Clears nodes, burns, uploads and station keeping.";
        message.text = !changed ? "Change a value to preview the new orbit." :
            OnMap ? "Preview uses your current communications settings." : "Gold shows the proposed orbit.";
        if (OnMap) UpdateMapPreview();
        else if (changed) BuildGhost();
    }

    private void ApplyEdit()
    {
        if (!ready || !changed || dirty || edit == null) return;
        if (!edit.CanApply(out var error)) { message.text = error; return; }
        if (!confirming && (edit.Group != null || edit.ClearsPlan))
        {
            confirming = true;
            applyText.text = "Confirm changes";
            message.text = "Review the warnings above. Confirm to apply.";
            return;
        }
        Finish(edit.Commit());
    }

    internal void Tick()
    {
        if (!edit.Target || !edit.Target.isActiveAndEnabled || !ctx.TimeController.IsPlanningHeld)
        { Close(); return; }
        float scale = Mathf.Min(shield.rect.height / 1040, shield.rect.width / 1780);
        card.localScale = Vector3.one * scale;
        card.anchoredPosition = Vector2.right * (285 * scale - shield.rect.width / 2);
        previewFrame.localScale = Vector3.one * Mathf.Min((shield.rect.width - 600 * scale) / 1536, shield.rect.height / 1000);
        previewFrame.anchoredPosition = Vector2.right * (278 * scale);
        if (dirty) Review();
        if (ready && changed && !OnMap)
        {
            if (ctx.CameraMovement && (ctx.CameraMovement.RotatedThisFrame || ctx.CameraMovement.ZoomedThisFrame))
            {
                ClearGhost();
                BuildGhost();
            }
            DrawGhost();
        }
    }

    internal void Close() => Finish(null);

    private void Finish(NBody applied)
    {
        EventSystem.current?.SetSelectedGameObject(null);
        shield.gameObject.SetActive(false);
        ReleaseDraft();
        closed(applied);
    }

    private void ReleaseDraft()
    {
        ClearGhost();
        edit = null;
        livePlot = null;
        if (ctx.TimeController) ctx.TimeController.EndPlanningHold();
    }

    internal void Dispose()
    {
        if (Editing) ReleaseDraft();
        if (shield) Object.Destroy(shield.gameObject);
        if (ghostMaterial) Object.Destroy(ghostMaterial);
        if (ghostMesh) Object.Destroy(ghostMesh);
    }
}
