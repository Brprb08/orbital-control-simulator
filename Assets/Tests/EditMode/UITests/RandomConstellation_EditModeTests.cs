using NUnit.Framework;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

public class RandomConstellation_EditModeTests
{
    [Test]
    public void Random_button_follows_the_selected_placement_mode()
    {
        var root = new GameObject("Random", typeof(RectTransform), typeof(Button));
        try
        {
            var label = new GameObject("Label", typeof(RectTransform), typeof(TextMeshProUGUI)).GetComponent<TMP_Text>();
            label.transform.SetParent(root.transform, false);
            root.SetActive(false);
            var dropdown = new GameObject("Mode", typeof(RectTransform), typeof(TMP_Dropdown)).GetComponent<TMP_Dropdown>();
            dropdown.transform.SetParent(root.transform, false);
            dropdown.AddOptions(new System.Collections.Generic.List<string> { "Cartesian", "TLE / GP", "Kepler", "Constellation" });
            var refs = new UIReferences.Placement
            {
                placementModeDropdown = dropdown,
                randomSatelliteButton = root.GetComponent<Button>()
            };
            var ui = new PlacementUIController(refs, null);
            var view = new UIRoot.Visibility(CameraMode.Free, false, true, false, false);
            foreach (int i in new[] { 0, 1, 2, 3, 0 })
            {
                dropdown.value = i;
                ui.Apply(view);
                Assert.AreEqual(i == 3, ui.IsConstellation);
                Assert.AreEqual(i == 3 ? "Place Random Constellation" : "Place Random Satellite", label.text);
            }
        }
        finally { Object.DestroyImmediate(root); }
    }

    [Test]
    public void Generated_layout_fits_every_remaining_capacity()
    {
        var state = Random.state;
        var root = new GameObject("Spawner");
        try
        {
            Random.InitState(123);
            var builder = new PlacementSpawnBuilder(null, null, root.AddComponent<SatelliteSpawner>(),
                10000, 3.986004418e14, 6371000);
            Assert.IsFalse(builder.TryBuildRandomConstellation(0, out _, out _));
            Assert.IsFalse(builder.TryBuildRandomConstellation(1, out _, out _));
            for (int capacity = 2; capacity <= 50; capacity++)
            {
                Assert.IsTrue(builder.TryBuildRandomConstellation(capacity, out var data, out var error), error);
                Assert.That(data.Members.Count, Is.InRange(2, capacity));
                Assert.AreEqual(data.Definition.TotalSatellites, data.Members.Count);
                if (capacity >= 6) Assert.GreaterOrEqual(data.Definition.Planes, 2);
                foreach (var member in data.Members)
                    Assert.That(member.Spawn.Position.magnitude, Is.InRange(682f, 798f));
            }
        }
        finally
        {
            Random.state = state;
            Object.DestroyImmediate(root);
        }
    }
}
