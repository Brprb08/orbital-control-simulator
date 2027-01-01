using System.Collections.Generic;
using TMPro;
using UnityEngine;

/// <summary>
/// Populates and maintains a body-selection dropdown backed by BodyService,
/// and keeps the selection synchronized with the camera’s tracked body.
/// Listens to camera and body list changes, and routes user selections to tracking.
/// </summary>
public class BodyDropdownManager : MonoBehaviour
{
    [Header("References - UI")]
    [SerializeField] private TMP_Dropdown bodyDropdown;
    private CameraController cameraTracker;
    private TutorialController tutorialController;
    private BodyRuntimeCoordinator runtime;
    private ManeuverNodeManager nodes;
    private BodyService bodyService;
    private ConstellationRegistry constellationRegistry;

    private enum DropdownEntryKind
    {
        Body,
        ConstellationPlane
    }

    private readonly struct DropdownEntry
    {
        public readonly DropdownEntryKind Kind;
        public readonly NBody Body;
        public readonly ConstellationRecord Constellation;
        public readonly ConstellationPlaneRecord Plane;
        public readonly string Label;

        public DropdownEntry(NBody body)
        {
            Kind = DropdownEntryKind.Body;
            Body = body;
            Constellation = null;
            Plane = null;
            Label = body != null ? body.name : "--";
        }

        public DropdownEntry(ConstellationRecord constellation, ConstellationPlaneRecord plane)
        {
            Kind = DropdownEntryKind.ConstellationPlane;
            Body = null;
            Constellation = constellation;
            Plane = plane;
            Label = plane != null ? plane.DisplayName : "--";
        }

        public NBody ResolveTrackingBody()
        {
            return Kind == DropdownEntryKind.ConstellationPlane
                ? Plane?.RepresentativeBody
                : Body;
        }
    }

    // index -> typed selection map (avoids name lookups)
    private readonly List<DropdownEntry> _optionsMap = new List<DropdownEntry>();

    private bool _rebuildQueued;
    private bool _awaitingDropdownStart;

    internal void Initialize(SimContext ctx)
    {
        if (isActiveAndEnabled) UnbindListeners();
        cameraTracker = ctx.CameraController;
        bodyService = ctx.BodyService;
        constellationRegistry = ctx.ConstellationRegistry;
        tutorialController = ctx.TutorialController;
        runtime = ctx.BodyRuntimeCoordinator;
        nodes = ctx.ManeuverNodeManager;

        if (!bodyDropdown) Debug.LogError("[BodyDropdown] Missing TMP_Dropdown.");
        UIHelpers.UseLiteralNames(bodyDropdown);
        if (isActiveAndEnabled) BindListeners();
        else RebuildOptionsAndSelection();
    }

    private void OnEnable()
    {
        if (bodyService) BindListeners();
    }

    private void BindListeners()
    {
        if (bodyService) bodyService.MembershipChanged += QueueRebuild;
        if (constellationRegistry) constellationRegistry.Changed += QueueRebuild;
        if (cameraTracker)
        {
            cameraTracker.OnTrackedBodyChanged += OnTrackedBodyChanged;
            cameraTracker.OnTrackedPlaceholderChanged += OnTrackedPlaceholderChanged;
            cameraTracker.OnModeChanged += OnModeChanged;
        }
        if (bodyDropdown) bodyDropdown.onValueChanged.AddListener(HandleDropdownValueChanged);
        RebuildOptionsAndSelection();
    }

    private void OnDisable() => UnbindListeners();

    private void UnbindListeners()
    {
        if (bodyService) bodyService.MembershipChanged -= QueueRebuild;
        if (constellationRegistry) constellationRegistry.Changed -= QueueRebuild;
        if (cameraTracker)
        {
            cameraTracker.OnTrackedBodyChanged -= OnTrackedBodyChanged;
            cameraTracker.OnTrackedPlaceholderChanged -= OnTrackedPlaceholderChanged;
            cameraTracker.OnModeChanged -= OnModeChanged;
        }
        if (bodyDropdown) bodyDropdown.onValueChanged.RemoveListener(HandleDropdownValueChanged);
    }

    // A bulk restore or orbit edit can change both the membership and plane layout.
    // Read the finished lists once after both publishers have updated.
    private void QueueRebuild() => _rebuildQueued = true;

    private void LateUpdate()
    {
        if (_rebuildQueued)
            RebuildOptionsAndSelection();
        else if (_awaitingDropdownStart && bodyDropdown && bodyDropdown.didStart)
            UpdateDropdownSelection();
    }

    /// <summary>
    /// Tracks the selected body when the user chooses an option.
    /// </summary>
    private void HandleDropdownValueChanged(int index)
    {
        if (bodyDropdown == null) return;
        if (runtime && runtime.IsTrackedBurnInProgress)
        {
            UpdateDropdownSelection();
            return;
        }
        if (index < 0 || index >= _optionsMap.Count) return;

        var entry = _optionsMap[index];
        var target = entry.ResolveTrackingBody();
        if (target == null) return;

        if (nodes != null && nodes.LocksTracking && target != cameraTracker?.CurrentBody)
        {
            nodes.uiController?.ShowTrackingLockedFeedback();
            UpdateDropdownSelection();
            return;
        }

        cameraTracker?.TrackBody(target);

        tutorialController?.Record(RequirementType.SwitchSatelliteTrack);

        Debug.Log($"[BodyDropdown] Tracking switched to: {entry.Label}");
    }

    private void OnTrackedBodyChanged(NBody _) => UpdateDropdownSelection();
    private void OnTrackedPlaceholderChanged(Transform _) => SetDropdownNoSelection();

    private void OnModeChanged(CameraMode mode)
    {
        if (mode == CameraMode.Free) SetDropdownNoSelection();
        else UpdateDropdownSelection();
    }

    /// <summary>
    /// Rebuilds the option list and syncs selection to the tracked body.
    /// </summary>
    private void RebuildOptionsAndSelection()
    {
        _rebuildQueued = false;
        RebuildOptions();
        UpdateDropdownSelection();
    }

    /// <summary>
    /// Rebuilds options from current bodies and refreshes the index map.
    /// </summary>
    private void RebuildOptions()
    {
        if (bodyDropdown == null || bodyService == null) return;

        _optionsMap.Clear();
        bodyDropdown.ClearOptions();

        var opts = new List<TMP_Dropdown.OptionData>();
        var bodies = bodyService.Bodies;

        if (bodies != null)
        {
            foreach (var b in bodies)
            {
                if (b == null) continue;

                if (!b.CompareTag("Planet") && !b.CompareTag("Satellite")) continue;

                if (constellationRegistry != null && constellationRegistry.IsConstellationMember(b))
                    continue;

                _optionsMap.Add(new DropdownEntry(b));
                opts.Add(new TMP_Dropdown.OptionData(b.name));
            }
        }

        if (constellationRegistry != null)
        {
            var constellations = constellationRegistry.Constellations;
            for (int c = 0; c < constellations.Count; c++)
            {
                ConstellationRecord constellation = constellations[c];
                if (constellation == null)
                    continue;

                var planes = constellation.Planes;
                for (int p = 0; p < planes.Count; p++)
                {
                    ConstellationPlaneRecord plane = planes[p];
                    if (plane == null || plane.RepresentativeBody == null)
                        continue;

                    _optionsMap.Add(new DropdownEntry(constellation, plane));
                    opts.Add(new TMP_Dropdown.OptionData(plane.DisplayName));
                }
            }
        }

        if (opts.Count == 0)
        {
            // Placeholder when empty (value isn't used)
            opts.Add(new TMP_Dropdown.OptionData("--"));
        }

        bodyDropdown.AddOptions(opts);
        bodyDropdown.RefreshShownValue();
    }

    /// <summary>
    /// Updates the dropdown selection to reflect the currently tracked body.
    /// </summary>
    private void UpdateDropdownSelection()
    {
        if (bodyDropdown == null) return;

        // TMP refreshes the caption from its option list in Start, which can
        // run after we restore an individual spacecraft from a save.
        _awaitingDropdownStart = !bodyDropdown.didStart;
        var tracked = cameraTracker != null ? cameraTracker.CurrentBody : null;
        int idx = -1;

        if (tracked != null)
        {
            for (int i = 0; i < _optionsMap.Count; i++)
            {
                DropdownEntry entry = _optionsMap[i];

                if (entry.Kind == DropdownEntryKind.Body && entry.Body == tracked)
                {
                    idx = i;
                    break;
                }

                if (entry.Kind == DropdownEntryKind.ConstellationPlane &&
                    constellationRegistry != null &&
                    constellationRegistry.TryGetPlaneForBody(tracked, out var constellation, out var plane) &&
                    entry.Constellation == constellation &&
                    entry.Plane == plane)
                {
                    idx = i;
                    break;
                }
            }
        }

        if (idx < 0)
        {
            SetDropdownNoSelection();
            return;
        }
        bodyDropdown.SetValueWithoutNotify(idx);
        bodyDropdown.RefreshShownValue();
        // The list groups large fleets by plane, but a burn acts on just
        // one member. Always identify that member in the closed control.
        if (bodyDropdown.captionText && _optionsMap[idx].Kind == DropdownEntryKind.ConstellationPlane)
            bodyDropdown.captionText.text = tracked.name;
    }

    private void SetDropdownNoSelection()
    {
        if (bodyDropdown && bodyDropdown.captionText) bodyDropdown.captionText.text = "Select satellite";
    }
}
