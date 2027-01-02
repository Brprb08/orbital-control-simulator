using System;
using System.IO;
using System.Linq;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

public sealed partial class ScenarioMenu
{
    [Header("Simulation menu")]
    [SerializeField] private RectTransform shade, sheet, toastPanel;
    [SerializeField] private TMP_Text brand, titleText, subtitle, details, toast;
    [Header("Landing screen")]
    [SerializeField] private GameObject landing;
    [SerializeField] private MenuGlobe globe;
    [SerializeField] private Button sandbox, tutorial, missions, watch, load, resume, reset, latest, settings, import, quit;
    [SerializeField] private TMP_Text landingStatus;
    [Header("Dynamic form templates")]
    [SerializeField] private RectTransform form;
    [SerializeField] private Button option;
    [SerializeField] private TMP_Text caption;
    [SerializeField] private TMP_InputField entry;

    private RectTransform content;
    private string latestPath;
    private Button launcher;
    private Action back;
    private int row;
    private static readonly int[] intervalChoices={0,1,5,10,30};
    private static readonly int[] slotChoices={1,3,5,10};
    private static readonly string[] startChoices={"Main menu","Sandbox","Most recent save"};
    private static readonly Color32 blue=FlightTheme.Control, teal=FlightTheme.Primary, red=FlightTheme.Danger;

    private TMP_Text Label(Transform parent, string value, float x, float y, float w, float h, float size, bool center = false)
    {
        var label = Instantiate(caption, parent, false);
        FlightPanelStyle.Place(label, x, y, w, h);
        label.alignment = center ? TextAlignmentOptions.Center : TextAlignmentOptions.MidlineLeft;
        label.fontSizeMax = size;
        label.text = value;
        return label;
    }

    private Button MakeButton(Transform parent, string text, float x, float y, float width, float height, Action click, Color32 color)
    {
        var button = Instantiate(option, parent, false);
        button.name = text;
        FlightPanelStyle.Place(button, x, y, width, height);
        button.image.color = color;
        button.onClick.AddListener(click.Invoke);
        FlightControls.Caption(button).text = text;
        return button;
    }

    private void BindView()
    {
        launcher = ctx.UIRoot.SimulationButton;
        launcher.onClick.AddListener(OpenMenu);
        var central = ctx.BodyService.CentralBody;
        if (central && central.TryGetComponent<MeshRenderer>(out var renderer) && renderer.sharedMaterial)
            globe.texture = renderer.sharedMaterial.mainTexture;

        sandbox.onClick.AddListener(() => FirstFlight(false));
        tutorial.onClick.AddListener(() => FirstFlight(true));
        missions.onClick.AddListener(() =>
        {
            FirstFlight(false);
            ctx.UIRoot.References.Missions.Browse();
        });
        watch.onClick.AddListener(WatchBrief);
        load.onClick.AddListener(() => Library());
        resume.onClick.AddListener(Close);
        reset.onClick.AddListener(() => Guard("Reset simulation", () => Switch(null, null, false)));
        latest.onClick.AddListener(() => Guard("Load latest", () => Read(latestPath)));
        settings.onClick.AddListener(Settings);
        import.onClick.AddListener(() => Library(2));
        quit.onClick.AddListener(RequestQuit);
        if (Application.isEditor) FlightControls.Caption(quit).text = "Stop Play Mode";
    }

    private void ClearForm()
    {
        EventSystem.current?.SetSelectedGameObject(null);
        if (!content) return;
        content.gameObject.SetActive(false);
        Destroy(content.gameObject);
        content = null;
    }

    private void Page(string title, string sub, string info, Action previous)
    {
        ClearForm();
        landing.SetActive(false);
        shade.GetComponent<Image>().color = new Color32(3, 7, 13, 164);
        sheet.gameObject.SetActive(true);
        content = Instantiate(form, sheet, false);
        titleText.text = title;
        subtitle.text = sub;
        details.text = info;
        row = 0;
        back = previous;
    }

    private float Y()
    {
        float y=220-65*row++;
        // Short forms and confirmations keep the same header and footer insets as the library.
        float inset=Mathf.Max(0,7-row)*32.5f;
        // Name entry needs one short validation message, while the library has multiple lines.
        float trim=string.IsNullOrEmpty(details.text)?72:0;
        sheet.sizeDelta=new Vector2(790,924-2*inset-2*trim);
        brand.rectTransform.anchoredPosition=Vector2.up*(403-inset-trim);
        titleText.rectTransform.anchoredPosition=Vector2.up*(340-inset-trim);
        subtitle.rectTransform.anchoredPosition=Vector2.up*(286-inset-trim);
        content.anchoredPosition=Vector2.down*(inset+trim);
        FlightPanelStyle.Place(details,0,-346+inset+trim*.35f,690,182-trim*1.6f);
        return y;
    }

    private Button Option(string text, Action action, bool danger = false)
    {
        float y = Y();
        return MakeButton(content, text, 0, y, 690, 54, action, danger ? red : row == 1 ? teal : blue);
    }

    private (Button left, Button right) Pair(string first, Action a, string second, Action b)
    {
        float y = Y();
        return (MakeButton(content, first, -176, y, 338, 54, a, blue),
            MakeButton(content, second, 176, y, 338, 54, b, blue));
    }

    private void Home()
    {
        if (startupScreen) { Main(); return; }
        Page("Simulation", (current==null?"Untitled scenario":Path.GetFileNameWithoutExtension(current)) +
            (Dirty?"    /    Unsaved changes":""), "Ctrl + S    Save           Ctrl + Shift + S    Save As           Ctrl + O    Load\n"+
            (Plans ? "Scheduled burns are saved. Unconfirmed drafts are excluded." :
            "Loading a scenario opens it paused. Mission records are separate."),Close);
        Option("Resume",Close);
        Pair("Save",()=>Save(Close),"Save as...",()=>NameSave(false,Close));
        Option("Load scenario",()=>Library());
        Pair("Export JSON",()=>NameSave(true,Close),"Import JSON",()=>Library(2));
        Pair("Physics",PhysicsPage,"Save settings",Settings);
        Pair("Main menu",Main,"Reset simulation",()=>Guard("Reset simulation",()=>Switch(null,null,false)));
        Option(Application.isEditor?"Stop Play Mode":"Quit",RequestQuit,true);
    }

    private void Main()
    {
        ClearForm();
        back = startupScreen ? null : (Action)Home;
        sheet.gameObject.SetActive(false);
        shade.GetComponent<Image>().color = FlightTheme.Canvas;
        landingStatus.text = status ?? (Application.isEditor ? "" : "F11    Toggle fullscreen");
        latestPath = null;
        try { latestPath = store.Latest(); }
        catch (Exception ex) { landingStatus.text = "Cannot list saved scenarios. " + ex.Message; }
        if (latestPath != null)
        {
            string name = Path.GetFileNameWithoutExtension(latestPath);
            if (name.Length > 36) name = name.Substring(0, 35) + "…";
            FlightControls.Caption(latest).text = "Continue    /    " + name;
        }
        latest.gameObject.SetActive(latestPath != null);
        sandbox.gameObject.SetActive(startupScreen);
        missions.gameObject.SetActive(startupScreen && ctx.UIRoot.References.Missions);
        tutorial.gameObject.SetActive(startupScreen && ctx.TutorialController);
        resume.gameObject.SetActive(!startupScreen);
        reset.gameObject.SetActive(!startupScreen);
        landing.SetActive(true);
    }

    private void FirstFlight(bool withTutorial)
    {
        ctx.Sky.Set(DateTime.UtcNow, true, true);
        startupScreen = false;
        Close();
        if (withTutorial) ctx.TutorialController.StartFirstFlight();
        else ctx.CameraMovement.FrameOpeningView();
    }

    private void WatchBrief()
    {
        Page("Atlantic Watch", "12 survey satellites    /    1 spare    /    3 stations",
            "Press M to see which observations reached the ground. Goose Bay goes offline in 30 minutes. Burns need a radio link.\n\n" +
            "Try Warp to → One period and watch for traffic. Press F to check drifting satellites or assign the spare to an open slot.", Main);
        void StartWatch()
        {
            try
            {
                var watch = AtlanticWatch.Create(PhysicsConstants.MuMeters(ctx.BodyService.CentralBody.TotalMassKilograms));
                var issues = watch.Validate();
                if (issues.Count > 0) throw new InvalidDataException(issues[0]);
                Switch(watch, null, false);
            }
            catch (Exception error) { Failure(error); }
        }
        Option("Start paused", () => Guard("Start Atlantic Watch", StartWatch, cancel: WatchBrief));
        Option("Back", Main);
    }

    private void PhysicsPage()
    {
        bool locked = Plans || Burning || Placing || ctx.UIRoot.FlightUI.Rendezvous.HasOpenDraft;
        Page("Simulation physics", "Earth gravity    /    All satellites",
            locked ? "Finish the burn, placement or flight plan, or close the draft before changing physics." :
            "J2 models Earth's equatorial bulge and orbital precession.\n" +
            "Switching drag off preserves each satellite's area and drag coefficient.\n" +
            "These settings are saved with this scenario. Missions use their own defaults.", Home);
        void Change(bool gravity)
        {
            if (locked) return;
            if (gravity) ctx.EnableJ2 = !ctx.EnableJ2;
            else ctx.DisableDrag = !ctx.DisableDrag;
            ctx.TrajectoryRenderer.RefreshEditedOrbit();
            ctx.UIRoot.InvalidateForecast();
            ctx.Changes.Modified();
            PhysicsPage();
        }
        Option("J2 perturbation     /     " + (ctx.EnableJ2 ? "On" : "Off"), () => Change(true)).interactable = !locked;
        Option("Atmospheric drag     /     " + (ctx.DisableDrag ? "Off" : "On"), () => Change(false)).interactable = !locked;
        var body = ctx.CameraController.CurrentBody;
        if (ctx.EnableJ2 && body && !body.isCentralBody &&
            OrbitalCalculations.TryJ2NodeRate(BodyOrbit.Parameters(body, ctx.BodyService), out double rate))
        {
            var drift = Label(content, $"{body.name}    /    Estimated RAAN drift    {rate:+0.000;-0.000;0.000}° per day",
                0, Y(), 690, 44, 21, true);
            drift.color = FlightTheme.Accent;
        }
        Option("Earth & Sun     /     " + UtcText(), AstronomyPage);
        Option("Back", Home);
    }

    private void Settings()
    {
        Page("Save settings",Application.isEditor?"Editor preferences":"Standalone preferences",
            "Autosaves use elapsed real time and rotate through a fixed number of files.\n"+
            "Burns, pending plans, placement and editing defer autosave.\n\n"+Application.persistentDataPath,Home);
        Option("On startup     /     "+startChoices[startup],()=>
        {
            startup=(startup+1)%3;
            Preference("Startup",startup);
        });
        Option("Autosave     /     "+(minutes==0?"Off":minutes+" min"),()=>
        {
            minutes=intervalChoices[(Array.IndexOf(intervalChoices,minutes)+1)%intervalChoices.Length];
            Schedule();
            Preference("Minutes",minutes);
        });
        Option("Autosave slots     /     "+slots,()=>
        {
            int next=slotChoices[(Array.IndexOf(slotChoices,slots)+1)%slotChoices.Length];
            void Change()
            {
                try { store.Trim(next); slots=next; Preference("Slots",slots); }
                catch (Exception ex) { Failure(ex); }
            }
            if (next>=slots) Change();
            else
            {
                Page("Reduce autosaves?", $"Keep slots 1 through {next}.", "Higher numbered autosaves will be deleted.",Settings);
                Option("Reduce to "+next,Change,true);
                Option("Cancel",Settings);
            }
        }).interactable=automatic==null;
        Option("Open saves folder",()=>Reveal(store.Saves));
        Option("Back",Home);
    }

    private void Preference(string key,int value)
    {
        PlayerPrefs.SetInt(prefs+key,value);
        PlayerPrefs.Save();
        Settings();
    }

    private void Reveal(string dir)
    {
        try { Directory.CreateDirectory(dir); Application.OpenURL(new Uri(dir+Path.DirectorySeparatorChar).AbsoluteUri); }
        catch (Exception ex) { Failure(ex); }
    }

    private void Library(int tab=0,int page=0)
    {
        string dir=tab==0?store.Saves:tab==1?store.Auto:store.Exchange;
        try
        {
            string[] files=store.Files(dir);
            int pages=Math.Max(1,(files.Length+3)/4);
            page=Math.Clamp(page,0,pages-1);
            Page(tab==0?"Saved scenarios":tab==1?"Autosaves":"Import JSON",
                $"{files.Length} {(files.Length == 1 ? "file" : "files")}     /     Page {page+1} of {pages}",
                tab==2?"Place a .json scenario in the Import-Export folder. Imports open as untitled scenarios.":
                "Select a file to load or manage it. Manual saves are shared with the Editor. Autosaves are separate.",Home);
            float y=Y();
            MakeButton(content,"Manual", -232,y,224,52,()=>Library(),tab==0?teal:blue);
            MakeButton(content,"Autosaves",0,y,224,52,()=>Library(1),tab==1?teal:blue);
            MakeButton(content,"Import / Export",232,y,224,52,()=>Library(2),tab==2?teal:blue);
            foreach (string file in files.Skip(page*4).Take(4))
            {
                var info=new FileInfo(file);
                Option($"{Path.GetFileNameWithoutExtension(file)}     /     {info.LastWriteTime:MMM dd, yyyy  HH:mm}     /     {info.Length/1024.0:N1} KB",
                    ()=>FilePage(file,tab,page));
            }
            if (pages>1)
            {
                var (previous, next) = Pair("Previous",()=>Library(tab,page-1),"Next",()=>Library(tab,page+1));
                previous.interactable = page > 0;
                next.interactable = page+1 < pages;
            }
            Pair("Open folder",()=>Reveal(dir),"Back",Home);
        }
        catch (Exception ex) { Failure(ex); }
    }

    private void FilePage(string path,int tab,int page)
    {
        void Return() => Library(tab,page);
        void Manage() => FilePage(path,tab,page);
        Page(Path.GetFileName(path),"Scenario file",path,Return);
        Option("Load",()=>Guard("Replace simulation",()=>Read(path,cancel:Manage),cancel:Manage));
        if (tab==0)
        {
            if (File.Exists(path+".bak"))
                Option("Load previous version",()=>Guard("Restore backup",()=>Read(path,true,Manage),backupOf:path,cancel:Manage));
            Option("Rename",()=>NamePage("Rename scenario",Path.GetFileNameWithoutExtension(path),name=>
            {
                string target=store.NewSavePath(name);
                File.Move(path,target);
                try { if (File.Exists(path+".bak")) File.Move(path+".bak",target+".bak"); }
                catch { File.Move(target,path); throw; }
                if (current==path) current=target;
                Return();
            },Manage));
            Option("Duplicate",()=>NamePage("Duplicate scenario",Path.GetFileNameWithoutExtension(path)+" copy",name=>
            {
                File.Copy(path,ScenarioStore.Named(store.Saves,name,".orbit"));
                Return();
            },Manage));
            Option("Delete",()=>
            {
                Page("Delete scenario?",Path.GetFileName(path),"This also deletes its previous backup.",Manage);
                Option("Delete file and backup",()=>
                {
                    try
                    {
                        File.Delete(path+".bak");
                        File.Delete(path);
                        if (current==path) { current=null; ctx.Changes.Modified(); }
                        Return();
                    }
                    catch (Exception ex) { Failure(ex); }
                },true);
                Option("Cancel",Manage);
            },true);
        }
        Option("Back",Return);
    }

    private void NameSave(bool plain,Action after)
    {
        NamePage(plain?"Export JSON":"Save scenario as",current==null?"":Path.GetFileNameWithoutExtension(current),name=>
        {
            string target=ScenarioStore.Named(plain?store.Exchange:store.Saves,name,plain?".json":".orbit");
            if (!File.Exists(target)) Write(target,plain,after);
            else
            {
                Page("Replace file?",Path.GetFileName(target),plain?"The existing JSON file will be replaced.":
                    "Only one previous version is retained. Recovered saves omit excluded items.",Home);
                Option("Overwrite",()=>Write(target,plain,after),true);
                Option("Cancel",Home);
            }
        },Home);
    }

    private void NamePage(string title,string value,Action<string> accept,Action cancel)
    {
        Page(title,"Scenario name","",cancel);
        var input=TextEntry("Scenario name",value);
        input.ActivateInputField();
        var confirm=Option("Confirm",()=>
        {
            try { accept(input.text.Trim()); }
            catch (Exception ex) { details.text=ex.Message; }
        });
        confirm.image.color=teal;
        Option("Cancel",cancel);
    }

    private TMP_InputField TextEntry(string name, string value)
    {
        var input = Instantiate(entry, content, false);
        input.name = name;
        FlightPanelStyle.Place(input, 0, Y(), 690, 54);
        input.text = value;
        return input;
    }
}
