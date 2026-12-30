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
    private ManeuverNode observedNode;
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
    private bool hasEncounter;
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
    private bool open;
    private bool optionsDirty = true;
    private float nextReadoutTime;

    public NBody TargetBody => target;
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
        planPanel = new RendezvousPlanUIController(refs, bodies, runtime, maneuvers, trajectories,
            ShowPlanProposal, InvalidateEncounter);
    }

    public void Initialize()
    {
        planPanel.Initialize();
        if (refs.rendezvousPanel && refs.rendezvousReadoutText && refs.rendezvousEncounterText)
        {
            encounterPanel = FlightPanelStyle.Background(refs.rendezvousPanel.transform, "Encounter background");
            FlightPanelStyle.Place(encounterPanel, 717, -214, 406, 194);
            FlightPanelStyle.Place(refs.rendezvousReadoutText, 717, -170, 358, 74);
            FlightPanelStyle.Place(refs.rendezvousEncounterText, 717, -253, 358, 98);
            foreach (var text in new[] { refs.rendezvousReadoutText, refs.rendezvousEncounterText })
            {
                text.color = FlightPanelStyle.Ink;
                text.fontSize = 18;
                text.lineSpacing = 4;
                text.alignment = TextAlignmentOptions.TopLeft;
                text.raycastTarget = false;
            }
            encounterPanel.GetComponent<Image>().raycastTarget = false;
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
        UpdateEncounter();
        // Keep the proposal available while the pilot pauses to review it.
        planPanel.Tick(controlled, target, open);
        if (planPanel.ConsumePlanOutcome(out string outcome, out bool succeeded))
        {
            if (succeeded) { ClearTarget(outcome, true); RefreshSelection(); return; }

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

    internal void RestoreFlight(NBody candidate,RendezvousPlanner.Result plan,double epoch)
    {
        SetMissionTarget(candidate);
        open = true;
        // Bind before installing the schedule. The first tick cancels plans on a target change.
        planPanel.Tick(controlled,target,open);
        planPanel.RestoreFlight(plan,epoch);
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
        target = candidate;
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
        if (refs.rendezvousEncounterText != null) refs.rendezvousEncounterText.text = EncounterReadout();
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
    }

    private string CurrentReadout()
    {
        if (controlled == null || target == null) return "";
        if (!TryMeasure(controlled.state.position, controlled.state.velocity, target.state.position,
                target.state.velocity, out double distance, out double rate))
            return "Distance unavailable";

        string motion = distance < 1e-6 ? "At contact" : Math.Abs(rate) < .005 ? "Distance steady" :
            (rate < 0 ? "Closing at " : "Moving apart at ") + FormatSpeed(Math.Abs(rate));
        return "<color=#74DFFF><b>NOW</b></color>\n" + FormatDistance(distance) + " apart\n" + motion;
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

    private void ShowPlanProposal(RendezvousPlanner.Result plan, double epoch)
    {
        InvalidateEncounter();
        encounterTimeline = plan.Prediction;
        encounterEpoch = epoch;
        encounterIncludesNode = true;
        encounterSearchStart = plan.ArrivalSeconds;
        hasEncounter = encounterTimeline.TryGetClosest(encounterSearchStart, out encounter);
    }

    private void InvalidateEncounter()
    {
        encounterGeneration++;
        encounterCancellation?.Cancel();
        hasEncounter = false;
        encounterTimeline = null;
        nextEncounterRefresh = 0;
        encounterMessage = "Waiting for encounter prediction...";
        HideEncounterMarkers();
    }

    private void UpdateEncounter()
    {
        bool available = open && controlled != null && target != null && runtime != null;
        if (available) ObserveEncounterPlan();
        bool burning = available && (controlled.isThrusting || target.isThrusting || runtime.IsTrackedBurnInProgress);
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
        if (!available || burning) return;
        // Give the planner sole use of the prediction worker budget while building a proposal.
        if (planPanel.IsCalculating)
        {
            encounterCancellation?.Cancel();
            return;
        }
        double age = runtime.SimulationTimeSeconds - encounterEpoch;
        if (encounterTimeline != null && encounterTimeline.IsValid)
        {
            if (encounterSearchStart > encounterTimeline.Horizon)
            {
                hasEncounter = false;
                encounterMessage = "No valid post-burn coverage. " + encounterTimeline.Notice;
                HideEncounterMarkers();
                return;
            }
            hasEncounter = encounterTimeline.TryGetClosest(Math.Max(age, encounterSearchStart), out encounter);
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
            // Extend coverage in the background while keeping the current future passes visible.
            else if (age < encounterTimeline.Horizon * 0.5) return;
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
        TrajectoryMatchedPredictor.EncounterBurn burn = default;
        taskSearchStart = 0;
        taskIncludesNode = observedNode != null;
        if (taskIncludesNode)
        {
            burn = observedUsesVector
                ? new TrajectoryMatchedPredictor.EncounterBurn(planStartEpoch - taskEpoch,
                    observedDuration, new double3(observedVectorDirection.x, observedVectorDirection.y,
                        observedVectorDirection.z), controlled.EffectiveThrustNewtons,
                    controlled.DryMassKilograms, controlled.FuelMassKilograms,
                    controlled.SpecificImpulseSeconds, !controlled.UnlimitedPropellant)
                : new TrajectoryMatchedPredictor.EncounterBurn(planStartEpoch - taskEpoch,
                    observedDuration, observedBurnType, controlled.EffectiveThrustNewtons,
                    controlled.DryMassKilograms, controlled.FuelMassKilograms,
                    controlled.SpecificImpulseSeconds, !controlled.UnlimitedPropellant);
            taskSearchStart = Math.Max(0, burn.End);
            if (burn.End >= horizon)
            {
                encounterMessage = "The maneuver ends beyond automatic prediction coverage.";
                encounterCancellation.Dispose(); encounterCancellation = null;
                nextEncounterRefresh = Time.unscaledTime + 5f;
                return;
            }
        }
        const bool autoWindow = true;
        TrajectoryMatchedPredictor.EncounterBurn[] sequence = null;
        if (maneuvers != null && maneuvers.HasRendezvousPlan)
        {
            var nodes = maneuvers.GetRendezvousSchedule();
            sequence = new TrajectoryMatchedPredictor.EncounterBurn[nodes.Length];
            for (int i = 0; i < nodes.Length; i++)
                sequence[i] = nodes[i].usesVectorDirection
                    ? new TrajectoryMatchedPredictor.EncounterBurn(nodes[i].burnTime-taskEpoch,
                        nodes[i].duration, new double3(nodes[i].vectorDirectionWorld.x,
                            nodes[i].vectorDirectionWorld.y, nodes[i].vectorDirectionWorld.z),
                        controlled.EffectiveThrustNewtons, controlled.DryMassKilograms,
                        controlled.FuelMassKilograms, controlled.SpecificImpulseSeconds,
                        !controlled.UnlimitedPropellant)
                    : new TrajectoryMatchedPredictor.EncounterBurn(nodes[i].burnTime-taskEpoch,
                        nodes[i].duration, nodes[i].burnType, controlled.EffectiveThrustNewtons,
                        controlled.DryMassKilograms, controlled.FuelMassKilograms,
                        controlled.SpecificImpulseSeconds, !controlled.UnlimitedPropellant);
            // The plan remains active while coasting to arrival after its last burn.
            // At that point the executable schedule is empty, but the encounter
            // prediction still needs to run from the current flight state.
            if (RendezvousFlightSchedule.TryGetLastBurnEnd(sequence, out double lastBurnEnd))
            {
                taskSearchStart = Math.Max(0, lastBurnEnd);
                horizon = Math.Min(TrajectoryMatchedPredictor.MaxEncounterHorizonSeconds,
                    Math.Max(horizon, taskSearchStart + 600));
            }
        }
        encounterTask = Task.Run(() => TrajectoryMatchedPredictor.PredictEncounterTimeline(a, b, horizon, token, burn, autoWindow, sequence), token);
        if (!hasEncounter) encounterMessage = "Calculating closest approach...";
    }

    private void ObserveEncounterPlan()
    {
        ManeuverNode node = maneuvers != null ? maneuvers.CurrentNode : null;
        if (node != null && node.targetBody != controlled) node = null;
        if (node != null && node.isFinalized && ManeuverBurnMath.GetBurnEndTime(node) <= runtime.SimulationTimeSeconds)
            node = null;
        double start = node != null ? node.burnTime : 0;
        if (node != null && !node.isFinalized &&
            ManeuverNodeTiming.TryGetBoundOrbitPeriod(bodies, controlled, out float period))
            start = ManeuverNodeTiming.ResolveFutureBurnTime(node.burnTime, runtime.SimulationTimeSeconds, period);
        bool changed = !ReferenceEquals(node, observedNode) || (node != null &&
            (node.burnTime != observedBurnTime || node.duration != observedDuration ||
             node.burnType != observedBurnType || node.usesVectorDirection != observedUsesVector ||
             node.vectorDirectionWorld != observedVectorDirection ||
             node.isFinalized != observedFinalized || Math.Abs(start - planStartEpoch) > 0.01));
        if (!changed) return;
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
            "in " + UIHelpers.FormatCountdown(encounter.Seconds - age);
        string title = encounter.Seconds >= encounterTimeline.Horizon - .01 ? "SEARCH LIMIT" :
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

    private bool ProjectMarker(RectTransform marker, Vector3 world, Camera camera)
    {
        if (marker == null || markerCanvas == null || !(marker.parent is RectTransform parent) ||
            !CameraVisibilityPolicy.IsInsideViewport(camera.WorldToViewportPoint(world), 0.01f) ||
            CameraVisibilityPolicy.IsOccludedByCentralBody(camera.transform.position, world, bodies.CentralBody))
            return false;

        Canvas root = markerCanvas.rootCanvas;
        Camera uiCamera = root.renderMode == RenderMode.ScreenSpaceOverlay ? null : root.worldCamera;
        if (!RectTransformUtility.ScreenPointToWorldPointInRectangle(parent, camera.WorldToScreenPoint(world),
                uiCamera, out var point)) return false;
        marker.position = point;
        return true;
    }

    private void DrawPassMarkers(Camera camera)
    {
        var you = refs.rendezvousControlledEncounterMarker;
        var other = refs.rendezvousTargetEncounterMarker;
        bool showYou = ProjectMarker(you, encounter.ControlledPosition.ToVector3(), camera);
        bool showOther = ProjectMarker(other, encounter.TargetPosition.ToVector3(), camera);
        // Both markers share the canvas. Use canvas units so zoom and UI scaling agree.
        bool both = showYou && showOther;
        Vector2 gap = both ? you.anchoredPosition - other.anchoredPosition : Vector2.zero;
        mergedPass = both && gap.magnitude < (mergedPass ? 40 : 32);
        if (mergedPass) you.anchoredPosition -= gap * .5f;
        if (controlledPassLabel != null)
            controlledPassLabel.text = mergedPass ? "Closest pass" : "You at pass";
        if (you != null) UIHelpers.SetActive(you.gameObject, showYou);
        if (other != null) UIHelpers.SetActive(other.gameObject, showOther && !mergedPass);
    }

    private readonly Rect[] occupied = new Rect[10]; // three panels, four dots and three captions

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
        var craft = camera.WorldToViewportPoint(controlled.RenderPosition);
        if (CameraVisibilityPolicy.IsInsideViewport(craft, 0))
        {
            var center = Rect.NormalizedToPoint(area.rect, craft);
            occupied[count++] = new Rect(center - Vector2.one * 12, Vector2.one * 24);
        }

        var space = area.rect;
        space.yMin += 96; // flight tabs and telemetry
        space.yMax -= 90; // time controls
        void Caption(RectTransform marker, TMP_Text label, bool name)
        {
            if (!marker || !marker.gameObject.activeInHierarchy || !label) return;
            var point = marker.anchoredPosition;
            var size = label.rectTransform.rect.size;
            bool visible = TryPlaceCaption(point, size, name, space, occupied.AsSpan(0, count), out var offset);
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
        ReadOnlySpan<Rect> occupied, out Vector2 offset)
    {
        var side = Vector2.right * ((point.x < 0 ? -1 : 1) * (size.x * .5f + 22));
        var above = Vector2.up * (size.y * .5f + 18);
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

    private static string FormatDistance(double meters) => meters >= 1000
        ? (meters / 1000).ToString(meters >= 1000000 ? "N0" : "N2", Numbers) + " km"
        : meters.ToString("0.##", Numbers) + " m";

    private static string FormatSpeed(double speed) => speed >= 1000
        ? (speed / 1000).ToString("0.###", Numbers) + " km/s"
        : speed.ToString("0.##", Numbers) + " m/s";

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
        if (camera != null && hasEncounter && open && target != null && runtime != null &&
            encounterEpoch + encounter.Seconds > runtime.SimulationTimeSeconds + .01)
            DrawPassMarkers(camera);
        else HideEncounterMarkers();
        UpdateLiveMarker(camera);
        if (open && camera && target && controlled) PlaceEncounterLabels(camera);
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
        if (!ProjectMarker(refs.rendezvousTargetMarker, target.RenderPosition, camera))
        {
            SetMarkerVisible(false);
            return;
        }
        SetMarkerVisible(true);
        var caption = refs.rendezvousTargetMarkerText;
        if (caption == null) return;
        if (!open)
        {
            if (!caption.enabled) caption.enabled = true;
            PlaceTargetLabel(refs.rendezvousTargetMarker, caption);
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
    private static void PlaceTargetLabel(RectTransform marker, TMP_Text label)
    {
        if (marker.parent is not RectTransform area) return;
        var point = marker.anchoredPosition;
        var size = label.rectTransform.rect.size;
        float side = point.x >= 0 ? 1 : -1;
        float gap = Mathf.Abs(point.y) > 185 ? 56 : 24;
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
