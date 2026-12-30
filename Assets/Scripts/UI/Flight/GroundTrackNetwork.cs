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
    private StationRule[] StationRules() => Enumerable.Range(0,stations.Count).Select(StationRuleAt).ToArray();

    private static void RemoveLabel(TMP_Text label)
    {
        if (Application.isPlaying) Object.Destroy(label.gameObject);
        else Object.DestroyImmediate(label.gameObject);
    }

    private void RefreshStations()
    {
        beam.SetValueWithoutNotify(Mask.Width);
        minimum.SetValueWithoutNotify(Mask.Elevation);
        plot.Sites.Clear();
        counts.Clear();
        for (int i = 0; i < stations.Count; i++)
        {
            plot.Sites.Add(stations.Direction(i));
            counts.Add(0);
            if (i < stationLabels.Count) continue;
            var label = Text(plot.transform, "", 0, 0, 104, 17);
            label.fontStyle = FontStyles.Bold;
            stationLabels.Add(label);
        }
        while (stationLabels.Count > stations.Count)
        {
            int last = stationLabels.Count - 1;
            RemoveLabel(stationLabels[last]);
            stationLabels.RemoveAt(last);
        }
        plot.ActiveSite = Math.Min(plot.ActiveSite, stations.Count - 1);
        nextRefresh = nextCommsRefresh = 0;
        InvalidateAnalysis();
    }

    private NetworkWorkspace network;
    private void OpenNetwork()
    {
        if (!stations.Editable || network!=null || ctx.TimeController.IsPlanningHeld) return;
        CloseSurvey();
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
        private readonly Button resultsButton, previousSites, nextSites;
        private bool changedLayout;
        private bool Comparing => changedLayout && original.Length>0;
        private string LayoutName => changedLayout ? "Draft network" : "Live network";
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
            return true;
        }
        private Task<NetworkForecast.Result[]> job;
        private CancellationTokenSource cancel;
        private NetworkForecast.Result[] report;
        private string error;
        private static readonly Color32 Aqua=FlightTheme.Accent,Muted=FlightTheme.Muted,
            Active=FlightTheme.Primary,Idle=FlightTheme.Control,Warn=FlightTheme.Amber;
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
            bg.color=FlightTheme.Field;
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
            original=map.stations.Capture();
            draft=original.Select(s=>s.Copy()).ToList();
            focus=Math.Max(0,map.plot.ActiveSite);
            budget=map.stations.Budget;
            next=map.stations.NextId;
            board=Box(map.frame,"Network planner",0,12,1720,1100);
            board.gameObject.AddComponent<Image>().color=FlightTheme.Canvas;
            Label(board,"GROUND NETWORK",-792,482,363,28).color=Aqua;
            scopeButton=Btn(board,"Scope",-333,482,286,SelectScope);
            meta=Label(board,"",-172,482,286,17);
            Btn(board,"Presets",205,482,152,()=>{if (FlushEdit()) Library(0);},true);
            Btn(board,"Save network",386,482,185,Save);
            resultsButton=Btn(board,"Results",572,482,162,ShowResults).GetComponentInParent<Button>();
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
            previousSites=Btn(board,"Previous",-49,-111,133,()=>{page--; Draw();}).GetComponentInParent<Button>();
            nextSites=Btn(board,"Next",92,-111,119,()=>{page++; Draw();}).GetComponentInParent<Button>();
            for(int i=0;i<rows.Length;i++)
            {
                int slot=i;
                rows[i]=Btn(board,"",-320,-173-i*57,944,()=>Choose(page*rows.Length+slot));
                rows[i].alignment=TextAlignmentOptions.MidlineLeft;
                rows[i].fontSizeMax=18;
            }
            notice=Label(board,"",-792,-474,1180,18);
            Btn(board,"Discard",494,-474,172,ReturnToCaller);
            Btn(board,"Apply network",694,-474,198,Apply,true);
            page=focus/rows.Length;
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
            resultsButton.interactable=true;
            resultsButton.image.color=Idle;
            pendingEdit=null;
            redraw=null;
            pane=Box(board,"Station details",486,5,614,854);
            pane.gameObject.AddComponent<Image>().color=FlightTheme.Surface;
            Label(pane,title,-277,382,554,24).color=Aqua;
        }

        private void Draw()
        {
            string group=view==Scope.All ? $"All ({members.Length})" :
                view==Scope.Single ? members[0].name : $"Group ({members.Length})";
            scopeButton.text=$"Test group   /   {group}    >";
            string countText=budget>0 ? $"{draft.Count}/{budget}" : draft.Count.ToString();
            int available = draft.Where(s => new StationRule(s,map.Mask,epoch).Online()).Sum(s => s.Capacity);
            string unit = (budget > 0 ? budget : draft.Count) == 1 ? "site" : "sites";
            meta.text = $"{countText} {unit}   /   {available} {(available == 1 ? "channel" : "channels")}   /   Clock held";
            int pages=Math.Max(1,(draft.Count+rows.Length-1)/rows.Length);
            page=Math.Clamp(page,0,pages-1);
            range.text=$"Page {page+1} of {pages}";
            previousSites.interactable=page>0;
            nextSites.interactable=page+1<pages;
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
                int j=page*rows.Length+i;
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
            Show("Spacecraft in forecast");
            Label(pane,"Choose which spacecraft to show on the map and test.",-277,326,554,18);
            void Select(Scope chosen,NBody[] targets)
            {
                view=chosen;
                members=targets;
                Forecast();
                Draw();
                SelectScope();
            }
            Btn(pane,$"All spacecraft   /   {map.fleet.Count}",0,253,554,
                ()=>Select(Scope.All,map.fleet.ToArray()),view==Scope.All);
            Btn(pane,"Selected   /   "+map.selected.name,0,186,554,
                ()=>Select(Scope.Single,new[]{map.selected}),view==Scope.Single);
            var group=map.GroupOf(map.selected);
            if (group!=null)
            {
                var targets=map.fleet.Where(b=>map.GroupOf(b)==group).ToArray();
                Btn(pane,$"{group.Name}   /   {targets.Length} spacecraft",0,119,554,
                    ()=>Select(Scope.Constellation,targets),view==Scope.Constellation);
            }
            Label(pane,"Live stations still serve the entire fleet.",-277,39,554,18).color=Muted;
            Label(pane,"Open Results to see which spacecraft have contact in the next 24 h.",-277,-8,554,18).color=Muted;
            Btn(pane,"View results",0,-90,554,ShowResults,true);
            Btn(pane,draft.Count==0 ? "Choose a preset" : "View stations",0,-157,554,Edit);
        }

        private void Choose(int index)
        {
            if (!FlushEdit()) return;
            focus=index;
            page=focus/rows.Length;
            Draw();
            Edit();
        }

        private void Changed(string message)
        {
            dirty=true;
            focus=Math.Clamp(focus,0,Math.Max(0,draft.Count-1));
            page=focus/rows.Length;
            Forecast();
            Draw();
            Tell(message);
        }

        private void Propose(Vector3 p)
        {
            if (!FlushEdit()) return;
            if (draft.Count>=64 || budget>0 && draft.Count>=budget || next>=100000000)
            { Tell("Station limit reached. Change the limit in Results or remove a station.",true); return; }
            if (draft.Any(s=>(ScenarioSnapshot.Vec(s.normal)-p).sqrMagnitude<1e-10f))
            { Tell("A station already occupies this location.",true); return; }
            draft.Add(new Site { id=next++,normal=ScenarioSnapshot.Vec(p),channels=1 });
            focus=draft.Count-1;
            Changed("Site added to draft. Select its marker to edit or remove it.");
            ShowResults();
        }

        internal void Back()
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
            // Keep the saved window intact as the clock advances. Only a new schedule
            // uses whole minutes. The summary below shows the exact remaining times.
            bool scheduled=s.offlineUntil>epoch;
            double from=scheduled ? Math.Max(epoch,s.offlineFrom) : epoch;
            int startMinutes=(int)Math.Round((from-epoch)/60);
            int durationMinutes=scheduled ? Math.Max(1,(int)Math.Round((s.offlineUntil-from)/60)) : 30;
            var start=Field("Starts in (minutes)",startMinutes.ToString(),-146,-63,262);
            var duration=Field("Duration (minutes)",durationMinutes.ToString(),146,-63,262);
            Label(pane,scheduled ? $"Offline from +{TimeText((int)Math.Max(0,s.offlineFrom-epoch))} to +{TimeText((int)(s.offlineUntil-epoch))}" : "No upcoming outage",-277,-111,554,17);
            var schedule=Btn(pane,"Schedule outage",-146,-161,262,()=>{
                if (!int.TryParse(start.text,out int wait) || !int.TryParse(duration.text,out int minutes) ||
                    wait<0 || wait>525600 || minutes<=0 || minutes>525600)
                { Tell("Enter whole minutes, up to one year. Duration must be positive.",true); return; }
                if (!FlushEdit()) return;
                draft[focus].offlineFrom=epoch+60d*wait;
                draft[focus].offlineUntil=draft[focus].offlineFrom+60d*minutes;
                Changed("Maintenance scheduled in draft. Apply to activate."); Edit();
            }).GetComponentInParent<Button>();
            schedule.interactable=!scheduled;
            void OutageEdited(string _) => schedule.interactable=true;
            start.onValueChanged.AddListener(OutageEdited);
            duration.onValueChanged.AddListener(OutageEdited);
            Btn(pane,"Clear outage",146,-161,262,()=>{
                if (!FlushEdit()) return;
                draft[focus].offlineFrom=draft[focus].offlineUntil=0; Changed("Maintenance cleared in draft."); Edit();
            }).GetComponentInParent<Button>().interactable=scheduled;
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
                Changed("Station saved in draft. Open Results to check coverage or apply the network.");
                return true;
            }
            Btn(pane,"Update station",0,-361,554,()=>{
                if (UpdateSettings()) Edit();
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
                        int channels = sites.Sum(x => x.Capacity);
                        Label(pane,$"{sites.Length} {(sites.Length == 1 ? "site" : "sites")}   /   {channels} configured {(channels == 1 ? "channel" : "channels")}",-277,316,554);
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
            { Tell("Layout exceeds the station limit. Change the limit in Results.",true); return; }
            try { GroundNetwork.Validate(result.ToArray()); }
            catch(Exception e) { Tell(e.Message,true); return; }
            next=id;
            draft.Clear();
            draft.AddRange(result);
            focus=0;
            Changed("Preview only. Apply network to change live stations. Pending orders retain progress.");
            ShowResults();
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

        private void ShowResults()
        {
            if (!FlushEdit()) return;
            Show(Comparing ? "Live network vs draft" : LayoutName);
            resultsButton.interactable=false;
            resultsButton.image.color=Active;
            string explanation=Comparing ? "Live is in use now. Apply network replaces it with your draft." :
                changedLayout ? "No stations are live yet. Apply network to use this draft." :
                original.Length==0 ? "Add a station or choose a preset to forecast contact." :
                "These stations are in use now. Edit a station to compare changes.";
            Label(pane,explanation,-277,335,554,17).color=Muted;
            Label(pane,"Contact over the next 24 h",-277,282,287).color=Aqua;
            int firstColumn=Comparing ? 0 : 1;
            if (Comparing) Label(pane,"Live",17,282,120).color=Aqua;
            Label(pane,changedLayout ? "Draft" : "Live",157,282,120).color=Aqua;
            string[] labels={"Spacecraft reached","Time to reach everyone","Average wait for first link","Average time in contact",
                "Multiple stations in view","Longest blackout","Contact windows"};
            var values=new TMP_Text[labels.Length,2];
            for(int i=0;i<labels.Length;i++)
            {
                float y=237-38*i;
                Label(pane,labels[i],-277,y,285,18);
                for(int j=firstColumn;j<2;j++) values[i,j]=Label(pane,"-",17+j*140,y,120,18);
            }
            Label(pane,"Average wait includes only spacecraft with contact.",-277,-35,554,16).color=Muted;
            var summary=new TMP_Text[2];
            for(int j=firstColumn;j<2;j++)
                summary[j]=Label(pane,"",-277,Comparing ? -79-j*38 : -95,554,18);
            Btn(pane,"By spacecraft",-189,-184,176,()=>{ if (FlushEdit()) Breakdown(0,1); },true);
            Btn(pane,"Test uploads",0,-184,174,()=>{ if (FlushEdit()) UploadTest(0,1,0); });
            Btn(pane,draft.Count==0 ? "Choose preset" : "View stations",189,-184,176,()=>{ if (FlushEdit()) Edit(); });
            var limit=Field("Station limit (0 = 64)",budget.ToString(),-146,-294,262);
            bool UpdateLimit()
            {
                if (!int.TryParse(limit.text,out int value) || value<0 || value>64 || value>0 && value<draft.Count)
                { Tell("Choose 0 or a limit between the draft size and 64 stations.",true); return false; }
                dirty|=budget!=value;
                budget=value;
                Draw();
                Tell("Station limit updated in draft. Apply network to keep it.");
                return true;
            }
            limit.onValueChanged.AddListener(_=>pendingEdit=UpdateLimit);
            Btn(pane,"Set limit",146,-294,262,()=>{ if (UpdateLimit()) pendingEdit=null; });
            Label(pane,"Caps the number of stations, including disabled ones.",-277,-357,554,17).color=Muted;
            redraw=()=>{
                summary[1].text=error ?? "Calculating forecast...";
                if (report==null) return;
                for(int j=firstColumn;j<2;j++)
                {
                    var r=report[j];
                    string[] col={$"{r.Reached} / {members.Length}",WaitTime(r.AllReachedAt),WaitTime(r.AverageFirstAt),
                        r.Mean.ToString("P1"),r.Redundant.ToString("P1"),TimeText(r.Gap),r.Passes.ToString()};
                    for(int i=0;i<labels.Length;i++) values[i,j].text=col[i];
                    string prefix=Comparing ? (j==0 ? "Live   /   " : "Draft   /   ") : "";
                    summary[j].text=prefix+CoverageSummary(r);
                    summary[j].color=r.Reached==members.Length ? Aqua : Warn;
                }
            };
            redraw();
        }

        private static string WaitTime(int seconds) => seconds<0 ? "Unavailable" : seconds==0 ? "Now" : TimeText(seconds);

        private string CoverageSummary(NetworkForecast.Result result)
        {
            int missing=members.Length-result.Reached;
            if (missing==0)
                return result.AllReachedAt==0 ? "All spacecraft have contact now." :
                    $"Last to connect   /   {members[result.LastReached].name} in {TimeText(result.AllReachedAt)}";
            var names=members.Where((body,i)=>result.FirstAt[i]<0).Take(3).Select(body=>body.name);
            return "No contact in 24 h   /   "+string.Join(", ",names)+(missing>3 ? $"   (+{missing-3} more)" : "");
        }

        private static string MissReason(NetworkForecast.Result result,int index)
        {
            var upload=result.Uploads[index];
            if (result.Current.Length==0) return "No stations";
            if (upload.Station!=null)
            {
                string site=$"GS{upload.Station.id:00}";
                return upload.Busy ? $"{site} channels busy" : $"{site} link too short";
            }
            return result.AnyOnline ? "No link in time" : "Stations offline";
        }

        private void Breakdown(int first,int column)
        {
            const int pageSize=6;
            string layout=column==0 ? "Live network" : LayoutName;
            Show($"{layout}   /   By spacecraft");
            Btn(pane,"Back to results",Comparing ? -146 : 0,-364,Comparing ? 262 : 554,ShowResults);
            if (Comparing)
                Btn(pane,column==1 ? "Show live network" : "Show draft",146,-364,262,()=>Breakdown(0,1-column));
            if (report==null)
            {
                var status=Label(pane,error ?? "Calculating forecast...",-277,314,554);
                redraw=()=>{ if (report!=null) Breakdown(first,column); else status.text=error; };
                return;
            }
            var result=report[column];
            // Unreachable craft come first, then the longest waits for a first link.
            var order=Enumerable.Range(0,members.Length)
                .OrderByDescending(i=>result.FirstAt[i]<0 ? int.MaxValue : result.FirstAt[i]).ToArray();
            var summary=Label(pane,CoverageSummary(result),-277,331,554,18);
            summary.color=result.Reached==members.Length ? Aqua : Warn;
            Label(pane,"First link is the wait from now. Coverage is the share of the next 24 h.",-277,296,554,17).color=Muted;
            Label(pane,"Spacecraft",-277,240,143,18).color=Aqua;
            Label(pane,"First link",-126,240,119,18).color=Aqua;
            Label(pane,"Coverage",3,240,120,18).color=Aqua;
            Label(pane,"Longest gap",136,240,141,18).color=Aqua;
            int end=Math.Min(first+pageSize,members.Length);
            for(int row=first;row<end;row++)
            {
                int i=order[row];
                float y=194-72*(row-first);
                var station=result.FirstStation[i];
                Label(pane,members[i].name,-277,y,140,18).color=station==null ? Warn : FlightTheme.Ink;
                if (station==null)
                    Label(pane,"No contact",-126,y,119,18).color=Warn;
                else
                {
                    Label(pane,WaitTime(result.FirstAt[i]),-126,y,119,18);
                    Label(pane,$"GS{station.id:00}",-126,y-26,119,16).color=Muted;
                }
                Label(pane,$"{100d*result.Contact[i]/NetworkForecast.HorizonSeconds:0.#}%",3,y,120,18);
                Label(pane,TimeText(result.Contact[i]),3,y-26,120,16).color=Muted;
                Label(pane,TimeText(result.Longest[i]),136,y,141,18);
            }
            Label(pane,$"Coast forecast sampled every {NetworkForecast.SampleSeconds} s. Future burns excluded.",-277,-240,554,16).color=Muted;
            if (first>0) Btn(pane,"Previous page",-146,-299,262,()=>Breakdown(first-pageSize,column));
            if (end<members.Length) Btn(pane,"Next page",146,-299,262,()=>Breakdown(end,column));
        }

        private void UploadTest(int first,int column,int minutes)
        {
            const int pageSize=5;
            const int maxMinutes=NetworkForecast.HorizonSeconds/60;
            Show($"{(column==0 ? "Live network" : LayoutName)}   /   Upload test");
            Label(pane,$"One simulated {NetworkForecast.UploadSeconds} s order per craft, starting with an empty queue.",-277,333,554,17).color=Muted;
            Label(pane,"Uploads must finish before your deadline. No live orders are sent.",-277,299,554,17).color=Muted;
            var limit=Field($"Minutes from now (1–{maxMinutes})",minutes==0 ? "" : minutes.ToString(),-146,205,262);
            var status=Label(pane,"Enter a deadline to test this group.",-277,140,554,18);
            Btn(pane,"Run test",146,205,262,()=>{
                if (!int.TryParse(limit.text,out int value) || value<1 || value>maxMinutes)
                {
                    status.text=$"Enter a whole number from 1 to {maxMinutes} minutes.";
                    status.color=Warn;
                    return;
                }
                Forecast(value*60);
                UploadTest(0,column,value);
            },true);
            Btn(pane,"Back to results",Comparing ? -146 : 0,-364,Comparing ? 262 : 554,ShowResults);
            if (Comparing)
                Btn(pane,column==1 ? "Show live network" : "Show draft",146,-364,262,()=>UploadTest(0,1-column,minutes));
            if (minutes==0) return;
            if (report==null)
            {
                status.text=error ?? "Testing uploads...";
                redraw=()=>{ if (report!=null) UploadTest(first,column,minutes); else status.text=error; };
                return;
            }
            var result=report[column];
            status.text=$"{result.Delivered} of {members.Length} uploaded before +{TimeText(minutes*60)}   /   {result.Contended} channel waits";
            status.color=result.Delivered==members.Length ? Aqua : Warn;
            var order=Enumerable.Range(0,members.Length).OrderBy(i=>result.Uploads[i].DeliveredAt>0).ToArray();
            Label(pane,"Spacecraft",-277,85,210,18).color=Aqua;
            Label(pane,"Result",-52,85,125,18).color=Aqua;
            Label(pane,"Station or reason",85,85,192,18).color=Aqua;
            int end=Math.Min(first+pageSize,members.Length);
            for(int row=first;row<end;row++)
            {
                int i=order[row];
                float y=34-57*(row-first);
                var upload=result.Uploads[i];
                bool sent=upload.DeliveredAt>0;
                Label(pane,members[i].name,-277,y,210,18);
                Label(pane,sent ? "+"+TimeText(upload.DeliveredAt) : "Missed",-52,y,125,18).color=sent ? Aqua : Warn;
                Label(pane,sent ? $"GS{upload.Station.id:00}" : MissReason(result,i),85,y,192,17);
            }
            if (first>0) Btn(pane,"Previous page",-146,-299,262,()=>UploadTest(first-pageSize,column,minutes));
            if (end<members.Length) Btn(pane,"Next page",146,-299,262,()=>UploadTest(end,column,minutes));
        }

        private void Forecast(int deadlineSeconds=0)
        {
            cancel?.Cancel(); cancel?.Dispose();
            cancel=new CancellationTokenSource();
            var token=cancel.Token;
            var central=map.ctx.BodyService.CentralBody;
            var local=Quaternion.Inverse(central.transform.rotation);
            var paths=members.Select(b=>CoastPath.ForGroundForecast(b,central,local)).ToArray();
            var mask=map.Mask;
            float radius=central.radius;
            double mu=PhysicsConstants.GDouble*central.TotalMassKilograms;
            changedLayout=!NetworkForecast.SameLayout(original,draft);
            var proposed=changedLayout ? draft.Select(s=>s.Copy()).ToArray() : original;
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
            job=Task.Run(()=>NetworkForecast.Compare(paths,original,proposed,mask,radius,mu,epoch,token,deadlineSeconds),token);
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
            try { map.stations.Apply(draft.ToArray(),budget,next,epoch); }
            catch (InvalidDataException e) { Tell(e.Message,true); return; }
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
