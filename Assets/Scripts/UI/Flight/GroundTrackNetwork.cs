using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using Object=UnityEngine.Object;
using Site=ScenarioData.Site;

internal sealed partial class GroundTrackMap
{
    private bool BudgetFull => ctx.Uplinks.Budget>0 && stationIds.Count>=ctx.Uplinks.Budget;
    private StationRule[] StationRules() => Enumerable.Range(0,stationIds.Count).Select(StationRuleAt).ToArray();

    private static void RemoveLabel(TMP_Text label)
    {
        if (Application.isPlaying) Object.Destroy(label.gameObject);
        else Object.DestroyImmediate(label.gameObject);
    }

    private Site StationAt(int index)
    {
        int id=stationIds[index];
        var s=ctx.Uplinks.Settings.TryGetValue(id,out var cfg) ? cfg.Copy() : new Site {id=id};
        s.normal=ScenarioSnapshot.Vec(plot.Sites[index]);
        return s;
    }

    private string StationName(int index) => ctx.Uplinks.Settings.TryGetValue(stationIds[index],out var s) &&
        !string.IsNullOrEmpty(s.name) ? s.name : $"GS{stationIds[index]:00}";

    private void AddStation(Site s)
    {
        plot.ActiveSite=stationIds.Count;
        stationIds.Add(s.id);
        nextId=Math.Max(nextId,s.id+1);
        plot.Sites.Add(ScenarioSnapshot.Vec(s.normal).normalized);
        ctx.Uplinks.Settings[s.id]=s;
        counts.Add(0);
        var label=Text(plot.transform,"",0,0,104,17);
        label.fontStyle=FontStyles.Bold;
        stationLabels.Add(label);
        nextRefresh=0;
    }

    private NetworkWorkspace network;
    private void OpenNetwork()
    {
        if (network!=null || ctx.TimeController.IsPlanningHeld) return;
        CloseAnalysis();
        ClosePicker();
        panel.gameObject.SetActive(false);
        FilterBodies();
        if (bodies.Count==0) return;
        ctx.TimeController.BeginPlanningHold();
        network=new NetworkWorkspace(this);
        // The planner owns the top row while the clock is held. Keep the flight
        // controls behind the opaque map, even if the flight HUD refreshes.
        RestoreTimePanel();
    }

    private void TickNetwork() => network?.Tick();
    private void CloseNetwork()
    {
        if (network==null) return;
        network.Dispose();
        network=null;
        if (IsOpen && timePanel) timePanel.SetParent(root, true);
        if (ctx.TimeController) ctx.TimeController.EndPlanningHold();
        nextRefresh=0;
    }

    private sealed class NetworkWorkspace
    {
        private readonly GroundTrackMap map;
        private readonly RectTransform board,world;
        private RectTransform pane;
        private readonly TMP_Text notice,meta,range;
        private readonly TMP_Text[] dots=new TMP_Text[64],rows=new TMP_Text[5];
        private readonly Site[] original;
        private readonly List<Site> draft;
        private NBody[] members;
        internal Action OnReturn;
        private readonly NetworkSatellites sky;
        private readonly TMP_Text scopeButton;
        private Scope view;
        private readonly double epoch;
        private int focus,page,budget,next;
        private bool dirty;
        private Action redraw;
        private Func<bool> pendingEdit;
        private bool FlushEdit()
        {
            if (pendingEdit==null) return true;
            if (!pendingEdit()) return false;
            pendingEdit=null;
            Changed("Updated station settings in the draft.");
            return true;
        }
        private Task<NetworkForecast.Result[]> job;
        private CancellationTokenSource cancel;
        private NetworkForecast.Result[] report;
        private string error;
        private static readonly Color32 Aqua=new(91,221,243,255),Muted=new(155,186,206,255),
            Active=new(0,112,136,255),Idle=new(28,68,92,255),Warn=new(255,186,113,255);
        private static string Name(Site s) => string.IsNullOrEmpty(s.name) ? $"GS{s.id:00}" : s.name;
        private static string Coords(Site s) => GroundTrackPlot.Coordinates(ScenarioSnapshot.Vec(s.normal));
        private static string TimeText(int seconds) => seconds<0 ? "None" : $"{seconds/3600:00}:{seconds/60%60:00}:{seconds%60:00}";

        private TMP_Text Label(Transform parent,string value,float left,float y,float width,int size=19)
        {
            var label=Text(parent,value,left+width/2,y,width,size,TextAlignmentOptions.MidlineLeft);
            label.richText=false;
            return label;
        }
        private TMP_Text Btn(Transform parent,string name,float x,float y,float width,Action click,bool active=false)
        {
            var txt=map.Button(name,x,y,width,()=>click(),parent);
            txt.richText=false;
            txt.GetComponentInParent<Button>().image.color=active ? Active : Idle;
            return txt;
        }
        private static void Drop(RectTransform item)
        {
            if (!item) return;
            item.gameObject.SetActive(false);
            if (Application.isPlaying) Object.Destroy(item.gameObject);
            else Object.DestroyImmediate(item.gameObject);
        }
        private TMP_InputField Field(string name,string value,float x,float y,float w)
        {
            Label(pane,name,x-w/2,y+37,w,16).color=Muted;
            var field=Box(pane,name,x,y,w,44);
            var bg=field.gameObject.AddComponent<Image>();
            bg.color=new Color32(19,59,80,255);
            var view=Box(field,"Viewport",0,0,w-20,42);
            view.gameObject.AddComponent<RectMask2D>();
            var label=Label(view,"",10-w/2,0,w-20);
            label.enableAutoSizing=false;
            label.fontSize=19;
            label.overflowMode=TextOverflowModes.Overflow;
            var input=CreateInput(field,view,bg,label);
            input.characterLimit=32;
            input.SetTextWithoutNotify(value);
            return input;
        }

        internal NetworkWorkspace(GroundTrackMap map)
        {
            this.map=map;
            members=map.bodies.ToArray();
            view=map.scope;
            epoch=map.ctx.BodyRuntimeCoordinator.SimulationTimeSeconds;
            original=Enumerable.Range(0,map.stationIds.Count).Select(map.StationAt).ToArray();
            draft=original.Select(s=>s.Copy()).ToList();
            focus=Math.Max(0,map.plot.ActiveSite);
            budget=map.ctx.Uplinks.Budget;
            next=map.nextId;
            board=Box(map.frame,"Network planner",0,12,1720,1100);
            board.gameObject.AddComponent<Image>().color=new Color32(3,15,25,255);
            Label(board,"GROUND NETWORK",-792,482,363,28).color=Aqua;
            scopeButton=Btn(board,"Scope",-333,482,286,SelectScope);
            meta=Label(board,"",-172,482,286,17);
            Btn(board,"Presets",205,482,152,()=>{if (FlushEdit()) Library(0);},true);
            Btn(board,"Save network",386,482,185,Save);
            Btn(board,"Compare",572,482,162,Compare);
            Btn(board,"Back",730,482,126,Back);
            world=Box(board,"Propose station",-320,196,944,472);
            var image=world.gameObject.AddComponent<RawImage>();
            image.texture=map.earth.texture;
            image.color=new Color(.65f,.79f,.87f);
            var trigger=world.gameObject.AddComponent<EventTrigger>();
            var entry=new EventTrigger.Entry {eventID=EventTriggerType.PointerClick};
            entry.callback.AddListener(data=>{
                if (data is PointerEventData e && e.button==PointerEventData.InputButton.Left &&
                    RectTransformUtility.ScreenPointToLocalPointInRectangle(world,e.position,e.pressEventCamera,out var p))
                    Propose(GroundTrackPlot.Direction(p*(1536f/944)));
            });
            trigger.triggers.Add(entry);
            sky=Box(world,"Spacecraft",0,0,944,472).gameObject.AddComponent<NetworkSatellites>();
            sky.raycastTarget=false;
            for(int i=0;i<64;i++)
            {
                int index=i;
                var label=dots[i]=Btn(world,"",0,0,39,()=>Choose(index));
                label.fontSizeMax=16;
                ((RectTransform)label.transform.parent).sizeDelta=new Vector2(39,31);
            }
            Label(board,"Click to add a site. Select a number to edit. Green satellites have contact. White satellites are offline.",-792,-68,944,17).color=Muted;
            Label(board,"STATIONS      /      Coordinates",-792,-111,460).color=Aqua;
            range=Label(board,"",-310,-111,200,17);
            Btn(board,"Previous",-49,-111,133,()=>{page=Math.Max(0,page-1);Draw();});
            Btn(board,"Next",92,-111,119,()=>{page=Math.Min(Math.Max(0,(draft.Count-1)/5),page+1);Draw();});
            for(int i=0;i<5;i++)
            {
                int slot=i;
                rows[i]=Btn(board,"",-320,-173-i*57,944,()=>Choose(page*5+slot));
                rows[i].alignment=TextAlignmentOptions.MidlineLeft;
                rows[i].fontSizeMax=18;
            }
            notice=Label(board,"",-792,-474,1180,18);
            Btn(board,"Discard",494,-474,172,ReturnToCaller);
            Btn(board,"Apply network",694,-474,198,Apply,true);
            page=focus/5;
            Forecast();
            Draw();
            if (draft.Count==0) Library(0); else Edit();
            Tell("Planning hold. Changes stay in the draft until you apply the network.");
        }

        private void Tell(string text,bool warning=false)
        {
            notice.text=text;
            notice.color=warning ? Warn : Muted;
        }

        private void Show(string title)
        {
            Drop(pane);
            pendingEdit=null;
            redraw=null;
            pane=Box(board,"Station details",486,5,614,854);
            pane.gameObject.AddComponent<Image>().color=new Color32(12,35,51,255);
            Label(pane,title,-277,382,554,24).color=Aqua;
        }

        private void Draw()
        {
            scopeButton.text=(view==Scope.All ? "All spacecraft" : view==Scope.Single ? "Selected spacecraft" : "Constellation")+$"   /   {members.Length}   >";
            meta.text=$"{draft.Count} sites   /   {draft.Where(s=>new StationRule(s,map.Mask,epoch).Online()).Sum(s=>s.Capacity)} channels   /   Clock held";
            range.text=$"Page {page+1} of {Math.Max(1,(draft.Count+4)/5)}";
            for(int i=0;i<dots.Length;i++)
            {
                var label=dots[i];
                label.transform.parent.gameObject.SetActive(i<draft.Count);
                if (i>=draft.Count) continue;
                var s=draft[i];
                var p=GroundTrackPlot.Project(ScenarioSnapshot.Vec(s.normal))*(944f/1536);
                ((RectTransform)label.transform.parent).anchoredPosition=new Vector2(Mathf.Clamp(p.x,-452,452),Mathf.Clamp(p.y,-220,220));
                label.text=$"{s.id:00}";
                label.GetComponentInParent<Button>().image.color=i==focus ? new Color32(181,111,31,255) :
                    new StationRule(s,map.Mask,epoch).Online() ? Active : new Color32(97,60,77,255);
            }
            for(int i=0;i<rows.Length;i++)
            {
                int j=page*5+i;
                var label=rows[i];
                label.transform.parent.gameObject.SetActive(j<draft.Count);
                if (j>=draft.Count) continue;
                var s=draft[j];
                var rule=new StationRule(s,map.Mask,epoch);
                var state=s.disabled ? "Disabled" : !rule.Online() ? "Maintenance" : "Online";
                label.richText=true;
                string shown=Name(s);
                if (shown.Length>22) shown=shown.Substring(0,21)+"...";
                if (shown==$"GS{s.id:00}") shown="Hand-placed site";
                string count=report==null ? "-" : report[1].Current[j]==1 ? "1 link" : $"{report[1].Current[j]} links";
                label.text=$"  GS{s.id:00}   {shown}<pos=37%>{Coords(s)}<pos=64%>{state}<pos=79%>{s.Capacity} ch<pos=88%>{count}";
                label.GetComponentInParent<Button>().image.color=focus==j ? Active : Idle;
            }
        }

        private void SelectScope()
        {
            if (!FlushEdit()) return;
            Show("Comparison scope");
            void Select(Scope chosen,NBody[] targets)
            {
                view=chosen;
                members=targets;
                Forecast();
                Draw();
                Compare();
            }
            Btn(pane,$"All spacecraft   /   {map.fleet.Count}",0,287,554,()=>Select(Scope.All,map.fleet.ToArray()));
            Btn(pane,"Selected   /   "+map.selected.name,0,220,554,()=>Select(Scope.Single,new[]{map.selected}));
            var group=map.GroupOf(map.selected);
            if (group!=null)
            {
                var targets=map.fleet.Where(b=>map.GroupOf(b)==group).ToArray();
                Btn(pane,$"{group.Name}   /   {targets.Length} spacecraft",0,153,554,()=>Select(Scope.Constellation,targets));
            }
            Label(pane,"This changes the planner only. Stations serve the entire fleet.",-277,60,554,18);
        }

        private void Choose(int index)
        {
            if (!FlushEdit()) return;
            focus=index;
            page=focus/5;
            Draw();
            Edit();
        }

        private void Changed(string message)
        {
            dirty=true;
            focus=Math.Clamp(focus,0,Math.Max(0,draft.Count-1));
            page=focus/5;
            Forecast();
            Draw();
            Tell(message);
        }

        private void Propose(Vector3 p)
        {
            if (!FlushEdit()) return;
            if (draft.Count>=64 || budget>0 && draft.Count>=budget || next>=100000000)
            { Tell("Station limit reached. Adjust the budget in Compare or remove a site.",true); return; }
            if (draft.Any(s=>(ScenarioSnapshot.Vec(s.normal)-p).sqrMagnitude<1e-10f))
            { Tell("A station already occupies this location.",true); return; }
            draft.Add(new Site { id=next++,normal=ScenarioSnapshot.Vec(p),channels=1 });
            focus=draft.Count-1;
            Changed("Site added to draft. Select its marker to edit or remove it.");
            Compare();
        }

        private void Back()
        {
            if (dirty || pendingEdit!=null) { Tell("You have a draft. Choose Apply network or Discard to return.",true); return; }
            ReturnToCaller();
        }

        // Only an explicit exit restores the calling panel. Closing the map,
        // loading a scenario or tearing down the UI must leave it closed.
        private void ReturnToCaller()
        {
            map.CloseNetwork();
            OnReturn?.Invoke();
        }

        private void Edit()
        {
            if (draft.Count==0) { Library(0); return; }
            var s=draft[focus];
            Show($"GS{s.id:00}   /   Station settings");
            Label(pane,Coords(s),-277,330,554).color=Muted;
            var name=Field("Station name",Name(s),-103,242,348);
            var channels=Field("Channels (1-16)",s.Capacity.ToString(),187,242,180);
            var elevation=Field("Min elevation (0-89° or blank for global)",s.localMask ? s.elevation.ToString(CultureInfo.InvariantCulture) : "",0,149,554);
            Btn(pane,s.disabled ? "Enable station" : "Disable station",-146,80,262,()=>{
                if (!FlushEdit()) return;
                draft[focus].disabled=!draft[focus].disabled; Changed("Station availability updated in draft."); Edit();
            });
            Btn(pane,"Remove from draft",146,80,262,()=>{
                draft.RemoveAt(focus); Changed("Station removed from draft."); Edit();
            });
            Label(pane,"MAINTENANCE   /   Simulation time",-277,17,554,18).color=Aqua;
            var start=Field("Starts in (minutes)","0",-146,-63,262);
            var duration=Field("Duration (minutes)","30",146,-63,262);
            Label(pane,s.offlineUntil>epoch ? $"Offline from +{TimeText((int)Math.Max(0,s.offlineFrom-epoch))} to +{TimeText((int)(s.offlineUntil-epoch))}" : "No upcoming outage",-277,-111,554,17);
            Btn(pane,"Schedule outage",-146,-161,262,()=>{
                if (!int.TryParse(start.text,out int wait) || !int.TryParse(duration.text,out int minutes) ||
                    wait<0 || wait>525600 || minutes<=0 || minutes>525600)
                { Tell("Enter whole minutes, up to one year. Duration must be positive.",true); return; }
                if (!FlushEdit()) return;
                draft[focus].offlineFrom=epoch+60d*wait;
                draft[focus].offlineUntil=draft[focus].offlineFrom+60d*minutes;
                Changed("Maintenance scheduled in draft. Apply to activate."); Edit();
            });
            Btn(pane,"Clear outage",146,-161,262,()=>{
                if (!FlushEdit()) return;
                draft[focus].offlineFrom=draft[focus].offlineUntil=0; Changed("Maintenance cleared in draft."); Edit();
            });
            var pass=Label(pane,"",-277,-230,554,18);
            var links=Label(pane,"",-277,-274,554,18);
            redraw=()=>{
                var r=report?[1];
                pass.text=error ?? (r==null ? "Predicting access..." : r.First[focus]<0 ? "No contact in the next 24 h" :
                    $"Network contact   +{TimeText(r.First[focus])}   to   {(r.Ends[focus]<0 ? "24 h+" : "+"+TimeText(r.Ends[focus]))}");
                links.text=$"Global minimum {map.Mask.Elevation:0}°   /   {map.ctx.Uplinks.Pending.Count(t=>t.Data.station==s.id)} active uploads on live site";
            };
            redraw();
            bool UpdateSettings()
            {
                var cfg=s.Copy();
                cfg.name=name.text.Trim();
                cfg.localMask=!string.IsNullOrWhiteSpace(elevation.text);
                if (!int.TryParse(channels.text,out cfg.channels) || cfg.channels<1 || cfg.channels>16 ||
                    cfg.localMask && !float.TryParse(elevation.text,NumberStyles.Float,CultureInfo.InvariantCulture,out cfg.elevation) ||
                    !ScenarioData.TextOK(cfg.name,32) || !GroundNetwork.Valid(cfg) ||
                    draft.Any(other=>other!=s && string.Equals(Name(other),cfg.name,StringComparison.OrdinalIgnoreCase)))
                { Tell("Use a unique name, 1-16 channels and a minimum elevation from 0 to 89 degrees.",true); return false; }
                draft[focus]=cfg;
                return true;
            }
            Btn(pane,"Update station",0,-361,554,()=>{
                if (!UpdateSettings()) return;
                Changed("Station saved in draft. Compare or apply when ready."); Edit();
            },true);
            void MarkChanged(string ignored)
            {
                pendingEdit=UpdateSettings;
                Tell("Choose Update station to preview these settings or Apply network to commit them.");
            }
            name.onValueChanged.AddListener(MarkChanged);
            channels.onValueChanged.AddListener(MarkChanged);
            elevation.onValueChanged.AddListener(MarkChanged);
        }

        private void Library(int index)
        {
            Show("Network presets");
            string[] files=Array.Empty<string>();
            try
            {
                if (Directory.Exists(GroundNetwork.Folder))
                    files=Directory.GetFiles(GroundNetwork.Folder,"*.json").OrderBy(Path.GetFileName).ToArray();
            }
            catch (Exception e) { Tell(e.Message,true); }
            int n=GroundNetwork.Names.Length,total=n+files.Length;
            Label(pane,"Preview a layout, then merge it or replace your draft.",-277,325,554,17).color=Muted;
            for(int i=0;i<8 && index+i<total;i++)
            {
                int slot=index+i;
                string label=slot<n ? GroundNetwork.Names[slot] : "Saved   /   "+Path.GetFileNameWithoutExtension(files[slot-n]);
                Btn(pane,label,0,259-i*66,554,()=>{
                    try
                    {
                        var sites=slot<n ? GroundNetwork.Preset(slot) : GroundNetwork.Read(files[slot-n]);
                        Show(label);
                        Label(pane,$"{sites.Length} sites   /   {sites.Sum(x=>x.Capacity)} configured channels",-277,316,554);
                        Label(pane,slot==5 ? "Deep-space locations only. Disabled until explicitly enabled." :
                            slot<n ? "Approximate sites. One simulated channel per station, 10° minimum." :
                            "Local layout. Maintenance stays with the scenario.",-277,273,554,17).color=Warn;
                        for(int j=0;j<Math.Min(10,sites.Length);j++)
                            Label(pane,Name(sites[j])+"     /     "+Coords(sites[j]),-277,217-j*39,554,18);
                        if (sites.Length>10) Label(pane,$"Plus {sites.Length-10} more stations",-277,-180,554);
                        Label(pane,"Queued orders retain progress. Changed links reconnect.",-277,-238,554,17).color=Muted;
                        Btn(pane,"Replace draft",-146,-304,262,()=>Import(sites,false));
                        if (sites.Length>0) Btn(pane,"Merge into draft",146,-304,262,()=>Import(sites,true),true);
                        Btn(pane,"Back to presets",0,-371,554,()=>Library(index));
                    }
                    catch (Exception e) { Tell("Cannot load network. "+e.Message,true); }
                });
            }
            if (index>0) Btn(pane,"Earlier presets",-146,-282,262,()=>Library(index-8));
            if (index+8<total) Btn(pane,"More layouts",146,-282,262,()=>Library(index+8));
            Btn(pane,"Import folder",0,-365,554,()=>{
                try
                {
                    Directory.CreateDirectory(GroundNetwork.Folder);
                    Application.OpenURL(new Uri(GroundNetwork.Folder).AbsoluteUri);
                    Tell("Copy a network JSON file into this folder and reopen Presets.");
                }
                catch (Exception e) { Tell(e.Message,true); }
            });
        }

        private void Import(Site[] incoming,bool merge)
        {
            var result=merge ? draft.ToList() : new List<Site>();
            int id=next;
            foreach(var item in incoming)
            {
                var s=item.Copy();
                bool Same(Site v) => (ScenarioSnapshot.Vec(v.normal)-ScenarioSnapshot.Vec(s.normal)).sqrMagnitude<1e-10f;
                if (result.Any(Same)) continue;
                var match=draft.FirstOrDefault(Same) ?? original.FirstOrDefault(Same);
                s.id=match?.id ?? id++;
                if (result.Any(other=>string.Equals(Name(other),Name(s),StringComparison.OrdinalIgnoreCase)))
                    s.name=$"GS{s.id:00}";
                result.Add(s);
            }
            if (result.Count>64 || budget>0 && result.Count>budget)
            { Tell("Layout exceeds the station limit. Adjust the budget under Compare.",true); return; }
            try { GroundNetwork.Validate(result.ToArray()); }
            catch(Exception e) { Tell(e.Message,true); return; }
            next=id;
            draft.Clear();
            draft.AddRange(result);
            focus=0;
            Changed("Preview only. Apply network to change live stations. Pending orders retain progress.");
            Compare();
        }

        private void Save()
        {
            if (!FlushEdit()) return;
            Show("Save a reusable network");
            var name=Field("Layout name","",0,257,554);
            Label(pane,$"{draft.Count} draft stations   /   Channels, masks and availability",-277,188,554);
            Label(pane,"Maintenance windows and commands remain in the scenario.",-277,141,554,17);
            Label(pane,"Share the JSON file through Presets > Import folder.",-277,95,554,17);
            Btn(pane,"Save layout",0,-10,554,()=>{
                try
                {
                    GroundNetwork.Save(GroundNetwork.Folder,name.text.Trim(),draft.ToArray());
                    Tell("Saved. Open Presets to load this layout in any scenario.");
                    Library(0);
                }
                catch (Exception e) { Tell(e.Message,true); }
            },true);
        }

        private void Compare()
        {
            if (!FlushEdit()) return;
            Show("Network comparison   /   24 hours");
            Label(pane,"Same spacecraft and epoch. Coast forecast excludes burns.",-277,332,554,17).color=Muted;
            Label(pane,"Metric",-277,272,240).color=Aqua;
            Label(pane,"Current",17,272,116).color=Aqua;
            Label(pane,"Draft",157,272,120).color=Aqua;
            string[] labels={"Average contact","Multiple sites in view","Longest blackout","Contact windows","Delivered before 30 min","Missed deadline","Channel waits (6 s slots)"};
            var values=new TMP_Text[labels.Length,2];
            for(int i=0;i<labels.Length;i++)
            {
                Label(pane,labels[i],-277,223-43*i,285,18);
                for(int j=0;j<2;j++) values[i,j]=Label(pane,"-",17+j*140,223-43*i,125,18);
            }
            Label(pane,"Test batch of one order per satellite, empty queue, 6 s per upload.",-277,-90,554,16).color=Muted;
            var goal=Label(pane,"",-277,-136,554,18);
            Btn(pane,"By spacecraft",-146,-197,262,()=>Breakdown(0));
            Btn(pane,"View stations",146,-197,262,Edit);
            var limit=Field("Site budget (0 = unlimited)",budget.ToString(),-146,-299,262);
            Btn(pane,"Set budget",146,-299,262,()=>{
                if (!int.TryParse(limit.text,out int value) || value<0 || value>64 || value>0 && value<draft.Count)
                { Tell("Choose 0 or a limit between the draft size and 64 stations.",true); return; }
                budget=value; dirty=true; Tell("Budget updated in draft."); Compare();
            });
            Label(pane,"Goal   /   Reach the entire fleet within 30 minutes under budget.",-277,-370,554,17).color=Muted;
            redraw=()=>{
                goal.text=error ?? "Calculating 24-hour forecast...";
                if (report==null) return;
                for(int j=0;j<2;j++)
                {
                    var r=report[j];
                    string[] col={r.Mean.ToString("P1"),r.Redundant.ToString("P1"),TimeText(r.Gap),r.Passes.ToString(),
                        $"{r.Delivered} / {members.Length}",(members.Length-r.Delivered).ToString(),r.Contended.ToString()};
                    for(int i=0;i<labels.Length;i++) values[i,j].text=col[i];
                }
                goal.text=report[1].Delivered==members.Length ? "Goal met. All orders delivered before the test burn." :
                    $"{members.Length-report[1].Delivered} missed. Try a different location or more channels.";
                goal.color=report[1].Delivered==members.Length ? Aqua : Warn;
            };
            redraw();
        }

        private void Breakdown(int first)
        {
            Show("Contact time   /   24 hours");
            Label(pane,"Spacecraft                                              Current          Draft",-277,314,554,18).color=Aqua;
            var lines=new List<TMP_Text>();
            for(int i=first;i<Math.Min(first+12,members.Length);i++)
            {
                float y=262-43*(i-first);
                Label(pane,members[i].name,-277,y,260,17);
                lines.Add(Label(pane,"...",0,y,277,18));
            }
            redraw=()=>{
                if (report==null) return;
                for(int i=0;i<lines.Count;i++)
                    lines[i].text=TimeText(report[0].Contact[first+i])+"        "+TimeText(report[1].Contact[first+i]);
            };
            redraw();
            if (first>0) Btn(pane,"Previous page",-146,-286,262,()=>Breakdown(first-12));
            if (first+12<members.Length) Btn(pane,"Next page",146,-286,262,()=>Breakdown(first+12));
            Btn(pane,"Back to comparison",0,-364,554,Compare);
        }

        private void Forecast()
        {
            cancel?.Cancel(); cancel?.Dispose();
            cancel=new CancellationTokenSource();
            var token=cancel.Token;
            var central=map.ctx.BodyService.CentralBody;
            var local=Quaternion.Inverse(central.transform.rotation);
            var paths=members.Select(b=>new CoastPath((local*(b.state.position-central.state.position).ToVector3()).ToDouble3(),
                (local*(b.state.velocity-central.state.velocity).ToVector3()).ToDouble3(),b)).ToArray();
            var mask=map.Mask;
            float radius=central.radius;
            double mu=PhysicsConstants.GDouble*central.TotalMassKilograms;
            var proposed=draft.Select(s=>s.Copy()).ToArray();
            sky.Points=new Vector2[members.Length];
            sky.Connected=new bool[members.Length];
            var rules=proposed.Select(s=>new StationRule(s,mask,epoch)).ToArray();
            for(int i=0;i<members.Length;i++)
            {
                var point=local*(members[i].state.position-central.state.position).ToVector3();
                sky.Points[i]=GroundTrackPlot.ProjectSatellite(point)*(944f/1536);
                for(int j=0;j<rules.Length;j++)
                    if (rules[j].Online() && rules[j].Mask.Linked(point,ScenarioSnapshot.Vec(proposed[j].normal),radius))
                    { sky.Connected[i]=true; break; }
            }
            sky.SetVerticesDirty();
            report=null; error=null;
            job=Task.Run(()=>NetworkForecast.Compare(paths,original,proposed,mask,radius,mu,epoch,token),token);
        }

        internal void Tick()
        {
            if (job==null || !job.IsCompleted) return;
            if (job.IsFaulted) error=job.Exception.GetBaseException().Message;
            else if (!job.IsCanceled) report=job.Result;
            job=null;
            Draw(); redraw?.Invoke();
        }

        private void Apply()
        {
            if (!FlushEdit()) return;
            try { GroundNetwork.Validate(draft.ToArray()); }
            catch (Exception e) { Tell(e.Message,true); return; }
            var net=map.ctx.Uplinks;
            foreach(var s in original)
            {
                var d=draft.FirstOrDefault(x=>x.id==s.id);
                if (d==null || d.Capacity!=s.Capacity || d.disabled!=s.disabled || d.localMask!=s.localMask ||
                    d.elevation!=s.elevation || !new StationRule(d,map.Mask,epoch).Online()) net.ReleaseStation(s.id);
            }
            foreach(var label in map.stationLabels) RemoveLabel(label);
            map.stationLabels.Clear(); map.counts.Clear();
            net.Settings.Clear(); net.Stations.Clear(); net.StationIds.Clear();
            net.Budget=budget;
            foreach(var s in draft) map.AddStation(s.Copy());
            map.nextId=next;
            map.plot.ActiveSite=draft.Count==0 ? -1 : focus;
            map.ctx.Scenarios?.Modified();
            ReturnToCaller();
        }

        internal void Dispose()
        {
            cancel?.Cancel();
            cancel?.Dispose();
            Drop(board);
        }
    }
}
