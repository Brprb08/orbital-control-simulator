using System;
using UnityEngine;

/// <summary>
/// Builds and spawns satellites from four placement paths:
/// 1) Manual position/mass/radius
/// 2) Keplerian elements
/// 3) TLE
/// 4) Constellation layouts
/// UI field plumbing lives in PlacementFieldsUI, while placement mode/panel
/// visibility lives in PlacementUIController.
/// </summary>
public class ObjectPlacementManager : MonoBehaviour
{
    [Header("References - Core")]
    [SerializeField] private Camera _mainCamera;
    [SerializeField] private SatelliteSpawner _satelliteSpawner;
    [SerializeField] private TutorialController _tutorialController;

    private PendingVelocityPlacementController _velocity;
    private CameraController _cameraTracker;
    private UIRoot _uiRoot;
    private SimContext _ctx;
    private PlacementFieldsUI _fields;
    private PlacementSpawnBuilder _spawnBuilder;

    [Header("Units & Central Body")]
    [Tooltip("Placement input scale. The simulation and native physics use 10,000 meters per unit; this field does not rescale physics.")]
    [SerializeField] private double _metersPerUnit = SimulationUnits.MetersPerUnit;

    [Tooltip("Standard gravitational parameter Î¼ = GM of the central body, in m^3/s^2 (Earth by default).")]
    [SerializeField] private double _mu = PhysicsConstants.EarthMuMeters;

    [Tooltip("Earth radius in meters (used for simple safety checks).")]
    [SerializeField] private double _earthRadiusMeters = PhysicsConstants.EarthRadiusMeters;

    [Header("Constellations")]
    [SerializeField, Min(1)] private int _maxConstellationSatellites = ConstellationGenerator.DefaultMaxSatellites;

    [Header("Ghost Preview")]
    [SerializeField] private GameObject _ghostPreviewPrefab;
    [SerializeField, Min(0f)] private float _manualPlacementEarthCamDistance = 4000f;
    private GameObject _ghostInstance;
    private bool _ghostObjectPlaced;
    private bool _clearingPosition;

    internal GameObject PendingBody => _velocity ? _velocity.PendingBody : null;
    internal SatelliteSpawner OrbitSpawner => _satelliteSpawner;
    internal int ConstellationLimit => _maxConstellationSatellites;
    private int AvailableConstellationSlots() => Math.Min(ConstellationLimit, _ctx.BodyService.RemainingSatelliteSlots);
    public double Mu => _ctx?.BodyService?.CentralBody is NBody earth && earth
        ? PhysicsConstants.MuMeters(earth.TotalMassKilograms) : _mu;
    public double EarthRadiusMeters => _earthRadiusMeters;
    public double MetersPerUnit => _metersPerUnit;

    internal void Initialize(SimContext ctx, PendingVelocityPlacementController velocity)
    {
        _ctx = ctx;
        _velocity = velocity;
        _cameraTracker = ctx.CameraController;
        _uiRoot = ctx.UIRoot;
        _tutorialController = ctx.TutorialController ?? _tutorialController;
        _fields = new PlacementFieldsUI(_uiRoot.References.placement, _uiRoot, _tutorialController, _mainCamera,
            AvailableConstellationSlots);
        _spawnBuilder = new PlacementSpawnBuilder(
            _fields,
            _mainCamera,
            _satelliteSpawner,
            _metersPerUnit,
            Mu,
            _earthRadiusMeters
        );
        _fields.BindTutorialHooks();
        _fields.PreviewConstellation = PreviewConstellation;

        if (_fields.PositionInput != null)
            _fields.PositionInput.onValueChanged.AddListener(OnPositionInputChanged);

        if (_ghostPreviewPrefab != null)
        {
            _ghostInstance = Instantiate(_ghostPreviewPrefab);
            HideGhost();
        }
    }

    private void LateUpdate() => _fields?.TickConstellation();

    private void OnDestroy()
    {
        _fields?.UnbindTutorialHooks();

        if (_fields?.PositionInput != null)
            _fields.PositionInput.onValueChanged.RemoveListener(OnPositionInputChanged);
    }

    /// <summary>
    /// Manual placement flow: validates manual fields, spawns a placeholder,
    /// hooks it up to the velocity staging manager, and locks the inputs.
    /// </summary>
    public void StartPlacement()
    {
        if (!CanStartPlacement(out string error) ||
            !_spawnBuilder.TryBuildManualPlaceholder(out var placement, out error))
        {
            SetFeedback(error);
            return;
        }

        HideGhost();

        var placeholder = _satelliteSpawner.CreatePlaceholder(placement.Name, placement.Position, placement.RadiusMeters);
        _velocity.ConfigurePendingPlacement(placeholder, placement.Mass, placement.RadiusMeters, placement.FuelMassKg);
        PreviewSilently(placeholder.transform);
        SwitchManualPlacementToEarthCam();

        LockManualPlacementInputs(true);

        _tutorialController?.Record(RequirementType.PlaceSatellite);

        SetFeedback(string.Empty);
        UIHelpers.ClearSelection();
    }

    /// <summary>
    /// Keplerian placement flow: validates elements, converts to ECI position/velocity,
    /// checks for Earth intersection, then spawns a tracked satellite.
    /// </summary>
    public void PlaceObjectFromKepler()
    {
        if (!CanStartPlacement(out string error) ||
            !_spawnBuilder.TryBuildKeplerSpawn(out var spawn, out error))
        {
            SetFeedback(error);
            return;
        }

        SpawnTracked(spawn, $"Placed '{spawn.Name}' from Keplerian elements.");
    }

    /// <summary>
    /// Propagate the full import to simulation UTC, then track the first satellite.
    /// </summary>
    public void PlaceObjectFromTLE()
    {
        if (!CanStartPlacement(out string error) ||
            !_spawnBuilder.TryBuildImports(out var imports, out error))
        {
            SetFeedback(error);
            return;
        }

        NBody first = null;
        int stale = 0;
        _ctx.BodyService.BeginBulkRegistration();
        try
        {
            foreach (var item in imports)
            {
                var body = Spawn(item.Spawn, trackAfterSpawn: false);
                if (!first) first = body;
                if (Math.Abs((item.WhenUtc - item.EpochUtc).TotalDays) > 14) stale++;
            }
        }
        finally { _ctx.BodyService.EndBulkRegistration(); }
        _satelliteSpawner.TrackBody(first);
        string subject = imports.Count == 1 ? $"'{first.name}'" : $"{imports.Count} satellites";
        string warning = stale == 0 ? "" : $" {stale} element set(s) over 14 days from epoch.";
        FinishPlacement($"Placed {subject} via SGP4 at {imports[0].WhenUtc:yyyy-MM-dd HH:mm:ss} UTC.{warning}");
    }

    /// <summary>
    /// Constellation placement flow: validates Walker-style layout inputs,
    /// generates individual Keplerian states, and spawns each member as a
    /// normal satellite with constellation metadata attached.
    /// </summary>
    private (string text, bool warning) PreviewConstellation()
    {
        if (!_satelliteSpawner || !_ctx.BodyService || !_ctx.BodyService.CentralBody) return default;
        if (!_spawnBuilder.TryBuildConstellationSpawn(AvailableConstellationSlots(), out var layout, out string issue)) return default;
        _fields.ShowConstellation(layout, _ctx.BodyService.CentralBody);
        if (!PlacementSafety.CheckLayout(layout.Members, _ctx.BodyService, out issue, out var meters))
            return (issue, true);
        var d = layout.Definition;
        double perigee = (d.SemiMajorAxisMeters * (1 - d.Eccentricity) - _earthRadiusMeters) / 1000;
        string separation = double.IsFinite(meters) ? $"    /    Closest pair now {meters / 1000:N3} km" : "";
        return ($"Perigee {perigee:N1} km{separation}", false);
    }

    public void PlaceConstellation()
    {
        if (!CanStartPlacement(out string error) ||
            !_spawnBuilder.TryBuildConstellationSpawn(AvailableConstellationSlots(), out var constellation, out error))
        {
            SetFeedback(error);
            return;
        }

        SpawnConstellation(constellation);
    }

    internal void PlaceRandomConstellation()
    {
        if (!CanStartPlacement(out string error) ||
            !_spawnBuilder.TryBuildRandomConstellation(AvailableConstellationSlots(), out var constellation, out error))
        {
            SetFeedback(error);
            return;
        }

        SpawnConstellation(constellation);
    }

    private void SpawnConstellation(PlacementSpawnBuilder.ConstellationSpawnData constellation)
    {
        var first = _satelliteSpawner.SpawnConstellation(constellation, out string error);
        if (!first)
        {
            SetFeedback(error);
            return;
        }
        _satelliteSpawner.TrackBody(first);

        FinishPlacement(
            $"Created constellation '{constellation.Definition.NamePrefix}' with " +
            $"{constellation.Definition.TotalSatellites} satellites across " +
            $"{constellation.Definition.Planes} planes."
        );
    }

    private NBody Spawn(PlacementSpawnBuilder.SpawnData spawn, bool trackAfterSpawn)
    {
        return _satelliteSpawner.SpawnOrbit(spawn, trackAfterSpawn);
    }

    private void SpawnTracked(PlacementSpawnBuilder.SpawnData spawn, string feedback)
    {
        Spawn(spawn, trackAfterSpawn: true);
        FinishPlacement(feedback);
    }

    private void FinishPlacement(string feedback)
    {
        ClearAllFields();
        SetFeedback(feedback);
        UpdateTrackCamButtonState(false);
    }

    /// <summary>
    /// Clears all input fields for manual, Kepler, TLE, and constellation placement.
    /// </summary>
    public void ClearAllFields()
    {
        _clearingPosition = true;
        _fields?.ClearAllFields();
        _clearingPosition = false;
    }

    /// <summary>
    /// Discard just the launch preview. Return to the same Cartesian inputs in Free Cam.
    /// </summary>
    public void CancelPlacement()
    {
        var placeholder = PendingBody;
        if (!placeholder) return;
        _velocity.ResetVelocityManager();
        _cameraTracker?.BreakToFreeCam();
        if (Application.isPlaying) Destroy(placeholder);
        else DestroyImmediate(placeholder);
        FinishManualPlacement();
        OnPositionInputChanged(_fields?.PositionInput?.text);
        _uiRoot?.RefreshAllUi();
        UIHelpers.ClearSelection();
    }

    internal void FinishManualPlacement()
    {
        SetFeedback(string.Empty);
        LockManualPlacementInputs(false);
    }

    /// <summary>
    /// Handles manual position changes, drives ghost preview visibility,
    /// and enforces a simple radial distance constraint.
    /// </summary>
    private void OnPositionInputChanged(string input)
    {
        if (_mainCamera == null) return;

        if (_ghostObjectPlaced && !_clearingPosition && _fields?.PositionInput != null && _fields.PositionInput.isFocused)
        {
            _cameraTracker?.BreakToFreeCam();
        }

        if (string.IsNullOrWhiteSpace(input))
        {
            HideGhost();
            SetFeedback(string.Empty);
            return;
        }

        if (ParsingUtils.TryParseVector3(input, out Vector3 targetPosition))
        {
            float distanceFromEarth = Vector3.Distance(Vector3.zero, targetPosition);

            if (distanceFromEarth < PlacementSpawnBuilder.PositionBounds.Min ||
                distanceFromEarth > PlacementSpawnBuilder.PositionBounds.Max)
            {
                _ghostObjectPlaced = false;
                if (_ghostInstance != null) _ghostInstance.SetActive(false);

                SetFeedback(
                    $"Position magnitude must be between {PlacementSpawnBuilder.PositionBounds.Min} " +
                    $"and {PlacementSpawnBuilder.PositionBounds.Max}. Example: 641,0,0"
                );
                return;
            }

            _tutorialController?.Record(RequirementType.EnterPosition);

            ShowGhostAt(targetPosition);
            SetFeedback(string.Empty);
        }
        else
        {
            HideGhost();
            SetFeedback("Invalid Position: Format is x,y,z. Example 1000,200,30");
        }
    }

    /// <summary>
    /// Runs a "silent" camera preview of a transform in free cam mode.
    /// </summary>
    private void PreviewSilently(Transform t)
    {
        if (_cameraTracker == null || t == null) return;

        _cameraTracker.BeginUiSuppress();
        _cameraTracker.PreviewPlaceholderInFree(t);
        _cameraTracker.EndUiSuppress();
    }

    private void SwitchManualPlacementToEarthCam()
    {
        _cameraTracker?.SwitchToEarthCam(_manualPlacementEarthCamDistance);
        if (_cameraTracker?.Mode == CameraMode.Free) _ctx?.UIRoot?.RefreshAllUi();
    }

    private void LockManualPlacementInputs(bool locked)
    {
        _fields?.LockManualInputs(locked);
    }

    private void UpdateTrackCamButtonState(bool state)
    {
        _fields?.SetTrackCamButtonInteractable(state);
    }

    internal void SetFeedback(string msg)
    {
        _fields?.SetFeedback(msg);
    }

    internal void ShowPositionPreview(bool visible)
    {
        if (PendingBody != null || _cameraTracker?.Mode != CameraMode.Free) return;
        if (visible) OnPositionInputChanged(_fields?.PositionInput?.text);
        else if (_ghostObjectPlaced)
        {
            if (_ghostInstance && _cameraTracker.CurrentPlaceholder == _ghostInstance.transform)
                _cameraTracker.BreakToFreeCam();
            HideGhost();
        }
    }

    /// <summary>
    /// Shows or moves the ghost preview to a world-space position and previews it in the camera.
    /// </summary>
    private void ShowGhostAt(Vector3 pos)
    {
        if (!_ghostInstance) return;

        _ghostInstance.SetActive(true);
        _ghostInstance.transform.position = pos;
        PreviewSilently(_ghostInstance.transform);
        _ghostObjectPlaced = true;
    }

    /// <summary>
    /// Hides the ghost preview, if present.
    /// </summary>
    private void HideGhost()
    {
        if (_ghostInstance) _ghostInstance.SetActive(false);
        _ghostObjectPlaced = false;
    }

    /// <summary>
    /// Checks whether a new placement can start (no pending velocity-set,
    /// and camera in Free mode).
    /// </summary>
    internal bool CanStartPlacement(out string error)
    {
        if (_ctx?.CanPlace == false)
        {
            error = "Placement is locked for this mission.";
            return false;
        }
        if (_ctx?.BodyService?.RemainingSatelliteSlots == 0)
        {
            error = _ctx.BodyService.LimitMessage;
            return false;
        }

        if (PendingBody != null)
        {
            error = $"Finish setting velocity for '{PendingBody.name}' first.";
            return false;
        }

        if (_cameraTracker == null)
        {
            error = "CameraTracker not set.";
            return false;
        }

        if (_cameraTracker.Mode != CameraMode.Free)
        {
            error = $"Switch to FreeCam (current: {_cameraTracker.Mode}).";
            return false;
        }

        error = null;
        return true;
    }
}
