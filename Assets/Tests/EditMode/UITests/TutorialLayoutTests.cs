using NUnit.Framework;
using UnityEngine;
using Dock = TutorialUIController.Dock;

public sealed class TutorialLayoutTests
{
    [TestCase(1920, 1080)]
    [TestCase(1920, 1440)]
    [TestCase(1920, 2200)]
    [TestCase(2560, 1080)]
    public void GuideKeepsLaunchReadoutAndRelativeControlsClear(int width, int height)
    {
        var hud = new GameObject("HUD", typeof(RectTransform));
        try
        {
            RectTransform Child(string name, int w, int h)
            {
                var rt = (RectTransform)new GameObject(name, typeof(RectTransform)).transform;
                rt.SetParent(hud.transform, false);
                rt.sizeDelta = new Vector2(w, h);
                return rt;
            }
            var canvas = (RectTransform)hud.transform;
            canvas.sizeDelta = new Vector2(width, height);
            var panel = Child("Guide", 468, 426);
            var readout = Child("Launch", 440, 520);
            var home = readout.anchoredPosition = new Vector2(-684, -44);
            var ui = new TutorialUIController(new UIReferences.Tutorial { tutorialPanel = panel.gameObject }, null);
            float Edge(Vector2 corner) => panel.TransformPoint(corner).y;
            ui.FitGuide(canvas, Dock.Launch, readout);
            Assert.LessOrEqual(Edge(panel.rect.max), canvas.rect.yMax - 70);
            Assert.Greater(Edge(panel.rect.min), readout.anchoredPosition.y + 275);
            Assert.Greater(readout.anchoredPosition.y - 282, canvas.rect.yMin);
            panel.gameObject.SetActive(false);
            ui.FitGuide(canvas, Dock.Launch, readout);
            Assert.AreEqual(home, readout.anchoredPosition);
            panel.gameObject.SetActive(true);
            ui.FitGuide(canvas, Dock.Flight, readout);
            Assert.Less(panel.TransformPoint(panel.rect.max).x, 667);
            panel.anchoredPosition += Vector2.down * 38;
            var moved = panel.anchoredPosition;
            ui.FitGuide(canvas, Dock.Rendezvous, readout);
            Assert.Greater(panel.TransformPoint(panel.rect.min).x, -310);
            Assert.Less(panel.TransformPoint(panel.rect.max).x, 415);
            Assert.Greater(Edge(panel.rect.min), 0);
            ui.FitGuide(canvas, Dock.Flight, readout);
            Assert.AreEqual(moved, panel.anchoredPosition);
        }
        finally { Object.DestroyImmediate(hud); }
    }
}
