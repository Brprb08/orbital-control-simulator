using System;
using System.IO;
using System.Threading.Tasks;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

[DefaultExecutionOrder(-60)]
public sealed partial class ScenarioMenu : MonoBehaviour
{
    private SimContext ctx;
    private SatelliteSpawner spawner;
    private ScenarioStore store;
    private string current, created, prefs;
    private double nextSave;
    private int minutes, slots, startup;
    private bool startupScreen, recovered, restoring, allowQuit, busy, switching, quitPending;
    private bool frameFreshSandbox;
    private Task automatic;
    private string status;
    private float statusUntil;
    internal bool Open => shade && shade.gameObject.activeSelf;
    private bool Dirty => ctx.Changes.Unsaved || recovered;
    private bool Plans => ctx.ManeuverNodeManager.HasNode || ctx.ManeuverNodeManager.HasRendezvousPlan ||
        System.Linq.Enumerable.Any(ctx.BodyService.Bodies,b=>b && b.Onboard.Count>0);
    private bool Burning => ctx.BodyRuntimeCoordinator.AnySpacecraftThrusting;
    private bool Placing => ctx.ObjectPlacementManager?.PendingBody != null ||
        ctx.CameraController.IsTrackingPlaceholder;

    internal void Initialize(SimContext context, SatelliteSpawner source, bool restoring)
    {
        ctx=context;
        spawner=source;
        ctx.Sky = new SimulationSky(ctx.BodyRuntimeCoordinator, SimulationSky.FindSun(), DateTime.UtcNow);
        prefs=Application.isEditor ? "Scenario.Editor." : "Scenario.Player.";
        store=new ScenarioStore(Application.persistentDataPath,Application.isEditor);
        minutes=PlayerPrefs.GetInt(prefs+"Minutes",Application.isEditor ? 0 : 5);
        slots=PlayerPrefs.GetInt(prefs+"Slots",3);
        startup=PlayerPrefs.GetInt(prefs+"Startup",Application.isEditor ? 1 : 0);
        if (PlayerSmokeTest.Requested)
        {
            // Never resume or autosave a user's flight during a packaging check.
            startup=1;
            minutes=0;
        }
        if (startup < 0 || startup >= startChoices.Length) startup=Application.isEditor ? 1 : 0;
        if (Array.IndexOf(intervalChoices,minutes)<0) minutes=0;
        if (Array.IndexOf(slotChoices,slots)<0) slots=3;
        BindView();
        BindAstronomyControls();
        this.restoring = restoring;
        ctx.Changes.Saved(ctx.Changes.Revision, ctx.BodyRuntimeCoordinator.SimulationTimeSeconds);
        if (restoring || startup != 1) ctx.TimeController.BeginPlanningHold();
        Application.wantsToQuit += WantsQuit;
        ctx.BodyService.BodyAdded += Added;
        ctx.BodyService.BodyRemoved += Removed;
        ctx.BodyRuntimeCoordinator.Impact += ReportImpact;
        foreach (var b in ctx.BodyService.Bodies) b.FlightConfigurationChanged += Configuration;
        try { store.Prepare(); }
        catch (Exception ex) { status = ex.Message; }
        Schedule();
    }

    private void Start()
    {
        if (restoring) return;
        if (PlayerSmokeTest.Requested) StartCoroutine(PlayerSmokeTest.Run(ctx.BodyService, ctx.BodyRuntimeCoordinator));
        frameFreshSandbox = startup == 1;
        if (startup != 1)
        {
            startupScreen=true;
            Enter();
            Home();
            if (startup == 2)
            {
                try { var path=store.Latest(); if (path!=null) Read(path); }
                catch (Exception ex) { Failure(ex); }
            }
        }
    }

    private void OnDestroy()
    {
        Application.wantsToQuit -= WantsQuit;
        if (ctx?.BodyRuntimeCoordinator) ctx.BodyRuntimeCoordinator.Impact -= ReportImpact;
        if (ctx?.BodyService == null) return;
        ctx.BodyService.BodyAdded -= Added;
        ctx.BodyService.BodyRemoved -= Removed;
        foreach (var b in ctx.BodyService.Bodies) if (b) b.FlightConfigurationChanged -= Configuration;
    }

    private void Added(NBody b) { b.FlightConfigurationChanged += Configuration; ctx.Changes.Modified(); }
    private void Removed(NBody b) { b.FlightConfigurationChanged -= Configuration; ctx.Changes.Modified(); }
    private void Configuration(NBody b) => ctx.Changes.Modified();

    internal void Restore(ScenarioData data,string path,bool repaired)
    {
        ctx.TimeController.EndPlanningHold();
        if (data != null) ScenarioSnapshot.Apply(data,ctx,spawner);
        else frameFreshSandbox = true;
        current=path;
        created=data?.createdUtc;
        recovered=repaired;
        restoring=true; // Suppress the launch menu on a scene swap.
        Schedule();
    }

    private void Schedule() => nextSave=Time.realtimeSinceStartupAsDouble+minutes*60;
    private void Update()
    {
        // Scene bodies populate their position and velocity in Start, after this menu starts.
        if (frameFreshSandbox)
        {
            frameFreshSandbox = false;
            ctx.CameraMovement.FrameOpeningView();
        }
        RefreshUtcLabel();
        if (restoring)
        {
            // Registrations, UI state and restored commands form the new baseline.
            ctx.Changes.Saved(ctx.Changes.Revision, ctx.BodyRuntimeCoordinator.SimulationTimeSeconds);
            restoring=false;
        }
        if (Burning && !Dirty) ctx.Changes.Modified();
        if (automatic != null && automatic.IsCompleted)
        {
            if (automatic.IsFaulted)
            {
                Notify("Autosave failed. " + automatic.Exception.GetBaseException().Message);
                ctx.Changes.RetryAutosave();
            }
            automatic=null;
        }
        if (quitPending && !busy && automatic==null)
        {
            quitPending=false;
            RequestQuit();
            return;
        }
        if (toastPanel.gameObject.activeSelf &&
            (Time.unscaledTime > statusUntil || ctx.UIRoot.FlightViewCovered || ctx.UIRoot.HudHidden))
            toastPanel.gameObject.SetActive(false);
        bool blocked=ctx.TimeController.IsPlanningHeld && !Open;
        launcher.gameObject.SetActive(!Open && !blocked && !ctx.UIRoot.GroundTrackOpen && !Placing && !Burning);
        if (busy || switching || ctx.UIRoot.References.Missions?.Browsing == true) return;
        if (Input.GetKeyDown(KeyCode.Escape) && !UIHelpers.EditingField)
        {
            if (Open) back?.Invoke();
            else if (!ctx.UIRoot.DismissTool() && !blocked) OpenMenu();
            return;
        }
        if (blocked || Open) return;
        bool ctrl=Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl);
        if (ctrl && (Input.GetKeyDown(KeyCode.O) || Input.GetKeyDown(KeyCode.S)) && !UIHelpers.EditingField)
        {
            if (!CanEnter()) return;
            Enter();
            if (Input.GetKeyDown(KeyCode.O)) Library();
            else if (Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift)) NameSave(false,Close);
            else Save(Close);
            return;
        }
        Autosave();
    }

    private void Autosave()
    {
        if (minutes==0 || automatic!=null || Time.realtimeSinceStartupAsDouble<nextSave ||
            Burning || Placing || ctx.ManeuverNodeManager.EditingNode?.isFinalized == false ||
            (ctx.UIRoot.FlightUI.Rendezvous.IsModeActive && !ctx.ManeuverNodeManager.HasRendezvousPlan)) return;
        double now=ctx.BodyRuntimeCoordinator.SimulationTimeSeconds;
        if (!ctx.Changes.NeedsAutosave(now)) return;
        Schedule();
        try
        {
            var data=ScenarioSnapshot.Capture(ctx,"Autosave",null);
            int count=slots;
            automatic=Task.Run(() => ScenarioStore.Write(data,store.Automatic(count),false));
            ctx.Changes.Autosaved(ctx.Changes.Revision, now);
        }
        catch (Exception ex) { Notify("Autosave deferred. "+ex.Message); }
    }

    private bool CanEnter()
    {
        if (Burning || Placing || ctx.TimeController.IsPlanningHeld)
        {
            Notify("Finish placement, editing or thrust first.");
            return false;
        }
        return true;
    }

    private void OpenMenu()
    {
        if (!CanEnter()) return;
        Enter();
        Home();
    }

    private void Enter()
    {
        if (Open) return;
        ctx.TimeController.BeginPlanningHold();
        ctx.CameraController.SuspendInput();
        shade.gameObject.SetActive(true);
        shade.SetAsLastSibling();
        EventSystem.current?.SetSelectedGameObject(null);
    }

    private void Close()
    {
        if (startupScreen) { Home(); return; }
        shade.gameObject.SetActive(false);
        ctx.CameraController.ResumeInput();
        ctx.TimeController.EndPlanningHold();
        EventSystem.current?.SetSelectedGameObject(null);
    }

    private void ReportImpact(NBody a, NBody b, double at, double speed)
    {
        string time = ctx.Sky.UtcAt(at).ToString("HH:mm:ss.fff") + " UTC";
        if (b.isCentralBody) Notify($"Earth impact   /   {a.name}   /   {time}");
        else
        {
            string rate = speed < 1000 ? $"{speed:F1} m/s" : $"{speed / 1000:F2} km/s";
            Notify($"Collision   /   {a.name} + {b.name}   /   {rate}   /   {time}");
        }
    }

    internal void Notify(string message)
    {
        status=message;
        if (ctx.UIRoot.HudHidden) return;
        toast.text=message;
        toastPanel.gameObject.SetActive(true);
        toastPanel.sizeDelta = new Vector2(Mathf.Min(760, toast.preferredWidth) + 36, toastPanel.sizeDelta.y);
        toastPanel.SetAsLastSibling();
        statusUntil=Time.unscaledTime+4;
    }

    private bool WantsQuit()
    {
        if (allowQuit || !this || Application.isEditor) return true;
        if (!isActiveAndEnabled)
        {
            if (!SceneHandoff.Suspended(gameObject.scene) || (!Dirty && !Plans)) return true;
            FindFirstObjectByType<MissionConsole>()?.Notify("Return to the sandbox to save or discard changes before quitting.");
            return false;
        }
        if (busy || automatic!=null) { quitPending=true; return false; }
        if (!Dirty) return true;
        RequestQuit();
        return false;
    }

    private void RequestQuit()
    {
        if (busy || automatic!=null) { quitPending=true; return; }
        if (!Open && !CanEnter()) return;
        Enter();
        Guard("Quit simulation", () =>
        {
            allowQuit=true;
#if UNITY_EDITOR
            UnityEditor.EditorApplication.isPlaying=false;
#else
            Application.Quit();
#endif
        });
    }

    // Saving over the selected file would rotate its .bak before Read opens it.
    // Untitled and recovered sessions also allow the user to pick that same path.
    internal static bool NeedsSaveCopy(string current,bool recovered,string backupOf) =>
        backupOf != null && (current == null || recovered ||
            string.Equals(current,backupOf,StringComparison.OrdinalIgnoreCase));

    private void Guard(string action,Action proceed,string backupOf=null,Action cancel=null)
    {
        cancel ??= Home;
        if (startupScreen || !Dirty) { proceed(); return; }
        bool saveCopy=NeedsSaveCopy(current,recovered,backupOf);
        Page(action,"Save changes before continuing?","Unsaved sandbox changes will be lost." +
            (saveCopy ? "\nChoose a new name to keep the selected backup intact." : "") +
            (Plans ? "\nScheduled burns are included when you save." : ""), cancel);
        if (saveCopy)
            Option("Save as a new scenario",()=>NamePage("Save scenario as","",
                name=>Write(store.NewSavePath(name),false,proceed),cancel));
        else
            Option("Save changes",()=>Save(proceed));
        Option("Discard and continue",proceed,true);
        Option("Cancel",cancel);
    }

    private void Switch(ScenarioData data,string path,bool repaired)
    {
        switching=true;
        Page("Opening scenario","Preparing the simulation...", "",null);
        var transfer = new SceneHandoff(gameObject.scene,
            destination => destination.UIRoot.Scenarios.Restore(data, path, repaired), Failure);
        transfer.Load(fromSave: data != null);
    }

    private void Save(Action after)
    {
        if (current==null) { NameSave(false,after); return; }
        if (recovered)
        {
            Page("Replace recovered save?","The original file contains damaged data.",
                "Overwrite omits excluded records. An existing good backup is kept.",Home);
            Option("Save as a different name",()=>NameSave(false,after));
            Option("Overwrite",()=>Write(current,false,after),true);
            Option("Cancel",Home);
            return;
        }
        Write(current,false,after);
    }

    private async void Write(string path,bool plain,Action after,bool confirmed=false)
    {
        if (busy) return;
        if (ctx.ManeuverNodeManager.EditingNode?.isFinalized == false && !confirmed)
        {
            Page("Unconfirmed maneuver","Only scheduled burns will be saved.",
                "Your draft stays in this session. Confirm it first to include it in the save.",Home);
            Option("Save without draft",()=>Write(path,plain,after,true));
            Option("Cancel",Home);
            return;
        }
        busy=true;
        try
        {
            Page("Saving scenario","Checking the snapshot...", "",null);
            var data=ScenarioSnapshot.Capture(ctx,Path.GetFileNameWithoutExtension(path),current==path?created:null);
            int captured=ctx.Changes.Revision;
            await Task.Run(()=>ScenarioStore.Write(data,path,!plain,plain));
            if (!this) return;
            if (!plain)
            {
                current=path;
                ctx.Changes.Saved(captured, data.simulationSeconds);
                created=data.createdUtc;
                recovered=false;
                Schedule();
            }
            busy=false;
            Notify((plain?"Exported ":"Saved ")+Path.GetFileName(path));
            after();
        }
        catch (Exception ex) { if (this) Failure(ex); }
    }

    private async void Read(string path,bool backup=false,Action cancel=null)
    {
        cancel ??= Home;
        if (busy) return;
        bool plain=path.EndsWith(".json",StringComparison.OrdinalIgnoreCase);
        path=Path.GetFullPath(path);
        string target=plain || !string.Equals(Path.GetDirectoryName(path),store.Saves,StringComparison.OrdinalIgnoreCase) ? null : path;
        busy=true;
        Page("Opening scenario","Validating file and references...", "",null);
        try
        {
            var result=await Task.Run(()=>ScenarioStore.Read(backup?path+".bak":path,plain));
            if (!this) return;
            busy=false;
            if (result.Issues.Count==0 && !backup)
            {
                Switch(result.Data,target,false);
                return;
            }
            void Report(int page)
            {
                string details=string.Join("\n",System.Linq.Enumerable.Take(System.Linq.Enumerable.Skip(result.Issues,page*5),5));
                Page("Scenario recovery",$"{result.Data.satellites.Length} satellites available   /   {result.Issues.Count} warnings",
                    (backup?"Loading the backup. ":"")+"The original stays untouched until you overwrite it.\n"+details,cancel);
                Option("Load recovered scenario",()=>Switch(result.Data,target,true));
                if ((page+1)*5<result.Issues.Count) Option("More warnings",()=>Report(page+1));
                if (page>0) Option("Previous warnings",()=>Report(page-1));
                Option("Cancel load",cancel);
            }
            Report(0);
        }
        catch (Exception error)
        {
            if (!this) return;
            Failure(error);
            if (!backup && target!=null && File.Exists(path+".bak"))
                Option("Try previous backup",()=>Read(path,true));
        }
    }

    internal void Failure(Exception error)
    {
        busy=switching=false;
        Page("Could not complete request","The active simulation is unchanged.",error.GetBaseException().Message,Home);
        Option("Back to menu",Home);
    }
}
