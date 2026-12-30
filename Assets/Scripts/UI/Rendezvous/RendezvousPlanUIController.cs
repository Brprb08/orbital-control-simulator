using System;
using System.Globalization;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using TMPro;
using Unity.Mathematics;
using UnityEngine;

/// <summary>Owns proposal jobs and review UI; scheduling remains in ManeuverNodeManager.</summary>
public sealed class RendezvousPlanUIController : IDisposable
{
    private readonly ButtonBindings buttons = new();
    private readonly UIReferences.Rendezvous refs;
    private readonly BodyService bodies;
    private readonly BodyRuntimeCoordinator runtime;
    private readonly ManeuverNodeManager nodes;
    private readonly TrajectoryRenderer renderer;
    private NBody controlled, target, requestedBody, requestedTarget;
    private Task<RendezvousPlanner.Result> task;
    private System.Diagnostics.Stopwatch planningClock;
    private RendezvousPlanner.Progress progress;
    private const int Fastest = (int)RendezvousPlanner.TimingPreference.FastestArrival;
    private bool fastestSearch;
    private RendezvousPlanner.Settings activePlannerSettings;
    private TMP_Dropdown arrivalModeDropdown, waypointDirectionDropdown;
    private TMP_InputField waypointDistanceInput;
    private bool holdsSimulation;
    private CancellationTokenSource cancellation;
    private RendezvousPlanner.Result proposal;
    private RendezvousPlanner.Result[] choices;
    private RendezvousPlanner.Result activePlan;
    private string[] proposalBurnReadouts, activeBurnReadouts;
    private double epoch, activeEpoch;
    private int generation, jobGeneration;
    private bool visible;
    private string pendingOutcome;
    private bool pendingSuccess;
    internal bool KeepTargetOnSuccess { get; private set; }
    public bool IsCalculating => task != null;
    internal bool Reviewing => IsCalculating || proposal != null;
    internal (RendezvousPlanner.Result plan, double epoch) DisplayedTransfer =>
        proposal != null ? (proposal, epoch) : (activePlan, activeEpoch);
    private float nextReadoutTime;
    private (float thrust, double dryMass, double fuel, float isp, bool unlimited) engineConfig;
    private (float radius, float drag, double area) controlledConfig;
    private (float radius, float drag, double area, double mass) targetConfig;
    private (RendezvousPlanner.ArrivalMode mode, int? direction, string distance) arrivalConfig;
    private double centralMass;
    private string message = "Select a target, then build a burn plan.";
    private static readonly CultureInfo Numbers = CultureInfo.InvariantCulture;

    public RendezvousPlanUIController(UIReferences.Rendezvous refs, BodyService bodies, BodyRuntimeCoordinator runtime,
        ManeuverNodeManager nodes, TrajectoryRenderer renderer)
    {
        this.refs = refs; this.bodies = bodies; this.runtime = runtime; this.nodes = nodes; this.renderer = renderer;
    }

    private UnityEngine.UI.Button settings;
    private TMP_Text settingsLabel;
    private bool editingSettings;
    private string completedMessage;

    public void Initialize()
    {
        if (nodes != null) nodes.RendezvousEnded += OnRendezvousEnded;
        InitializeArrivalControls();
        var build = refs.rendezvousBuildPlanButton;
        if (build && refs.rendezvousBurnCountDropdown && refs.rendezvousTimingPreferenceDropdown)
        {
            settings = refs.planSettingsButton;
            settingsLabel = settings.GetComponentInChildren<TMP_Text>(true);
            buttons.Bind(settings, () => { editingSettings = !editingSettings; Refresh(); });
        }
        StyleControls();
        if (refs.rendezvousBurnCountDropdown != null)
        {
            refs.rendezvousBurnCountDropdown.ClearOptions();
            refs.rendezvousBurnCountDropdown.AddOptions(new System.Collections.Generic.List<string>
                { "Auto (2–4 burns)", "2 burns", "3 burns", "4 burns" });
            refs.rendezvousBurnCountDropdown.SetValueWithoutNotify(0);
            refs.rendezvousBurnCountDropdown.onValueChanged.AddListener(ChangeBurnCount);
        }
        if (refs.rendezvousTimingPreferenceDropdown != null)
        {
            refs.rendezvousTimingPreferenceDropdown.ClearOptions();
            refs.rendezvousTimingPreferenceDropdown.AddOptions(new System.Collections.Generic.List<string>
                { "Save fuel", "Balanced", "Start sooner", "What Budget?" });
            refs.rendezvousTimingPreferenceDropdown.SetValueWithoutNotify(0);
            refs.rendezvousTimingPreferenceDropdown.onValueChanged.AddListener(ChangeTimingPreference);
        }
        if (refs.rendezvousPlanChoiceDropdown != null)
        {
            refs.rendezvousPlanChoiceDropdown.ClearOptions();
            refs.rendezvousPlanChoiceDropdown.interactable = false;
            refs.rendezvousPlanChoiceDropdown.gameObject.SetActive(false);
            refs.rendezvousPlanChoiceDropdown.onValueChanged.AddListener(SelectPlan);
        }
        buttons.Bind(refs.rendezvousBuildPlanButton, Build);
        buttons.Bind(refs.rendezvousSchedulePlanButton, Schedule);
        buttons.Bind(refs.rendezvousCancelPlanButton, CancelRequested);
    }

    private void InitializeArrivalControls()
    {
        arrivalModeDropdown = refs.rendezvousArrivalModeDropdown;
        waypointDirectionDropdown = refs.rendezvousWaypointDirectionDropdown;
        waypointDistanceInput = refs.rendezvousWaypointDistanceInput;
        if (arrivalModeDropdown != null)
        {
            arrivalModeDropdown.ClearOptions();
            arrivalModeDropdown.AddOptions(new System.Collections.Generic.List<string>
                { "Safe rendezvous", "Waypoint", "Intercept" });
            arrivalModeDropdown.SetValueWithoutNotify(0);
            arrivalModeDropdown.onValueChanged.AddListener(ChangeArrivalMode);
        }
        if (waypointDirectionDropdown != null)
        {
            waypointDirectionDropdown.ClearOptions();
            waypointDirectionDropdown.AddOptions(new System.Collections.Generic.List<string>
                { "Ahead (prograde)", "Behind (retrograde)", "Radial out", "Radial in", "Normal", "Anti-normal" });
            waypointDirectionDropdown.SetValueWithoutNotify(0);
            waypointDirectionDropdown.onValueChanged.AddListener(ChangeWaypointDirection);
        }
        if (waypointDistanceInput != null)
        {
            if (waypointDistanceInput.placeholder is TMP_Text placeholder)
                placeholder.text = "Meters";
            waypointDistanceInput.onFocusSelectAll = true;
            if (waypointDistanceInput.textComponent)
                waypointDistanceInput.textComponent.alignment = TextAlignmentOptions.Center;
            waypointDistanceInput.onValueChanged.AddListener(ChangeWaypointDistance);
            waypointDistanceInput.onSubmit.AddListener(KeepWaypointFocus);
        }
        UpdateArrivalControlVisibility();
    }

    private RendezvousPlanner.ArrivalMode SelectedArrivalMode => arrivalModeDropdown?.value switch
    {
        1 => RendezvousPlanner.ArrivalMode.Waypoint,
        2 => RendezvousPlanner.ArrivalMode.Intercept,
        _ => RendezvousPlanner.ArrivalMode.Safe
    };

    private void UpdateArrivalControlVisibility()
    {
        bool waypoint = target != null && SelectedArrivalMode == RendezvousPlanner.ArrivalMode.Waypoint;
        if (waypointDirectionDropdown != null) waypointDirectionDropdown.gameObject.SetActive(waypoint);
        if (waypointDistanceInput != null) waypointDistanceInput.gameObject.SetActive(waypoint);
    }

    private void ChangeArrivalMode(int _)
    {
        UpdateArrivalControlVisibility();
        if (refs.rendezvousBurnCountDropdown != null)
        {
            refs.rendezvousBurnCountDropdown.ClearOptions();
            refs.rendezvousBurnCountDropdown.AddOptions(SelectedArrivalMode == RendezvousPlanner.ArrivalMode.Intercept
                ? new System.Collections.Generic.List<string> { "Auto (1–4 burns)", "1 burn", "2 burns", "3 burns", "4 burns" }
                : new System.Collections.Generic.List<string> { "Auto (2–4 burns)", "2 burns", "3 burns", "4 burns" });
            refs.rendezvousBurnCountDropdown.SetValueWithoutNotify(0);
        }
        CancelDraft("Select Build Plan to preview the approach.");
        Refresh();
    }

    private void ChangeWaypointDirection(int _)
    {
        CancelDraft("Select Build Plan to preview this waypoint.");
        Refresh();
    }

    private void KeepWaypointFocus(string _)
    {
        if (waypointDistanceInput && waypointDistanceInput.interactable)
            waypointDistanceInput.ActivateInputField();
    }

    private void ChangeWaypointDistance(string _)
    {
        CancelDraft("Select Build Plan to preview this waypoint.");
        Refresh();
    }

    private bool TryArrivalGoal(out RendezvousPlanner.ArrivalGoal goal)
    {
        goal = default;
        if (controlled == null || target == null) return false;
        if (!float.IsFinite(controlled.radius) || !float.IsFinite(target.radius)) return false;
        double contact = ((double)Math.Max(0, controlled.radius) + Math.Max(0, target.radius)) * SimulationUnits.MetersPerUnit;
        var mode = SelectedArrivalMode;
        double distance = mode == RendezvousPlanner.ArrivalMode.Safe ? contact + 100 : 0;
        if (mode == RendezvousPlanner.ArrivalMode.Waypoint &&
            (!double.TryParse(waypointDistanceInput?.text, NumberStyles.Float, Numbers, out distance) ||
             !double.IsFinite(distance) || distance < contact + 1 || distance > 100000))
            return false;
        var direction = mode == RendezvousPlanner.ArrivalMode.Safe
            ? RendezvousPlanner.WaypointDirection.Retrograde
            : (RendezvousPlanner.WaypointDirection)(waypointDirectionDropdown?.value ?? 0);
        goal = new RendezvousPlanner.ArrivalGoal(mode, direction, distance, contact);
        return true;
    }

    public void Tick(NBody controlled, NBody target, bool visible)
    {
        if (this.controlled != controlled || this.target != target)
        {
            CancelAll(); this.controlled = controlled; this.target = target;
            editingSettings = false;
            if (target != null) completedMessage = null;
            if (target != null) message = "Select Build Plan to preview the burns.";
            nextReadoutTime = 0;
        }
        this.visible = visible;
        bool scheduled = nodes != null && nodes.HasRendezvousPlan;
        if (!scheduled) { activePlan = null; activeBurnReadouts = null; }
        if ((!visible || controlled == null || target == null) && (proposal != null || task != null && jobGeneration == generation))
            CancelDraft("Plan review closed; build a new proposal when ready.");
        if ((proposal != null || task != null && jobGeneration == generation) &&
            (controlled == null || target == null || controlled.isThrusting || target.isThrusting ||
             target.NextCommand != null || nodes != null && nodes.HasNode && !nodes.HasRendezvousPlan || !ConfigurationMatches()))
            CancelDraft("Flight or maneuver configuration changed; rebuild the plan.");

        if (task != null && task.IsCompleted)
        {
            if (task.IsFaulted)
            {
                var error = task.Exception;
                if (jobGeneration == generation) { Debug.LogException(error); message = "Planner failed; see the Console."; }
            }
            else if (jobGeneration == generation)
            {
                if (task.IsCanceled) message = "Planning canceled.";
                else
                {
                    proposal = task.Result; message = proposal.Message;
                    if (!proposal.Success) proposal = null;
                    else if (!ProposalCurrent()) CancelDraft("Flight state changed while calculating; rebuild the plan.");
                    else
                    {
                        choices = proposal.Choices ?? new[] { proposal };
                        PopulateChoices();
                        PreviewSelectedPlan();
                    }
                }
            }
            task = null; cancellation.Dispose(); cancellation = null;
            planningClock?.Stop();
            ReleasePlanningHold();
        }
        if (proposal != null && !ProposalCurrent())
        {
            int preference = refs.rendezvousTimingPreferenceDropdown != null
                ? refs.rendezvousTimingPreferenceDropdown.value : 0;
            if (RerankAvailablePlans(preference))
                message = "Previous departure expired; previewing another valid choice.";
            else CancelDraft("No time to point or flight changed. Rebuild the plan.");
        }
        if (Time.unscaledTime >= nextReadoutTime)
        { nextReadoutTime = Time.unscaledTime + 0.1f; Refresh(); }
    }

    private (float, double, double, float, bool) EngineConfig => (controlled.EffectiveThrustNewtons,
        controlled.DryMassKilograms, controlled.FuelMassKilograms, controlled.SpecificImpulseSeconds, controlled.UnlimitedPropellant);
    private (float, float, double) ControlledConfig => (controlled.radius, controlled.dragCoefficient, controlled.DragAreaSquareUnits);
    private (float, float, double, double) TargetConfig => (target.radius, target.dragCoefficient, target.DragAreaSquareUnits, target.TotalMassKilograms);
    private (RendezvousPlanner.ArrivalMode, int?, string) ArrivalConfig => (SelectedArrivalMode, waypointDirectionDropdown?.value, waypointDistanceInput?.text);

    private bool ConfigurationMatches() => engineConfig == EngineConfig && controlledConfig == ControlledConfig &&
        targetConfig == TargetConfig && centralMass == bodies?.CentralBody?.TotalMassKilograms && arrivalConfig == ArrivalConfig;

    private bool ProposalCurrent()
    {
        bool blockingNode = nodes != null && nodes.HasNode && !nodes.HasRendezvousPlan;
        if (proposal == null || runtime == null || controlled != requestedBody || target != requestedTarget ||
            controlled == null || target == null || nodes == null || blockingNode || !ConfigurationMatches()) return false;
        double age = runtime.SimulationTimeSeconds - epoch;
        if (age < 0 || !ManeuverNodeManager.DepartureOpen(controlled, proposal, age) ||
            !proposal.CoastReference.TrySample(age, out var expected)) return false;
        return proposal.MatchesFlight(expected, controlled.state.position, controlled.state.velocity,
            target.state.position, target.state.velocity);
    }

    private bool AlreadyRendezvoused()
    {
        if (!TryArrivalGoal(out var goal) || bodies?.CentralBody == null) return false;
        var settings = refs.rendezvousPlannerSettings != null
            ? refs.rendezvousPlannerSettings.Snapshot() : RendezvousPlanner.Settings.Default;
        double mu = PhysicsConstants.GDouble * bodies.CentralBody.TotalMassKilograms;
        // Preserve the close-and-slow Safe-mode block regardless of approach side.
        // Larger spacecraft also use their size-aware goal check below.
        if (goal.Mode == RendezvousPlanner.ArrivalMode.Safe &&
            math.distance(controlled.state.position, target.state.position) * 10000 <= settings.ValidationDistance &&
            math.distance(controlled.state.velocity, target.state.velocity) * 10000 <= settings.ValidationSpeed)
            return true;
        return goal.IsSatisfied(controlled.state.position, controlled.state.velocity,
            target.state.position, target.state.velocity, mu, settings.ValidationDistance, settings.ValidationSpeed);
    }

    private void Build()
    {
        bool replacingScheduledPlan = nodes != null && nodes.HasRendezvousPlan;
        if (!visible || task != null || controlled == null || target == null || nodes == null ||
            nodes.HasNode && !replacingScheduledPlan ||
            runtime == null || controlled.isThrusting || target.isThrusting || target.NextCommand != null) return;
        if (AlreadyRendezvoused())
        { message = "Already within rendezvous distance and relative-speed limits."; Refresh(); return; }
        if (!TryArrivalGoal(out var goal))
        { message = "Waypoint distance must be at least 1 m beyond the combined satellite radii (maximum 100 km)."; Refresh(); return; }
        CancelDraft("");
        if (nodes.timeController == null)
        { message = "Connect the maneuver manager's Time Controller before planning."; Refresh(); return; }
        if (bodies?.CentralBody == null || math.lengthsq(bodies.CentralBody.state.position) > 1e-12 ||
            math.lengthsq(bodies.CentralBody.state.velocity) > 1e-12)
        { message = "Planning requires a fixed central body at the origin."; Refresh(); return; }
        nodes.timeController?.SetTimeScale(1f);
        var request = new TrajectoryPredictionRequest(1, .02f, (float)runtime.SimulationTimeSeconds, 5, true, TrajectoryPredictionBackend.NativeMatched, 2);
        if (!TrajectoryMatchedPredictor.TryBuildWorkItem(controlled, bodies, request, out var a) ||
            !TrajectoryMatchedPredictor.TryBuildWorkItem(target, bodies, request, out var b)) return;
        engineConfig = EngineConfig;
        controlledConfig = ControlledConfig;
        targetConfig = TargetConfig;
        arrivalConfig = ArrivalConfig;
        centralMass = bodies.CentralBody.TotalMassKilograms;
        var engine = new RendezvousPlanner.Propulsion(engineConfig.thrust, engineConfig.dryMass,
            engineConfig.fuel, engineConfig.isp, !engineConfig.unlimited);
        System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(typeof(NativePhysics).TypeHandle);
        epoch = runtime.SimulationTimeSeconds; requestedBody = controlled; requestedTarget = target;
        jobGeneration = ++generation;
        cancellation = new CancellationTokenSource();
        var token = cancellation.Token;
        double requestEpoch = epoch;
        progress = new RendezvousPlanner.Progress();
        var jobProgress = progress;
        planningClock = System.Diagnostics.Stopwatch.StartNew();
        int countChoice = refs.rendezvousBurnCountDropdown != null ? refs.rendezvousBurnCountDropdown.value : 0;
        int burnCount = countChoice == 0 ? 0 : countChoice + (SelectedArrivalMode == RendezvousPlanner.ArrivalMode.Intercept ? 0 : 1);
        int timingChoice = refs.rendezvousTimingPreferenceDropdown != null ?
            refs.rendezvousTimingPreferenceDropdown.value : 0;
        var timingPreference = (RendezvousPlanner.TimingPreference)Math.Clamp(timingChoice, 0, Fastest);
        fastestSearch = timingChoice == Fastest;
        var plannerSettings = refs.rendezvousPlannerSettings != null
            ? refs.rendezvousPlannerSettings.Snapshot() : RendezvousPlanner.Settings.Default;
        plannerSettings = plannerSettings.WithGoal(goal);
        activePlannerSettings = plannerSettings;
        nodes.timeController?.BeginPlanningHold();
        holdsSimulation = nodes.timeController != null;
        try
        {
            task = Task.Run(() => RendezvousPlanner.Solve(a, b, engine, token, requestEpoch, jobProgress,
                burnCount, timingPreference, plannerSettings), token);
        }
        catch
        {
            ReleasePlanningHold();
            cancellation.Dispose(); cancellation = null;
            throw;
        }
        message = replacingScheduledPlan
            ? "Calculating a replacement with simulation time held; the existing schedule is preserved."
            : "Calculating and validating the full plan... (simulation time held)";
        Refresh();
    }

    internal void RestoreFlight(RendezvousPlanner.Result plan,double start)
    {
        activePlan = plan;
        activeEpoch = start;
        activeBurnReadouts = BuildBurnReadouts(plan);
        var goal = plan.Goal;
        arrivalModeDropdown?.SetValueWithoutNotify(goal.Mode == RendezvousPlanner.ArrivalMode.Intercept ? 2 :
            goal.Mode == RendezvousPlanner.ArrivalMode.Waypoint ? 1 : 0);
        waypointDirectionDropdown?.SetValueWithoutNotify((int)goal.Direction);
        waypointDistanceInput?.SetTextWithoutNotify(goal.DistanceMeters.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    private void Schedule()
    {
        if (AlreadyRendezvoused())
        { message = "Already within rendezvous distance and relative-speed limits."; Refresh(); return; }
        if (!visible || !ProposalCurrent()) { CancelDraft("Proposal is stale; rebuild it before scheduling."); Refresh(); return; }
        if (nodes.UsesGroundQueue)
        {
            if (nodes.TryScheduleRendezvousPlan(controlled,target,proposal,epoch))
                CancelDraft("Plan queued for upload. Keep this satellite tracked until acknowledged.");
            else message="Check pending uplinks and allow more than 11 s before departure.";
            Refresh();
            return;
        }
        var accepted = proposal;
        // Clear the draft before manager UI callbacks run, so they cannot invalidate the accepted schedule.
        proposal = null;
        if (refs.rendezvousSchedulePlanButton != null)
            refs.rendezvousSchedulePlanButton.interactable = false;
        if (nodes.TryScheduleRendezvousPlan(controlled, target, accepted, epoch))
        {
            message = $"Plan scheduled. All {accepted.Burns.Length} burns execute automatically.";
            pendingOutcome = null; activePlan = accepted; activeEpoch = epoch;
            if (accepted.Candidates != null)
                foreach (var candidate in accepted.Candidates)
                { candidate.Candidates = null; candidate.Choices = null; }
            activeBurnReadouts = proposalBurnReadouts; proposalBurnReadouts = null; choices = null;
            refs.rendezvousPlanChoiceDropdown?.ClearOptions();
            if (refs.rendezvousPlanChoiceDropdown != null)
                refs.rendezvousPlanChoiceDropdown.gameObject.SetActive(false);
        }
        else { proposal = accepted; message = "Could not schedule; check for an existing node or expired departure."; }
        Refresh();
    }

    private void ChangeBurnCount(int _)
    {
        if (proposal != null || IsCalculating) CancelDraft("Burn count changed; build a new proposal.");
        Refresh();
    }

    private bool RerankAvailablePlans(int preference)
    {
        if (proposal == null || runtime == null) return false;
        double age = runtime.SimulationTimeSeconds - epoch;
        var available = Array.FindAll(proposal.Candidates ?? new[] { proposal },
            candidate => controlled && ManeuverNodeManager.DepartureOpen(controlled, candidate, age));
        if (available.Length == 0) return false;
        proposal = RendezvousPlanner.RankPlans(available,
            (RendezvousPlanner.TimingPreference)Math.Clamp(preference, 0, Fastest), activePlannerSettings);
        if (!ProposalCurrent()) return false;
        choices = proposal.Choices;
        PopulateChoices();
        PreviewSelectedPlan();
        message = proposal.Message;
        return true;
    }

    private void ChangeTimingPreference(int preference)
    {
        if (fastestSearch != (preference == Fastest) && proposal != null)
            CancelDraft("Build a new plan for this priority.");
        else if (proposal != null && !RerankAvailablePlans(preference))
            CancelDraft("Proposals expired or flight state changed; rebuild the plan.");
        Refresh();
    }

    private void PopulateChoices()
    {
        if (refs.rendezvousPlanChoiceDropdown == null) return;
        var efficient = proposal.Candidates[0];
        var labels = new System.Collections.Generic.List<string>();
        for (int i = 0; i < choices.Length; i++)
        {
            var choice = choices[i];
            string timing = fastestSearch ? "Fast arrival" : choice == efficient ? "Save fuel" :
                choice.Phasing ? "Arrive in " + UIHelpers.FormatCountdown(choice.ArrivalSeconds) :
                UIHelpers.FormatCountdown(efficient.Burns[0].Start - choice.Burns[0].Start) + " earlier";
            labels.Add($"{timing} | {choice.DeltaV:F1} m/s | {choice.Burns.Length} burns");
        }
        refs.rendezvousPlanChoiceDropdown.ClearOptions();
        refs.rendezvousPlanChoiceDropdown.AddOptions(labels);
        refs.rendezvousPlanChoiceDropdown.SetValueWithoutNotify(0);
        refs.rendezvousPlanChoiceDropdown.interactable = choices.Length > 1;
        refs.rendezvousPlanChoiceDropdown.gameObject.SetActive(true);
    }

    private void SelectPlan(int index)
    {
        if (choices == null || index < 0 || index >= choices.Length) return;
        var previous = proposal;
        proposal = choices[index];
        if (!ProposalCurrent())
        {
            proposal = previous;
            refs.rendezvousPlanChoiceDropdown?.SetValueWithoutNotify(Array.IndexOf(choices, previous));
            message = "That departure has passed. Choose another plan or build again.";
            Refresh();
            return;
        }
        PreviewSelectedPlan();
        Refresh();
    }

    private void PreviewSelectedPlan()
    {
        proposalBurnReadouts = BuildBurnReadouts(proposal);
        renderer?.ShowRendezvousPlan(proposal, 0);
    }

    private void ReleasePlanningHold()
    {
        if (!holdsSimulation) return;
        holdsSimulation = false;
        nodes?.timeController?.EndPlanningHold();
    }

    private void CancelDraft(string reason)
    {
        bool hadProposal = proposal != null;
        ReleasePlanningHold();
        generation++; cancellation?.Cancel(); proposal = null; choices = null; proposalBurnReadouts = null;
        if (refs.rendezvousPlanChoiceDropdown != null)
        {
            refs.rendezvousPlanChoiceDropdown.ClearOptions();
            refs.rendezvousPlanChoiceDropdown.interactable = false;
            refs.rendezvousPlanChoiceDropdown.gameObject.SetActive(false);
        }
        message = reason;
        if (hadProposal && (nodes == null || !nodes.HasNode)) renderer?.ClearPlannedManeuver();
    }

    public void CancelAll()
    {
        ClearPlan();
        Refresh();
    }

    private void ClearPlan()
    {
        CancelDraft("Plan canceled. Build a new proposal when ready.");
        if (nodes != null && nodes.HasRendezvousPlan) nodes.ClearNode();
        activePlan = null;
        activeBurnReadouts = null;
    }

    private void CancelRequested()
    {
        if (proposal == null && task == null && nodes.HasRendezvousPlan && !nodes.CanCancelNow(controlled)) return;
        if (nodes != null && nodes.HasRendezvousPlan && (proposal != null || task != null))
        {
            CancelDraft("Replacement discarded; the scheduled plan is still active.");
            Refresh();
            return;
        }
        CancelAll();
    }

    private void OnRendezvousEnded(ManeuverNodeManager.RendezvousOutcome outcome, string reason)
    {
        pendingOutcome = reason;
        pendingSuccess = outcome == ManeuverNodeManager.RendezvousOutcome.Succeeded;
        KeepTargetOnSuccess = pendingSuccess && activePlan != null &&
            activePlan.Goal.Mode != RendezvousPlanner.ArrivalMode.Intercept;
        message = reason;
    }

    public bool ConsumePlanOutcome(out string reason, out bool succeeded)
    {
        reason = pendingOutcome; succeeded = pendingSuccess;
        if (reason == null) return false;
        pendingOutcome = null;
        message = reason;
        Refresh();
        return true;
    }

    public void FinishCompletedPlan(string reason)
    {
        completedMessage = reason;
        CancelDraft(reason);
        activePlan = null;
        activeBurnReadouts = null;
        Refresh();
    }

    private RectTransform controls;
    internal RectTransform Surface => controls;
    private TMP_Text heading;
    private const float Bottom = -432;

    private void StyleControls()
    {
        if (!refs.rendezvousPanel) return;
        Transform parent = refs.rendezvousPlanArea ? refs.rendezvousPlanArea : refs.rendezvousPanel.transform;
        controls = FlightPanelStyle.Background(parent, "Rendezvous background");
        var selection = refs.rendezvousSelectionText;
        heading = FlightPanelStyle.Heading(controls, selection, "RENDEZVOUS");
        var font = selection ? selection.font : null;
        if (selection)
        {
            selection.color = FlightPanelStyle.Ink;
            selection.fontSizeMax = 18;
            selection.fontSizeMin = 15;
            selection.alignment = TextAlignmentOptions.MidlineRight;
            selection.textWrappingMode = TextWrappingModes.NoWrap;
            selection.overflowMode = TextOverflowModes.Truncate;
        }

        void Field(UnityEngine.UI.Selectable field, float offset = 0, float width = 440)
        {
            if (!field) return;
            if (field is TMP_Dropdown dropdown) FlightPanelStyle.Dropdown(dropdown, font);
            FlightPanelStyle.Place(field, offset, 0, width, 40);
            // Arrival and settings captions are siblings of the dropdown's value.
            foreach (Transform child in field.transform)
            {
                if (!child.TryGetComponent<TMP_Text>(out var caption) ||
                    (field is TMP_Dropdown list && caption == list.captionText)) continue;
                FlightPanelStyle.Place(caption, 0, 34, width, 22);
                if (font) caption.font = font;
                caption.color = FlightPanelStyle.Ink;
                caption.fontSizeMax = 16;
            }
        }
        Field(refs.rendezvousTargetDropdown);
        Field(arrivalModeDropdown);
        Field(waypointDirectionDropdown, -114, 212);
        Field(waypointDistanceInput, 114, 212);
        FlightPanelStyle.NumberField(waypointDistanceInput, font, "Meters");
        Field(refs.rendezvousBurnCountDropdown, -114, 212);
        Field(refs.rendezvousTimingPreferenceDropdown, 114, 212);
        Field(refs.rendezvousPlanChoiceDropdown);

        FlightPanelStyle.StyleButton(refs.rendezvousViewTargetButton, -114, 0, 212, font: font);
        FlightPanelStyle.StyleButton(refs.rendezvousCancelTargetButton, 114, 0, 212, font: font);
        FlightPanelStyle.StyleButton(settings, 0, 0, 440, font: font);
        FlightPanelStyle.StyleButton(refs.rendezvousBuildPlanButton, -150, Bottom + 36, primary: true, font: font);
        FlightPanelStyle.StyleButton(refs.rendezvousSchedulePlanButton, 0, Bottom + 36, primary: true, font: font);
        FlightPanelStyle.StyleButton(refs.rendezvousCancelPlanButton, 150, Bottom + 36, destructive: true, font: font);
        if (refs.rendezvousPlanText)
        {
            refs.rendezvousPlanText.color = FlightPanelStyle.Ink;
            refs.rendezvousPlanText.fontSizeMax = 18;
        }
    }

    private static void MoveRow(Component field, float y)
    {
        if (!field || !(field.transform is RectTransform rect)) return;
        rect.anchoredPosition = new Vector2(rect.anchoredPosition.x, y);
    }

    // Grow upward from the fixed plan action row. Hidden rows consume no space.
    private void LayoutRows(bool selected, bool edit, bool waypoint, bool alternatives, bool scheduled)
    {
        bool actions = selected || scheduled || task != null;
        UIHelpers.SetActive(refs.rendezvousBuildPlanButton?.gameObject, actions);
        UIHelpers.SetActive(refs.rendezvousSchedulePlanButton?.gameObject, actions);
        UIHelpers.SetActive(refs.rendezvousCancelPlanButton?.gameObject, actions);
        float y = Bottom + 36 + (actions ? 52 : 0);
        if (selected)
        {
            if (alternatives)
            {
                MoveRow(refs.rendezvousPlanChoiceDropdown, y);
                y += 52;
            }
            if (edit)
            {
                MoveRow(refs.rendezvousBurnCountDropdown, y);
                MoveRow(refs.rendezvousTimingPreferenceDropdown, y);
                y += 76;
            }
            if (settings)
            {
                MoveRow(settings, y);
                y += 52;
            }
            if (waypoint)
            {
                MoveRow(waypointDirectionDropdown, y);
                MoveRow(waypointDistanceInput, y);
                y += 78;
            }
            MoveRow(arrivalModeDropdown, y);
            y += 76;
            MoveRow(refs.rendezvousViewTargetButton, y);
            MoveRow(refs.rendezvousCancelTargetButton, y);
            y += 52;
        }
        MoveRow(refs.rendezvousTargetDropdown, y);
        float header = y + 52;
        var readout = refs.rendezvousPlanText;
        if (readout && !string.IsNullOrEmpty(readout.text))
        {
            // Cap the review at the top HUD and let TMP fit longer four-burn plans.
            float height = Mathf.Min(-Bottom - 44 - header, Mathf.Ceil(readout.GetPreferredValues(readout.text, 440, Mathf.Infinity).y) + 4);
            FlightPanelStyle.Place(readout, 0, y + 36 + height / 2, 440, height);
            header += height + 16;
        }
        FlightPanelStyle.Place(refs.rendezvousSelectionText, 80, header, 280, 32);
        float top = header + 28;
        float middle = (top + Bottom) / 2;
        FlightPanelStyle.Place(controls, 0, middle, 488, top - Bottom);
        FlightPanelStyle.Place(heading, -144, header - middle, 152, 32);
    }

    private void Refresh()
    {
        bool scheduled = nodes != null && nodes.HasRendezvousPlan;
        bool alreadyRendezvoused = AlreadyRendezvoused();
        bool selected = target != null;
        UpdateArrivalControlVisibility();
        UIHelpers.SetActive(arrivalModeDropdown?.gameObject, selected);
        if (IsCalculating) editingSettings = false;
        bool edit = selected && (!settings || editingSettings);
        UIHelpers.SetActive(refs.rendezvousBurnCountDropdown?.gameObject, edit);
        UIHelpers.SetActive(refs.rendezvousTimingPreferenceDropdown?.gameObject, edit);
        bool waypoint = SelectedArrivalMode == RendezvousPlanner.ArrivalMode.Waypoint;
        if (settings)
        {
            UIHelpers.SetActive(settings.gameObject, selected);
            settings.interactable = !IsCalculating;
            if (settingsLabel && selected)
            {
                var burns = refs.rendezvousBurnCountDropdown;
                var timing = refs.rendezvousTimingPreferenceDropdown;
                settingsLabel.text = edit ? "Done editing settings" :
                    $"Settings   /   {burns.options[burns.value].text}   /   {timing.options[timing.value].text}";
            }
        }
        bool validGoal = controlled != null && target != null && TryArrivalGoal(out _);
        if (arrivalModeDropdown != null) arrivalModeDropdown.interactable = !IsCalculating;
        if (waypointDirectionDropdown != null) waypointDirectionDropdown.interactable = !IsCalculating;
        if (waypointDistanceInput != null) waypointDistanceInput.interactable = !IsCalculating;
        if (refs.rendezvousBurnCountDropdown != null) refs.rendezvousBurnCountDropdown.interactable = !IsCalculating;
        if (refs.rendezvousTimingPreferenceDropdown != null)
            refs.rendezvousTimingPreferenceDropdown.interactable = !IsCalculating;
        if (refs.rendezvousPlanChoiceDropdown != null)
        {
            refs.rendezvousPlanChoiceDropdown.interactable = proposal != null && choices?.Length > 1;
            refs.rendezvousPlanChoiceDropdown.gameObject.SetActive(proposal != null && choices?.Length > 1);
        }
        bool canReplaceScheduledPlan = scheduled && runtime != null && !runtime.IsTrackedBurnInProgress;
        if (refs.rendezvousBuildPlanButton != null)
            refs.rendezvousBuildPlanButton.interactable = visible && validGoal && task == null &&
                nodes != null && (!nodes.HasNode || canReplaceScheduledPlan) && !controlled.isThrusting &&
                !target.isThrusting && target.NextCommand == null && !alreadyRendezvoused;
        if (refs.rendezvousSchedulePlanButton != null) refs.rendezvousSchedulePlanButton.interactable = visible && proposal != null && task == null &&
            (!scheduled || runtime != null && !runtime.IsTrackedBurnInProgress) && !alreadyRendezvoused;
        if (refs.rendezvousCancelPlanButton != null) refs.rendezvousCancelPlanButton.interactable = proposal != null || task != null || scheduled;
        RefreshPlanText(selected, scheduled, validGoal, alreadyRendezvoused);
        LayoutRows(selected, edit, waypoint, proposal != null && choices?.Length > 1, scheduled);
    }

    private void RefreshPlanText(bool selected, bool scheduled, bool validGoal, bool alreadyRendezvoused)
    {
        if (refs.rendezvousPlanText == null) return;
        if (!selected && !scheduled)
        {
            refs.rendezvousPlanText.text = completedMessage ?? "";
            return;
        }
        if (task != null && jobGeneration == generation)
        {
            bool replacement = scheduled;
            refs.rendezvousPlanText.text = "Building plan   /   " + planningClock.Elapsed.TotalSeconds.ToString("F0", Numbers) +
                " s (simulation time held)\n" + progress.Stage + "\nCandidate " +
                progress.Seed + ", refinement " + progress.Iteration +
                "\nPhysics checks   /   " + progress.Evaluations +
                (replacement ? "\nCurrent schedule is preserved. Cancel discards only the replacement."
                    : "\nNo burns are scheduled yet. You can cancel.");
            return;
        }
        if (scheduled && proposal == null)
        {
            refs.rendezvousPlanText.text = ScheduledReadout(runtime.SimulationTimeSeconds);
            return;
        }
        if (proposal == null)
        {
            refs.rendezvousPlanText.text = !validGoal && controlled != null && target != null
                ? $"Enter a distance from target center between {Math.Ceiling((Math.Max(0d, controlled.radius) + Math.Max(0d, target.radius)) * SimulationUnits.MetersPerUnit + 1):N0} and 100,000 m."
                : target && target.NextCommand != null
                ? "Target burn queued. The plot includes it. Build a transfer after cutoff."
                : alreadyRendezvoused && !scheduled
                ? completedMessage ?? "Already within rendezvous distance and relative-speed limits. No new plan is needed."
                : nodes != null && nodes.HasNode && !scheduled
                    ? "Clear the existing maneuver node before building a rendezvous plan." : message;
            return;
        }
        refs.rendezvousPlanText.text = ProposalReadout(runtime.SimulationTimeSeconds);
    }

    private const string Accent = "<color=#74DFFF><b>";
    private const string EndAccent = "</b></color>";
    private const string Gap = "<size=55%>\n</size>";
    private const string Caption = "<size=84%><color=#9FC3D5>";
    private const string EndCaption = "</color></size>";

    private static void AppendBurn(StringBuilder text, int number, string direction, double delay,
        double duration, double? deltaV)
    {
        // Give mixed-axis directions the whole row, even on a four-burn plan.
        text.Append(Gap).Append(Accent).Append("BURN ").Append(number).Append(EndAccent)
            .Append("<pos=24%>").AppendLine(direction ?? "");
        if (delay <= 0 && delay + duration > 0)
            text.Append("<color=#FFB16B>Firing </color>").Append((duration + delay).ToString("0.0", Numbers)).Append(" s");
        else text.Append("In ").Append(UIHelpers.FormatCountdown(UIHelpers.BurnCountdown(delay)));
        text.Append("<pos=37%>Δv ");
        if (deltaV.HasValue) text.Append(deltaV.Value.ToString("0.0##", Numbers)).Append(" m/s");
        else text.Append("-");
        text.Append("<pos=74%>").Append(duration.ToString("0.0##", Numbers)).AppendLine(" s");
    }

    private string ScheduledReadout(double now)
    {
        int remaining = nodes.RendezvousBurnsRemaining;
        var text = new StringBuilder(512);
        text.Append(Accent).Append("SCHEDULED").Append(EndAccent);
        if (activePlan != null)
            text.Append("<pos=45%>Arrival in ").Append(UIHelpers.FormatCountdown(UIHelpers.BurnCountdown(activeEpoch + activePlan.ArrivalSeconds - now)));
        text.AppendLine();
        if (remaining == 0) return text.Append("Coasting to arrival").ToString();

        int index = activePlan == null ? 0 : activePlan.Burns.Length - remaining;
        foreach (var node in nodes.GetRendezvousSchedule())
        {
            var direction = activeBurnReadouts != null && index >= 0 && index < activeBurnReadouts.Length
                ? activeBurnReadouts[index] : null;
            double? dv = activePlan != null && index >= 0 && index < activePlan.BurnDeltaVs.Length
                ? activePlan.BurnDeltaVs[index] : (double?)null;
            AppendBurn(text, index + 1 + (activePlan?.CompletedBeforeLoad ?? 0), direction, node.burnTime - now, node.duration, dv);
            index++;
        }
        return text.ToString().TrimEnd();
    }

    private string ProposalReadout(double now)
    {
        var text = new StringBuilder(900);
        var goal = proposal.Goal;
        bool intercept = goal.Mode == RendezvousPlanner.ArrivalMode.Intercept;
        text.Append(Accent).Append("PLAN PREVIEW").Append(EndAccent);
        if (intercept)
            text.AppendLine("<pos=42%><color=#FFB16B><b>INTERCEPT</b></color>");
        else if (goal.Mode == RendezvousPlanner.ArrivalMode.Waypoint)
            text.Append("<pos=42%>").Append(goal.DistanceMeters.ToString("N0", Numbers)).Append(" m ").AppendLine(goal.Direction.ToString());
        else
            text.Append("<pos=42%>").AppendLine(goal.Mode == RendezvousPlanner.ArrivalMode.Safe ? "Safe · 24 h clearance" : goal.Mode.ToString());

        text.Append(Gap).Append(Caption).Append("ARRIVAL IN<pos=35%>SEPARATION<pos=67%>REL. SPEED").AppendLine(EndCaption)
            .Append(UIHelpers.FormatCountdown(UIHelpers.BurnCountdown(epoch + proposal.ArrivalSeconds - now)))
            .Append("<pos=35%>").Append(proposal.SeparationMeters.ToString("N1", Numbers)).Append(" m")
            .Append("<pos=67%>").Append(proposal.RelativeSpeed.ToString("N2", Numbers)).AppendLine(" m/s");
        for (int i = 0; i < proposal.Burns.Length; i++)
        {
            var burn = proposal.Burns[i];
            AppendBurn(text, i + 1, proposalBurnReadouts?[i] ?? burn.Type.ToString(),
                epoch + burn.Start - now, burn.Duration, proposal.BurnDeltaVs[i]);
        }

        text.Append(Gap).Append(Caption).Append("TOTAL Δv<pos=35%>FUEL<pos=67%>TRANSFER").AppendLine(EndCaption)
            .Append(proposal.DeltaV.ToString("0.0##", Numbers)).Append(" m/s<pos=35%>")
            .Append(proposal.Burns[0].FiniteFuel ? proposal.FuelKg.ToString("0.00#", Numbers) + " kg" : "Unlimited")
            .Append("<pos=67%>").AppendLine(UIHelpers.FormatCountdown(proposal.ArrivalSeconds - proposal.Burns[0].Start));
        var efficient = proposal.Candidates[0];
        if (!fastestSearch && proposal != efficient)
        {
            double lead = proposal.Phasing ? efficient.ArrivalSeconds - proposal.ArrivalSeconds :
                efficient.Burns[0].Start - proposal.Burns[0].Start;
            string extra = controlled.UnlimitedPropellant
                ? (proposal.DeltaV - efficient.DeltaV).ToString("N2", Numbers) + " m/s"
                : (proposal.FuelKg - efficient.FuelKg).ToString("N2", Numbers) + " kg";
            text.Append(Gap).Append("vs Save fuel<pos=35%>").Append(UIHelpers.FormatCountdown(lead))
                .Append(proposal.Phasing ? " sooner<pos=74%>+" : " earlier<pos=74%>+").AppendLine(extra);
        }
        if (double.IsFinite(proposal.HohmannOrbitChangeDeltaV))
            text.Append(Gap).Append("Ideal Hohmann (orbit only)<pos=67%>").Append(proposal.HohmannOrbitChangeDeltaV.ToString("N0", Numbers)).AppendLine(" m/s");
        text.Append(Gap).Append(intercept
            ? "<color=#FFB16B>Start Plan targets physical contact.</color>"
            : "Select Start Plan to schedule the approach.");
        return text.ToString();
    }

    private string[] BuildBurnReadouts(RendezvousPlanner.Result plan)
    {
        var readouts = new string[plan.Burns.Length];
        if (plan.Prediction == null) return readouts;
        for (int i = 0; i < plan.Burns.Length; i++)
        {
            var burn = plan.Burns[i];
            if (!plan.Prediction.TrySample(burn.Start, out var before)) continue;
            double3 radial = math.normalizesafe(before.A);
            double3 angularMomentum = math.cross(before.A, before.VA);
            if (math.lengthsq(radial) < 1e-12 || math.lengthsq(angularMomentum) < 1e-12) continue;
            double3 orbitNormal = math.normalize(angularMomentum);
            double3 alongTrack = math.normalize(math.cross(orbitNormal, radial));
            // Normal is -r x v in the simulator's attitude convention.
            double3 simulatorNormal = -orbitNormal;
            double3 velocityDirection = math.normalizesafe(before.VA, alongTrack);
            double3 direction = burn.UsesVectorDirection ? burn.VectorDirectionWorld : burn.Type switch
            {
                BurnType.Prograde => velocityDirection,
                BurnType.Retrograde => -velocityDirection,
                BurnType.RadialOut => radial,
                BurnType.RadialIn => -radial,
                BurnType.Normal => simulatorNormal,
                BurnType.AntiNormal => -simulatorNormal,
                _ => velocityDirection
            };
            double along = math.dot(direction, alongTrack);
            double outward = math.dot(direction, radial);
            double normal = math.dot(direction, simulatorNormal);
            // Show meaningful thrust directions without a second row of vector components.
            var labels = new System.Collections.Generic.List<string>();
            if (Math.Abs(along) >= 0.25) labels.Add(along >= 0 ? "Prograde" : "Retrograde");
            if (Math.Abs(outward) >= 0.25) labels.Add(outward >= 0 ? "Radial out" : "Radial in");
            if (Math.Abs(normal) >= 0.25) labels.Add(normal >= 0 ? "Normal" : "Anti-normal");
            readouts[i] = string.Join(" + ", labels);

        }
        return readouts;
    }

    public void Dispose()
    {
        buttons.Clear();
        if (nodes != null) nodes.RendezvousEnded -= OnRendezvousEnded;
        ClearPlan();
        refs.rendezvousBurnCountDropdown?.onValueChanged.RemoveListener(ChangeBurnCount);
        refs.rendezvousTimingPreferenceDropdown?.onValueChanged.RemoveListener(ChangeTimingPreference);
        refs.rendezvousPlanChoiceDropdown?.onValueChanged.RemoveListener(SelectPlan);
        arrivalModeDropdown?.onValueChanged.RemoveListener(ChangeArrivalMode);
        waypointDirectionDropdown?.onValueChanged.RemoveListener(ChangeWaypointDirection);
        waypointDistanceInput?.onValueChanged.RemoveListener(ChangeWaypointDistance);
        waypointDistanceInput?.onSubmit.RemoveListener(KeepWaypointFocus);
        if (task != null) { var source = cancellation; task.ContinueWith(t => { _ = t.Exception; source.Dispose(); }); }
    }
}

