using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using TMPro;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using ApproachKind = TrajectoryMatchedPredictor.ApproachKind;
using EncounterEnd = TrajectoryMatchedPredictor.EncounterEnd;

/// <summary>
/// Rendezvous selection, relative telemetry, marker, and optional visual pair focus.
/// Never transfers spacecraft control. Owned and disposed by FlightUIController.
/// </summary>
public sealed class RendezvousPanelUIController : IDisposable
{
    private readonly ButtonBindings buttons = new();
    private readonly UIReferences.Rendezvous refs;
    private readonly ICameraTracker tracker;
    private readonly BodyService bodies;
    private readonly CameraMovement cameraMovement;
    private readonly TrajectoryRenderer trajectories;
    private readonly BodyRuntimeCoordinator runtime;
    private readonly ManeuverNodeManager maneuvers;
    private readonly Action modeChanged;
    private readonly RendezvousPlanUIController planPanel;
    private Task<TrajectoryMatchedPredictor.EncounterTimeline> encounterTask;
    private TrajectoryMatchedPredictor.EncounterTimeline encounterTimeline;
    private ManeuverNode observedNode, firstOrder, firstTargetOrder;
    private int ownCount, targetCount;
    private double observedBurnTime, observedDuration;
    private BurnType observedBurnType;
    private bool observedUsesVector;
    private Vector3 observedVectorDirection;
    private bool observedFinalized;
    private double planStartEpoch;
    private bool encounterIncludesNode, taskIncludesNode;
    private double encounterSearchStart, taskSearchStart;
    private CancellationTokenSource encounterCancellation;
    private int encounterGeneration, taskGeneration;
    private double encounterEpoch, taskEpoch;
    private float nextEncounterRefresh;
    private bool hasEncounter, showingArrival;
    private ApproachKind approach;
    private TrajectoryMatchedPredictor.Encounter encounter;
    private string encounterMessage = "Select a target to predict closest approach.";
    private TMP_Text controlledPassLabel, targetPassLabel;
    private bool mergedPass;
    private Graphic markerGraphic;
    private RectTransform encounterPanel;
    private Canvas markerCanvas;
    private float nextMarkerTextTime;
    private int markerFrame = -1;
    private readonly HashSet<NBody> registered = new();
    private readonly List<NBody> options = new();
    private static readonly CultureInfo Numbers = CultureInfo.InvariantCulture;
    private NBody controlled;
    private NBody target;
    private float targetModelRadius;
    private bool open;
    private bool optionsDirty = true;
    private float nextReadoutTime;

    public NBody TargetBody => target;
    internal RectTransform PlanSurface => planPanel.Surface;
    internal RectTransform EncounterSurface => encounterPanel;
    internal bool ReviewingTransfer => open && planPanel.Reviewing;
    // A search boundary or a proposed (uncommitted) maneuver is not a pass.
    internal double? CoastPassTime => open && target && hasEncounter && !encounterIncludesNode && approach != ApproachKind.Boundary &&
        encounterTimeline.End == EncounterEnd.Horizon ? encounterEpoch + encounter.Seconds : null;
    internal bool MarkersCovered { private get; set; }
    internal RectTransform DetailedTelemetry { private get; set; }
    internal bool HasOpenDraft => open;
    public bool IsModeActive => open && controlled != null;

    public RendezvousPanelUIController(UIReferences.Rendezvous refs, ICameraTracker tracker, BodyService bodies,
        CameraMovement cameraMovement = null, TrajectoryRenderer trajectories = null,
        BodyRuntimeCoordinator runtime = null, ManeuverNodeManager maneuvers = null,
        Action modeChanged = null)
    {
        this.refs = refs;
        this.tracker = tracker;
        this.bodies = bodies;
        this.cameraMovement = cameraMovement;
        this.trajectories = trajectories;
        this.runtime = runtime;
        this.maneuvers = maneuvers;
        this.modeChanged = modeChanged;
        planPanel = new RendezvousPlanUIController(refs, bodies, runtime, maneuvers, trajectories);
    }

    public void Initialize()
    {
        planPanel.Initialize();
        if (refs.rendezvousPanel && refs.rendezvousReadoutText && refs.rendezvousEncounterText)
        {
            encounterPanel = refs.relativePlot ? refs.relativePlot.transform.parent as RectTransform : null;
            refs.relativePlot?.Bind(buttons);
            foreach (var text in new[] { refs.rendezvousReadoutText, refs.rendezvousEncounterText })
            {
                text.color = FlightPanelStyle.Ink;
                text.fontSize = 18;
                text.lineSpacing = 4;
                text.alignment = TextAlignmentOptions.TopLeft;
                text.raycastTarget = false;
            }
        }
        UIHelpers.UseLiteralNames(refs.rendezvousTargetDropdown);
        if (refs.rendezvousSelectionText) refs.rendezvousSelectionText.richText = false;
        if (refs.rendezvousTargetMarkerText) refs.rendezvousTargetMarkerText.richText = false;
        controlledPassLabel = InitializeEncounterMarker(refs.rendezvousControlledEncounterMarker);
        targetPassLabel = InitializeEncounterMarker(refs.rendezvousTargetEncounterMarker);
        buttons.Bind(refs.rendezvousViewTargetButton, ViewTarget);
        var anchor = refs.rendezvousTargetMarker ?? refs.rendezvousControlledEncounterMarker ?? refs.rendezvousTargetEncounterMarker;
        if (anchor != null) markerCanvas = anchor.GetComponentInParent<Canvas>();
        if (refs.rendezvousTargetMarker != null)
        {
            markerGraphic = refs.rendezvousTargetMarker.GetComponent<Graphic>();
            foreach (Graphic graphic in refs.rendezvousTargetMarker.GetComponentsInChildren<Graphic>(true))
                graphic.raycastTarget = false;
            refs.rendezvousTargetMarker.gameObject.SetActive(false);
        }
        Canvas.willRenderCanvases += UpdateMarker;
        buttons.Bind(refs.rendezvousPanelButton, Toggle);
        buttons.Bind(refs.rendezvousCancelTargetButton, CancelTarget);
        if (refs.rendezvousTargetDropdown != null) refs.rendezvousTargetDropdown.onValueChanged.AddListener(SelectTarget);
        if (tracker != null)
        {
            tracker.OnModeChanged += OnModeChanged;
            tracker.OnTrackedBodyChanged += OnTrackedBodyChanged;
        }
        if (bodies != null) bodies.MembershipChanged += OnMembershipChanged;
        OnMembershipChanged();
    }

    public void Dispose()
    {
        buttons.Clear();
        planPanel.Dispose();
        InvalidateEncounter();
        if (target != null) target.FlightConfigurationChanged -= OnEncounterConfigurationChanged;
        if (controlled != null) controlled.FlightConfigurationChanged -= OnEncounterConfigurationChanged;
        if (encounterTask != null)
        {
            var cancellation = encounterCancellation;
            encounterTask.ContinueWith(completed => { _ = completed.Exception; cancellation.Dispose(); });
            encounterTask = null;
            encounterCancellation = null;
        }
        if (target != null) target.IsRendezvousRenderTarget = false;
        trajectories?.SetRendezvousOrbit(null, false, Color.clear);
        Canvas.willRenderCanvases -= UpdateMarker;
        cameraMovement?.ClearRendezvousFocus();
        SetMarkerVisible(false);
        if (refs.rendezvousTargetDropdown != null) refs.rendezvousTargetDropdown.onValueChanged.RemoveListener(SelectTarget);
        if (tracker != null)
        {
            tracker.OnModeChanged -= OnModeChanged;
            tracker.OnTrackedBodyChanged -= OnTrackedBodyChanged;
        }
        if (bodies != null) bodies.MembershipChanged -= OnMembershipChanged;
        controlled = target = null;
        open = false;
    }

    private bool IsEligible(NBody body) => body != null && registered.Contains(body) &&
        body.isActiveAndEnabled && !body.isCentralBody && !body.isReferenceOrbit;

    private void OnMembershipChanged()
    {
        registered.Clear();
        if (bodies != null)
            foreach (NBody body in bodies.Bodies)
                if (body != null) registered.Add(body);
        optionsDirty = true;
        RefreshSelection();
    }

    private void OnModeChanged(CameraMode mode)
    {
        if (mode == CameraMode.Free)
        {
            ClearTarget("Rendezvous ended on entering Free Cam.");
            open = false;
        }
        RefreshSelection();
    }

    private void OnTrackedBodyChanged(NBody body) => RefreshSelection();

    public void RefreshSelection()
    {
        bool wasActive = IsModeActive;
        NBody selected = CameraVisibilityPolicy.SelectedBody(tracker);
        if (!IsEligible(selected)) selected = null;
        if (!ReferenceEquals(selected, controlled))
        {
            if (controlled != null) controlled.FlightConfigurationChanged -= OnEncounterConfigurationChanged;
            controlled = selected;
            if (controlled != null) controlled.FlightConfigurationChanged += OnEncounterConfigurationChanged;
            ClearTarget("Select another satellite to begin.");
        }
        if (!ReferenceEquals(target, null) && (!IsEligible(target) || target == controlled))
            ClearTarget("Target is no longer available. Select another satellite.");
        if (controlled == null) open = false;
        ApplyVisibility();
        if (wasActive != IsModeActive) modeChanged?.Invoke();
        if (open)
        {
            if (optionsDirty) RebuildOptions();
            RefreshReadouts();
        }
    }

    public void Tick()
    {
        // Target validity and any scheduled plan continue in either UI mode.
        NBody selected = CameraVisibilityPolicy.SelectedBody(tracker);
        if (!ReferenceEquals(selected, controlled) ||
            (controlled != null && !IsEligible(controlled)) ||
            (!ReferenceEquals(target, null) && !IsEligible(target)))
            RefreshSelection();
        UpdateTargetOrbit();
        // Keep the proposal available while the pilot pauses to review it.
        planPanel.Tick(controlled, target, open);
        UpdateEncounter();
        if (planPanel.ConsumePlanOutcome(out string outcome, out bool succeeded) && succeeded)
        {
            // Keep the target frame available to watch drift after braking.
            // An intercept, on the other hand, consumes both spacecraft.
            if (planPanel.KeepTargetOnSuccess && open && IsEligible(target))
                planPanel.FinishCompletedPlan(outcome);
            else ClearTarget(outcome, true);
            RefreshSelection();
            return;
        }
        if (!open || Time.unscaledTime < nextReadoutTime) return;
        nextReadoutTime = Time.unscaledTime + 0.1f;
        if (optionsDirty) RebuildOptions();
        RefreshReadouts();
    }

    internal bool LeaveDraft()
    {
        if (!open) return true;
        if (maneuvers != null && maneuvers.HasRendezvousPlan) return false;
        Toggle(); // ClearTarget cancels the worker, invalidates its result and releases the clock.
        return !open;
    }

    private void Toggle()
    {
        RefreshSelection();
        if (controlled == null || refs.rendezvousPanel == null) return;
        if (open)
        {
            ClearTarget("Rendezvous canceled. Select another satellite to begin.");
            open = false;
        }
        else open = true;
        ApplyVisibility();
        if (open)
        {
            RebuildOptions();
            RefreshReadouts();
        }
        modeChanged?.Invoke();
        EventSystem.current?.SetSelectedGameObject(null);
    }

    private void ApplyVisibility()
    {
        if (!open)
        {
            encounterCancellation?.Cancel();
            HideEncounterMarkers();
        }
        UpdateTargetOrbit();
        bool available = controlled != null;
        UIHelpers.SetActive(refs.rendezvousPanelButton != null ? refs.rendezvousPanelButton.gameObject : null, available);
        UIHelpers.SetActive(refs.rendezvousPanel, available && open);
        UpdateTargetActionVisibility();
        if (!available || !open) HideTargetDropdown();
        if (refs.rendezvousPanelButton != null)
        {
            refs.rendezvousPanelButton.interactable = refs.rendezvousPanel != null;
            FlightHud.Disclosure(refs.rendezvousPanelButton,"Rendezvous",available && open);
        }
    }

    private void HideTargetDropdown()
    {
        // TMP Hide selects the control even when the list is already closed.
        var dropdown = refs.rendezvousTargetDropdown;
        if (dropdown != null && dropdown.IsExpanded) dropdown.Hide();
    }

    private void RebuildOptions()
    {
        optionsDirty = false;
        options.Clear();
        var labels = new List<string> { "Select a target" };
        var names = new Dictionary<string, int>(StringComparer.Ordinal);
        if (bodies != null)
            foreach (NBody body in bodies.Bodies)
                if (IsEligible(body) && body != controlled)
                {
                    options.Add(body);
                    names.TryGetValue(body.name, out int count);
                    names[body.name] = count + 1;
                }
        int selectedIndex = 0;
        foreach (NBody body in options)
        {
            labels.Add(names[body.name] > 1 ? $"{body.name} (ID {body.GetInstanceID()})" : body.name);
            if (body == target) selectedIndex = labels.Count - 1;
        }
        if (refs.rendezvousTargetDropdown != null)
        {
            HideTargetDropdown();
            refs.rendezvousTargetDropdown.ClearOptions();
            refs.rendezvousTargetDropdown.AddOptions(labels);
            refs.rendezvousTargetDropdown.SetValueWithoutNotify(selectedIndex);
            refs.rendezvousTargetDropdown.interactable = controlled != null && options.Count > 0;
        }
    }

    private void SelectTarget(int index)
    {
        NBody previousControlled = controlled;
        NBody candidate = index > 0 && index <= options.Count ? options[index - 1] : null;
        RefreshSelection();
        if (!open || controlled == null || controlled != previousControlled) return;
        if (index == 0) { CancelTarget(); return; }
        if (candidate != target && maneuvers?.HasRendezvousPlan == true && !maneuvers.CanCancelNow(controlled))
        {
            RebuildOptions();
            return;
        }
        if (!IsEligible(candidate) || candidate == controlled)
        {
            optionsDirty = true;
            ClearTarget("Target is no longer available. Select another satellite.");
        }
        else BindTarget(candidate);
        RefreshSelection();
    }

    internal void RestoreObservation(NBody candidate, ScenarioData.Workspace state)
    {
        RefreshSelection();
        if (!controlled || !IsEligible(candidate) || candidate == controlled) return;
        // A restored flight or a pending guidance upload owns its choice
        // of target. A stale UI preference may never replace that plan.
        if (target && target != candidate) return;
        if (!target || !open) RestoreFlight(candidate, null, 0);
        refs.relativePlot?.Restore(state.plotView, state.plotSpan);
        if (state.framePair) cameraMovement?.FrameRendezvousTarget(controlled, candidate, state.pairCamera);
    }

    internal void RestoreFlight(NBody candidate,RendezvousPlanner.Result plan,double epoch)
    {
        SetMissionTarget(candidate);
        open = true;
        // Bind before installing the schedule. The first tick cancels plans on a target change.
        planPanel.Tick(controlled,target,open);
        if (plan != null) planPanel.RestoreFlight(plan,epoch);
        ApplyVisibility();
        RebuildOptions();
        modeChanged?.Invoke();
    }

    internal void SetMissionTarget(NBody candidate)
    {
        RefreshSelection();
        BindTarget(candidate);
    }

    private void BindTarget(NBody candidate)
    {
        cameraMovement?.ClearRendezvousFocus();
        if (target != null)
        {
            target.IsRendezvousRenderTarget = false;
            target.FlightConfigurationChanged -= OnEncounterConfigurationChanged;
        }
        InvalidateEncounter();
        refs.relativePlot?.ResetView();
        target = candidate;
        targetModelRadius = SatelliteModel.Radius(SatelliteModel.Measure(target));
        target.IsRendezvousRenderTarget = true;
        target.FlightConfigurationChanged += OnEncounterConfigurationChanged;
        nextMarkerTextTime = 0f;
    }

    private void ClearTarget(string message, bool completedPlan = false)
    {
        if (completedPlan) planPanel.FinishCompletedPlan(message);
        else planPanel.CancelAll();
        InvalidateEncounter();
        if (target != null) target.FlightConfigurationChanged -= OnEncounterConfigurationChanged;
        if (target != null) target.IsRendezvousRenderTarget = false;
        trajectories?.SetRendezvousOrbit(null, false, Color.clear);
        cameraMovement?.ClearRendezvousFocus();
        SetMarkerVisible(false);
        target = null;
        refs.relativePlot?.ResetView();

        optionsDirty = true;
        UpdateTargetActionVisibility();
        HideTargetDropdown();
        if (refs.rendezvousTargetDropdown != null)
            refs.rendezvousTargetDropdown.SetValueWithoutNotify(0);
    }

    public void CancelTarget()
    {
        if (maneuvers?.HasRendezvousPlan == true && !maneuvers.CanCancelNow(controlled))
        {
            RebuildOptions();
            return;
        }
        ClearTarget("Target canceled. Select another satellite to begin.");
        RefreshSelection();
    }

    private void RefreshReadouts()
    {
        UpdateTargetActionVisibility();
        if (encounterPanel) UIHelpers.SetActive(encounterPanel.gameObject, target != null);
        if (refs.rendezvousViewTargetButton != null)
        {
            refs.rendezvousViewTargetButton.interactable = controlled != null && target != null && cameraMovement != null;
            TMP_Text label = refs.rendezvousViewTargetButton.GetComponentInChildren<TMP_Text>(true);
            if (label != null) label.text = cameraMovement != null && cameraMovement.IsRendezvousView
                ? "Return to Satellite" : "View Target";
        }
        if (refs.rendezvousSelectionText != null)
            refs.rendezvousSelectionText.text = $"Controlled:   {(controlled != null ? controlled.name : "None")}";
        if (refs.rendezvousCancelTargetButton != null) refs.rendezvousCancelTargetButton.interactable = target != null;
        if (refs.rendezvousReadoutText != null) refs.rendezvousReadoutText.text = CurrentReadout();
        if (refs.relativePlot && controlled && target && runtime && open)
        {
            var live = new TrajectoryMatchedPredictor.EncounterSample(runtime.SimulationTimeSeconds - encounterEpoch,
                controlled.state.position, target.state.position, controlled.state.velocity, target.state.velocity);
            ManeuverNodeTiming.TryGetBoundOrbitPeriod(bodies, target, out float period);
            refs.relativePlot.Show(live, hasEncounter ? encounterTimeline : null,
                hasEncounter && approach != ApproachKind.Boundary ? encounter.Seconds : -1, showingArrival, period,
                (controlled.radius + target.radius) * SimulationUnits.MetersPerUnit);
        }
        if (refs.rendezvousEncounterText != null) refs.rendezvousEncounterText.text = EncounterReadout();
    }

    private string CurrentReadout()
    {
        if (controlled == null || target == null) return "";
        if (!TryMeasure(controlled.state.position, controlled.state.velocity, target.state.position,
                target.state.velocity, out double distance, out double rate))
            return "Distance unavailable";

        string motion = distance < 1e-6 ? "At contact" : Math.Abs(rate) < .0005 ? "Distance steady" :
            (rate < 0 ? "Closing at " : "Moving apart at ") + FormatSpeed(Math.Abs(rate));
        double speed = math.distance(controlled.state.velocity, target.state.velocity) * SimulationUnits.MetersPerUnit;
        return "<color=#74DFFF><b>NOW</b></color><pos=30%>" + FormatDistance(distance) +
            " apart\n" + motion + "\nRelative speed " + FormatSpeed(speed);
    }

    private void UpdateTargetActionVisibility()
    {
        bool show = open && target != null;
        UIHelpers.SetActive(refs.rendezvousCancelTargetButton != null
            ? refs.rendezvousCancelTargetButton.gameObject : null, show);
        UIHelpers.SetActive(refs.rendezvousViewTargetButton != null
            ? refs.rendezvousViewTargetButton.gameObject : null, show);
    }

    private void OnEncounterConfigurationChanged(NBody body) => InvalidateEncounter();

    private void InvalidateEncounter()
    {
        encounterGeneration++;
        encounterCancellation?.Cancel();
        hasEncounter = showingArrival = false;
        approach = default;
        encounterTimeline = null;
        nextEncounterRefresh = 0;
        encounterMessage = "Waiting for encounter prediction...";
        HideEncounterMarkers();
    }

    private void UpdateEncounter()
    {
        bool available = open && controlled != null && target != null && runtime != null;
        var (plan, epoch) = planPanel.DisplayedTransfer;
        if (available && plan != null)
        {
            // The planner and flight validator share this exact arrival. A new
            // minimum hours after cutoff is a different event.
            if (!showingArrival || encounterTimeline != plan.Prediction || encounterEpoch != epoch)
            {
                InvalidateEncounter();
                encounterTimeline = plan.Prediction;
                encounterEpoch = epoch;
                encounterIncludesNode = showingArrival = true;
                hasEncounter = encounterTimeline.TrySample(plan.ArrivalSeconds, out var sample);
                encounter = sample.AsEncounter;
            }
        }
        else
        {
            if (showingArrival) InvalidateEncounter();
            if (available) ObserveEncounterPlan();
        }
        bool burning = available && !showingArrival &&
            (controlled.isThrusting || target.isThrusting || runtime.IsTrackedBurnInProgress);
        if (burning)
        {
            InvalidateEncounter();
            encounterMessage = "Updating after the burn...";
        }
        if (encounterTask != null && encounterTask.IsCompleted)
        {
            if (encounterTask.IsFaulted)
            {
                // Observe faults even for invalidated work; never show a result from an old selection.
                var error = encounterTask.Exception;
                if (taskGeneration == encounterGeneration)
                {
                    encounterMessage = "Encounter prediction unavailable. See the Console for details.";
                    Debug.LogException(error);
                }
            }
            else if (!encounterTask.IsCanceled && taskGeneration == encounterGeneration && available && !burning)
            {
                encounterTimeline = encounterTask.Result;
                encounterEpoch = taskEpoch;
                encounterIncludesNode = taskIncludesNode;
                encounterSearchStart = taskSearchStart;
                encounterMessage = encounterTimeline.Error;
            }
            encounterTask = null;
            encounterCancellation.Dispose();
            encounterCancellation = null;
            if (taskGeneration == encounterGeneration) nextEncounterRefresh = Time.unscaledTime + 5f;
        }
        if (!available || burning || showingArrival) return;
        // Give the planner sole use of the prediction worker budget while building a proposal.
        if (planPanel.IsCalculating)
        {
            encounterCancellation?.Cancel();
            return;
        }
        double age = runtime.SimulationTimeSeconds - encounterEpoch;
        if (encounterTimeline != null && encounterTimeline.IsValid)
        {
            if (encounterTimeline.End != EncounterEnd.Horizon &&
                encounterTimeline.TrySample(encounterTimeline.Horizon, out var end))
            {
                hasEncounter = true;
                approach = default;
                encounter = end.AsEncounter;
            }
            else if (encounterSearchStart > encounterTimeline.Horizon)
            {
                hasEncounter = false;
                encounterMessage = "No valid post-burn coverage. " + encounterTimeline.Notice;
                HideEncounterMarkers();
                return;
            }
            else
            {
                hasEncounter = encounterTimeline.TryGetApproach(Math.Max(age, encounterSearchStart),
                    out encounter, out approach);
            }
            if (hasEncounter && encounterTimeline.TrySample(age, out var expected))
            {
                // Compare with the predicted state, not wall-clock age. Warp alone is not invalidation.
                double positionError = Math.Max(math.distance(expected.A, controlled.state.position),
                    math.distance(expected.B, target.state.position));
                double velocityError = Math.Max(math.distance(expected.VA, controlled.state.velocity),
                    math.distance(expected.VB, target.state.velocity));
                if (positionError * SimulationUnits.MetersPerUnit > 100 ||
                    velocityError * SimulationUnits.MetersPerUnit > 0.5)
                {
                    InvalidateEncounter();
                    encounterMessage = "Updating closest pass...";
                }
            }
            if (!hasEncounter)
            {
                encounterMessage = "Updating closest pass...";
                nextEncounterRefresh = 0;
                HideEncounterMarkers();
            }
            // Keep an interior minimum until passage. Extending a moving
            // horizon mid-coast can replace it just before a warp arrives.
            else if (age < encounterTimeline.Horizon * 0.5 ||
                (approach != ApproachKind.Boundary && encounter.Seconds > age + .01 && encounter.Seconds < encounterTimeline.Horizon - .01)) return;
        }
        // Keep at most one worker alive, including canceled work waiting to finish.
        if (encounterTask != null || Time.unscaledTime < nextEncounterRefresh) return;
        NBody central = bodies != null ? bodies.CentralBody : null;
        if (central == null || math.lengthsq(central.state.position) > 1e-12 ||
            math.lengthsq(central.state.velocity) > 1e-12)
        {
            hasEncounter = false;
            encounterMessage = "Coast prediction requires the fixed central-body frame.";
            nextEncounterRefresh = Time.unscaledTime + 5f;
            return;
        }
        var request = new TrajectoryPredictionRequest(1, 0.02f, (float)runtime.SimulationTimeSeconds, 5, true,
            TrajectoryPredictionBackend.NativeMatched, 2);
        if (!TrajectoryMatchedPredictor.TryBuildWorkItem(controlled, bodies, request, out var a) ||
            !TrajectoryMatchedPredictor.TryBuildWorkItem(target, bodies, request, out var b)) return;
        // NativePhysics initializes through Unity APIs; ensure this happens on the main thread.
        System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(typeof(NativePhysics).TypeHandle);
        taskEpoch = runtime.SimulationTimeSeconds;
        taskGeneration = encounterGeneration;
        encounterCancellation = new CancellationTokenSource();
        CancellationToken token = encounterCancellation.Token;
        double horizon = ResolveEncounterHorizon();
        var draft = observedNode != null && !observedFinalized ? observedNode : null;
        var ours = RendezvousFlightSchedule.Snapshot(controlled, taskEpoch, draft, planStartEpoch);
        var theirs = RendezvousFlightSchedule.Snapshot(target, taskEpoch);
        var radii = new TrajectoryMatchedPredictor.EncounterRadii(controlled.radius, target.radius, central.radius);
        taskIncludesNode = ours.Length + theirs.Length != 0;
        taskSearchStart = RendezvousFlightSchedule.TryGetLastBurnEnd(ours, out double cutoff)
            ? Math.Max(0, cutoff) : 0;
        if (taskSearchStart >= TrajectoryMatchedPredictor.MaxEncounterHorizonSeconds)
        {
            encounterMessage = "The maneuver ends beyond automatic prediction coverage.";
            encounterCancellation.Dispose();
            encounterCancellation = null;
            nextEncounterRefresh = Time.unscaledTime + 5f;
            return;
        }
        horizon = Math.Min(TrajectoryMatchedPredictor.MaxEncounterHorizonSeconds,
            Math.Max(horizon, taskSearchStart + 600));
        encounterTask = Task.Run(() => TrajectoryMatchedPredictor.PredictFlight(a, b, horizon, token, ours, theirs, radii), token);
        if (!hasEncounter) encounterMessage = "Calculating closest approach...";
    }

    private void ObserveEncounterPlan()
    {
        ManeuverNode node = maneuvers != null ? maneuvers.EditingNode : null;
        if (node != null && node.targetBody != controlled) node = null;
        if (node != null && node.isFinalized && ManeuverBurnMath.GetBurnEndTime(node) <= runtime.SimulationTimeSeconds)
            node = null;
        double start = node != null ? node.burnTime : 0;
        if (node != null && !node.isFinalized &&
            ManeuverNodeTiming.TryGetBoundOrbitPeriod(bodies, controlled, out float period))
            start = ManeuverNodeTiming.ResolveFutureBurnTime(node.burnTime, runtime.SimulationTimeSeconds, period);
        bool changed = controlled.NextCommand != firstOrder || controlled.Onboard.Count != ownCount ||
            target.NextCommand != firstTargetOrder || target.Onboard.Count != targetCount ||
            !ReferenceEquals(node, observedNode) || (node != null &&
            (node.burnTime != observedBurnTime || node.duration != observedDuration ||
             node.burnType != observedBurnType || node.usesVectorDirection != observedUsesVector ||
             node.vectorDirectionWorld != observedVectorDirection ||
             node.isFinalized != observedFinalized || Math.Abs(start - planStartEpoch) > 0.01));
        if (!changed) return;
        firstOrder = controlled.NextCommand;
        firstTargetOrder = target.NextCommand;
        ownCount = controlled.Onboard.Count;
        targetCount = target.Onboard.Count;
        observedNode = node;
        observedBurnTime = node != null ? node.burnTime : 0;
        observedDuration = node != null ? node.duration : 0;
        observedBurnType = node != null ? node.burnType : default;
        observedUsesVector = node != null && node.usesVectorDirection;
        observedVectorDirection = node != null ? node.vectorDirectionWorld : Vector3.zero;
        observedFinalized = node != null && node.isFinalized;
        planStartEpoch = start;
        InvalidateEncounter();
        nextEncounterRefresh = Time.unscaledTime + 0.25f; // Debounce dragging/editing a node.
    }

    private double ResolveEncounterHorizon()
    {
        double horizon = 90 * 60;
        if (ManeuverNodeTiming.TryGetBoundOrbitPeriod(bodies, controlled, out float controlledPeriod))
            horizon = Math.Max(horizon, 2 * controlledPeriod);
        if (ManeuverNodeTiming.TryGetBoundOrbitPeriod(bodies, target, out float targetPeriod))
            horizon = Math.Max(horizon, 2 * targetPeriod);
        if (observedNode != null)
            horizon += Math.Max(0, planStartEpoch - runtime.SimulationTimeSeconds) + observedDuration;
        return Math.Min(horizon, TrajectoryMatchedPredictor.MaxEncounterHorizonSeconds);
    }

    private string EncounterReadout()
    {
        if (target == null) return "";
        if (runtime == null) return "Prediction unavailable";
        if (!hasEncounter) return encounterMessage ?? "Calculating closest pass...";
        double age = Math.Max(0, runtime.SimulationTimeSeconds - encounterEpoch);
        string timing = encounter.Seconds <= age + .01 ? "now" :
            "in " + UIHelpers.FormatCountdown(UIHelpers.BurnCountdown(encounter.Seconds - age));
        if (encounterTimeline.End != EncounterEnd.Horizon)
        {
            string eventName = encounterTimeline.End == EncounterEnd.Contact ? "CONTACT" :
                encounterTimeline.End == EncounterEnd.ControlledImpact ? "YOUR IMPACT" : "TARGET IMPACT";
            return $"<color=#FF978D><b>{eventName}</b></color>  {timing}\n" +
                (encounterTimeline.End == EncounterEnd.Contact
                    ? "Relative speed " + FormatSpeed(encounter.RelativeSpeedMetersPerSecond)
                    : "Prediction stops at Earth.");
        }
        if (approach == ApproachKind.Boundary && refs.relativePlot && refs.relativePlot.Duration > 0)
        {
            var end = refs.relativePlot.LastPoint;
            string interval = UIHelpers.FormatCountdown(UIHelpers.BurnCountdown(refs.relativePlot.Duration));
            return $"<color=#FFD166><b>FORECAST</b></color>  in {interval}\n" +
                FormatDistance(end.Range) + " apart\nRelative speed " + FormatSpeed(end.Speed);
        }
        string title = showingArrival ? "ARRIVAL" : approach == ApproachKind.Next ? "NEXT PASS" :
            approach == ApproachKind.Boundary ? "FORECAST" :
            encounterIncludesNode ? "PLANNED PASS" : "CLOSEST PASS";
        string warning = string.IsNullOrEmpty(encounterTimeline.Notice) ? "" : "\nPrediction ends early";
        return $"<color=#FFD166><b>{title}</b></color>  {timing}\n" +
            FormatDistance(encounter.DistanceMeters) + " apart\nRelative speed " +
            FormatSpeed(encounter.RelativeSpeedMetersPerSecond) + warning;
    }

    private static TMP_Text InitializeEncounterMarker(RectTransform marker)
    {
        if (marker == null) return null;
        foreach (Graphic graphic in marker.GetComponentsInChildren<Graphic>(true)) graphic.raycastTarget = false;
        UIHelpers.SetActive(marker.gameObject, false);
        return marker.GetComponentInChildren<TMP_Text>(true);
    }

    private void HideEncounterMarkers()
    {
        if (refs.rendezvousControlledEncounterMarker != null) UIHelpers.SetActive(refs.rendezvousControlledEncounterMarker.gameObject, false);
        if (refs.rendezvousTargetEncounterMarker != null) UIHelpers.SetActive(refs.rendezvousTargetEncounterMarker.gameObject, false);
    }

    private bool ProjectMarker(RectTransform marker, double3 world, Camera camera)
    {
        var screen = cameraMovement.CloseUp.Viewport(camera, world);
        if (marker == null || markerCanvas == null || !(marker.parent is RectTransform parent) ||
            !CameraVisibilityPolicy.IsInsideViewport(screen, 0.01f) ||
            CameraVisibilityPolicy.IsOccludedByCentralBody(camera.transform.position, world.ToVector3(), bodies.CentralBody))
            return false;

        Canvas root = markerCanvas.rootCanvas;
        Camera uiCamera = root.renderMode == RenderMode.ScreenSpaceOverlay ? null : root.worldCamera;
        if (!RectTransformUtility.ScreenPointToWorldPointInRectangle(parent, camera.ViewportToScreenPoint(screen),
                uiCamera, out var point)) return false;
        marker.position = point;
        return true;
    }

    private void DrawPassMarkers(Camera camera)
    {
        var you = refs.rendezvousControlledEncounterMarker;
        var other = refs.rendezvousTargetEncounterMarker;
        bool showYou = ProjectMarker(you, encounter.ControlledPosition, camera);
        bool showOther = ProjectMarker(other, encounter.TargetPosition, camera);
        // Both markers share the canvas. Use canvas units so zoom and UI scaling agree.
        bool both = showYou && showOther;
        Vector2 gap = both ? you.anchoredPosition - other.anchoredPosition : Vector2.zero;
        mergedPass = both && gap.magnitude < (mergedPass ? 40 : 32);
        if (mergedPass) you.anchoredPosition -= gap * .5f;
        if (controlledPassLabel != null)
            controlledPassLabel.text = encounterTimeline.End switch
            {
                EncounterEnd.Contact => "Contact",
                EncounterEnd.ControlledImpact => "Impact",
                EncounterEnd.TargetImpact => "You at impact",
                _ => showingArrival ? (mergedPass ? "Arrival" : "You at arrival") :
                    !mergedPass ? "You at pass" : approach == ApproachKind.Next ? "Next pass" : "Closest pass"
            };
        if (you != null) UIHelpers.SetActive(you.gameObject, showYou);
        if (targetPassLabel != null)
            targetPassLabel.text = encounterTimeline.End switch
            {
                EncounterEnd.Contact => "Contact",
                EncounterEnd.TargetImpact => "Impact",
                EncounterEnd.ControlledImpact => "Target at impact",
                _ => showingArrival ? "Target at arrival" : "Target at pass"
            };
        if (other != null) UIHelpers.SetActive(other.gameObject, showOther && !mergedPass);
    }

    private readonly Rect[] occupied = new Rect[11]; // three panels, warp notice, four dots and three captions

    private void PlaceEncounterLabels(Camera camera)
    {
        var live = refs.rendezvousTargetMarker;
        var you = refs.rendezvousControlledEncounterMarker;
        var other = refs.rendezvousTargetEncounterMarker;
        var anchor = live ?? you ?? other;
        if (!anchor || anchor.parent is not RectTransform area) return;

        // The markers share a centered parent. Keep the dots at the projected locations
        // and try the free sides of each dot, giving the live spacecraft name priority.
        int count = 0;
        void Reserve(RectTransform item)
        {
            if (!item || !item.gameObject.activeInHierarchy) return;
            Vector2 min = area.InverseTransformPoint(item.TransformPoint(item.rect.min));
            Vector2 max = area.InverseTransformPoint(item.TransformPoint(item.rect.max));
            occupied[count++] = new Rect(min, max - min);
        }
        Reserve(planPanel.Surface);
        Reserve(encounterPanel);
        Reserve(DetailedTelemetry);
        Reserve(live);
        Reserve(you);
        Reserve(other);
        var craft = cameraMovement.CloseUp.Viewport(camera, controlled.RenderPositionDouble);
        if (CameraVisibilityPolicy.IsInsideViewport(craft, 0))
        {
            var center = Rect.NormalizedToPoint(area.rect, craft);
            occupied[count++] = new Rect(center - Vector2.one * 12, Vector2.one * 24);
        }

        float targetSize = ProjectedTargetRadius(camera) / Mathf.Max(.01f, markerCanvas.rootCanvas.scaleFactor);
        var space = area.rect;
        occupied[count++] = new Rect(-230, space.yMax - 209, 460, 209);
        space.yMin += 96; // flight tabs and telemetry
        space.yMax -= 90; // time controls
        void Caption(RectTransform marker, TMP_Text label, bool name)
        {
            if (!marker || !marker.gameObject.activeInHierarchy || !label) return;
            var point = marker.anchoredPosition;
            var size = label.rectTransform.rect.size;
            bool visible = TryPlaceCaption(point, size, name, space, occupied.AsSpan(0, count), out var offset,
                name ? targetSize : 0);
            if (label.enabled != visible) label.enabled = visible;
            if (!visible) return;
            label.rectTransform.anchoredPosition = offset;
            label.alignment = offset.x > 0 ? TextAlignmentOptions.MidlineLeft :
                offset.x < 0 ? TextAlignmentOptions.MidlineRight : TextAlignmentOptions.Midline;
            occupied[count++] = new Rect(point + offset - size * .5f, size);
        }
        Caption(live, refs.rendezvousTargetMarkerText, true);
        Caption(you, controlledPassLabel, false);
        Caption(other, targetPassLabel, false);
    }

    internal static bool TryPlaceCaption(Vector2 point, Vector2 size, bool preferSide, Rect space,
        ReadOnlySpan<Rect> occupied, out Vector2 offset, float radius = 0)
    {
        var side = Vector2.right * ((point.x < 0 ? -1 : 1) * (size.x * .5f + Mathf.Max(22, radius + 8)));
        var above = Vector2.up * (size.y * .5f + Mathf.Max(18, radius + 6));
        for (int i = 0; i < 4; i++)
        {
            offset = (i < 2) == preferSide ? side : above;
            if (i % 2 != 0) offset = -offset;
            var box = new Rect(point + offset - size * .5f, size);
            if (!space.Contains(box.min) || !space.Contains(box.max)) continue;
            bool free = true;
            foreach (var rect in occupied)
                if (box.Overlaps(rect)) { free = false; break; }
            if (free) return true;
        }
        // At a crowded screen edge the dot still identifies the position.
        offset = default;
        return false;
    }

    private void UpdateTargetOrbit()
    {
        Color color = markerGraphic != null ? markerGraphic.color : new Color(1f, 0.65f, 0.1f);
        trajectories?.SetRendezvousOrbit(target,
            controlled != null && target != null &&
            tracker != null && tracker.Mode != CameraMode.Free, color);
    }

    internal static string FormatDistance(double meters) => meters >= 1000
        ? (meters / 1000).ToString(meters >= 1000000 ? "N0" : "N2", Numbers) + " km"
        : meters.ToString("0.##", Numbers) + " m";

    internal static string FormatSpeed(double speed)
    {
        if (speed >= 1000) return (speed / 1000).ToString("0.###", Numbers) + " km/s";
        if (speed >= .1 || speed == 0) return speed.ToString("0.##", Numbers) + " m/s";
        return speed < .0005 ? "under 1 mm/s" : (speed * 1000).ToString("0", Numbers) + " mm/s";
    }

    private void ViewTarget()
    {
        RefreshSelection();
        if (!open || controlled == null || target == null || cameraMovement == null) return;
        if (cameraMovement.IsRendezvousView) cameraMovement.ClearRendezvousFocus();
        else
        {
            // Leaving Earth view selects the SAME controlled body, never the rendezvous target.
            if (tracker.IsEarthView) tracker.TrackBody(controlled);
            if (target != null) cameraMovement.FrameRendezvousTarget(controlled, target);
        }
        RefreshReadouts();
        EventSystem.current?.SetSelectedGameObject(null);
    }

    private void SetMarkerVisible(bool visible)
    {
        if (refs.rendezvousTargetMarker != null) UIHelpers.SetActive(refs.rendezvousTargetMarker.gameObject, visible);
    }

    // Canvas render callback runs after the camera's LateUpdate, avoiding a one-frame marker lag.
    private void UpdateMarker()
    {
        if (markerFrame == Time.frameCount) return;
        markerFrame = Time.frameCount;
        if (MarkersCovered)
        {
            SetMarkerVisible(false);
            HideEncounterMarkers();
            return;
        }
        Camera camera = cameraMovement != null ? cameraMovement.MainCamera : null;
        // A pass happening now is already marked by the two live spacecraft.
        if (camera != null && hasEncounter && approach != ApproachKind.Boundary && open && target != null && runtime != null &&
            encounterEpoch + encounter.Seconds > runtime.SimulationTimeSeconds + .01)
            DrawPassMarkers(camera);
        else HideEncounterMarkers();
        UpdateLiveMarker(camera);
        if (open && camera && target && controlled) PlaceEncounterLabels(camera);
    }

    private float ProjectedTargetRadius(Camera camera)
    {
        var depth = cameraMovement.CloseUp.Viewport(camera, target.RenderPositionDouble).z;
        // Track Cam restores the enlarged display model. Keep both the dot and
        // the name clear of its panels when returning from the physical pair view.
        return CameraVisibilityPolicy.ProjectedRadius(camera, depth, targetModelRadius * target.transform.lossyScale.x);
    }

    private void UpdateLiveMarker(Camera camera)
    {
        if (tracker == null || tracker.Mode == CameraMode.Free ||
            !IsEligible(controlled) || !IsEligible(target) || camera == null || markerCanvas == null ||
            refs.rendezvousTargetMarker == null)
        {
            SetMarkerVisible(false);
            return;
        }
        if (!ProjectMarker(refs.rendezvousTargetMarker, target.RenderPositionDouble, camera))
        {
            SetMarkerVisible(false);
            return;
        }
        SetMarkerVisible(true);
        float radius = ProjectedTargetRadius(camera);
        if (markerGraphic) markerGraphic.enabled = radius < 10;
        var caption = refs.rendezvousTargetMarkerText;
        if (caption == null) return;
        if (!open)
        {
            if (!caption.enabled) caption.enabled = true;
            PlaceTargetLabel(refs.rendezvousTargetMarker, caption, radius / Mathf.Max(.01f, markerCanvas.rootCanvas.scaleFactor));
        }
        if (Time.unscaledTime >= nextMarkerTextTime)
        {
            nextMarkerTextTime = Time.unscaledTime + 0.1f;
            string label = target.name;
            if (!open)
            {
                double meters = math.distance(target.state.position, controlled.state.position) * SimulationUnits.MetersPerUnit;
                if (double.IsFinite(meters)) label += "\n" + FormatDistance(meters);
            }
            caption.text = label;
        }
    }

    // Leave the dot exactly on the spacecraft. Put the caption on the space
    // side of the orbit, turning it inward before it reaches the side panels.
    private static void PlaceTargetLabel(RectTransform marker, TMP_Text label, float radius)
    {
        if (marker.parent is not RectTransform area) return;
        var point = marker.anchoredPosition;
        var size = label.rectTransform.rect.size;
        float side = point.x >= 0 ? 1 : -1;
        float gap = Mathf.Max(radius + 8, Mathf.Abs(point.y) > 185 ? 56 : 24);
        float inset = side > 0 ? 308 : 420;
        if (Mathf.Abs(point.x) + size.x + gap > area.rect.width * .5f - inset)
            side = -side;

        // Keep the caption next to its dot, even when panning past the top row.
        float halfHeight = area.rect.height * .5f;
        float y = Mathf.Clamp(point.y, -halfHeight + 120, halfHeight - 334);
        label.alignment = side > 0 ? TextAlignmentOptions.MidlineLeft : TextAlignmentOptions.MidlineRight;
        label.rectTransform.anchoredPosition = new Vector2(side * (size.x * .5f + gap),
            Mathf.Clamp(y - point.y, -48, 48));
    }

    /// <summary>Same-epoch physics states in world units. Positive range rate means separating.
    /// This is line-of-sight range rate, not total relative speed or rotating-frame velocity.</summary>
    public static bool TryMeasure(double3 controlledPosition, double3 controlledVelocity,
        double3 targetPosition, double3 targetVelocity, out double distanceMeters, out double rangeRateMetersPerSecond)
    {
        double3 separation = targetPosition - controlledPosition;
        double3 relativeVelocity = targetVelocity - controlledVelocity;
        distanceMeters = math.length(separation) * SimulationUnits.MetersPerUnit;
        rangeRateMetersPerSecond = 0.0;
        if (!math.all(math.isfinite(separation)) || !math.all(math.isfinite(relativeVelocity)) ||
            !double.IsFinite(distanceMeters)) return false;
        if (distanceMeters < 1e-6) return true;
        rangeRateMetersPerSecond = math.dot(separation / (distanceMeters / SimulationUnits.MetersPerUnit),
            relativeVelocity) * SimulationUnits.MetersPerUnit;
        return double.IsFinite(rangeRateMetersPerSecond);
    }
}
