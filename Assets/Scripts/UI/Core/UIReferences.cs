using TMPro;
using UnityEngine;
using UnityEngine.UI;

public sealed class UIReferences : MonoBehaviour
{
    [SerializeField] private MissionConsole missions;
    [SerializeField] internal ScenarioMenu simulationMenu;
    public MissionConsole Missions => missions;
    public Navigation navigation = new();
    public Flight flight = new();
    public Engine engine = new();
    public Placement placement = new();
    public Trajectory trajectory = new();
    public Rendezvous rendezvous = new();
    public TimeControls timeControls = new();
    public Tutorial tutorial = new();

    [System.Serializable]
    public sealed class Navigation
    {
        public Button freeCamButton;
        public Button trackCamButton;
        public Button earthView;
        public TMP_Text earthCamButtonText;
        public TMP_Dropdown trackedSatellites;
        public Button removeSatellite;
        public GameObject cameraControls;
        public GameObject dropdown;
        [Tooltip("Parent object containing the constellation plane next/previous buttons.")]
        public GameObject constellationNavigationPanel;
        public ConfirmDialog removalDialog;
    }

    [System.Serializable]
    public sealed class Flight
    {
        public Button burnControlButton;
        public GameObject burnControlsPanel;
        public GameObject thrustButtons;
        public GameObject attitudeControlPanel;
        public GameObject maneuverNodePanel;
    }

    [System.Serializable]
    public sealed class Engine
    {
        public Button enginePanelButton;
        public GameObject enginePanel;
        public TMP_Dropdown enginePresetDropdown;
        public TMP_InputField engineThrustInputField;
        public TMP_InputField engineIspInputField;
        public TMP_InputField engineMassInputField;
        public TMP_InputField engineFuelMassInputField;
        [Tooltip("Checked = Unlimited (default); unchecked = Finite. Code binds the event.")]
        public Toggle engineUnlimitedFuelToggle;
        public TMP_Text engineTargetText;
        public TMP_Text engineReadoutText;
        public TMP_Text engineStatusText;
    }

    [System.Serializable]
    public sealed class Placement
    {
        public TMP_Dropdown placementModeDropdown;
        public Button randomSatelliteButton;
        public GameObject placementSelectPanel;
        public GameObject randomPlacementPanel;
        public RectTransform feedbackPanel;
        public TextMeshProUGUI feedbackText;
        public GameObject objectPlacementPanel;
        public Button placeObjectButton;
        public Button editPlacementButton;
        public GameObject placeKeplerPanel;
        public Button placeKeplerObjectButton;
        public GameObject placeTLEPanel;
        public Button placeTleObjectButton;
        public GameObject placeConstellationPanel;
        public Button placeConstellationObjectButton;
        public TMP_Dropdown orbitPresets;
        public Button pasteElements, clearElements;
        public Button axisUnits;
        public TMP_Text axisCaption, layoutCount, layoutHint;

        [Header("Manual")]
        public TMP_InputField nameInputField;
        public TMP_InputField positionInputField;
        public TMP_InputField massInputField;
        public TMP_InputField fuelMassInputField;
        public TMP_InputField radiusInputField;
        public TMP_InputField velocityInputField;

        [Header("Orbital elements")]
        public TMP_InputField kepNameInputField;
        public TMP_InputField kepMassInputField;
        public TMP_InputField kepFuelMassInputField;
        public TMP_InputField kepADegOrMetersInputField;
        public TMP_InputField kepEccInputField;
        public TMP_InputField kepIncDegInputField;
        public TMP_InputField kepRAANDegInputField;
        public TMP_InputField kepArgPDegInputField;
        public TMP_InputField kepTrueAnomDegInputField;

        [Header("TLE")]
        public TMP_InputField tleNameInputField;
        public TMP_InputField tleMassInputField;
        public TMP_InputField tleFuelMassInputField;
        public TMP_InputField tleLine1InputField;
        public TMP_InputField tleLine2InputField;

        [Header("Constellation")]
        public TMP_InputField constellationNamePrefixInputField;
        public TMP_InputField constellationMassInputField;
        public TMP_InputField constellationFuelMassInputField;
        public TMP_InputField constellationSemiMajorAxisInputField;
        public TMP_InputField constellationEccInputField;
        public TMP_InputField constellationIncDegInputField;
        public TMP_InputField constellationArgPDegInputField;
        public TMP_InputField constellationRAANStartDegInputField;
        public TMP_InputField constellationRAANSpreadDegInputField;
        public TMP_InputField constellationPlanesInputField;
        public TMP_InputField constellationSatellitesPerPlaneInputField;
        public TMP_InputField constellationWalkerPhaseInputField;
        public TMP_InputField constellationTrueAnomalyOffsetDegInputField;
    }

    [System.Serializable]
    public sealed class Trajectory
    {
        public GameObject objectInfoPanel;
        public GameObject apogeePerigeePanel;
        public GameObject toggleOptionsPanel;
        public Button removePreManeuverLineButton;
        public Button vectorToggleButton;
        public TextMeshProUGUI vectorToggleButtonText;
        public TextMeshProUGUI apogeeText;
        public TextMeshProUGUI perigeeText;
        public TextMeshProUGUI semiMajorAxisText;
        public TextMeshProUGUI eccentricityText;
        public TextMeshProUGUI orbitalPeriodText;
        public TextMeshProUGUI inclinationText;
        public TextMeshProUGUI raanText;
        public TextMeshProUGUI meanAnomalyText;
        public TextMeshProUGUI argumentOfPerigeeText;
        public TextMeshProUGUI trueAnomalyText;
        public TextMeshProUGUI radialSpeedText;
        public TextMeshProUGUI deltaVText;
        public TextMeshProUGUI timeToPerigeeText;
        public TextMeshProUGUI timeToApogeeText;
    }

    [System.Serializable]
    public sealed class Rendezvous
    {
        [Tooltip("Mode button outside the swappable rendezvous content root.")]
        public Button rendezvousPanelButton;
        [Tooltip("Rendezvous controls, excluding the mode button and orbit markers.")]
        public GameObject rendezvousPanel;
        public RectTransform rendezvousPlanArea;
        public TMP_Dropdown rendezvousTargetDropdown;
        public Button rendezvousCancelTargetButton;
        public TMP_Text rendezvousSelectionText;
        public TMP_Text rendezvousReadoutText;
        public Button rendezvousViewTargetButton;
        [Tooltip("Screen-space marker root, outside the rendezvous content root, under a Canvas.")]
        public RectTransform rendezvousTargetMarker;
        public TMP_Text rendezvousTargetMarkerText;

        [Header("Arrival")]
        [Tooltip("Canvas dropdown for Safe rendezvous, Waypoint, and Intercept. Options and events are configured by code.")]
        public TMP_Dropdown rendezvousArrivalModeDropdown;
        [Tooltip("Canvas dropdown for waypoint direction. Visible only in Waypoint mode; options and events are configured by code.")]
        public TMP_Dropdown rendezvousWaypointDirectionDropdown;
        [Tooltip("Canvas input for waypoint distance from target center in meters. Visible only in Waypoint mode.")]
        public TMP_InputField rendezvousWaypointDistanceInput;
        public TMP_Text rendezvousEncounterText;
        public RelativePlot relativePlot;
        public RectTransform rendezvousControlledEncounterMarker;
        public RectTransform rendezvousTargetEncounterMarker;

        [Header("Planning")]
        [Tooltip("Optional. Options are populated automatically: Auto, 2, 3, 4 burns.")]
        public TMP_Dropdown rendezvousBurnCountDropdown;
        [Tooltip("Priority options are populated by the planner. What Budget? requires unlimited fuel.")]
        public TMP_Dropdown rendezvousTimingPreferenceDropdown;
        [Tooltip("Optional. Choose among independently validated plans. Options are populated after Build Plan.")]
        public TMP_Dropdown rendezvousPlanChoiceDropdown;
        public Button planSettingsButton;
        public Button rendezvousBuildPlanButton;
        public Button rendezvousSchedulePlanButton;
        public Button rendezvousCancelPlanButton;
        public TMP_Text rendezvousPlanText;
        [Tooltip("Optional planner policy asset. Built-in defaults are used when unassigned.")]
        public RendezvousPlannerSettings rendezvousPlannerSettings;
    }

    [System.Serializable]
    public sealed class TimeControls
    {
        public GameObject timeControlsPanel;
        public Slider timeSlider;
        public TextMeshProUGUI timeScaleTitle;
        public TextMeshProUGUI timeScaleText;
        public TMP_Text utcLabel;
        public Button pauseButton;
        public TextMeshProUGUI pauseButtonText;
    }

    [System.Serializable]
    public sealed class Tutorial
    {
        public Button instructionsButton;
        public Button skipButton;
        public GameObject tutorialPanel;
    }
}
