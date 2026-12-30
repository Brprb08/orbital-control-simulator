using System.Collections.Generic;
using UnityEngine.Events;
using System;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

/// <summary>
/// Small null-safe UI operations shared by lightweight UI controllers.
/// </summary>
public static class UIHelpers
{
    public static Vector2 IndicatorPosition(Rect cameraPixels, Vector2 viewport, float padding)
    {
        Vector2 pixel = Rect.NormalizedToPoint(cameraPixels, viewport);
        return new Vector2(
            Mathf.Clamp(pixel.x, cameraPixels.xMin + padding, cameraPixels.xMax - padding),
            Mathf.Clamp(pixel.y, cameraPixels.yMin + padding, cameraPixels.yMax - padding));
    }

    // A closed dropdown keeps keyboard selection. Only editing or an open
    // popup should consume shortcuts meant for the surrounding view.
    internal static bool EditingField
    {
        get
        {
            var selected = EventSystem.current?.currentSelectedGameObject;
            return selected && (selected.GetComponentInParent<TMP_InputField>()?.isFocused == true ||
                selected.GetComponentInParent<InputField>()?.isFocused == true ||
                selected.GetComponentInParent<TMP_Dropdown>()?.IsExpanded == true);
        }
    }

    public static void UseLiteralNames(TMP_Dropdown dropdown)
    {
        if (!dropdown) return;
        if (dropdown.captionText) dropdown.captionText.richText = false;
        if (dropdown.itemText) dropdown.itemText.richText = false;
    }

    // Use one precision for the draft, marker and queued plan. A tiny float
    // conversion error must not add a second to one of the countdowns.
    internal static double BurnCountdown(double seconds) => Math.Ceiling(Math.Round(seconds, 3));

    public static string FormatCountdown(double seconds)
    {
        var duration = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return duration.Days > 0
            ? $"{duration.Days}d {duration.Hours:D2}:{duration.Minutes:D2}:{duration.Seconds:D2}"
            : $"{duration.Hours:D2}:{duration.Minutes:D2}:{duration.Seconds:D2}";
    }

    /// <summary>
    /// Returns true if the pointer is inside the active TMP dropdown popup (named "Dropdown List").
    /// </summary>
    public static bool IsPointerOverTMPDropdown()
    {
        var dropdownList = GameObject.Find("Dropdown List");
        if (dropdownList == null || !dropdownList.activeInHierarchy) return false;

        var rect = dropdownList.GetComponent<RectTransform>();
        return RectTransformUtility.RectangleContainsScreenPoint(rect, Input.mousePosition, null);
    }

    // Node handles read mouse input before the EventSystem updates its hover
    // state. Check this press against the visible UI at its actual position.
    internal static bool PointerOverUI(Vector2 position)
    {
        var events = EventSystem.current;
        if (!events) return false;
        using var lease = UnityEngine.Pool.ListPool<RaycastResult>.Get(out var hits);
        events.RaycastAll(new PointerEventData(events) { position = position }, hits);
        foreach (var hit in hits)
            if (hit.module is GraphicRaycaster) return true;
        return false;
    }

    public static void SetActive(GameObject target, bool active)
    {
        if (target != null && target.activeSelf != active)
            target.SetActive(active);
    }

    public static void SetChildActive(Transform root, string childName, bool active)
    {
        if (root == null)
            return;

        Transform child = root.Find(childName);
        if (child != null)
            SetActive(child.gameObject, active);
    }

    public static void SetInteractable(Selectable selectable, bool interactable)
    {
        if (selectable != null)
            selectable.interactable = interactable;
    }

    public static void SetInteractable(bool interactable, params Selectable[] selectables)
    {
        if (selectables == null)
            return;

        for (int i = 0; i < selectables.Length; i++)
            SetInteractable(selectables[i], interactable);
    }

    public static void SetText(TMP_Text text, string value)
    {
        if (text != null)
            text.text = value ?? string.Empty;
    }

    public static void ClearInput(TMP_InputField input, bool clearSelection = true)
    {
        if (input == null)
            return;

        input.text = string.Empty;

        if (clearSelection)
            ClearSelection();
    }

    public static void ClearInputs(bool clearSelection, params TMP_InputField[] inputs)
    {
        if (inputs == null)
            return;

        for (int i = 0; i < inputs.Length; i++)
            ClearInput(inputs[i], clearSelection: false);

        if (clearSelection)
            ClearSelection();
    }

    public static void ClearSelection()
    {
        EventSystem.current?.SetSelectedGameObject(null);
    }
}

// Keep the exact button and delegate so teardown never removes another owner's listeners.
internal sealed class ButtonBindings
{
    private readonly List<(Button button, UnityAction action)> bindings = new();

    public void Bind(Button button, UnityAction action)
    {
        if (button == null) return;
        button.onClick.AddListener(action);
        bindings.Add((button, action));
    }

    public void Clear()
    {
        foreach (var (button, action) in bindings)
            if (button != null) button.onClick.RemoveListener(action);
        bindings.Clear();
    }
}
