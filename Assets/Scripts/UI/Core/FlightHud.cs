using TMPro;
using UnityEngine;
using UnityEngine.UI;

internal static class FlightHud
{
    internal static void Disclosure(Button button, string title, bool open, bool toolbar = false)
    {
        if (!button) return;
        var label = button.GetComponentInChildren<TMP_Text>(true);
        if (label && label.text != title) label.text = title;
        var caret = button.transform.Find("Disclosure");
        if (caret)
        {
            UIHelpers.SetActive(caret.gameObject, button.interactable);
            caret.localScale = new Vector3(1, open ? -1 : 1, 1);
        }
        if (toolbar) SetToolbarActive(button, open);
        else SetActive(button, open);
    }

    internal static void SetToolbarActive(Button button, bool active)
    {
        if (!button) return;
        var colors = button.colors;
        colors.normalColor = active ? FlightTheme.GlassActive : FlightTheme.Glass;
        colors.selectedColor = active ? FlightTheme.GlassActive : new Color32(67, 103, 130, 237);
        button.colors = colors;
        Underline(button, active);
    }

    // A transparent button still owns its full hit area. Only the caption and rule stay lit.
    internal static void SetActive(Button button, bool active)
    {
        if (!button) return;
        var label = button.GetComponentInChildren<TMP_Text>(true);
        if (label) label.color = active ? FlightTheme.Accent : button.interactable ? FlightTheme.Ink : FlightTheme.Muted;
        Underline(button, active);
    }

    private static void Underline(Button button, bool active)
    {
        var line = button.transform.Find("Edge");
        if (line) UIHelpers.SetActive(line.gameObject, active);
    }
}
