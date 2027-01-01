using System;
using UnityEngine;

// The renderer ticks pending input at most ten times a second. A long preview
// replaces any queued edit, and neither kind can overwrite a newer result.
internal sealed class TrajectoryPreviewModule
{
    private readonly TrajectoryLineSet lines;
    private readonly BodyService bodies;
    private readonly TrajectoryComputeController gpu;
    private readonly Func<Vector3[], Vector3[]> clipper, singleOrbitClipper;
    private readonly Vector3[] apogeeLinePoints = new Vector3[2];
    private readonly Vector3[] perigeeLinePoints = new Vector3[2];

    private Vector3 previewPos, previewVel;
    private float previewMass, nextPreview;
    private bool pending;
    private uint generation;

    internal TrajectoryPreviewModule(TrajectoryLineSet lines, BodyService bodies,
        TrajectoryComputeController gpu, Func<Vector3[], Vector3[]> clipper,
        Func<Vector3[], Vector3[]> singleOrbitClipper)
    {
        this.lines = lines;
        this.bodies = bodies;
        this.gpu = gpu;
        this.clipper = clipper;
        this.singleOrbitClipper = singleOrbitClipper;
    }

    internal void Reset()
    {
        generation++;
        pending = false;
        nextPreview = 0;
        ClearLines();
    }

    private void ClearLines()
    {
        lines.Preview?.Clear();
        ClearApsides();
    }

    internal void QuickPreviewFromState(Vector3 startPos, Vector3 startVel, float bodyMass)
    {
        previewPos = startPos;
        previewVel = startVel;
        previewMass = bodyMass;
        pending = true;
        Tick();
    }

    internal void Tick()
    {
        if (!pending || Time.unscaledTime < nextPreview) return;
        nextPreview = Time.unscaledTime + .1f;
        pending = false;
        Show(previewPos, previewVel, previewMass, quick: true);
    }

    internal void QuickPreviewOnceLong(Vector3 startPos, Vector3 startVel, float bodyMass,
        int steps, float dt, bool singleOrbit, bool smoothClosedLoop)
    {
        pending = false;
        nextPreview = 0;
        Show(startPos, startVel, bodyMass, quick: false, steps, dt, singleOrbit, smoothClosedLoop);
    }

    private void Show(Vector3 position, Vector3 velocity, float mass, bool quick,
        int steps = 0, float dt = 0, bool singleOrbit = false, bool smoothClosedLoop = false)
    {
        uint request = ++generation;
        var central = bodies ? bodies.CentralBody : null;
        if (!central)
        {
            ClearLines();
            return;
        }

        UpdateApsides(position, velocity, central);
        Vector3 center = central.transform.position;
        // A geometric ellipse has no time horizon. Clip it before closing the loop.
        if (singleOrbit && TrajectoryConicSampler.TrySampleBoundOrbit(position, velocity, center,
                central.TotalMassKilograms, 768, out Vector3[] ellipse))
        {
            var visible = clipper(ellipse);
            lines.Preview.UpdateLine(visible, smoothClosedLoop: ReferenceEquals(visible, ellipse));
            return;
        }

        if (!gpu)
        {
            ClearLines();
            return;
        }
        if (steps <= 0 || dt <= 0)
            (steps, dt) = TrajectoryPredictionPlanner.PreviewSampling(position - center, velocity,
                central.TotalMassKilograms, quick);

        gpu.CalculateTrajectoryGPU_Async(position, velocity, Mathf.Max(1f, mass),
            new[] { center }, new[] { (float)central.TotalMassKilograms },
            Mathf.Max(.0001f, dt), Mathf.Max(2, steps),
            points =>
            {
                if (request != generation) return;
                if (points == null || points.Length < 2)
                {
                    ClearLines();
                    return;
                }

                var visible = clipper(points);
                bool wholeOrbit = singleOrbit && ReferenceEquals(visible, points);
                if (wholeOrbit) visible = singleOrbitClipper(visible);
                lines.Preview.UpdateLine(visible, smoothClosedLoop && wholeOrbit);
            },
            coalesceKey: "ManeuverPreview", j2Scale: (float)central.J2Scale);
    }

    private void UpdateApsides(Vector3 startPos, Vector3 startVel, NBody central)
    {
        Vector3 center = central.transform.position;
        OrbitalParameters orbit = OrbitalCalculations.CalculateOrbitalParameters(
            central.TotalMassKilograms,
            center.ToDouble3(),
            startPos.ToDouble3(),
            startVel.ToDouble3()
        );

        if (!orbit.isValid)
        {
            ClearApsides();
            return;
        }

        bool hasPerigee = orbit.perigeeRadius > 0f;
        bool hasApogee = orbit.apogeeRadius > 0f;
        bool nearCircular = hasApogee &&
            (orbit.eccentricity <= OrbitalCalculations.SmallEccentricity ||
             Mathf.Abs(orbit.apogeeRadius - orbit.perigeeRadius) < CoastApsides.MinimumSpan);

        DrawApsides(
            center + orbit.apogeePosition,
            hasApogee && !nearCircular,
            center + orbit.perigeePosition,
            hasPerigee && !nearCircular,
            center
        );
    }

    private void DrawApsides(
        Vector3 apogee,
        bool showApogee,
        Vector3 perigee,
        bool showPerigee,
        Vector3 center)
    {
        if (lines.PreviewApogee == null || lines.PreviewPerigee == null)
            return;

        if (showApogee)
        {
            apogeeLinePoints[0] = apogee;
            apogeeLinePoints[1] = center;
            lines.PreviewApogee.UpdateLine(apogeeLinePoints);
        }
        else
        {
            lines.PreviewApogee.Clear();
        }

        if (showPerigee)
        {
            perigeeLinePoints[0] = perigee;
            perigeeLinePoints[1] = center;
            lines.PreviewPerigee.UpdateLine(perigeeLinePoints);
        }
        else
        {
            lines.PreviewPerigee.Clear();
        }
    }

    private void ClearApsides()
    {
        lines.PreviewApogee?.Clear();
        lines.PreviewPerigee?.Clear();
    }
}
