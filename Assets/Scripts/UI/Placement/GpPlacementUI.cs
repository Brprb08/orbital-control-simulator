using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

// Large pastes are kept as parsed records. TMP only renders a two-line summary.
internal sealed class GpPlacementUI
{
    private readonly UIReferences.Placement ui;
    private readonly Action<string> feedback;
    private readonly TMP_Text action, first, second;
    private string suggestedName;
    internal List<GpElements> Records { get; private set; }

    internal GpPlacementUI(UIReferences.Placement fields, Action<string> report)
    {
        ui = fields;
        feedback = report;
        var panel = ui.placeTLEPanel.transform;
        action = ui.placeTleObjectButton.GetComponentInChildren<TMP_Text>(true);
        first = panel.Find("Txt_TLE1")?.GetComponent<TMP_Text>();
        second = panel.Find("Txt_TLE2")?.GetComponent<TMP_Text>();
        if (ui.tleNameInputField)
        {
            ui.tleNameInputField.characterLimit = 128;
            if (ui.tleNameInputField.placeholder is TMP_Text label)
                label.text = "Optional name or batch prefix";
        }
        if (ui.tleMassInputField && ui.tleMassInputField.placeholder is TMP_Text mass)
            mass.text = "Dry mass per satellite (kg)";
        ui.tleLine1InputField.lineType = TMP_InputField.LineType.MultiLineNewline;
        // The fixed-width TLE row should not wrap a pasted 69-character line.
        if (ui.tleLine1InputField.textComponent)
            ui.tleLine1InputField.textComponent.textWrappingMode = TextWrappingModes.NoWrap;
        if (ui.tleLine1InputField.placeholder is TMP_Text prompt)
            prompt.text = "Line 1 or use Paste for TLE, GP CSV or JSON";
        AddButton("Paste TLE / GP", -242, 265, () => Load(GUIUtility.systemCopyBuffer));
        AddButton("Clear data", 30, 200, () =>
        {
            Reset();
            feedback("");
        });
        Reset();
    }

    private Button AddButton(string text, float x, float width, Action click)
    {
        var rect = (RectTransform)new GameObject(text, typeof(RectTransform)).transform;
        rect.SetParent(ui.placeTLEPanel.transform, false);
        rect.sizeDelta = new Vector2(width, 46);
        rect.anchoredPosition = new Vector2(x, -155);
        var image = rect.gameObject.AddComponent<Image>();
        image.color = new Color32(15, 65, 84, 255);
        var button = rect.gameObject.AddComponent<Button>();
        button.targetGraphic = image;
        button.onClick.AddListener(() => click());
        var label = new GameObject("Label", typeof(RectTransform)).AddComponent<TextMeshProUGUI>();
        label.rectTransform.SetParent(rect, false);
        label.rectTransform.sizeDelta = rect.sizeDelta;
        label.raycastTarget = false;
        label.fontSize = 20;
        label.alignment = TextAlignmentOptions.Center;
        label.text = text;
        return button;
    }

    internal void Load(string text)
    {
        List<GpElements> rows;
        try { rows = GpImporter.Parse(text); }
        catch (FormatException ex)
        {
            feedback("Paste rejected. Current data unchanged. " + ex.Message);
            return;
        }

        Reset();
        Records = rows;
        var head = rows[0];
        if (rows.Count == 1 && string.IsNullOrWhiteSpace(ui.tleNameInputField.text))
        {
            suggestedName = head.DisplayName;
            ui.tleNameInputField.text = suggestedName;
        }
        if (first) first.text = "Import";
        if (second) second.text = "Epoch";
        ui.tleLine1InputField.readOnly = ui.tleLine2InputField.readOnly = true;
        ui.tleLine1InputField.SetTextWithoutNotify(rows.Count == 1
            ? $"{head.DisplayName}   /   NORAD {head.Catalog}"
            : $"{rows.Count} satellites   /   {head.DisplayName}  …  {rows[rows.Count - 1].DisplayName}");
        DateTime min = head.Epoch, max = min;
        foreach (var item in rows)
        {
            if (item.Epoch < min) min = item.Epoch;
            if (item.Epoch > max) max = item.Epoch;
        }
        ui.tleLine2InputField.SetTextWithoutNotify(min == max
            ? $"{min:yyyy-MM-dd HH:mm:ss} UTC   /   SGP4"
            : $"{min:yyyy-MM-dd} to {max:yyyy-MM-dd} UTC   /   SGP4");
        if (action) action.text = $"Place {rows.Count:N0}";
        feedback("SGP4 uses simulation UTC at placement. Dry mass and fuel apply to each satellite.");
    }

    internal void Reset()
    {
        Records = null;
        if (suggestedName != null && ui.tleNameInputField.text == suggestedName)
            ui.tleNameInputField.text = "";
        suggestedName = null;
        ui.tleLine1InputField.readOnly = ui.tleLine2InputField.readOnly = false;
        ui.tleLine1InputField.SetTextWithoutNotify("");
        ui.tleLine2InputField.SetTextWithoutNotify("");
        if (first) first.text = "TLE 1";
        if (second) second.text = "TLE 2";
        if (action) action.text = "Place TLE / GP";
    }
}
