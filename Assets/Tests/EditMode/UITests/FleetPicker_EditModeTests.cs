using System.Linq;
using NUnit.Framework;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

public class FleetPicker_EditModeTests
{
    [TestCase(false)]
    [TestCase(true)]
    public void Search_uses_original_dropdown_indices_and_rejects_replaced_options(bool rebuild)
    {
        using var rig = SimTestBootstrap.CreateBasic(1);
        var canvas = new GameObject("Canvas", typeof(RectTransform), typeof(Canvas)).GetComponent<Canvas>();
        canvas.transform.SetParent(rig.Root.transform, false);
        var dropdown = new GameObject("Fleet", typeof(RectTransform), typeof(TMP_Dropdown)).GetComponent<TMP_Dropdown>();
        dropdown.transform.SetParent(canvas.transform, false);
        dropdown.ClearOptions();
        for (int i = 1; i <= 1000; i++)
            dropdown.options.Add(new TMP_Dropdown.OptionData($"Ship {i}"));

        var map = new GroundTrackMap(rig.Ctx, canvas, dropdown.transform);
        map.OpenDropdown(dropdown, "Track body");
        Assert.IsTrue(map.FlightPickerOpen);
        var search = canvas.GetComponentInChildren<TMP_InputField>();
        var menu = search.transform.parent;
        Assert.AreEqual(10, menu.GetComponentsInChildren<Button>().Count(b => b.name.StartsWith("Option ")));
        search.text = "ship 1000";
        var result = menu.GetComponentsInChildren<Button>().Single(b => b.name.StartsWith("Option "));
        if (rebuild)
        {
            dropdown.ClearOptions();
            for (int i = 1; i <= 1000; i++)
                dropdown.options.Add(new TMP_Dropdown.OptionData($"Ship {i}"));
        }
        result.onClick.Invoke();
        Assert.AreEqual(rebuild ? 0 : 999, dropdown.value);
        Assert.IsFalse(map.FlightPickerOpen);
    }
}
