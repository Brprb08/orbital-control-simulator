using System;
using System.Collections.Generic;
using System.Linq;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

internal sealed partial class GroundTrackMap
{
    private sealed partial class FleetOperations
    {
        private readonly List<Entry> all = new();
        private readonly Dictionary<string,string> scopes = new();
        private string groupKey;
        private RectTransform menuRoot, menuCard;
        private TMP_Text menuTitle, menuNote, menuRange;
        private TMP_InputField menuSearch;
        private Button menuBack, menuNext;
        private readonly Button[] menuRows = new Button[8];
        private readonly List<(string name,Action action)> options = new();
        private readonly List<int> results = new();
        private int menuPage;
        private Button dropdownAnchor;
        private string activeChoice;

        private static void MarkDropdown(TMP_Text label)
        {
            var box=(RectTransform)label.transform.parent;
            label.alignment=Align;
            label.rectTransform.sizeDelta=new Vector2(box.sizeDelta.x-46,42);
            label.rectTransform.anchoredPosition=new Vector2(-10,0);
            for(int sign=-1;sign<=1;sign+=2)
            {
                var line=Box(box,"Dropdown",box.sizeDelta.x/2-20+sign*4,0,12,2);
                line.localRotation=Quaternion.Euler(0,0,sign*45);
                var image=line.gameObject.AddComponent<Image>();
                image.raycastTarget=false;
                image.color=Accent;
            }
        }

        private void BuildMenu()
        {
            menuRoot=Box(board,"Fleet menu",0,0,6000,4000);
            var dismiss=menuRoot.gameObject.AddComponent<Button>();
            dismiss.targetGraphic=menuRoot.gameObject.AddComponent<Image>();
            dismiss.image.color=new Color32(1,8,16,174);
            dismiss.onClick.AddListener(CloseMenu);
            menuCard=Box(menuRoot,"Choices",0,0,664,684);
            menuCard.gameObject.AddComponent<Image>().color=FlightTheme.Surface;
            menuTitle=Label("",-306,0,480,24,menuCard);
            menuTitle.color=Accent;

            Button Make(string name,float x,float width,Action action)
            {
                var b=map.Button(name,x,0,width,()=>action(),menuCard).GetComponentInParent<Button>();
                b.image.color=FlightTheme.Control;
                b.navigation=new Navigation {mode=Navigation.Mode.None};
                ((RectTransform)b.transform).sizeDelta=new Vector2(width,44);
                return b;
            }
            Make("Close",252,104,CloseMenu);
            menuNote=Label("",-306,0,612,18,menuCard);
            menuNote.color=Muted;
            menuNote.textWrappingMode=TextWrappingModes.Normal;
            menuNote.rectTransform.sizeDelta=new Vector2(612,55);
            menuNote.lineSpacing=7;
            var field=Box(menuCard,"Find spacecraft",0,0,612,46);
            var bg=field.gameObject.AddComponent<Image>();
            bg.color=Idle;
            var area=Box(field,"Viewport",0,0,588,44);
            area.gameObject.AddComponent<RectMask2D>();
            var input=Label("",-294,0,588,20,area);
            input.enableAutoSizing=false;
            input.fontSize=20;
            input.overflowMode=TextOverflowModes.Overflow;
            menuSearch=CreateInput(field,area,bg,input);
            menuSearch.characterLimit=128;
            menuSearch.placeholder=Label("Search all spacecraft by name or slot",-294,0,588,19,area);
            menuSearch.onValueChanged.AddListener(FilterMenu);
            for(int i=0;i<menuRows.Length;i++)
            {
                int slot=i;
                var row=menuRows[i]=Make("Choice",0,612,()=>
                {
                    int index=menuPage*menuRows.Length+slot;
                    if (index>=results.Count) return;
                    var choose=options[results[index]].action;
                    // A drill-down within a preview keeps its planning hold.
                    ClearMenu();
                    choose();
                });
                var t=Caption(row);
                t.richText=false;
                t.alignment=Align;
                t.rectTransform.sizeDelta=new Vector2(576,42);
            }
            menuBack=Make("Back",-232,148,()=>{menuPage--; DrawMenu();});
            menuNext=Make("More",232,148,()=>{menuPage++; DrawMenu();});
            menuRange=Label("",-60,0,180,18,menuCard);
            menuRoot.gameObject.SetActive(false);
        }

        private void CloseMenu()
        {
            EndCorrections();
            ClearMenu();
        }

        private void ClearMenu()
        {
            viewingGroundLog=false;
            menuRoot.gameObject.SetActive(false);
            if (menuRoot.parent!=board) menuRoot.SetParent(board,false);
            dropdownAnchor=null;
            activeChoice=null;
            EventSystem.current?.SetSelectedGameObject(null);
            options.Clear();
            results.Clear();
        }

        // Short toolbar lists open under the control. Searches and confirmations use the full card.
        private void OpenDropdown(Button anchor,string selected=null)
        {
            if (ViewingNodes) menuRoot.SetParent(nodeBar,false);
            dropdownAnchor=anchor;
            activeChoice=selected;
            OpenMenu("","");
        }

        private void OpenMenu(string caption,string note,bool searchable=false)
        {
            confirmRules=false;
            menuTitle.text=caption;
            menuNote.text=note;
            menuRoot.gameObject.SetActive(true);
            menuSearch.gameObject.SetActive(searchable);
            ((TMP_Text)menuSearch.placeholder).text=caption=="Quick find" ?
                "Search all spacecraft by name or slot" : "Search constellations and planes";
            menuSearch.SetTextWithoutNotify("");
            FilterMenu("");
            if (searchable) menuSearch.ActivateInputField();
        }

        private void FilterMenu(string text)
        {
            results.Clear();
            menuPage=0;
            string term=text.Trim();
            for (int i=0;i<options.Count;i++)
                if (options[i].name.IndexOf(term,StringComparison.OrdinalIgnoreCase)>=0) results.Add(i);
            DrawMenu();
        }

        private void DrawMenu()
        {
            bool search=menuSearch.gameObject.activeSelf;
            bool pages=results.Count>menuRows.Length || search;
            int start=menuPage*menuRows.Length;
            int size=search ? menuRows.Length : Math.Min(menuRows.Length,results.Count);
            bool compact=dropdownAnchor!=null;
            float width=compact ? Mathf.Max(280,((RectTransform)dropdownAnchor.transform).sizeDelta.x) : 664;
            float height=compact ? 18+size*52 : 160+size*56+(pages ? 58 : 0)+(search ? 61 : 0);
            menuCard.sizeDelta=new Vector2(width,height);
            menuTitle.gameObject.SetActive(!compact);
            menuNote.gameObject.SetActive(!compact);
            menuCard.Find("Close").gameObject.SetActive(!compact);
            menuRoot.GetComponent<Image>().color=new Color32(1,8,16,compact ? (byte)90 : (byte)174);
            if (compact)
            {
                var anchor=(RectTransform)dropdownAnchor.transform;
                float x=anchor.anchoredPosition.x+(width-anchor.sizeDelta.x)/2;
                menuCard.anchoredPosition=new Vector2(Mathf.Clamp(x,Left+width/2,-Left-width/2),
                    anchor.anchoredPosition.y+(ViewingNodes ? 1 : -1)*(anchor.sizeDelta.y/2+8+height/2));
            }
            else menuCard.anchoredPosition=new Vector2(-274,Math.Max(287-height/2,-42));
            float top=height/2;
            void Place(Transform element,float y)
            {
                var rect=(RectTransform)element;
                rect.anchoredPosition=new Vector2(rect.anchoredPosition.x,y);
            }
            Place(menuTitle.transform,top-36);
            Place(menuCard.Find("Close"),top-36);
            Place(menuNote.transform,top-94);
            Place(menuSearch.transform,top-161);
            for(int i=0;i<menuRows.Length;i++)
            {
                var b=menuRows[i];
                b.gameObject.SetActive(start+i<results.Count);
                if (!b.gameObject.activeSelf) continue;
                var option=options[results[start+i]];
                b.interactable=option.action!=null;
                ((RectTransform)b.transform).sizeDelta=new Vector2(width-(compact ? 18 : 52),44);
                b.image.color=corrections!=null && option.action==null ? Color.clear :
                    compact && option.name==activeChoice ? Active : compact ? Idle : FlightTheme.Control;
                var caption=Caption(b);
                caption.rectTransform.sizeDelta=new Vector2(width-(compact ? 46 : 88),42);
                caption.text=option.name;
                Place(b.transform,compact ? top-35-52*i : top-159-(search ? 61 : 0)-56*i);
            }
            foreach (var control in new[]{menuBack.transform,menuNext.transform,menuRange.transform})
            {
                control.gameObject.SetActive(pages);
                Place(control,-top+41);
            }
            menuBack.interactable=start>0;
            menuNext.interactable=start+menuRows.Length<results.Count;
            menuRange.text=results.Count==0 ? "No matches" : $"{start+1}-{Math.Min(results.Count,start+menuRows.Length)} of {results.Count}";
        }

        private void SelectScope(string key)
        {
            groupKey=key;
            query.SetTextWithoutNotify("");
            filter=pageIndex=0;
            flat=true;
            Changed();
        }

        private void ChooseScope()
        {
            options.Add(("All spacecraft",()=>SelectScope(null)));
            var primary=new HashSet<string>(all.Select(e=>e.Group));
            foreach (var pair in scopes.OrderByDescending(p=>primary.Contains(p.Key)).ThenBy(p=>p.Value))
                options.Add((pair.Value,()=>SelectScope(pair.Key)));
            OpenMenu("Fleet scope","Show every member of one constellation or plane.",options.Count>menuRows.Length);
        }

        private void ChooseFilter()
        {
            for(int i=0;i<Filters.Length;i++)
            {
                int index=i;
                options.Add((Filters[i],()=>{filter=index; if (index==6) tab=7; pageIndex=0;Changed();}));
            }
            OpenDropdown(filterLabel.GetComponentInParent<Button>(),Filters[filter]);
        }

        private void QuickFind()
        {
            foreach (var e in all.OrderBy(c=>c.Name,StringComparer.OrdinalIgnoreCase))
                options.Add(($"{e.Name}     /     {e.Slot}",()=>
                {
                    if (!e.Body) { Refresh(); return; }
                    if (!InScope(e)) groupKey=e.Group;
                    filter=0;
                    query.SetTextWithoutNotify("");
                    selectedId=e.Body.ScenarioId;
                    reveal=true;
                    Changed();
                }));
            OpenMenu("Quick find","Select to reveal the row and inspect it without moving the camera.",true);
        }

        private bool InScope(Entry e) => groupKey==null || e.Group==groupKey || (e.Member && e.Plane==groupKey);

        private bool FuelEditable(NBody body) => body && body.CanEditFlightConfiguration &&
            !body.MissionEngineLocked && Ctx.ManeuverNodeManager?.PlanUses(body)!=true;

        private void ChooseFuel()
        {
            // Freeze the exact target list while the operator reviews it, even at high warp.
            var targets=chosen.Count>0 ? all.Where(e=>chosen.Contains(e.Body)).Select(e=>e.Body).ToArray() :
                entries.Select(e=>e.Body).ToArray();
            string scope=chosen.Count>0 ? "Checked spacecraft, including hidden rows" : groupKey==null ? "All spacecraft" : scopes[groupKey];
            if (chosen.Count==0 && (filter!=0 || query.text.Trim().Length>0)) scope+="   /   filtered";
            int empty=targets.Count(b=>b && b.FuelMassKilograms==0);
            int locked=targets.Count(b=>!FuelEditable(b));
            foreach (bool unlimited in new[]{false,true})
            {
                int changes=targets.Count(b=>FuelEditable(b) && b.UnlimitedPropellant!=unlimited);
                string label=unlimited ? "Use unlimited fuel" : "Use finite fuel";
                string count=changes==1 ? "1 change" : $"{changes} changes";
                options.Add(($"{label}     /     {count}",changes==0 ? null : ()=>ApplyFuel(targets,unlimited)));
            }
            OpenMenu($"Batch fuel   /   {targets.Length} matched",scope+"\n"+
                $"All matching pages. {empty} empty, {locked} locked. Fuel mass stays unchanged.");
        }

        private void ApplyFuel(NBody[] targets,bool unlimited)
        {
            var live=new HashSet<NBody>(Ctx.BodyService.Bodies);
            int changed=0, skipped=0;
            foreach(var b in targets)
            {
                if (!b || !b.isActiveAndEnabled || !live.Contains(b)) { skipped++; continue; }
                if (b.UnlimitedPropellant==unlimited) continue;
                if (FuelEditable(b) && b.TrySetUnlimitedPropellant(unlimited))
                {
                    b.LogCommand(unlimited ? "Unlimited fuel" : "Finite fuel");
                    changed++;
                }
                else skipped++;
            }
            if (changed>0)
            {
                Ctx.Scenarios?.Modified();
                forecast.Stop();
                Ctx.TrajectoryRenderer?.RequestPredictionRefresh();
            }
            notice=$"{(unlimited ? "Unlimited" : "Finite")} fuel   /   {changed} changed, {skipped} skipped, {targets.Length-changed-skipped} already set. Fuel mass unchanged.";
            noticeUntil=Time.unscaledTime+6;
            Refresh();
        }

        private string notice;
        private float noticeUntil;
    }
}
