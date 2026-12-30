using System;
using System.Linq;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

internal sealed partial class GroundTrackMap
{
    private TransferPanel transferPanel;

    internal void TickTransfer(bool visible)
    {
        if (transferPanel==null)
        {
            if (ctx.Uplinks.Journal.Records.Count==0) return;
            transferPanel=new TransferPanel(this);
        }
        transferPanel.Tick(visible && !IsOpen && !FleetOpen && !Editing && !FlightCommunications && !FlightPickerOpen);
    }

    private sealed class TransferPanel
    {
        private readonly GroundTrackMap map;
        private readonly TransferProgress progress=new();
        private FleetOperation current;
        private RectTransform card, content, fill, viewButton;
        private TMP_Text title, toggle, percent, remaining, issues, outcome;
        private readonly TMP_Text[] counts=new TMP_Text[4];
        private float nextRefresh, hideAfter;
        private bool folded;
        private static readonly Color32 Cyan=FlightTheme.Accent, Green=new(107,241,195,255), Amber=FlightTheme.Amber;
        private const float Width=330;

        internal TransferPanel(GroundTrackMap map) => this.map=map;
        internal void Dispose()
        {
            if (card) UnityEngine.Object.Destroy(card.gameObject);
        }

        private void Build()
        {
            card=Box(map.root.parent,"Constellation transfer",0,0,Width,310);
            card.anchorMin=card.anchorMax=card.pivot=new Vector2(0,1);
            card.gameObject.AddComponent<Image>().color=FlightTheme.Surface;
            content=Box(card,"Transfer details",0,0,Width,310);
            content.anchorMin=content.anchorMax=content.pivot=new Vector2(.5f,1);

            TMP_Text Label(Transform parent,string value,float left,float y,float width,int size,bool right=false)
            {
                var text=Text(parent,value,left+width/2-Width/2,-y,width,size,
                    right ? TextAlignmentOptions.MidlineRight : TextAlignmentOptions.MidlineLeft);
                text.rectTransform.anchorMin=text.rectTransform.anchorMax=new Vector2(.5f,1);
                text.richText=false;
                return text;
            }
            TMP_Text Control(Transform parent,string caption,float left,float y,float w,float h,Action click)
            {
                var text=map.Button(caption,left+w/2-Width/2,-y,w,()=>click(),parent);
                var button=text.GetComponentInParent<Button>();
                var rect=(RectTransform)button.transform;
                rect.sizeDelta=new Vector2(w,h);
                rect.anchorMin=rect.anchorMax=new Vector2(.5f,1);
                button.navigation=new Navigation {mode=Navigation.Mode.None};
                button.image.color=FlightTheme.Active;
                text.fontSizeMax=18;
                return text;
            }
            title=Label(card,"",16,25,226,19);
            title.color=Cyan;
            toggle=Control(card,"Hide",250,25,65,32,()=>{ folded=!folded; Draw(); });
            var track=Box(card,"Slot progress",0,-52,298,5);
            track.anchorMin=track.anchorMax=new Vector2(.5f,1);
            track.gameObject.AddComponent<Image>().color=FlightTheme.Line;
            fill=Box(track,"In position",0,0,0,5);
            fill.anchorMin=fill.anchorMax=fill.pivot=new Vector2(0,.5f);
            fill.gameObject.AddComponent<Image>().color=Green;

            percent=Label(content,"",16,81,298,20);
            percent.color=Green;
            string[] labels={"Awaiting upload","Awaiting departure","Transferring","In position"};
            for(int i=0;i<labels.Length;i++)
            {
                float y=116+27*i;
                var label=Label(content,labels[i],16,y,221,18);
                if (i==3) outcome=label;
                counts[i]=Label(content,"",240,y,74,18,true);
            }
            issues=Label(content,"",16,224,298,17);
            issues.color=Amber;
            remaining=Label(content,"",16,250,298,17);
            viewButton=(RectTransform)Control(content,"View operation",16,288,298,38,OpenOperation).transform.parent;
        }

        private void OpenOperation()
        {
            if (current==null || !map.ctx.Uplinks.Journal.Records.Contains(current) ||
                map.ctx.TimeController.IsPlanningHeld || map.ctx.BodyRuntimeCoordinator.IsTrackedSpacecraftThrusting) return;
            card.gameObject.SetActive(false);
            map.OpenFleet();
            map.operations.OpenTransfer(current,progress.FirstIssue);
        }

        internal void Tick(bool visible)
        {
            float now=Time.unscaledTime;
            if (card && !visible) card.gameObject.SetActive(false);
            if (now<nextRefresh)
            {
                if (card && card.gameObject.activeSelf) Place();
                return;
            }
            nextRefresh=now+.25f;
            var history=map.ctx.Uplinks.Journal.Records;
            // Ignore unrelated commands. Prefer a transfer involving the tracked
            // spacecraft when more than one fleet is moving.
            string tracked=map.ctx.CameraTracker.CurrentBody?.ScenarioId;
            FleetOperation active=null;
            foreach(var op in history)
            {
                if (op.timing!=(int)FleetTiming.Formation || !op.results.Any(r=>r.Active)) continue;
                active??=op;
                if (tracked!=null && (tracked==op.reference || op.results.Any(r=>r.body==tracked || r.reference==tracked)))
                { active=op; break; }
            }
            if (active!=null)
            {
                current=active;
                hideAfter=0;
            }
            else if (current!=null)
            {
                if (hideAfter==0 && visible) hideAfter=now+12;
                if (!history.Contains(current) || hideAfter>0 && now>=hideAfter) current=null;
            }
            if (current==null || !visible)
            {
                if (card) card.gameObject.SetActive(false);
                return;
            }
            if (!card) Build();
            progress.Update(map.ctx,current);
            Draw();
            card.gameObject.SetActive(true);
        }

        private void Place()
        {
            const float margin=40, header=86, notificationBottom=195, gap=14;
            var corner=map.ctx.UIRoot ? map.ctx.UIRoot.FlightStackCorner() : new Vector2(0,float.PositiveInfinity);
            // Keep the warning strip and transient notifications clear even
            // if a tall stack forces the card out of the left column.
            var position=header+card.sizeDelta.y+gap<=corner.y
                ? new Vector2(margin,-header)
                : new Vector2(corner.x+gap,-notificationBottom-gap);
            if (card.anchoredPosition!=position) card.anchoredPosition=position;
        }

        private void Draw()
        {
            string group=current.results.FirstOrDefault(r=>r.state!=FleetState.Blocked)?.group;
            title.text=current.maintainSpacing ? folded ? $"Spacing    {progress.InPosition} / {progress.Total}" : "Station keeping" :
                folded ? $"Transfer    {progress.InPosition} / {progress.Total}" :
                string.IsNullOrEmpty(group) ? "Constellation transfer" : "Transfer    /    "+group;
            toggle.text=folded ? "Show" : "Hide";
            float fraction=(float)progress.InPosition/progress.Total;
            fill.sizeDelta=new Vector2(298*fraction,5);
            content.gameObject.SetActive(!folded);
            bool exceptions=progress.Attention>0;
            card.sizeDelta=new Vector2(Width,folded ? 65 : exceptions ? 322 : 295);
            Place();
            if (folded) return;
            outcome.text=current.maintainSpacing ? "Completed" : "In position";
            percent.text=$"{progress.Total} spacecraft    /    {100*progress.InPosition/progress.Total}% "+
                (current.maintainSpacing ? "complete" : "in position");
            counts[0].text=progress.Uploads.ToString();
            counts[1].text=progress.Departures.ToString();
            counts[2].text=progress.Transferring.ToString();
            counts[3].text=progress.InPosition.ToString();
            issues.text=exceptions ? $"Needs review    /    {progress.Attention}" : "";
            remaining.text=progress.Finished ? current.maintainSpacing ?
                exceptions ? "Station keeping ended" : "Station keeping complete" :
                exceptions ? "Transfer ended" : "All spacecraft in position" :
                progress.Uploads>0 ? map.ctx.GroundControl ? "ETA pending uploads" : "Uploads held in Sandbox" :
                progress.Planning>0 ? $"Planning onboard    /    {progress.Planning}" :
                double.IsFinite(progress.Remaining) ? "Time remaining    "+FleetClock(progress.Remaining) : "Checking schedule";
            remaining.rectTransform.anchoredPosition=new Vector2(0,exceptions ? -250 : -223);
            viewButton.anchoredPosition=new Vector2(0,exceptions ? -288 : -261);
        }
    }
}
