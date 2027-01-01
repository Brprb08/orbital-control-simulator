using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

public class AttitudeUIController : MonoBehaviour
{
    public ICameraTracker cameraTracker;
    public Button btnPrograde, btnRetrograde, btnNadir, btnZenith, btnNormal, btnAntiNormal;
    public Button btnHold;
    public TextMeshProUGUI currentAttitudeLockText;
    private TextMeshProUGUI btnText;
    public Toggle tSnap;
    public Slider slewRate;
    private ManeuverNodeManager maneuverNodes;

    private Dictionary<AttitudeController.PointingMode, Button> modeToButton;

    // ui state
    [SerializeField] private TMP_Text slewLabel;

    AttitudeController CurrentAtt =>
        cameraTracker?.CurrentBody
            ? cameraTracker.CurrentBody.GetComponent<AttitudeController>()
            : null;

    // track changes to body and mode for auto-refresh
    private NBody _lastBody;
    private AttitudeController.PointingMode _lastModeMirror;
    private bool _haveMirror = false;
    private bool _lastNodeBurnLock;

    private BodyRuntimeCoordinator runtime;
    private ScenarioChanges changes;

    internal void Initialize(ICameraTracker tracker, ManeuverNodeManager nodes,
        BodyRuntimeCoordinator runtime, ScenarioChanges changes)
    {
        this.runtime = runtime;
        this.changes = changes;
        cameraTracker = tracker;
        maneuverNodes = nodes;
    }

    void Awake()
    {
        modeToButton = new Dictionary<AttitudeController.PointingMode, Button>
        {
            { AttitudeController.PointingMode.Velocity,    btnPrograde   },
            { AttitudeController.PointingMode.Retrograde,  btnRetrograde },
            { AttitudeController.PointingMode.Nadir,       btnNadir      },
            { AttitudeController.PointingMode.Zenith,      btnZenith     },
            { AttitudeController.PointingMode.Normal,      btnNormal     },
            { AttitudeController.PointingMode.AntiNormal,  btnAntiNormal }
        };
    }

    void Start()
    {
        if (btnHold) btnText = btnHold.GetComponentInChildren<TextMeshProUGUI>(true);
        SetHoldUI(false); // start in auto
        ForceFullRefresh();
    }

    private readonly ButtonBindings buttons = new();

    void OnEnable()
    {
        foreach (var entry in modeToButton)
            buttons.Bind(entry.Value, () => SetMode(entry.Key));
        buttons.Bind(btnHold, HoldHere);
        if (tSnap) tSnap.onValueChanged.AddListener(SetSnap);
        if (slewRate) slewRate.onValueChanged.AddListener(SetSlew);
        ForceFullRefresh();
    }

    void OnDisable()
    {
        buttons.Clear();
        if (tSnap) tSnap.onValueChanged.RemoveListener(SetSnap);
        if (slewRate) slewRate.onValueChanged.RemoveListener(SetSlew);
    }

    void Update()
    {
        var currentBody = cameraTracker?.CurrentBody;
        if (currentBody != _lastBody)
        {
            _lastBody = currentBody;
            ForceFullRefresh();
            return;
        }

        var att = CurrentAtt;
        if (!att) return;

        bool nodeBurnLocked = IsLockedByNodeBurn();
        if (nodeBurnLocked != _lastNodeBurnLock)
        {
            _lastNodeBurnLock = nodeBurnLocked;
            UpdateModeButtons(att.mode);
            RefreshUIFrom(att);
        }

        if (!_haveMirror || att.mode != _lastModeMirror)
        {
            // mode changed somewhere else, reflect it
            _lastModeMirror = att.mode;
            _haveMirror = true;
            RefreshUIFrom(att);
            UpdateModeButtons(att.mode);
        }

        RefreshAuxiliaryControls();
    }

    void SetMode(AttitudeController.PointingMode m)
    {
        if (IsLockedByNodeBurn())
            return;

        var att = CurrentAtt;
        if (!att) return;

        att.SetMode(m);

        // mirror state immediately so Update() doesn’t stop it
        _lastModeMirror = att.mode;
        _haveMirror = true;

        RefreshUIFrom(att);
        UpdateModeButtons(att.mode);
    }

    void HoldHere()
    {
        if (IsLockedByNodeBurn())
            return;

        var att = CurrentAtt;
        if (!att) return;

        if (att.mode == AttitudeController.PointingMode.HoldCurrent)
            att.ResumeTracking();
        else
            att.FreezeCurrentAttitude();

        _lastModeMirror = att.mode; // keep mirror in sync
        _haveMirror = true;

        RefreshUIFrom(att);
        UpdateModeButtons(att.mode);
    }

    void SetHoldUI(bool isLocked)
    {
        if (btnText) btnText.text = isLocked ? "Resume tracking" : "Lock attitude";
        if (currentAttitudeLockText)
            currentAttitudeLockText.text = isLocked ? "Locked" : "Auto tracking";
    }

    void UpdateModeButtons(AttitudeController.PointingMode active)
    {
        bool lockedByNodeBurn = IsLockedByNodeBurn();
        SetHoldUI(active == AttitudeController.PointingMode.HoldCurrent);
        if (lockedByNodeBurn && currentAttitudeLockText) currentAttitudeLockText.text = "Auto pointing";
        foreach (var kv in modeToButton)
        {
            var button = kv.Value;
            if (!button) continue;
            bool selected = kv.Key == active;
            var colors = button.colors;
            colors.disabledColor = selected && !lockedByNodeBurn ? colors.normalColor : FlightTheme.DisabledTint;
            button.colors = colors;
            if (button.image) button.image.color = selected && !lockedByNodeBurn ? FlightTheme.Primary : FlightTheme.Control;
            button.interactable = !lockedByNodeBurn && !selected;
        }

        if (btnHold) btnHold.interactable = !lockedByNodeBurn;

        RefreshAuxiliaryControls();

        // clear Unity's current selection to avoid ghost highlight from previous satellite
        if (EventSystem.current && EventSystem.current.currentSelectedGameObject)
            EventSystem.current.SetSelectedGameObject(null);
    }

    void RefreshUIFromCurrent()
    {
        var att = CurrentAtt;
        if (!att) return;

        _lastModeMirror = att.mode;
        _haveMirror = true;

        RefreshUIFrom(att);
        UpdateModeButtons(att.mode);
    }

    void RefreshUIFrom(AttitudeController att)
    {
        if (tSnap) tSnap.SetIsOnWithoutNotify(att.snapAttitude);
        if (slewRate) slewRate.SetValueWithoutNotify(att.maxSlewRateDegPerSec);
        ShowSlewRate(att.maxSlewRateDegPerSec);
    }

    void ShowSlewRate(float rate)
    {
        if (slewLabel) slewLabel.text = $"Slew rate  <color=#EBF6FF>{rate:0.##}\u00B0/s</color>";
    }

    void SetSnap(bool snap)
    {
        if (IsLockedByNodeBurn())
            return;

        var att = CurrentAtt;
        if (att)
        {
            att.snapAttitude = snap;
            maneuverNodes?.PointingChanged();
            changes?.Modified();
        }
    }

    void SetSlew(float degs)
    {
        if (IsLockedByNodeBurn())
            return;

        var att = CurrentAtt;
        if (att)
        {
            att.maxSlewRateDegPerSec = degs;
            maneuverNodes?.PointingChanged();
            ShowSlewRate(degs);
            changes?.Modified();
        }
    }

    // force a full refresh (used on Start/OnEnable/body switch)
    void ForceFullRefresh()
    {
        // clear old selection visuals
        foreach (var kv in modeToButton)
            if (kv.Value) kv.Value.interactable = true;

        if (EventSystem.current)
            EventSystem.current.SetSelectedGameObject(null);

        _lastNodeBurnLock = IsLockedByNodeBurn();
        RefreshUIFromCurrent();
    }

    private bool IsLockedByNodeBurn()
    {
        var body = cameraTracker?.CurrentBody;
        return maneuverNodes?.TrackedBurnInProgress == true || (body && runtime &&
            ScheduledBurn.ControlsAttitude(body.NextCommand, runtime.SimulationTimeSeconds));
    }

    private void RefreshAuxiliaryControls()
    {
        bool interactable = !IsLockedByNodeBurn();

        if (tSnap) tSnap.interactable = interactable;
        if (slewRate) slewRate.interactable = interactable;
    }
}
