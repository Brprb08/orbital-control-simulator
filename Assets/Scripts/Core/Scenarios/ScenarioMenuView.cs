using System;
using System.IO;
using System.Linq;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

public sealed partial class ScenarioMenu
{
    private RectTransform shade, sheet, content;
    private TMP_Text toast, titleText, subtitle, details;
    private Button launcher;
    private Action back;
    private int row;
    private static readonly int[] intervalChoices={0,1,5,10,30};
    private static readonly int[] slotChoices={1,3,5,10};
    private static readonly string[] startChoices={"Main menu","Default simulation","Most recent save"};
    private static readonly Color32 blue=new(15,51,74,255), teal=new(8,104,106,255), red=new(91,40,49,255);

    private static RectTransform Rect(Transform parent,string name,float x,float y,float w,float h)
    {
        var rect=(RectTransform)new GameObject(name,typeof(RectTransform)).transform;
        rect.SetParent(parent,false);
        rect.anchoredPosition=new Vector2(x,y);
        rect.sizeDelta=new Vector2(w,h);
        return rect;
    }

    private static TMP_Text Label(Transform parent,string value,float x,float y,float w,float h,float size,bool center=false)
    {
        var label=Rect(parent,"Label",x,y,w,h).gameObject.AddComponent<TextMeshProUGUI>();
        label.raycastTarget=false;
        label.alignment=center?TextAlignmentOptions.Center:TextAlignmentOptions.MidlineLeft;
        label.richText=false;
        label.enableAutoSizing=true;
        label.fontSizeMin=14;
        label.fontSizeMax=size;
        label.textWrappingMode=TextWrappingModes.NoWrap;
        label.overflowMode=TextOverflowModes.Ellipsis;
        label.color=new Color32(222,241,255,255);
        label.text=value;
        return label;
    }

    private static Button MakeButton(Transform parent,string caption,float x,float y,float width,float height,Action click,Color32 color)
    {
        var r=Rect(parent,caption,x,y,width,height);
        var bg=r.gameObject.AddComponent<Image>();
        bg.color=color;
        var button=r.gameObject.AddComponent<Button>();
        button.targetGraphic=bg;
        button.onClick.AddListener(()=>click());
        Label(r,caption,0,0,width-20,height-4,21,true);
        return button;
    }

    private void Build()
    {
        launcher=ctx.UIRoot.SimulationButton;
        launcher.onClick.AddListener(OpenMenu);
        var canvas=new GameObject("Scenario navigation",typeof(RectTransform),typeof(Canvas),typeof(CanvasScaler),typeof(GraphicRaycaster));
        canvas.transform.SetParent(transform,false);
        var overlay=canvas.GetComponent<Canvas>();
        overlay.renderMode=RenderMode.ScreenSpaceOverlay;
        overlay.sortingOrder=30000;
        var scaler=canvas.GetComponent<CanvasScaler>();
        scaler.uiScaleMode=CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution=new Vector2(1920,1080);
        scaler.matchWidthOrHeight=.75f;
        shade=Rect(canvas.transform,"Scenario menu",0,0,0,0);
        shade.anchorMin=Vector2.zero;
        shade.anchorMax=Vector2.one;
        shade.gameObject.AddComponent<Image>().color=new Color32(0,7,16,216);
        sheet=Rect(shade,"Scenarios",0,0,790,924);
        sheet.gameObject.AddComponent<Image>().color=new Color32(5,20,34,254);
        Rect(sheet,"Accent",0,460,790,4).gameObject.AddComponent<Image>().color=new Color32(71,219,220,255);
        var brand=Label(sheet,"ORBITAL CONTROL SIMULATOR     /     SANDBOX",0,403,690,32,18);
        brand.characterSpacing=4;
        brand.color=new Color32(102,225,234,255);
        titleText=Label(sheet,"",0,340,690,70,43);
        subtitle=Label(sheet,"",0,286,690,44,21);
        subtitle.color=new Color32(163,204,228,255);
        details=Label(sheet,"",0,-346,690,182,19);
        details.color=new Color32(171,202,219,255);
        details.textWrappingMode=TextWrappingModes.Normal;
        shade.gameObject.SetActive(false);
        toast=Label(canvas.transform,"",0,389,760,48,20,true);
        toast.gameObject.SetActive(false);
    }

    private void Page(string title,string sub,string info,Action previous)
    {
        EventSystem.current?.SetSelectedGameObject(null);
        if (content) { content.gameObject.SetActive(false); Destroy(content.gameObject); }
        content=Rect(sheet,"Actions",0,0,700,900);
        titleText.text=title;
        subtitle.text=sub;
        details.text=info;
        row=0;
        back=previous;
    }

    private float Y() => 220-65*row++;
    private Button Option(string text,Action action,bool danger=false)
    {
        float y=Y();
        return MakeButton(content,text,0,y,690,54,action,danger?red:row==1?teal:blue);
    }
    private void Pair(string first,Action a,string second,Action b)
    {
        float y=Y();
        MakeButton(content,first,-176,y,338,54,a,blue);
        MakeButton(content,second,176,y,338,54,b,blue);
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
        Page("Orbital Control Simulator","Choose a starting point",status ?? "Manual scenarios are shared with the Editor. Autosaves are separate.",
            startupScreen ? null : (Action)Home);
        if (!startupScreen) Option("Return to sandbox",Close);
        string latest=null;
        try { latest=store.Latest(); }
        catch (Exception ex) { details.text="Cannot list saved scenarios. "+ex.Message; }
        if (latest!=null)
        {
            string name=Path.GetFileNameWithoutExtension(latest);
            if (name.Length>36) name=name.Substring(0,35)+"…";
            Option("Continue latest save    /    "+name,()=>Guard("Load latest",()=>Read(latest)))
                .GetComponentInChildren<TMP_Text>().richText=false;
        }

        void FirstFlight(bool tutorial)
        {
            ctx.Sky.Set(DateTime.UtcNow,true,true);
            startupScreen=false;
            Close();
            ctx.CameraMovement.FitSelectedOrbit();
            if (tutorial)
            {
                ctx.TutorialController.OpenTutorial();
                ctx.UIRoot.TutorialUI.Apply();
            }
        }
        Option("Default simulation",()=>
        {
            if (!startupScreen) Guard("Reset simulation",()=>Switch(null,null,false));
            else FirstFlight(false);
        });
        if (startupScreen && ctx.TutorialController)
            Option("Start with tutorial",()=>FirstFlight(true));
        Option("Load scenario",()=>Library());
        Pair("Save settings",Settings,"Import JSON",()=>Library(2));
        Option(Application.isEditor?"Stop Play Mode":"Quit",RequestQuit,true);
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
            Modified();
            PhysicsPage();
        }
        Option("J2 perturbation     /     " + (ctx.EnableJ2 ? "On" : "Off"), () => Change(true)).interactable = !locked;
        Option("Atmospheric drag     /     " + (ctx.DisableDrag ? "Off" : "On"), () => Change(false)).interactable = !locked;
        var body = ctx.CameraTracker.CurrentBody;
        if (ctx.EnableJ2 && body && !body.isCentralBody &&
            OrbitalCalculations.TryJ2NodeRate(OrbitalCalculations.TryParams(body, ctx.BodyService), out double rate))
        {
            var drift = Label(content, $"{body.name}    /    Estimated RAAN drift    {rate:+0.000;-0.000;0.000}° per day",
                0, Y(), 690, 44, 21, true);
            drift.color = new Color32(102,225,234,255);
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
                $"{files.Length} files     /     Page {page+1} of {pages}",
                tab==2?"Place a .json scenario in the Import-Export folder. Imports open as untitled scenarios.":
                "Select a file to load or manage it. The current sandbox stays intact during validation.",Home);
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
            if (pages>1) Pair("Previous",()=>Library(tab,page-1),"Next",()=>Library(tab,page+1));
            Pair("Open folder",()=>Reveal(dir),"Back",Home);
        }
        catch (Exception ex) { Failure(ex); }
    }

    private void FilePage(string path,int tab,int page)
    {
        void Return() => Library(tab,page);
        Page(Path.GetFileName(path),"Scenario file",path,Return);
        Option("Load",()=>Guard("Replace simulation",()=>Read(path)));
        if (tab==0)
        {
            if (File.Exists(path+".bak"))
                Option("Load previous version",()=>Guard("Restore backup",()=>Read(path,true),backupOf:path));
            Option("Rename",()=>NamePage("Rename scenario",Path.GetFileNameWithoutExtension(path),name=>
            {
                string target=store.NewSavePath(name);
                File.Move(path,target);
                try { if (File.Exists(path+".bak")) File.Move(path+".bak",target+".bak"); }
                catch { File.Move(target,path); throw; }
                if (current==path) current=target;
                Return();
            },Return));
            Option("Duplicate",()=>NamePage("Duplicate scenario",Path.GetFileNameWithoutExtension(path)+" copy",name=>
            {
                File.Copy(path,ScenarioStore.Named(store.Saves,name,".orbit"));
                Return();
            },Return));
            Option("Delete",()=>
            {
                Page("Delete scenario?",Path.GetFileName(path),"This also deletes its previous backup.",Return);
                Option("Delete file and backup",()=>
                {
                    try
                    {
                        File.Delete(path+".bak");
                        File.Delete(path);
                        if (current==path) { current=null; Modified(); }
                        Return();
                    }
                    catch (Exception ex) { Failure(ex); }
                },true);
                Option("Cancel",Return);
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
        Option("Confirm",()=>
        {
            try { accept(input.text.Trim()); }
            catch (Exception ex) { details.text=ex.Message; }
        });
        Option("Cancel",cancel);
    }

    private TMP_InputField TextEntry(string name, string value)
    {
        var r=Rect(content,name,0,Y(),690,54);
        r.gameObject.SetActive(false);
        var bg=r.gameObject.AddComponent<Image>();
        bg.color=blue;
        var viewport=Rect(r,"Viewport",0,0,662,46);
        viewport.gameObject.AddComponent<RectMask2D>();
        var label=Label(viewport,"",0,0,662,46,23);
        label.enableAutoSizing=false;
        label.fontSize=23;
        label.overflowMode=TextOverflowModes.Overflow;
        var input=r.gameObject.AddComponent<TMP_InputField>();
        input.textViewport=viewport;
        input.textComponent=label;
        input.targetGraphic=bg;
        input.characterLimit=60;
        input.richText=false;
        input.customCaretColor=true;
        input.caretColor=Color.cyan;
        input.caretWidth=3;
        r.gameObject.SetActive(true);
        input.text=value;
        return input;
    }
}
