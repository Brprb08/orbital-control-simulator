using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using static FlightControls;

// The console and 3D burn editor share one popup. Selecting a row can open
// a new popup immediately, so release the previous choices before its action.
internal sealed class FleetMenu
{
    private readonly RectTransform board;
    private readonly Button close;
    private bool plainRows;
    private readonly RectTransform menuRoot, menuCard;
    private readonly TMP_Text menuTitle, menuNote, menuRange;
    private readonly TMP_InputField menuSearch;
    private readonly Button menuBack, menuNext;
    private readonly Button[] menuRows = new Button[8];
    private readonly List<(string name,Action action)> options = new();
    private readonly List<int> results = new();
    private int menuPage;
    private Button dropdownAnchor;
    private string activeChoice;

    internal bool Visible => menuRoot.gameObject.activeSelf;
    internal int Count => options.Count;
    internal bool HasPages => Count > menuRows.Length;
    internal string Note { set => menuNote.text = value; }

    internal void Add(string label, Action action) => options.Add((label, action));
    internal void Relabel(int index, string label) => options[index] = (label, options[index].action);

    internal void AddDirections(Action<BurnType> select)
    {
        foreach (BurnType direction in Enum.GetValues(typeof(BurnType)))
            Add(direction.ToDisplayName(), () => select(direction));
    }

    internal FleetMenu(RectTransform board, Action dismissMenu)
    {
        this.board = board;
        menuRoot=Box(board,"Fleet menu",0,0,6000,4000);
        var dismiss=menuRoot.gameObject.AddComponent<Button>();
        dismiss.targetGraphic=menuRoot.gameObject.AddComponent<Image>();
        dismiss.image.color=new Color32(1,8,16,174);
        dismiss.onClick.AddListener(() => dismissMenu());
        menuCard=Box(menuRoot,"Choices",0,0,664,684);
        menuCard.gameObject.AddComponent<Image>().color=FlightTheme.Surface;
        menuTitle=LeftLabel("",-306,0,480,24,menuCard);
        menuTitle.color=FlightTheme.Accent;

        Button Make(string name,float x,float width,Action action)
        {
            var b=MakeButton(name,x,0,width,()=>action(),menuCard).GetComponentInParent<Button>();
            b.image.color=FlightTheme.Control;
            b.navigation=new Navigation {mode=Navigation.Mode.None};
            ((RectTransform)b.transform).sizeDelta=new Vector2(width,44);
            return b;
        }
        close = Make("Close",252,104,dismissMenu);
        menuNote=LeftLabel("",-306,0,612,18,menuCard);
        menuNote.color=FlightTheme.Muted;
        menuNote.textWrappingMode=TextWrappingModes.Normal;
        menuNote.rectTransform.sizeDelta=new Vector2(612,55);
        menuNote.lineSpacing=7;
        var field=Box(menuCard,"Find spacecraft",0,0,612,46);
        var bg=field.gameObject.AddComponent<Image>();
        bg.color=FlightTheme.Control;
        var area=Box(field,"Viewport",0,0,588,44);
        area.gameObject.AddComponent<RectMask2D>();
        var input=LeftLabel("",-294,0,588,20,area);
        input.enableAutoSizing=false;
        input.fontSize=20;
        input.overflowMode=TextOverflowModes.Overflow;
        menuSearch=CreateInput(field,area,bg,input);
        menuSearch.characterLimit=128;
        menuSearch.placeholder=LeftLabel("Search all spacecraft by name or slot",-294,0,588,19,area);
        menuSearch.onValueChanged.AddListener(FilterMenu);
        for(int i=0;i<menuRows.Length;i++)
        {
            int slot=i;
            var row=menuRows[i]=Make("Choice",0,612,()=>
            {
                int index=menuPage*menuRows.Length+slot;
                if (index>=results.Count) return;
                var choose=options[results[index]].action;
                Clear();
                choose();
            });
            var t=Caption(row);
            t.richText=false;
            t.alignment=TextAlignmentOptions.MidlineLeft;
            t.rectTransform.sizeDelta=new Vector2(576,42);
        }
        menuBack=Make("Back",-232,148,()=>{menuPage--; Refresh();});
        menuNext=Make("More",232,148,()=>{menuPage++; Refresh();});
        menuRange=LeftLabel("",-60,0,180,18,menuCard);
        menuRoot.gameObject.SetActive(false);
    }

    internal void Clear()
    {
        menuRoot.gameObject.SetActive(false);
        if (menuRoot.parent!=board) menuRoot.SetParent(board,false);
        dropdownAnchor=null;
        activeChoice=null;
        EventSystem.current?.SetSelectedGameObject(null);
        options.Clear();
        results.Clear();
    }

    // Short toolbar lists open under the control. Searches and confirmations use the full card.
    internal void Dropdown(Button anchor, string selected = null, RectTransform above = null)
    {
        if (above) menuRoot.SetParent(above, false);
        dropdownAnchor=anchor;
        activeChoice=selected;
        Show("", "");
    }

    internal void Show(string caption, string note, string searchPrompt = null, bool plainRows = false)
    {
        this.plainRows = plainRows;
        menuTitle.text = caption;
        menuNote.text = note;
        menuRoot.SetAsLastSibling();
        menuRoot.gameObject.SetActive(true);
        menuSearch.gameObject.SetActive(searchPrompt != null);
        if (searchPrompt != null) ((TMP_Text)menuSearch.placeholder).text = searchPrompt;
        menuSearch.SetTextWithoutNotify("");
        FilterMenu("");
        if (searchPrompt != null) menuSearch.ActivateInputField();
    }

    private void FilterMenu(string text)
    {
        results.Clear();
        menuPage=0;
        string term=text.Trim();
        for (int i=0;i<options.Count;i++)
            if (options[i].name.IndexOf(term,StringComparison.OrdinalIgnoreCase)>=0) results.Add(i);
        Refresh();
    }

    internal void Refresh()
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
        close.gameObject.SetActive(!compact);
        menuRoot.GetComponent<Image>().color=new Color32(1,8,16,compact ? (byte)90 : (byte)174);
        if (compact)
        {
            var anchor=(RectTransform)dropdownAnchor.transform;
            float x=anchor.anchoredPosition.x+(width-anchor.sizeDelta.x)/2;
            float halfWidth = board.sizeDelta.x * .5f - 28;
            float direction = menuRoot.parent == board ? -1 : 1;
            menuCard.anchoredPosition = new Vector2(Mathf.Clamp(x, -halfWidth + width / 2, halfWidth - width / 2),
                anchor.anchoredPosition.y + direction * (anchor.sizeDelta.y / 2 + 8 + height / 2));
        }
        else menuCard.anchoredPosition=new Vector2(-274,Math.Max(287-height/2,-42));
        float top=height/2;
        void Place(Transform element,float y)
        {
            var rect=(RectTransform)element;
            rect.anchoredPosition=new Vector2(rect.anchoredPosition.x,y);
        }
        Place(menuTitle.transform,top-36);
        Place(close.transform,top-36);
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
            b.image.color=plainRows && option.action==null ? Color.clear :
                compact && option.name==activeChoice ? FlightTheme.Primary : FlightTheme.Control;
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
}
