using TMPro;
using UnityEngine;
using UnityEngine.UI;

// Scene coordinates use the CanvasScaler's 1920 x 1080 reference resolution.
internal static class FlightHud
{
    public static Button ApplyLayout(UIReferences refs)
    {
        var orbit = refs.trajectory;
        var flight = refs.flight;
        var panel = orbit.toggleOptionsPanel.transform;
        foreach (var button in panel.GetComponentsInChildren<Button>(true))
        {
            var rect = (RectTransform)button.transform;
            // The scene places the three controls one row above, at and below center.
            int row = System.Math.Sign(rect.anchoredPosition.y);
            Fit(button, 220, 36, 0, -31 + 44 * row);
        }
        Fit(orbit.vectorToggleButton, 220, 36, 810, 167);
        LayoutRendezvous(refs.rendezvous);

        if (flight.thrustButtons.transform is RectTransform thrustRow)
        {
            thrustRow.anchoredPosition = new Vector2(-690, -137);
            Fit(thrustRow.GetComponentInChildren<Button>(true), 222, 40);
        }
        // The burn controls' parent sits 296 units above the canvas origin.
        var attitude = Object.Instantiate(flight.burnControlButton, flight.burnControlButton.transform.parent);
        attitude.name = "Btn_Attitude";
        Fit(attitude, 144, 40, -844, -780);
        Fit(flight.burnControlButton, 148, 40, -690, -780);
        Fit(refs.engine.enginePanelButton, 144, 40, -536, -484);
        Position(flight.attitudeControlPanel, -690, -305);
        // Keep the orbit preview aligned below the independently anchored burn timeline.
        foreach (Transform group in flight.maneuverNodePanel.transform)
            if (group.name is "Burn Settings" or "Placement Actions" or "Fine Adjustments")
                ((RectTransform)group).anchoredPosition = new Vector2(588, 29);
        Position(refs.engine.enginePanel, -676, -154);
        Fit(refs.navigation.freeCamButton, 184, 40, 753, -610);
        Fit(refs.navigation.trackCamButton, 184, 40, 559, -610);
        Fit(refs.navigation.earthView, 220, 40);
        Fit(refs.navigation.removeSatellite, 220, 40);
        return attitude;
    }

    private static void Position(GameObject panel, float x, float y)
    {
        if (panel && panel.transform is RectTransform rect)
            rect.anchoredPosition = new Vector2(x, y);
    }

    public static Button DisplayButton(UIReferences refs)
    {
        var button = Object.Instantiate(refs.flight.burnControlButton, refs.trajectory.toggleOptionsPanel.transform.parent);
        button.name = "Btn_DisplayControls";
        Fit(button, 220, 38, 810, 344);
        return button;
    }

    private static void LayoutRendezvous(UIReferences.Rendezvous r)
    {
        Fit(r.rendezvousPanelButton, 224, 40);
        Fit(r.rendezvousBuildPlanButton, 148, 40, -844, -484);
        Fit(r.rendezvousSchedulePlanButton, 148, 40, -688, -484);
        Fit(r.rendezvousCancelPlanButton, 148, 40, -532, -484);
        Fit(r.rendezvousViewTargetButton, 224, 38, -806, 231);
        Fit(r.rendezvousCancelTargetButton, 224, 38, -570, 231);
        Field(r.rendezvousTargetDropdown, -688, 284, 460);
        Field(r.rendezvousArrivalModeDropdown, -688, 155, 460, "ARRIVAL");
        Field(r.rendezvousWaypointDirectionDropdown, -806, 77, 224, "DIRECTION");
        Field(r.rendezvousWaypointDistanceInput, -570, 77, 224, "FROM TARGET CENTER (m)");
        Field(r.rendezvousBurnCountDropdown, -806, 0, 224, "BURNS");
        Field(r.rendezvousTimingPreferenceDropdown, -570, 0, 224, "PRIORITY");
        Field(r.rendezvousPlanChoiceDropdown, -688, -54, 460);
        if (r.rendezvousSelectionText)
        {
            Place(r.rendezvousSelectionText.rectTransform, -688, 337, 460, 48);
            r.rendezvousSelectionText.margin = Vector4.zero;
            r.rendezvousSelectionText.alignment = TextAlignmentOptions.MidlineLeft;
            AutoSize(r.rendezvousSelectionText, 23);
        }
        if (r.rendezvousPlanText)
        {
            var text = r.rendezvousPlanText;
            Place(text.rectTransform, -676, -268, 484, 364);
            text.richText = true;
            text.alignment = TextAlignmentOptions.BottomLeft;
            text.margin = Vector4.zero;
            text.enableAutoSizing = true;
            text.fontSizeMin = 13;
            text.fontSizeMax = 20;
        }
    }

    private static void Place(RectTransform rect, float x, float y, float width, float height)
    {
        rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(.5f, .5f);
        rect.anchoredPosition = new Vector2(x, y);
        rect.sizeDelta = new Vector2(width, height);
    }

    private static void Field(Selectable field, float x, float y, float width, string title = null)
    {
        if (!field) return;
        var rect = (RectTransform)field.transform;
        rect.localScale = Vector3.one;
        Place(rect, x, y, width, 40);
        var caption = field is TMP_Dropdown dropdown ? dropdown.captionText : ((TMP_InputField)field).textComponent;
        if (caption) AutoSize(caption, 20);
        if (title == null) return;
        var label = new GameObject(title, typeof(RectTransform), typeof(TextMeshProUGUI)).GetComponent<TextMeshProUGUI>();
        label.transform.SetParent(rect, false);
        Place(label.rectTransform, 0, 34, width, 22);
        label.raycastTarget = false;
        label.alignment = TextAlignmentOptions.MidlineLeft;
        label.fontStyle = FontStyles.Bold;
        label.color = new Color32(116, 223, 255, 255);
        label.text = title;
        AutoSize(label, 16);
    }

    internal static void Fit(Button button, float width, float height, float? x = null, float y = 0)
    {
        if (!button) return;
        var rect = (RectTransform)button.transform;
        rect.sizeDelta = new Vector2(width, height);
        if (x.HasValue) rect.anchoredPosition = new Vector2(x.Value, y);
        var label = button.GetComponentInChildren<TMP_Text>(true);
        if (!label) return;
        AutoSize(label, 20);
    }

    private static void AutoSize(TMP_Text label, float max)
    {
        label.textWrappingMode = TextWrappingModes.NoWrap;
        label.enableAutoSizing = true;
        label.fontSizeMin = 12;
        label.fontSizeMax = max;
    }
}
