using System;
using UnityEngine;

public enum TrajectoryDragRefreshTransition
{
    None,
    EnteredDragPassage,
    ExitedDragPassage
}

[Serializable]
public sealed class TrajectoryDragRefreshPolicy
{
    // Expensive continuous drag previews stay near the dense-atmosphere passage.
    // These are rendering-work thresholds, not the physical atmosphere ceiling.
    [SerializeField, Min(0f)] private float enterAltitudeKm = 480f;
    [SerializeField, Min(0f)] private float exitAltitudeKm = 520f;

    private bool useHighOrbitDrag;
    public bool DragRefreshOrbitActive { get; private set; }
    public bool LongDragPassageRefreshActive { get; private set; }

    public void Reset()
    {
        useHighOrbitDrag = false;
        DragRefreshOrbitActive = false;
        LongDragPassageRefreshActive = false;
    }

    public TrajectoryDragRefreshTransition Update(NBody trackedBody, BodyService bodyService, bool isThrusting)
    {
        bool wasPassageActive = LongDragPassageRefreshActive;
        useHighOrbitDrag = false;
        DragRefreshOrbitActive = false;

        if (trackedBody == null || bodyService == null || bodyService.CentralBody == null || isThrusting)
        {
            LongDragPassageRefreshActive = false;
        }
        else
        {
            OrbitalParameters orbitalParameters = OrbitalCalculations.TryParams(trackedBody, bodyService);
            if (orbitalParameters.isValid)
                DragRefreshOrbitActive =
                    trackedBody.EffectiveDrag > 0f &&
                    (orbitalParameters.perigeeRadius - bodyService.CentralBody.radius) * SimulationUnits.KilometersPerUnit <=
                    TrajectoryPredictionPlanner.DragPeriapsisThresholdKm;

            if (!DragRefreshOrbitActive)
            {
                LongDragPassageRefreshActive = false;
            }
            else
            {
                // A full high-altitude coast fits the native display budget. Keep the
                // passage policy for deep dips and transfers that would be truncated.
                double periapsisKm = (orbitalParameters.perigeeRadius - bodyService.CentralBody.radius) *
                    SimulationUnits.KilometersPerUnit;
                useHighOrbitDrag = periapsisKm >= enterAltitudeKm &&
                    !TrajectoryPredictionPlanner.IsLongDragTransferOrbit(trackedBody, bodyService, orbitalParameters);
                float currentAltitudeKm = (float)trackedBody.altitude * SimulationUnits.KilometersPerUnit;
                float thresholdKm = wasPassageActive ? exitAltitudeKm : enterAltitudeKm;
                LongDragPassageRefreshActive = currentAltitudeKm <= thresholdKm;
            }
        }

        if (LongDragPassageRefreshActive == wasPassageActive)
            return TrajectoryDragRefreshTransition.None;

        return LongDragPassageRefreshActive
            ? TrajectoryDragRefreshTransition.EnteredDragPassage
            : TrajectoryDragRefreshTransition.ExitedDragPassage;
    }

    public TrajectoryPredictionRequest ResolveRequest(
        NBody body,
        NBody trackedBody,
        TrajectoryPredictionRequest request)
    {
        if (body == null || body != trackedBody || !DragRefreshOrbitActive || LongDragPassageRefreshActive || useHighOrbitDrag)
            return request;

        if (request.Backend == TrajectoryPredictionBackend.NativeMatched)
            return request.WithBackend(TrajectoryPredictionBackend.GpuGravity);

        return request;
    }

    public bool ShouldSuppressContinuousRefresh(NBody body, NBody trackedBody)
    {
        return body == trackedBody && DragRefreshOrbitActive && !LongDragPassageRefreshActive && !useHighOrbitDrag;
    }
}
