using System;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using Objective = MissionDefinition.Objective;
using Difficulty = MissionDefinition.Difficulty;

// The list and brief occupy the same modal. Only the console owns the flight and planning hold.
internal sealed class MissionPicker
{
    private static readonly (string Name, Objective[] Tasks)[] Groups =
    {
        ("Orbital Basics", new[] { Objective.Apogee, Objective.Circularize, Objective.Trim,
            Objective.Period, Objective.Tilt, Objective.Shape }),
        ("Multi-burn Maneuvers", new[] { Objective.Descend, Objective.Reshape, Objective.Widen,
            Objective.Climb, Objective.Transfer }),
        ("Orbital Navigation", new[] { Objective.Recovery, Objective.TimedOrbit, Objective.LongExposure,
            Objective.Realign, Objective.Switchback }),
        ("Rendezvous Basics", new[] { Objective.Phase, Objective.Pursuit, Objective.DropIn, Objective.Crossing,
            Objective.InclinedArrival }),
        ("Constellations", new[] { Objective.FillTheGaps, Objective.DeadAir, Objective.CloseCall, Objective.KnockOnEffect, Objective.LastWindow })
    };

    private readonly GameObject sheet;
    private readonly RectTransform panel;
    private readonly TMP_FontAsset font;
    private readonly TMP_Text heading, progress;
    private readonly Button[] groups = new Button[Groups.Length];
    private readonly RectTransform[] lists = new RectTransform[Groups.Length];
    private readonly Button[] rows = new Button[MissionDefinition.Count];
    private readonly TMP_Text[] marks = new TMP_Text[MissionDefinition.Count];
    private readonly int[] wins = new int[Groups.Length];
    private readonly TMP_Text[] totals = new TMP_Text[Groups.Length];
    private readonly Func<Objective, Difficulty, bool> completed;
    private readonly Button back, toReport;
    private int selected;

    internal bool Visible => panel.gameObject.activeSelf;
    internal string GroupName => Groups[selected].Name;

    internal MissionPicker(GameObject sheet, TMP_FontAsset font, Action<Objective> choose,
        Action toSandbox, Action returnToReport, Func<Objective, Difficulty, bool> completed)
    {
        this.sheet = sheet;
        this.font = font;
        this.completed = completed;
        panel = Box(sheet.transform.parent, "Mission picker", 0, 0, 1060, 624);
        panel.gameObject.SetActive(false);
        panel.gameObject.AddComponent<Image>().color = FlightTheme.Surface;
        var rail = Box(panel, "Groups", -350, 0, 360, 624);
        rail.gameObject.AddComponent<Image>().color = FlightTheme.Field;
        FlightTheme.Rule(panel, FlightTheme.Accent, height: 4);

        var title = Label(rail, "Missions", 0, 252, 272, 34, FlightTheme.Ink, true);
        title.margin = new Vector4(42, 0, 0, 0);
        FlightGlyph.Add(title.transform, FlightGlyph.Symbol.Flag, 13, 29, FlightTheme.Accent);
        heading = Label(panel, "", 60, 252, 408, 29, FlightTheme.Ink, true);
        progress = Label(panel, "", 392, 252, 220, 19, FlightTheme.Muted);
        progress.alignment = TextAlignmentOptions.MidlineRight;

        for (int i = 0; i < Groups.Length; i++)
        {
            int index = i;
            var (name, tasks) = Groups[i];
            var button = groups[i] = Control(rail, name, 0, 170 - i * 72, 308, 62, () => SelectGroup(index));
            Label(button.transform, name, -24, 0, 224, 21, FlightTheme.Ink);
            totals[i] = Label(button.transform, "", 113, 0, 46, 18, FlightTheme.Muted);
            totals[i].alignment = TextAlignmentOptions.MidlineRight;

            var list = lists[i] = Box(panel, name + " missions", 179, 0, 646, 624);
            for (int j = 0; j < tasks.Length; j++)
            {
                var task = tasks[j];
                var mission = new MissionDefinition(Difficulty.Easy, task);
                var row = rows[(int)task] = Control(list, mission.Title, 0, 170 - j * 82, 646, 74, () => choose(task));
                Label(row.transform, $"{mission.Number:00}", -279, 0, 42, 20, FlightTheme.Accent, true);
                Label(row.transform, mission.Title, -40, 13, 418, 22, FlightTheme.Ink, true);
                Label(row.transform, mission.ShortGoal(), -40, -14, 418, 18, FlightTheme.Muted);
                var mark = marks[(int)task] = Label(row.transform, "", 222, 0, 88, 17, FlightTheme.Good);
                mark.alignment = TextAlignmentOptions.MidlineRight;
                mark.rectTransform.sizeDelta = new Vector2(88, 48);
                FlightGlyph.Add(row.transform, FlightGlyph.Symbol.Arrow, -30, 21, FlightTheme.Muted);
            }
        }

        Button ReturnButton(string caption, int y, Action action)
        {
            var button = Control(rail, caption, 0, y, 308, 54, action);
            Label(button.transform, caption, 0, 0, 280, 20, FlightTheme.Ink).alignment = TextAlignmentOptions.Midline;
            return button;
        }
        if (returnToReport != null) toReport = ReturnButton("Back to report", -190, returnToReport);
        back = ReturnButton("Back to sandbox", -256, toSandbox);
    }

    internal void Show(Objective task)
    {
        sheet.SetActive(false);
        for (int i = 0; i < Groups.Length; i++)
        {
            int count = 0;
            foreach (var objective in Groups[i].Tasks)
            {
                Difficulty? best = completed(objective, Difficulty.Hard) ? Difficulty.Hard :
                    completed(objective, Difficulty.Normal) ? Difficulty.Normal :
                    completed(objective, Difficulty.Easy) ? Difficulty.Easy : null;
                if (best.HasValue) count++;
                marks[(int)objective].text = best.HasValue ? $"Cleared\n{best}" : "";
            }
            wins[i] = count;
            totals[i].text = $"{count}/{Groups[i].Tasks.Length}";
        }
        SelectGroup(Array.FindIndex(Groups, group => Array.IndexOf(group.Tasks, task) >= 0));
        panel.gameObject.SetActive(true);
        rows[(int)task].Select();
    }

    internal void Hide()
    {
        panel.gameObject.SetActive(false);
        sheet.SetActive(true);
        UIHelpers.ClearSelection();
    }

    private void SelectGroup(int index)
    {
        selected = index;
        heading.text = GroupName;
        var tasks = Groups[index].Tasks;
        var first = rows[(int)tasks[0]];
        for (int i = 0; i < groups.Length; i++)
        {
            lists[i].gameObject.SetActive(i == index);
            groups[i].image.color = i == index ? FlightTheme.Primary : FlightTheme.Shelf;
            totals[i].color = i == index ? FlightTheme.Ink : FlightTheme.Muted;
            Link(groups[i], i == 0 ? null : groups[i - 1], i + 1 < groups.Length ? groups[i + 1] : toReport ?? back, null, first);
        }
        if (toReport) Link(toReport, groups[^1], back, null, rows[(int)tasks[^1]]);
        Link(back, toReport ?? groups[^1], null, null, rows[(int)tasks[^1]]);

        for (int i = 0; i < tasks.Length; i++)
        {
            var task = tasks[i];
            Link(rows[(int)task], i == 0 ? null : rows[(int)tasks[i - 1]],
                i + 1 < tasks.Length ? rows[(int)tasks[i + 1]] : null, groups[index], null);
        }
        progress.text = $"{wins[index]} of {tasks.Length} complete";
    }

    // Keep keyboard navigation on this sheet instead of jumping to the HUD behind it.
    private static void Link(Button button, Button up, Button down, Button left, Button right)
    {
        button.navigation = new Navigation
        {
            mode = Navigation.Mode.Explicit, selectOnUp = up, selectOnDown = down,
            selectOnLeft = left, selectOnRight = right
        };
    }

    private static RectTransform Box(Transform parent, string name, float x, float y, float width, float height)
    {
        var rect = (RectTransform)new GameObject(name, typeof(RectTransform)).transform;
        rect.SetParent(parent, false);
        FlightPanelStyle.Place(rect, x, y, width, height);
        return rect;
    }

    private static Button Control(Transform parent, string name, float x, float y, float width, float height, Action click)
    {
        var rect = Box(parent, name, x, y, width, height);
        var image = rect.gameObject.AddComponent<Image>();
        FlightTheme.Finish(image, FlightTheme.Shelf);
        var button = rect.gameObject.AddComponent<Button>();
        button.targetGraphic = image;
        FlightTheme.Feedback(button);
        button.onClick.AddListener(click.Invoke);
        return button;
    }

    private TMP_Text Label(Transform parent, string text, float x, float y, float width, int size, Color32 color, bool bold = false)
    {
        var label = Box(parent, "Label", x, y, width, size + 8).gameObject.AddComponent<TextMeshProUGUI>();
        label.raycastTarget = false;
        label.font = font;
        label.fontSize = label.fontSizeMax = size;
        label.fontSizeMin = size - 2;
        label.enableAutoSizing = true;
        label.overflowMode = TextOverflowModes.Truncate;
        label.fontStyle = bold ? FontStyles.Bold : FontStyles.Normal;
        label.alignment = TextAlignmentOptions.MidlineLeft;
        label.textWrappingMode = TextWrappingModes.NoWrap;
        label.color = color;
        label.text = text;
        return label;
    }
}
