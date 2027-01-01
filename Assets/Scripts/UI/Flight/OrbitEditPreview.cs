using System;
using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UI;
using TMPro;
using static FlightControls;

internal sealed partial class OrbitEditor
{
    private RectTransform previewFrame;
    private GroundTrackPlot previewPlot;
    private RawImage previewEarth, previewHeat;
    private TMP_Text previewTitle, previewStatus, traceLegend;
    private Material ghostMaterial;
    private Mesh ghostMesh;
    private Camera ghostCamera;
    private readonly List<Vector3> ghostPoints = new();
    private readonly List<int> ghostTriangles = new();

    private void BuildMapPreview()
    {
        previewFrame = Box(shield, "Proposed ground track", 0, 0, 1536, 768);
        previewEarth = previewFrame.gameObject.AddComponent<RawImage>();
        previewEarth.color = earth.color;
        var clip = Box(previewFrame, "Coverage", 0, 0, 1536, 768);
        clip.gameObject.AddComponent<RectMask2D>();
        previewHeat = clip.gameObject.AddComponent<RawImage>();
        previewPlot = Box(clip, "Orbit preview", 0, 0, 1536, 768).gameObject.AddComponent<GroundTrackPlot>();
        previewPlot.raycastTarget = false;
        previewPlot.RuleAt = index => ctx.Uplinks.Rule(index);
        previewTitle = Text(previewFrame, "", -106, 445, 1288, 32);
        MakeButton("Analysis", 667, 445, 202, toggleAnalysis, previewFrame);
        traceLegend = Text(previewFrame, Cyan + "Solid   /   Proposed</color>        <color=#FFCC80>Dashed   /   Current</color>        One orbit each   /   " + GroundTrackAnalysis.ModelLabel(ctx),
            0, 404, 1500, 23);
        previewStatus = Text(previewFrame, "", 0, -432, 1500, 26);
    }

    internal void ShowStatus(bool visible)
    {
        if (previewStatus) previewStatus.enabled = visible;
    }

    internal void UpdateMapPreview()
    {
        var p = previewPlot;
        previewEarth.texture = earth.texture;
        p.Sites.Clear();
        p.Sites.AddRange(livePlot.Sites);
        p.ActiveSite = livePlot.ActiveSite;
        p.Sun = livePlot.Sun;
        p.ResetPositions(ctx.Uplinks.FootprintMask(p.ActiveSite), edit.Earth.radius);
        p.Selected = edit.Focus;
        p.Coverage = edit.Group == null ? 1 : 3;
        p.ShowBeam = livePlot.ShowBeam;
        var local = Quaternion.Inverse(edit.Earth.transform.rotation);
        int links = 0;
        foreach (var item in edit.Draft)
        {
            var pos = local * item.Spawn.Position;
            p.AddPosition(pos);
        }
        for (int i = 0; i < p.Sites.Count; i++) links += p.LinkCount(i);
        p.Links = links > 256 ? 1 : 0;
        p.BeamLimit = p.Mask.Beam(p.Caps[p.Selected].magnitude, p.Radius);
        if (previewHeat.enabled) previewHeat.texture = p.RefreshHeatmap();
        void Trace(List<Vector2> points, double3 r, double3 v)
        {
            points.Clear();
            double mu = edit.Mu / (edit.Unit * edit.Unit * edit.Unit);
            double inv = 2 / math.length(r) - math.lengthsq(v) / mu;
            if (!(inv > 0)) return;
            double period = 2 * Math.PI / Math.Sqrt(mu * inv * inv * inv);
            var path = new CoastPath(r, v, edit.Target);
            for (int i = 0; i <= GroundTrackPlot.Samples; i++)
            {
                double seconds = i * period / GroundTrackPlot.Samples;
                if (!path.At(mu, seconds, out var sample)) break;
                points.Add(GroundTrackPlot.ProjectSatellite(Quaternion.AngleAxis(SimulationSky.EarthRotationRate *
                    (float)seconds, Vector3.up) * (local * sample.ToVector3())));
            }
        }
        var proposed = edit.Draft[p.Selected].Spawn;
        Trace(p.Track, proposed.ExactPosition, proposed.ExactVelocity);
        p.OriginalTrack.Clear();
        if (compare && changed) Trace(p.OriginalTrack, edit.Target.state.position - edit.Earth.state.position,
            edit.Target.state.velocity - edit.Earth.state.velocity);
        p.SetVerticesDirty();
        string label = changed ? "Proposed" : edit.Group == null ? "Current" : "Saved design";
        traceLegend.text = Cyan + "Solid   /   " + label + "</color>" +
            (compare && changed ? "      <color=#FFCC80>Dashed   /   Current</color>" : "") + "      One orbit   /   " + GroundTrackAnalysis.ModelLabel(ctx);
        previewTitle.text = $"GROUND TRACK    /    PAUSED      {Cyan}{edit.Draft.Count} {(edit.Draft.Count == 1 ? "satellite" : "satellites")}</color>     {links} station {(links == 1 ? "link" : "links")}";
        previewStatus.text = edit.Group == null ? "Gold ring   /   Usable coverage" :
            "Satellites in range     0 dark     <color=#718FFF>1</color>     <color=#42BEFF>2-3</color>     <color=#37E9B8>4-5</color>     <color=#FFCB58>6-8</color>     <color=#FF7967>9+</color>";
    }

    private void ClearGhost()
    {
        ghostPoints.Clear();
        ghostTriangles.Clear();
    }

    private void GhostQuad(Vector3 a, Vector3 b, Vector3 c, Vector3 d)
    {
        int n = ghostPoints.Count;
        ghostPoints.Add(a); ghostPoints.Add(b); ghostPoints.Add(c); ghostPoints.Add(d);
        ghostTriangles.Add(n); ghostTriangles.Add(n + 1); ghostTriangles.Add(n + 2);
        ghostTriangles.Add(n); ghostTriangles.Add(n + 2); ghostTriangles.Add(n + 3);
    }

    private void BuildGhost()
    {
        ghostCamera = Camera.main;
        if (!ghostCamera) return;
        if (!ghostMaterial)
        {
            var shader = Shader.Find("Custom/ConstellationIndicator") ?? Shader.Find("Sprites/Default");
            if (!shader) return;
            ghostMaterial = new Material(shader) { renderQueue = (int)RenderQueue.Transparent + 5 };
            ghostMaterial.SetColor(ghostMaterial.HasProperty("_BaseColor") ? "_BaseColor" : "_Color",
                new Color(1, .76f, .26f, .72f));
            ghostMesh = new Mesh { name = "Proposed orbits", indexFormat = IndexFormat.UInt32 };
        }
        var camera = ghostCamera.transform;
        var eye = camera.position - edit.Earth.RenderPosition;
        float pixel = 2 * Mathf.Tan(ghostCamera.fieldOfView * Mathf.Deg2Rad / 2) / Mathf.Max(1, ghostCamera.pixelHeight);
        float Size(Vector3 p) => Mathf.Max(1, Vector3.Dot(p - eye, camera.forward)) * pixel;
        var d = edit.Design;
        foreach (var member in edit.Draft)
        {
            var pos = member.Spawn.Position;
            var right = camera.right * (Size(pos) * 8);
            var up = camera.up * (Size(pos) * 8);
            GhostQuad(pos - right, pos + up, pos + right, pos - up);
            if (member.SlotIndex != 0) continue;
            var last = Vector3.zero;
            for (int i = 0; i <= 256; i++)
            {
                var (r, _) = KeplerUtils.FromElements(d.SemiMajorAxisMeters, d.Eccentricity, d.InclinationDeg,
                    d.RaanStartDeg + member.PlaneIndex * d.RaanSpreadDeg / d.Planes, d.ArgumentOfPerigeeDeg,
                    360.0 * i / 256, edit.Mu);
                var point = FrameUtils.EciToUnity(r, edit.Unit);
                var side = Vector3.Cross(point - last, eye - last).normalized * (Size(point) * 1.35f);
                if (i > 0) GhostQuad(last - side, last + side, point + side, point - side);
                last = point;
            }
        }
        ghostMesh.Clear();
        ghostMesh.SetVertices(ghostPoints);
        ghostMesh.SetTriangles(ghostTriangles, 0);
    }

    private void DrawGhost()
    {
        if (ghostMesh && ghostCamera && ghostPoints.Count > 0)
            Graphics.DrawMesh(ghostMesh, Matrix4x4.Translate(edit.Earth.RenderPosition), ghostMaterial,
                0, ghostCamera, 0, null, ShadowCastingMode.Off, false);
    }
}
