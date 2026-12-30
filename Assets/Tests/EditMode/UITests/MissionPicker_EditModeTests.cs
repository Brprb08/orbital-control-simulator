using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using Difficulty = MissionDefinition.Difficulty;
using Objective = MissionDefinition.Objective;

public class MissionPicker_EditModeTests
{
    private GameObject root, sheet;
    private readonly List<Objective> picks = new();
    private Button[] Visible => root.GetComponentsInChildren<Button>();
    private Button Find(string name) => Visible.Single(b => b.name == name);

    [SetUp]
    public void SetUp()
    {
        root = new GameObject("Overlay", typeof(RectTransform), typeof(Canvas));
        sheet = new GameObject("Brief", typeof(RectTransform));
        sheet.transform.SetParent(root.transform, false);
        picks.Clear();
    }

    [TearDown]
    public void TearDown() => UnityEngine.Object.DestroyImmediate(root);

    [Test]
    public void Every_mission_is_reachable_once_by_group_and_title()
    {
        var picker = new MissionPicker(sheet, TMP_Settings.defaultFontAsset, picks.Add,
            () => { }, null, (_, _) => false);
        picker.Show(Objective.Apogee);
        Assert.IsFalse(sheet.activeSelf);
        Assert.AreEqual("Orbital Basics", picker.GroupName);
        var groups = new[] { "Orbital Basics", "Multi-burn Maneuvers", "Orbital Navigation", "Rendezvous Basics", "Constellations" };
        foreach (var name in groups)
        {
            Find(name).onClick.Invoke();
            Assert.AreEqual(name, picker.GroupName);
            foreach (var row in Visible.Where(b => !groups.Contains(b.name) && b.name != "Back to sandbox"))
            {
                row.onClick.Invoke();
                var mission = new MissionDefinition(Difficulty.Easy, picks.Last());
                Assert.AreEqual(mission.Title, row.name);
                Assert.IsTrue(row.GetComponentsInChildren<TMP_Text>().Any(t => t.text == $"{mission.Number:00}"));
                Assert.AreEqual(Find(name), row.navigation.selectOnLeft);
            }
        }
        CollectionAssert.AreEquivalent(Enum.GetValues(typeof(Objective)), picks);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Returning_shows_correct_group_and_counts_each_win_once(bool fromReport)
    {
        bool won = false;
        bool returned = false, sandbox = false;
        var picker = new MissionPicker(sheet, TMP_Settings.defaultFontAsset, picks.Add, () => sandbox = true,
            fromReport ? () => returned = true : (Action)null, (task, level) => won && task == Objective.Crossing && level != Difficulty.Easy);
        picker.Show(Objective.Apogee);
        Find("Rendezvous Basics").onClick.Invoke();
        Find("Crossing Paths").onClick.Invoke();
        CollectionAssert.AreEqual(new[] { Objective.Crossing }, picks);
        Assert.IsFalse(Visible.Any(b => b.name == "A Little Higher"));
        picker.Hide();
        Assert.IsTrue(sheet.activeSelf);
        won = true;
        picker.Show(picks.Single());
        Assert.AreEqual("Rendezvous Basics", picker.GroupName);
        Assert.IsTrue(Find("Crossing Paths").GetComponentsInChildren<TMP_Text>().Any(t => t.text == "Cleared\nHard"));
        Assert.IsTrue(root.GetComponentsInChildren<TMP_Text>().Any(t => t.text == "1 of 5 complete"));
        Assert.IsTrue(Find("Rendezvous Basics").GetComponentsInChildren<TMP_Text>().Any(t => t.text == "1/5"));
        Find("Orbital Basics").onClick.Invoke();
        Assert.IsTrue(root.GetComponentsInChildren<TMP_Text>().Any(t => t.text == "0 of 6 complete"));
        if (fromReport) Find("Back to report").onClick.Invoke();
        Assert.AreEqual(fromReport, returned);
        Assert.IsFalse(sandbox);
        Find("Back to sandbox").onClick.Invoke();
        Assert.IsTrue(sandbox);
    }
}
