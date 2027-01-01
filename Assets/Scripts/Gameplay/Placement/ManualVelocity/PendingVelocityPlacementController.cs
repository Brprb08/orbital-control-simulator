using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.Serialization;

/// <summary>
/// Handles manual-placement velocity intent controls, keeps the UI in sync,
/// and drives short/long trajectory previews through the TrajectoryRenderer.
/// </summary>
public class PendingVelocityPlacementController : MonoBehaviour
{
    [Header("References - Components")]
    [SerializeField] public TrajectoryRenderer trajectoryRenderer;
    [SerializeField] private TutorialController _tutorialController;

    private SimContext _ctx;

    internal GameObject PendingBody { get; private set; }

    [Header("Mass Handling")]
    [SerializeField] public float placeholderMass;
    private double placeholderFuelMassKg;
    private Vector3 placeholderRadiusMeters;

    [Header("Orbit Intent Presets")]
    [SerializeField] private float raiseApogeeSpeedScale = 1.08f;
    [SerializeField] private float lowerPerigeeSpeedScale = 0.92f;
    [SerializeField, Range(0.01f, 0.5f)] private float radialClickStep = 0.01f;
    [SerializeField, Range(0f, 1f)] private float maxRadialAmount = 0.75f;
    [SerializeField, Range(0.1f, 15f)] private float tiltClickDegrees = 1f;
    [SerializeField, Range(0f, 90f)] private float maxTiltDegrees = 90f;
    [SerializeField, Range(0f, 2f)] private float defaultIntentSpeedScale = 1f;

    private bool _usingOrbitIntentControls;
    private bool _suppressTutorialVelocityCredit;
    private Vector3 _currentVelocity;
    private Vector3 _stagedDirection = Vector3.zero;
    private float _sliderSpeed;
    private readonly ManualVelocityIntent _orbitIntent = new();

    [Header("Preview Settings")]
    [Tooltip("Delay (seconds) after input stops before running the long preview.")]
    [SerializeField] private float _longPreviewDelay = 0.2f;

    [Header("Runtime Arrow")]
    [FormerlySerializedAs("_dragArrow")]
    [SerializeField] private RuntimeArrow _directionArrow;
    [SerializeField] private float _arrowLengthVisualMultiplier = 8f;
    [SerializeField] private float _arrowHeadLengthVisualMultiplier = 2f;
    [SerializeField] private float _arrowThicknessVisualMultiplier = 0.25f;
    [SerializeField] private float _arrowHeadRadiusVisualMultiplier = 0.6f;
    [SerializeField] private Color _arrowColor = new Color(0.3f, 1f, 1f, 1f);

    internal bool IsManualVelocityPlacementActive => PendingBody != null;

    [Header("Performance Tuning")]
    [Tooltip("Minimum time (seconds) between quick preview recomputes while editing velocity.")]
    [SerializeField] private float _minPreviewInterval = 0.05f; // 20 Hz
    [Tooltip("Angular change (degrees) required to trigger a new quick preview.")]
    [SerializeField] private float _directionAngleThresholdDeg = 0.5f;
    [Tooltip("Speed magnitude delta required to trigger a new quick preview.")]
    [SerializeField] private float _speedThreshold = 0.01f;

    private Vector3 _lastArrowStart, _lastArrowEnd;
    private ManualVelocityPlacementUIController _manualVelocityUi;
    private ManualVelocityPreviewController _previewController;

    private const float DefaultPlaceholderMass = 400000f;
    private const float MinVelocityToApplySqr = SimulationLimits.MinPlacementSpeedSquared;
    private const float DefaultVelocityScale = 1f;

    /// <summary>
    /// Binds references from the sim context, wires up UI and input handlers,
    /// and sets up the runtime arrow.
    /// </summary>
    internal void Initialize(SimContext ctx, ManualVelocityPlacementUIController velocityUI)
    {
        _ctx = ctx;
        trajectoryRenderer = ctx.TrajectoryRenderer ?? trajectoryRenderer;
        _tutorialController = ctx.TutorialController ?? _tutorialController;
        _manualVelocityUi = velocityUI;
        SubscribeManualVelocityUi();

        EnsureDirectionArrow();
        _directionArrow.Hide();

        _lastArrowStart = _lastArrowEnd = new Vector3(float.NaN, float.NaN, float.NaN);

        _previewController = new ManualVelocityPreviewController(
            this,
            trajectoryRenderer,
            ctx.BodyService,
            _minPreviewInterval,
            _directionAngleThresholdDeg,
            _speedThreshold,
            _longPreviewDelay
        );
        _orbitIntent.Reset(defaultIntentSpeedScale);

        _manualVelocityUi?.ClearManualOrbitReadout();
    }

    private void OnDestroy()
    {
        _previewController?.CancelLongPreview();
        UnsubscribeManualVelocityUi();
    }

    public void ConfigurePendingPlacement(GameObject placeholder, float mass, Vector3 radiusMeters,
        double fuelMassKg = SimulationLimits.DefaultSatelliteFuelMassKg)
    {
        ResetVelocityManager();
        PendingBody = placeholder;
        placeholderMass = mass;
        placeholderFuelMassKg = fuelMassKg;
        placeholderRadiusMeters = radiusMeters;
        ResetOrbitIntentState();

        if (placeholder != null && !placeholder.TryGetComponent(out PendingVelocityPlacementMarker _))
            placeholder.AddComponent<PendingVelocityPlacementMarker>();

        _manualVelocityUi?.SetPendingInteractable(placeholder != null);

        _suppressTutorialVelocityCredit = true;
        try
        {
            StageCircularOrbitVelocity();
        }
        finally
        {
            _suppressTutorialVelocityCredit = false;
        }
        RefreshPlacementUi();
    }

    public void StageCircularOrbitVelocity()
    {
        _orbitIntent.StageCircular(DefaultVelocityScale);
        RefreshOrbitIntentButtonStates();
        RestageOrbitIntent();
    }

    public void StageRetrogradeCircularVelocity()
    {
        _orbitIntent.StageRetrogradeCircular(DefaultVelocityScale);
        RefreshOrbitIntentButtonStates();
        RestageOrbitIntent();
    }

    public void StageRaiseApogeeVelocity()
    {
        _orbitIntent.StageRaiseApogee(raiseApogeeSpeedScale);
        RefreshSpeedIntentButtonStates();
        RestageOrbitIntent();
    }

    public void StageLowerPerigeeVelocity()
    {
        _orbitIntent.StageLowerPerigee(lowerPerigeeSpeedScale);
        RefreshSpeedIntentButtonStates();
        RestageOrbitIntent();
    }

    public void SelectProgradeBase()
    {
        _orbitIntent.SelectPrograde();
        RefreshBaseDirectionButtonState();
        RestageOrbitIntent();
    }

    public void SelectRetrogradeBase()
    {
        _orbitIntent.SelectRetrograde();
        RefreshBaseDirectionButtonState();
        RestageOrbitIntent();
    }

    public void SelectRadialOutModifier()
    {
        _orbitIntent.StepRadial(1f, radialClickStep, maxRadialAmount);
        RestageOrbitIntent();
    }

    public void SelectRadialInModifier()
    {
        _orbitIntent.StepRadial(-1f, radialClickStep, maxRadialAmount);
        RestageOrbitIntent();
    }

    public void ClearRadialModifier()
    {
        _orbitIntent.ClearRadial();
        RestageOrbitIntent();
    }

    public void SelectTiltPositiveModifier()
    {
        _orbitIntent.StepTilt(-1f, tiltClickDegrees, maxTiltDegrees);
        RestageOrbitIntent();
    }

    public void SelectTiltNegativeModifier()
    {
        _orbitIntent.StepTilt(1f, tiltClickDegrees, maxTiltDegrees);
        RestageOrbitIntent();
    }

    public void ClearTiltModifier()
    {
        _orbitIntent.ClearTilt();
        RestageOrbitIntent();
    }

    public void ClearOrbitShapeModifiers()
    {
        _orbitIntent.ClearShapeModifiers(DefaultVelocityScale);
        RefreshOrbitIntentButtonStates();
        RestageOrbitIntent();
    }

    private void RestageOrbitIntent(bool syncSpeedSlider = true)
    {
        if (!IsManualVelocityPlacementActive)
            return;

        NBody central = GetCentralBody();
        if (!ManualVelocityIntentResolver.TryResolve(
                _orbitIntent,
                PendingBody.transform,
                central,
                maxTiltDegrees,
                out ManualVelocityIntentResult resolved,
                out string error))
        {
            OnVelocityInputChanged(string.Empty);
            SetVelocityFeedback(error);
            return;
        }

        StageOrbitVelocity(resolved.Velocity, syncSpeedSlider);
    }

    private void RefreshSpeedIntentButtonStates()
    {
        _manualVelocityUi?.RefreshSpeedIntent(_orbitIntent.SpeedSelection);
    }

    private void RefreshBaseDirectionButtonState()
    {
        _manualVelocityUi?.RefreshBaseDirection(IsManualVelocityPlacementActive, _orbitIntent.BaseDirection);
    }

    private void RefreshOrbitIntentButtonStates()
    {
        RefreshSpeedIntentButtonStates();
        RefreshBaseDirectionButtonState();
    }

    private void StageOrbitVelocity(Vector3 velocity, bool syncSpeedSlider)
    {
        _previewController?.CancelLongPreview();
        if (!_usingOrbitIntentControls) RefreshBaseDirectionButtonState();
        _usingOrbitIntentControls = true;
        if (!PlacementSafety.TryValidateVelocity(velocity, out string velocityError))
        {
            OnVelocityInputChanged(string.Empty);
            SetVelocityFeedback(velocityError);
            return;
        }
        _currentVelocity = velocity;
        _sliderSpeed = velocity.magnitude;

        if (_currentVelocity.sqrMagnitude > MinVelocityToApplySqr)
            _stagedDirection = _currentVelocity.normalized;

        if (!_suppressTutorialVelocityCredit)
            _tutorialController?.Record(RequirementType.AddVelocity);

        _manualVelocityUi?.SyncVelocityInput(_currentVelocity);
        if (syncSpeedSlider)
            _manualVelocityUi?.SyncSpeedSlider(_usingOrbitIntentControls, _orbitIntent.SpeedTrimScale, _sliderSpeed);
        RefreshManualOrbitReadout();

        _previewController?.ResetChangeTracking();
        RefreshVelocityPreview();
        UpdateArrowFromCurrent();
        RefreshSetVelocityButtonState();
    }

    private void ResetOrbitIntentState()
    {
        _orbitIntent.Reset(defaultIntentSpeedScale);
        _usingOrbitIntentControls = false;
        RefreshOrbitIntentButtonStates();
    }

    private NBody GetCentralBody() => _ctx?.BodyService?.CentralBody;

    /// <summary>
    /// Makes sure there is a RuntimeArrow instance and applies basic styling.
    /// </summary>
    private void EnsureDirectionArrow()
    {
        if (_directionArrow == null)
        {
            var go = new GameObject("VelocityDirectionArrow");
            _directionArrow = go.AddComponent<RuntimeArrow>();
        }

        _directionArrow.SetColor(_arrowColor);
        _directionArrow.Hide();
    }

    /// <summary>
    /// Called when the speed slider changes. Updates current velocity,
    /// UI display, arrow, and triggers a new preview.
    /// </summary>
    public void OnSpeedSliderChanged(float value)
    {
        if (!IsManualVelocityPlacementActive)
            return;

        if (_usingOrbitIntentControls)
        {
            _orbitIntent.SelectSpeedIntent(ManualOrbitSpeedIntentSelection.None);
            _orbitIntent.SetTrimScale(value);
            RefreshSpeedIntentButtonStates();
            RestageOrbitIntent(syncSpeedSlider: false);
        }
        else
        {
            _sliderSpeed = value;
            _currentVelocity = _stagedDirection * _sliderSpeed;
            if (!PlacementSafety.TryValidateVelocity(_currentVelocity, out _))
            {
                OnVelocityInputChanged(string.Empty);
                return;
            }

            _tutorialController?.Record(RequirementType.AddVelocity);

            _manualVelocityUi?.SyncVelocityInputFromSlider(_currentVelocity);

            RefreshManualOrbitReadout();
            RefreshVelocityPreview();
            RefreshSetVelocityButtonState();
            UpdateArrowFromCurrent();
        }
    }

    /// <summary>
    /// Parses manual velocity input and refreshes the ghost arrow and preview.
    /// </summary>
    private void OnVelocityInputChanged(string inputText)
    {
        if (!IsManualVelocityPlacementActive)
            return;

        _usingOrbitIntentControls = false;
        _manualVelocityUi?.RefreshBaseDirection(false, _orbitIntent.BaseDirection);
        _orbitIntent.SelectSpeedIntent(ManualOrbitSpeedIntentSelection.None);
        RefreshSpeedIntentButtonStates();
        if (ManualVelocityPlacementUIController.TryParseVelocityFromUI(inputText, out var newVelocity))
        {
            _currentVelocity = newVelocity;
            if (_currentVelocity.sqrMagnitude > MinVelocityToApplySqr)
                _stagedDirection = _currentVelocity.normalized;
            _tutorialController?.Record(RequirementType.AddVelocity);
            _sliderSpeed = _currentVelocity.magnitude;
            _manualVelocityUi?.SyncSpeedSlider(_usingOrbitIntentControls, _orbitIntent.SpeedTrimScale, _sliderSpeed);
            RefreshSetVelocityButtonState();
            UpdateArrowFromCurrent();
            RefreshManualOrbitReadout();
            RefreshVelocityPreview();
        }
        else
        {
            _currentVelocity = Vector3.zero;
            _previewController?.CancelLongPreview();
            _previewController?.ResetChangeTracking();
            trajectoryRenderer?.ClearPreview();
            RefreshManualOrbitReadout();
            UpdateArrowFromCurrent();
            RefreshSetVelocityButtonState();
            SetVelocityFeedback($"Enter X, Y, Z in km/s (e.g. 0, 7.6, 0). Speed must be above 0 and at most {SimulationLimits.MaxPlacementSpeedKmPerSecond:0.###} km/s.");
        }
    }

    /// <summary>
    /// Button callback: applies the currently staged velocity to the satellite.
    /// </summary>
    private void ApplyStagedVelocity()
    {
        if (!CanApplyCurrentVelocity())
        {
            RefreshSetVelocityButtonState();
            SetVelocityFeedback("Set a non-zero velocity before launching this satellite.");
            return;
        }

        trajectoryRenderer?.ClearPreview();
        ApplyVelocityToPlanet(_currentVelocity);
        if (EventSystem.current != null)
            EventSystem.current.SetSelectedGameObject(null);
    }

    /// <summary>
    /// Makes sure the satellite has an NBody (and attitude) and then
    /// actually applies the velocity, registers it, and hands it off to tracking.
    /// </summary>
    public void ApplyVelocityToPlanet(Vector3 velocityToApply)
    {
        if (!IsManualVelocityPlacementActive) return;
        if (velocityToApply.sqrMagnitude <= MinVelocityToApplySqr)
        {
            RefreshSetVelocityButtonState();
            SetVelocityFeedback("Set a non-zero velocity before launching this satellite.");
            return;
        }

        var result = ManualVelocityLaunch.TryLaunch(
            _ctx.BodyService,
            _ctx.CanPlace,
            PendingBody,
            velocityToApply,
            placeholderMass,
            placeholderRadiusMeters,
            placeholderFuelMassKg
        );

        if (!result.Success)
        {
            RefreshSetVelocityButtonState();
            if (!string.IsNullOrWhiteSpace(result.Error))
                SetVelocityFeedback(result.Error);
            return;
        }

        PendingBody = null;
        _ctx.CameraController?.TrackBody(result.Body);
        _ctx.CameraController?.ReturnToTracking();
        _previewController?.CancelLongPreview();

        _tutorialController?.Record(RequirementType.SetVelocity);

        placeholderRadiusMeters = default;
        _orbitIntent.SelectSpeedIntent(ManualOrbitSpeedIntentSelection.None);
        RefreshSpeedIntentButtonStates();
        RefreshBaseDirectionButtonState();

        _directionArrow.Hide();
        _manualVelocityUi?.ClearManualOrbitReadout();
        _ctx.ObjectPlacementManager?.FinishManualPlacement();
        SetVelocityFeedback("Satellite launched and tracked. Open maneuver controls to plan a burn.");
        EventSystem.current?.SetSelectedGameObject(null);

        _manualVelocityUi?.ResetVelocityControls();

        RefreshPlacementUi();
    }

    /// <summary>
    /// Rebuilds the arrow from the current staged direction and satellite position.
    /// </summary>
    private void UpdateArrowFromCurrent()
    {
        if (PendingBody == null || _directionArrow == null) return;

        Vector3 startPos = PendingBody.transform.position;
        Vector3 dir = (_stagedDirection.sqrMagnitude > MinVelocityToApplySqr) ? _stagedDirection : Vector3.forward;
        Vector3 end = startPos + dir * GetArrowLength();
        ShowArrowCached(startPos, end);
    }

    private float GetPendingVisualScale()
    {
        if (placeholderRadiusMeters != Vector3.zero)
            return SatelliteSizing.ResolveVisualScaleUnits(placeholderRadiusMeters);

        return PendingBody != null
            ? Mathf.Max(PendingBody.transform.localScale.x, SatelliteSizing.MinVisualScale)
            : SatelliteSizing.MinVisualScale;
    }

    private float GetArrowLength()
    {
        return Mathf.Max(0.35f, GetPendingVisualScale() * _arrowLengthVisualMultiplier);
    }

    private float GetArrowHeadLength()
    {
        return Mathf.Max(0.08f, GetPendingVisualScale() * _arrowHeadLengthVisualMultiplier);
    }

    private float GetArrowThickness()
    {
        return Mathf.Max(0.006f, GetPendingVisualScale() * _arrowThicknessVisualMultiplier);
    }

    private float GetArrowHeadRadius()
    {
        return Mathf.Max(0.018f, GetPendingVisualScale() * _arrowHeadRadiusVisualMultiplier);
    }

    private bool CanApplyCurrentVelocity()
    {
        return IsManualVelocityPlacementActive && PlacementSafety.TryValidateVelocity(_currentVelocity, out _);
    }

    private void RefreshSetVelocityButtonState()
    {
        _manualVelocityUi?.RefreshSetVelocityButton(CanApplyCurrentVelocity());
    }

    private void SetVelocityFeedback(string message) => _manualVelocityUi?.SetFeedback(message);

    /// <summary>
    /// Shows the arrow only when its endpoints have actually changed.
    /// </summary>
    private void ShowArrowCached(Vector3 start, Vector3 end)
    {
        if ((start - _lastArrowStart).sqrMagnitude < 1e-6f &&
            (end - _lastArrowEnd).sqrMagnitude < 1e-6f) return;

        _directionArrow.Show(start, end, GetArrowThickness(), GetArrowHeadLength(), GetArrowHeadRadius());
        _lastArrowStart = start;
        _lastArrowEnd = end;
    }

    private void RefreshVelocityPreview()
    {
        float massForPreview = (float)(((placeholderMass > 0f) ? placeholderMass : DefaultPlaceholderMass) + placeholderFuelMassKg);
        _previewController?.RequestPreview(
            IsManualVelocityPlacementActive,
            PendingBody,
            _currentVelocity,
            _stagedDirection,
            massForPreview
        );
    }

    internal void ResetVelocityManager()
    {
        _previewController?.CancelLongPreview();
        PendingBody = null;
        _currentVelocity = Vector3.zero;
        _stagedDirection = Vector3.zero;
        _sliderSpeed = 0f;
        ResetOrbitIntentState();
        placeholderMass = 0f;
        placeholderFuelMassKg = 0.0;
        placeholderRadiusMeters = default;

        ResetVelocityControls();
        if (_directionArrow != null)
            _directionArrow.Hide();

        _manualVelocityUi?.ClearManualOrbitReadout();
        _manualVelocityUi?.SetVelocityControlsVisible(false);
        SetVelocityFeedback(string.Empty);
        trajectoryRenderer?.ClearPreview();
        trajectoryRenderer?.ClearPreManeuverOrbit();
    }

    private void RefreshPlacementUi()
    {
        if (_ctx?.UIRoot != null) _ctx.UIRoot.RefreshAllUi();
        else _manualVelocityUi?.SetVelocityControlsVisible(IsManualVelocityPlacementActive);
    }

    private float GetKilometersPerUnit()
    {
        if (_ctx?.ObjectPlacementManager is ObjectPlacementManager placement && placement)
            return (float)(placement.MetersPerUnit / (double)SimulationUnits.MetersPerKilometer);

        return SimulationUnits.KilometersPerUnit;
    }

    private void RefreshManualOrbitReadout()
    {
        _manualVelocityUi?.RefreshManualOrbitReadout(
            PendingBody,
            _currentVelocity,
            GetCentralBody(),
            GetKilometersPerUnit(),
            _usingOrbitIntentControls ? _orbitIntent : null,
            SatelliteSizing.ResolvePhysicalRadiusSimUnits(placeholderRadiusMeters)
        );
    }

    private void ResetVelocityControls()
    {
        _manualVelocityUi?.ResetVelocityControls();
    }

    private void SubscribeManualVelocityUi()
    {
        if (_manualVelocityUi == null)
            return;

        _manualVelocityUi.CircularizeRequested += StageCircularOrbitVelocity;
        _manualVelocityUi.RetrogradeCircularizeRequested += StageRetrogradeCircularVelocity;
        _manualVelocityUi.RaiseApogeeRequested += StageRaiseApogeeVelocity;
        _manualVelocityUi.LowerPerigeeRequested += StageLowerPerigeeVelocity;
        _manualVelocityUi.RadialOutRequested += SelectRadialOutModifier;
        _manualVelocityUi.RadialInRequested += SelectRadialInModifier;
        _manualVelocityUi.TiltPositiveRequested += SelectTiltPositiveModifier;
        _manualVelocityUi.TiltNegativeRequested += SelectTiltNegativeModifier;
        _manualVelocityUi.ProgradeRequested += SelectProgradeBase;
        _manualVelocityUi.RetrogradeRequested += SelectRetrogradeBase;
        _manualVelocityUi.ClearRadialRequested += ClearRadialModifier;
        _manualVelocityUi.ClearTiltRequested += ClearTiltModifier;
        _manualVelocityUi.ClearOrbitShapeRequested += ClearOrbitShapeModifiers;
        _manualVelocityUi.ApplyVelocityRequested += ApplyStagedVelocity;
        _manualVelocityUi.SpeedSliderChanged += OnSpeedSliderChanged;
        _manualVelocityUi.VelocityTextChanged += OnVelocityInputChanged;
    }

    private void UnsubscribeManualVelocityUi()
    {
        if (_manualVelocityUi == null)
            return;

        _manualVelocityUi.CircularizeRequested -= StageCircularOrbitVelocity;
        _manualVelocityUi.RetrogradeCircularizeRequested -= StageRetrogradeCircularVelocity;
        _manualVelocityUi.RaiseApogeeRequested -= StageRaiseApogeeVelocity;
        _manualVelocityUi.LowerPerigeeRequested -= StageLowerPerigeeVelocity;
        _manualVelocityUi.RadialOutRequested -= SelectRadialOutModifier;
        _manualVelocityUi.RadialInRequested -= SelectRadialInModifier;
        _manualVelocityUi.TiltPositiveRequested -= SelectTiltPositiveModifier;
        _manualVelocityUi.TiltNegativeRequested -= SelectTiltNegativeModifier;
        _manualVelocityUi.ProgradeRequested -= SelectProgradeBase;
        _manualVelocityUi.RetrogradeRequested -= SelectRetrogradeBase;
        _manualVelocityUi.ClearRadialRequested -= ClearRadialModifier;
        _manualVelocityUi.ClearTiltRequested -= ClearTiltModifier;
        _manualVelocityUi.ClearOrbitShapeRequested -= ClearOrbitShapeModifiers;
        _manualVelocityUi.ApplyVelocityRequested -= ApplyStagedVelocity;
        _manualVelocityUi.SpeedSliderChanged -= OnSpeedSliderChanged;
        _manualVelocityUi.VelocityTextChanged -= OnVelocityInputChanged;
    }
}
