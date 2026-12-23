using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

internal sealed partial class GroundTrackMap
{
    private enum MapMenu { Scope, Satellite, Links, Layer }
    private MapMenu menu;
    private RectTransform pickerBlock, picker;
    private TMP_Text pickerHeader, range;
    private TMP_InputField search;
    private readonly TMP_Text[] options = new TMP_Text[10];
    private Button previousPage, nextPage;
    private int page;
    private readonly List<(string title, Action choose)> choices = new();
    private readonly List<int> matches = new();

    private TMP_Text MenuButton(string title, float x, float width, MapMenu kind)
    {
        var value = Button(title, x, 456, width, () => ShowPicker(kind, x));
        var box = (RectTransform)value.transform.parent;
        box.sizeDelta = new Vector2(width, 72);
        value.richText = false;
        value.alignment = TextAlignmentOptions.MidlineLeft;
        value.rectTransform.sizeDelta = new Vector2(width - 55, 34);
        value.rectTransform.anchoredPosition = new Vector2(-12, -13);
        Text(box, Cyan + title.ToUpperInvariant() + "</color>", 0, 15, width - 30, 16, TextAlignmentOptions.MidlineLeft);
        for (int sign = -1; sign <= 1; sign += 2)
        {
            var edge = Box(box, "Chevron", width / 2 - 23 + sign * 4, 0, 12, 2.5f);
            edge.localRotation = Quaternion.Euler(0, 0, sign * 45);
            edge.gameObject.AddComponent<Image>().raycastTarget = false;
        }
        return value;
    }

    private void BuildPicker()
    {
        pickerBlock = Box(frame, "Dismiss map menu", 0, 0, 6000, 3000);
        var close = pickerBlock.gameObject.AddComponent<Button>();
        close.targetGraphic = pickerBlock.gameObject.AddComponent<Image>();
        close.image.color = new Color(0, 0, 0, .18f);
        close.onClick.AddListener(ClosePicker);
        picker = Box(pickerBlock, "Map choices", 0, 0, 464, 700);
        picker.gameObject.AddComponent<Image>().color = new Color32(4, 22, 37, 255);
        pickerHeader = Text(picker, "", -44, 0, 342, 20, TextAlignmentOptions.MidlineLeft);
        Button("Done", 172, 0, 86, ClosePicker, picker);
        var field = Box(picker, "Satellite search", 0, 0, 430, 46);
        var bg = field.gameObject.AddComponent<Image>();
        bg.color = new Color32(26, 60, 79, 255);
        var area = Box(field, "Viewport", 0, 0, 406, 44);
        area.gameObject.AddComponent<RectMask2D>();
        var label = Text(area, "", 0, 0, 406, 21, TextAlignmentOptions.MidlineLeft);
        label.richText = label.enableAutoSizing = false;
        label.fontSize = 21;
        label.overflowMode = TextOverflowModes.Overflow;
        search = CreateInput(field, area, bg, label);
        search.placeholder = Text(area, "Search by name or slot, e.g. P03-02", 0, 0, 406, 19, TextAlignmentOptions.MidlineLeft);
        search.onValueChanged.AddListener(FilterChoices);
        for (int i = 0; i < options.Length; i++)
        {
            int row = i;
            options[i] = Button("Option " + i, 0, 0, 430, () =>
            {
                bool onMap = IsOpen;
                int index = matches[page * options.Length + row];
                var select = choices[index].choose;
                var source = DropdownCurrent ? dropdown : null;
                ClosePicker();
                if (source) source.value = index;
                else select?.Invoke();
                nextRefresh = 0;
                if (onMap)
                {
                    if (menu == MapMenu.Scope || menu == MapMenu.Satellite) InvalidateAnalysis();
                    Tick();
                }
            }, picker);
            options[i].richText = false;
            options[i].alignment = TextAlignmentOptions.MidlineLeft;
            options[i].rectTransform.sizeDelta = new Vector2(394, 42);
        }
        previousPage = Button("Back 10", -149, 0, 132, () => { page--; RenderPage(); }, picker).GetComponentInParent<Button>();
        nextPage = Button("Next 10", 149, 0, 132, () => { page++; RenderPage(); }, picker).GetComponentInParent<Button>();
        range = Text(picker, "", 0, 0, 150, 18);
        pickerBlock.gameObject.SetActive(false);
    }

    private void ClosePicker()
    {
        dropdown = null;
        firstOption = null;
        pickerBlock.gameObject.SetActive(false);
        pickerBlock.SetParent(frame, false);
        pickerBlock.localScale = Vector3.one;
        pickerBlock.anchoredPosition = Vector2.zero;
        choices.Clear();
        EventSystem.current?.SetSelectedGameObject(null);
    }

    internal bool FlightPickerOpen => !IsOpen && pickerBlock.gameObject.activeSelf;

    private TMP_Dropdown dropdown;
    private TMP_Dropdown.OptionData firstOption;

    // Both controllers replace the option objects on rebuild. Reject a stale
    // list even when a replacement fleet has exactly the same names and size.
    private bool DropdownCurrent => dropdown && dropdown.isActiveAndEnabled &&
        dropdown.IsInteractable() && dropdown.options.Count == choices.Count &&
        ReferenceEquals(firstOption, dropdown.options[0]);

    internal void CheckDropdown()
    {
        if (firstOption != null && (!DropdownCurrent || Input.GetKeyDown(KeyCode.Escape))) ClosePicker();
    }

    internal void OpenDropdown(TMP_Dropdown source, string title)
    {
        if (IsOpen || Editing || source.options.Count == 0) return;
        PrepareFlightPicker();
        pickerHeader.text = title;
        dropdown = source;
        firstOption = source.options[0];
        for (int i = 0; i < source.options.Count; i++)
            choices.Add((source.options[i].text, null));
        OpenPicker(0);
    }

    private void PrepareFlightPicker()
    {
        CloseFlightCommunications();
        pickerBlock.SetParent(root.parent, false);
        var canvas = (RectTransform)root.parent;
        pickerBlock.localScale = Vector3.one * Mathf.Min(canvas.rect.width / 1720, canvas.rect.height / 1040);
        pickerBlock.SetAsLastSibling();
        menu = MapMenu.Satellite;
        choices.Clear();
    }

    internal void FindMember()
    {
        var constellation = GroupOf(ctx.CameraTracker.CurrentBody);
        if (ctx.ThrustController.IsThrusting) return;
        PrepareFlightPicker();
        pickerHeader.text = "Find satellite";
        void Add(NBody body)
        {
            if (!body || !body.isActiveAndEnabled || body.isReferenceOrbit || !body.CompareTag("Satellite")) return;
            choices.Add((body.name, () =>
            {
                if (!body || !body.isActiveAndEnabled || ctx.ThrustController.IsThrusting ||
                    ctx.BodyRuntimeCoordinator.IsNodeBurnInProgress) return;
                ctx.CameraController.TrackBodyPreservingCameraMode(body);
                if (ctx.TutorialController && ctx.TutorialController.inTutorialMode)
                    ctx.TutorialController.hasSwitchedSatellites = true;
            }));
        }
        if (constellation != null)
            foreach (var plane in constellation.Planes)
                foreach (var member in plane.Members) Add(member);
        if (constellation == null || ctx.BodyService.SatelliteCount>5)
            foreach (var body in ctx.BodyService.Bodies)
                if (constellation == null || GroupOf(body)!=constellation) Add(body);
        OpenPicker(382);
    }

    private void ShowPicker(MapMenu kind, float x)
    {
        panel.gameObject.SetActive(false);
        menu = kind;
        choices.Clear();
        switch (kind)
        {
            case MapMenu.Scope:
                pickerHeader.text = "Which satellites appear?";
                choices.Add(("All satellites", () => { scope = Scope.All; group = null; }));
                choices.Add(("Selected satellite only", () => { scope = Scope.Single; group = null; }));
                groups.Clear();
                foreach (var body in fleet)
                {
                    var record = GroupOf(body);
                    if (record == null || groups.Contains(record)) continue;
                    groups.Add(record);
                    choices.Add(("Constellation   /   " + record.Name, () => { scope = Scope.Constellation; group = record; }));
                }
                break;
            case MapMenu.Satellite:
                pickerHeader.text = "Jump to a satellite";
                foreach (var body in scope == Scope.Constellation ? bodies : fleet)
                    choices.Add((body.name, () => { if (body) selected = body; }));
                break;
            case MapMenu.Links:
                pickerHeader.text = "Draw communication lines";
                choices.Add(("From all stations", () => linkMode = 0));
                choices.Add(("From selected station only", () => linkMode = 1));
                choices.Add(("Hide station lines", () => linkMode = 2));
                break;
            case MapMenu.Layer:
                pickerHeader.text = "Show usable coverage";
                choices.Add(("Selected satellite footprint", () => coverage = 1));
                if (bodies.Count <= GroundTrackPlot.FleetLimit)
                    choices.Add(("All visible satellite footprints", () => coverage = 2));
                choices.Add(("Heatmap of available links", () => coverage = 3));
                choices.Add(("No coverage layer", () => coverage = 0));
                break;
        }
        OpenPicker(x);
    }

    private void OpenPicker(float x)
    {
        pickerBlock.SetAsLastSibling();
        pickerBlock.gameObject.SetActive(true);
        search.gameObject.SetActive(menu == MapMenu.Satellite);
        search.SetTextWithoutNotify("");
        picker.anchoredPosition = new Vector2(Mathf.Clamp(x, -536, 536), 0);
        FilterChoices("");
        if (menu == MapMenu.Satellite) search.ActivateInputField();
    }

    private void FilterChoices(string query)
    {
        matches.Clear();
        query = query.Trim();
        for (int i = 0; i < choices.Count; i++)
            if (choices[i].title.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0) matches.Add(i);
        page = 0;
        RenderPage();
    }

    private void RenderPage()
    {
        int start = page * options.Length;
        float height = 84 + Math.Min(options.Length, matches.Count) * 56 + (menu == MapMenu.Satellite ? 58 : 0) +
            (choices.Count > options.Length || menu == MapMenu.Satellite ? 58 : 0);
        float top = height / 2;
        picker.sizeDelta = new Vector2(464, height);
        picker.anchoredPosition = new Vector2(picker.anchoredPosition.x, 413 - top);
        pickerHeader.rectTransform.anchoredPosition = new Vector2(-44, top - 36);
        ((RectTransform)picker.Find("Done")).anchoredPosition = new Vector2(172, top - 36);
        ((RectTransform)search.transform).anchoredPosition = new Vector2(0, top - 98);
        for (int i = 0; i < options.Length; i++)
        {
            var row = (RectTransform)options[i].transform.parent;
            row.gameObject.SetActive(start + i < matches.Count);
            if (!row.gameObject.activeSelf) continue;
            options[i].text = choices[matches[start + i]].title;
            row.anchoredPosition = new Vector2(0, top - 100 - 56 * i - (menu == MapMenu.Satellite ? 58 : 0));
        }
        bool pages = choices.Count > options.Length || menu == MapMenu.Satellite;
        range.gameObject.SetActive(pages);
        previousPage.gameObject.SetActive(matches.Count>options.Length);
        nextPage.gameObject.SetActive(matches.Count>options.Length);
        previousPage.interactable = page > 0;
        nextPage.interactable = start + options.Length < matches.Count;
        float y = 40 - top;
        ((RectTransform)previousPage.transform).anchoredPosition = new Vector2(-149, y);
        ((RectTransform)nextPage.transform).anchoredPosition = new Vector2(149, y);
        range.rectTransform.anchoredPosition = new Vector2(0, y);
        range.text = matches.Count == 0 ? "No matches" : $"{start + 1}-{Math.Min(start + options.Length, matches.Count)} of {matches.Count}";
    }
}
