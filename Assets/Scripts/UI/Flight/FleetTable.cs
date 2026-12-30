using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.UI;

internal sealed partial class GroundTrackMap
{
    private sealed partial class FleetOperations
    {
        private sealed class Entry
        {
            internal NBody Body;
            internal StationContact Link;
            internal GroundUplinks.Ticket Upload;
            internal ConstellationMember Member;
            internal AttitudeController Attitude;
            internal ManeuverNode Node;
            internal string Name, Group, Plane;
            internal readonly Item Row;
            private string groupId;
            private int planeIndex;

            internal Entry(NBody body)
            {
                Body = body;
                Attitude = body.GetComponent<AttitudeController>();
                Member = body.GetComponent<ConstellationMember>();
                Row = new Item { Craft = this };
            }

            // Fetch the native name once per refresh. Sorting can compare a row many times.
            internal void RefreshIdentity()
            {
                Name = Body.name;
                if (!Member)
                {
                    Group = "solo";
                    Plane = null;
                    return;
                }
                if (Plane != null && groupId == Member.constellationId && planeIndex == Member.planeIndex) return;
                groupId = Member.constellationId;
                planeIndex = Member.planeIndex;
                Group = "g:" + groupId;
                Plane = Group + ":" + planeIndex;
            }
            internal string Mode => Attitude ? Attitude.mode.ToDisplayName() : "-";
            internal double Fraction => Body.FuelReferenceKg>0 ? Body.FuelMassKilograms/Body.FuelReferenceKg : 0;
            internal string Fuel => Body.UnlimitedPropellant ? "Unlimited" : $"{Fraction*100:0}%   {Body.FuelMassKilograms:N1} kg";
            internal string Reserve => Body.UnlimitedPropellant ? "Unlimited" : $"{Body.AvailableDeltaVMetersPerSecond:N1} m/s";
            internal string FuelDetail => Body.UnlimitedPropellant ? "Unlimited" : $"{Fraction*100:0.#}%   {Body.FuelMassKilograms:N2} kg";
            internal string Station => Link.Site>0 ? $"GS{Link.Site:00} linked" : "Offline";
            internal string Engine => Body.isThrusting ? "Firing" : Body.HasUsableThrust ? "Ready" : "Unavailable";
            internal string Slot => Member ? $"{Member.constellationName}   /   P{Member.planeIndex+1:00}-{Member.slotIndex+1:00}" : "Independent";
        }

        private sealed class Item
        {
            internal int Scheduled;
            internal string Key, Name;
            internal Entry Craft;
            internal int Depth, Total, Online, Finite;
            internal double Fuel, Reference;
        }

        private readonly HashSet<string> expanded = new();
        private readonly List<Entry> entries = new();
        private readonly List<Item> items = new();
        private readonly Dictionary<NBody,Entry> cache = new();
        private int cacheVersion = -1, layoutVersion = -1;
        private int pageIndex, tab, filter, sort;
        private bool flat, descending, reveal;
        private string selectedId;
        private Entry current;
        private double now;
        private static readonly string[][] Headers = {
            new[]{"Spacecraft","Contact","Fuel","","Next burn"},
            new[]{"Spacecraft","Fuel","Delta-v","Thrust","Engine"},
            new[]{"Spacecraft","Best station","Elevation","Slant range","Next change"},
            new[]{"Spacecraft","Apogee","Perigee","Inclination","Period"},
            new[]{"Spacecraft","Pointing","Response","Slew limit","Roll hold"},
            new[]{"Spacecraft","Plan","Next burn","Duration","Direction"},
            new[]{"Spacecraft","Now      +15"," +30"," +45"," +60        +75      +90"},
            new[]{"Spacecraft","Command","Delivery","Station","Time left / end"}
        };

        internal ScenarioData.FleetView Capture() => new()
        {
            body=selectedId, groupKey=groupKey, search=query.text, page=pageIndex, tab=tab, filter=filter, sort=sort, descending=descending,
            flat=flat, expanded=expanded.ToArray()
        };

        internal void Restore(ScenarioData.FleetView state)
        {
            CloseActivity();
            expanded.Clear();
            expanded.Add("solo");
            flat=true;
            if (state == null) return;
            groupKey=state.groupKey;
            selectedId=state.body;
            query.SetTextWithoutNotify(state.search?.Length<=128 ? state.search : "");
            pageIndex=Math.Max(0,state.page);
            tab=Math.Clamp(state.tab,0,Views.Length-1);
            filter=Math.Clamp(state.filter,0,Filters.Length-1);
            sort=Math.Clamp(state.sort,0,3);
            descending=state.descending;
            flat=state.flat;
            expanded.Clear();
            if (state.expanded!=null)
                foreach(var key in state.expanded.Take(2*SimulationLimits.MaxSatellites+1))
                    if (!string.IsNullOrEmpty(key) && key.Length<=128) expanded.Add(key);
        }

        private void Reset()
        {
            filter=sort=pageIndex=0;
            descending=false;
            groupKey=null;
            flat=true;
            expanded.Clear();
            expanded.Add("solo");
            query.SetTextWithoutNotify("");
            Changed();
        }


        private bool ShowAltitude => tab==0 && map.Stations.Count==0;
        private double AltitudeKm(Entry e)
        {
            var central=Ctx.BodyService.CentralBody;
            return (Unity.Mathematics.math.distance(e.Body.state.position,central.state.position)-central.radius)*
                SimulationUnits.KilometersPerUnit;
        }

        private int ColumnKey(int col)
        {
            if (col==0) return 0;
            if (col==1 && (tab==0 || tab==2)) return 1;
            if (tab==0 && col==2 || tab==1 && col==1) return 2;
            if (tab==1 && col==2) return 3;
            return -1;
        }

        private void Sort(int col)
        {
            int key=ColumnKey(col);
            if (key<0) return;
            descending=sort==key && !descending;
            sort=key;
            flat=true;
            pageIndex=0;
            Changed();
        }

        private int Compare(Entry a, Entry b)
        {
            int order=sort switch
            {
                1 when ShowAltitude=>AltitudeKm(a).CompareTo(AltitudeKm(b)),
                1=>a.Link.Site.CompareTo(b.Link.Site),
                2=>(a.Body.UnlimitedPropellant ? double.PositiveInfinity : tab==0 ? a.Fraction : a.Body.FuelMassKilograms)
                    .CompareTo(b.Body.UnlimitedPropellant ? double.PositiveInfinity : tab==0 ? b.Fraction : b.Body.FuelMassKilograms),
                3=>a.Body.AvailableDeltaVMetersPerSecond.CompareTo(b.Body.AvailableDeltaVMetersPerSecond),
                _=>0
            };
            if (order==0) order=StringComparer.OrdinalIgnoreCase.Compare(a.Name,b.Name);
            if (order==0) order=string.CompareOrdinal(a.Body.ScenarioId,b.Body.ScenarioId);
            return descending ? -order : order;
        }

        private void BuildList()
        {
            int layout = Ctx.ConstellationRegistry ? Ctx.ConstellationRegistry.LayoutVersion : 0;
            if (cacheVersion != Ctx.BodyService.MembershipVersion || layoutVersion != layout)
            {
                layoutVersion = layout;
                cache.Clear();
                cacheVersion = Ctx.BodyService.MembershipVersion;
            }
            all.Clear();
            scopes.Clear();
            entries.Clear();
            items.Clear();
            int total=0, online=0, empty=0, firing=0;
            var manager=Ctx.ManeuverNodeManager;
            string term=query.text.Trim();
            foreach (var b in Ctx.BodyService.Bodies)
            {
                if (!b || !b.isActiveAndEnabled || b.isReferenceOrbit || !b.CompareTag("Satellite")) continue;
                if (!cache.TryGetValue(b,out var e))
                {
                    e = new Entry(b);
                    if (e.Member && string.IsNullOrEmpty(e.Member.constellationId)) e.Member = null;
                    cache.Add(b, e);
                }
                e.RefreshIdentity();
                e.Upload=null;
                all.Add(e);
                if (!scopes.ContainsKey(e.Group)) scopes.Add(e.Group,e.Member ? e.Member.constellationName : "Independent");
                if (e.Member && !scopes.ContainsKey(e.Plane))
                    scopes.Add(e.Plane,$"{e.Member.constellationName}   /   Plane {e.Member.planeIndex+1:00}");
            }
            if (groupKey!=null && !scopes.ContainsKey(groupKey))
            {
                groupKey=null;
                notice="The selected group is no longer available. Showing all spacecraft.";
                noticeUntil=Time.unscaledTime+6;
            }
            foreach (var ticket in Ctx.Uplinks.Pending)
                if (ticket.Body && cache.TryGetValue(ticket.Body,out var owner)) owner.Upload??=ticket;
            scopeLabel.text=groupKey==null ? "All spacecraft" : scopes[groupKey];
            foreach (var e in all)
            {
                var b=e.Body;
                e.Link=map.Contact(b);
                e.Node=manager ? manager.NextFor(b) : b.NextCommand;
                if (!InScope(e)) continue;
                total++;
                if (b.isThrusting) firing++;
                if (e.Link.Site>0) online++;
                if (!b.UnlimitedPropellant && b.FuelMassKilograms<=0) empty++;
                if (filter==1 && e.Link.Site==0 || filter==2 && e.Link.Site>0 ||
                    filter==3 && b.UnlimitedPropellant || filter==4 && e.Node==null || filter==5 && e.Upload==null ||
                    filter==6 && Ctx.Uplinks.LastReport(b.ScenarioId)?.Missed!=true) continue;
                if (term.Length>0 && e.Name.IndexOf(term,StringComparison.OrdinalIgnoreCase)<0 &&
                    e.Slot.IndexOf(term,StringComparison.OrdinalIgnoreCase)<0) continue;
                entries.Add(e);
            }
            string contact=map.Stations.Count==0 ? "No stations" : $"{online} linked";
            string control=Ctx.RequireUplink ? "Ground control" : Ctx.IsMission ? "Direct control" : "Sandbox";
            bool alert=Ctx.UIRoot?.ApproachPending==true;
            summary.color=alert ? FlightTheme.Amber : Muted;
            summary.text=$"{total} spacecraft     /     {contact}\n"+
                (alert ? "Close approach   [F]" :
                    control+(empty>0 ? $"     /     {empty} empty" : "")+(firing>0 ? $"     /     {firing} firing" : ""));
            if (flat) entries.Sort(Compare);
            else entries.Sort((a,b)=>
            {
                int group=string.CompareOrdinal(a.Group,b.Group);
                if (group!=0) return group;
                if (!a.Member) return string.CompareOrdinal(a.Name,b.Name);
                int plane=a.Member.planeIndex.CompareTo(b.Member.planeIndex);
                return plane!=0 ? plane : a.Member.slotIndex.CompareTo(b.Member.slotIndex);
            });
            current=entries.Find(e=>e.Body.ScenarioId==selectedId) ?? entries.FirstOrDefault();
            if (current!=null) selectedId=current.Body.ScenarioId;
            if (current!=null && reveal)
            {
                expanded.Add(current.Group);
                if (current.Member) expanded.Add(current.Plane);
            }
            bool expandAll=term.Length>0;
            Item groupRow=null, planeRow=null;
            foreach (var e in entries)
            {
                if (!flat)
                {
                    if (groupRow?.Key!=e.Group)
                    {
                        groupRow=new Item {Key=e.Group, Name=e.Member ? e.Member.constellationName : "Independent"};
                        items.Add(groupRow);
                        planeRow=null;
                    }
                    Count(groupRow,e);
                    if (!expandAll && !expanded.Contains(groupRow.Key)) continue;
                    if (e.Member)
                    {
                        if (planeRow?.Key!=e.Plane)
                        {
                            planeRow=new Item {Key=e.Plane,Name=$"Plane {e.Member.planeIndex+1:00}",Depth=1};
                            items.Add(planeRow);
                        }
                        Count(planeRow,e);
                        if (!expandAll && !expanded.Contains(planeRow.Key)) continue;
                    }
                }
                if (reveal && e==current) pageIndex=items.Count/rows.Length;
                e.Row.Depth = flat ? 0 : e.Member ? 2 : 1;
                items.Add(e.Row);
            }
            reveal=false;
            pageIndex=Math.Clamp(pageIndex,0,Math.Max(0,(items.Count-1)/rows.Length));
        }

        private static void Count(Item item, Entry e)
        {
            item.Total++;
            if (e.Node!=null) item.Scheduled++;
            if (e.Link.Site>0) item.Online++;
            if (e.Body.UnlimitedPropellant) return;
            item.Finite++;
            item.Fuel+=e.Body.FuelMassKilograms;
            item.Reference+=e.Body.FuelReferenceKg;
        }

        private void TurnPage(int offset)
        {
            pageIndex=Math.Clamp(pageIndex+offset,0,Math.Max(0,(items.Count-1)/rows.Length));
            var first=items.Skip(pageIndex*rows.Length).Take(rows.Length).FirstOrDefault(i=>i.Craft!=null);
            if (first!=null) selectedId=first.Craft.Body.ScenarioId;
            Changed();
        }

        private void PickRow(int index)
        {
            int i=pageIndex*rows.Length+index;
            if (i>=items.Count) return;
            var item=items[i];
            if (item.Craft!=null) selectedId=item.Craft.Body.ScenarioId;
            else if (!expanded.Add(item.Key)) expanded.Remove(item.Key);
            Changed();
        }

        private void Step(int offset)
        {
            if (entries.Count<2) return;
            int index=(entries.IndexOf(current)+offset+entries.Count)%entries.Count;
            selectedId=entries[index].Body.ScenarioId;
            reveal=true;
            Changed();
        }

        private IEnumerable<NBody> VisibleBodies()
        {
            if (current!=null) yield return current.Body;
            for (int i=pageIndex*rows.Length;i<Math.Min(items.Count,(pageIndex+1)*rows.Length);i++)
                if (items[i].Craft!=null) yield return items[i].Craft.Body;
        }

        private string Transition(Entry e) => map.Stations.Count==0 ? "No stations" :
            FormatContactTransition(forecast.Get(e.Body),now,e.Link.Site>0);
        private string NextBurn(Entry e) => e.Node==null ? "-" : e.Node.burnTime<=now ? "Active" : FleetClock(e.Node.burnTime-now);
        private string Plan(Entry e) => e.Node==null ? "-" :
            Ctx.ManeuverNodeManager.HasRendezvousPlan && Ctx.ManeuverNodeManager.CurrentNode==e.Node ?
            $"Rendezvous ({Ctx.ManeuverNodeManager.RendezvousBurnsRemaining})" :
            $"Queued ({Ctx.ManeuverNodeManager.CountFor(e.Body)})";

        private string[] Orbit(Entry e)
        {
            var orbit=OrbitalCalculations.TryParams(e.Body,Ctx.BodyService);
            string Alt(double radius) => radius>0 && double.IsFinite(radius) ?
                $"{OrbitalCalculations.RadialAltitudeKm(radius,Ctx.BodyService.CentralBody.radius):N1} km" : "-";
            return orbit.isValid ? new[]{Alt(orbit.apogeeRadius),Alt(orbit.perigeeRadius),$"{orbit.inclination:F2}°",
                orbit.orbitalPeriod>0 ? FleetClock(orbit.orbitalPeriod) : "-"} : new[]{"-","-","-","-"};
        }

        private string OverviewBurn(Entry e)
        {
            if (e.Node!=null) return NextBurn(e);
            if (Ctx.Maintenance.Busy(e.Body)) return "Planning";
            return Ctx.Uplinks.Pending.Any(t=>t.Body==e.Body && t.Action==FleetCommand.Kind.Burn) ? "In outbox" : "-";
        }

        private string[] Values(Entry e)
        {
            var b=e.Body;
            var a=e.Attitude;
            return tab switch
            {
                7=>UploadCells(e),
                1=>new[]{e.Fuel,e.Reserve,$"{b.EffectiveThrustNewtons:G6} N",e.Engine},
                2=>new[]{e.Station,e.Link.Site>0 ? $"{e.Link.Elevation:F1}°" : "-",
                    e.Link.Site>0 ? $"{e.Link.Range:N1} km" : "-",Transition(e)},
                3=>Orbit(e),
                4=>new[]{e.Mode,!a ? "-" : a.snapAttitude ? "Instant" : "Slew",
                    a ? $"{a.maxSlewRateDegPerSec:F1}°/s" : "-",a ? $"{a.rollHold:P0}" : "-"},
                5=>new[]{Plan(e),NextBurn(e),e.Node==null ? "-" : $"{e.Node.duration:F2} s",
                    e.Node==null ? "-" : e.Node.usesVectorDirection ? "Vector" : e.Node.burnType.ToString()},
                _=>new[]{ShowAltitude ? $"{AltitudeKm(e):N1} km" : e.Link.Site>0 ? $"GS{e.Link.Site:00}" : "Offline",
                    b.UnlimitedPropellant ? "Unlimited" : $"{e.Fraction*100:0}%", "",OverviewBurn(e)}
            };
        }

        private void RenderRow(Row row, Item item, int index)
        {
            row.Button.gameObject.SetActive(item!=null);
            row.Check.gameObject.SetActive(item!=null);
            if (item==null) return;
            DrawSelection(row,item);
            var e=item.Craft;
            bool graph=e!=null && tab==6;
            row.Timeline.gameObject.SetActive(graph);
            bool gauge=tab==0 && (e!=null ? !e.Body.UnlimitedPropellant : item.Finite>0);
            row.FuelBar.gameObject.SetActive(gauge);
            if (gauge)
            {
                // The group gauge covers only spacecraft with finite tanks.
                float fill=Mathf.Clamp01((float)(e!=null ? e.Fraction : item.Reference>0 ? item.Fuel/item.Reference : 0));
                row.FuelLevel.rectTransform.sizeDelta=new Vector2(90*fill,6);
                row.FuelLevel.color=fill<.1f ? Coral : fill<.25f ? Amber : new Color32(87,167,194,255);
            }
            row.Button.image.color=e==null ? Idle : e==current ? FlightTheme.Active :
                FlightTheme.Surface;
            string indent=new string(' ',item.Depth*4);
            row.Cells[0].color=e==null ? Accent : e.Body.RecentImpulse ? new Color32(255,184,72,255) : Color.white;
            row.Cells[0].text=indent+(e!=null ? e.Name :
                $"{(expanded.Contains(item.Key) || query.text.Trim().Length>0 ? "- " : "+ ")} {item.Name}  ({item.Total})");
            string[] values=graph ? null : e!=null ? Values(e) : new[]{
                $"{item.Online}/{item.Total} linked",
                item.Finite==0 ? "Unlimited" : $"{(item.Reference>0 ? item.Fuel/item.Reference : 0):P0}   {item.Fuel:N1} kg",
                item.Finite==0 ? "" : $"{item.Finite} finite", item.Total==item.Finite ? "" : $"{item.Total-item.Finite} unlimited"};
            if (tab==0 && e==null)
            {
                if (ShowAltitude) values[0]="";
                values[1]=!gauge ? "Unlimited" : $"{(item.Reference>0 ? item.Fuel/item.Reference*100 : 0):0}%";
                if (item.Finite>0 && item.Finite!=item.Total) values[1]="Mixed";
                values[3]=item.Scheduled>0 ? $"{item.Scheduled} scheduled" : "-";
            }
            for (int j=1;j<5;j++)
            {
                var t=row.Cells[j];
                bool show=!graph && (tab!=0 || j!=3);
                t.gameObject.SetActive(show);
                if (!show) continue;
                t.text=values[j-1];
                t.color=e==null ? Muted : tab==7 && j==2 ? DeliveryColor(e) : j==1 && (tab==0 || tab==2) ?
                    map.Stations.Count==0 ? Muted : e.Link.Site>0 ? Green : new Color32(255,132,132,255) :
                    j==ColumnFuel && !e.Body.UnlimitedPropellant && e.Body.FuelMassKilograms<=0 ?
                    new Color32(255,168,106,255) : tab==0 && (j==2 && !gauge || j==4 && e.Node==null) ? Muted : FlightTheme.Ink;
            }
            if (graph)
            {
                var t=Ctx.GroundControl ? e.Upload : null;
                var strip=forecast.Get(e.Body);
                double window=t==null ? -1 : e.Link.Site>0 ? 0 : (strip?.NextWindow(now) ?? double.PositiveInfinity)-now;
                row.Timeline.Set(strip,now,e.Node==null ? -1 : e.Node.burnTime-now,
                    t==null ? -1 : t.Data.deadline-now,t?.Data.station>0,window);
            }
        }

        private Color DeliveryColor(Entry e)
        {
            if (filter!=6 && e.Upload!=null) return Amber;
            var last=Ctx.Uplinks.LastReport(e.Body.ScenarioId);
            return last?.Missed==true ? Coral : last?.state==FleetState.Onboard ? Green : Muted;
        }

        private int ColumnFuel => tab==0 ? 2 : tab==1 ? 1 : -1;

        private static readonly Unity.Profiling.ProfilerMarker RefreshMarker = new("Orbit.Fleet.Refresh");
        private void Refresh()
        {
            using var sample = RefreshMarker.Auto();
            refresh=Time.unscaledTime+.25f;
            now=Ctx.BodyRuntimeCoordinator.SimulationTimeSeconds;
            BuildList();
            groundLog.gameObject.SetActive(Ctx.GroundControl || Ctx.Uplinks.Pending.Count>0 || Ctx.Uplinks.HasReports || tab==7);
            if (!activity.gameObject.activeSelf)
                forecast.Update(VisibleBodies(),now,tab==7 && filter!=6 && current!=null &&
                    current.Link.Site==0 && current.Upload!=null ? current.Body.ScenarioId : null);
            RefreshClock();
            if (activity.gameObject.activeSelf)
            {
                DrawActivity();
                return;
            }
            filterLabel.text=Filters[filter];
            filterLabel.color=filter==0 ? FlightTheme.Ink : Accent;
            viewLabel.text="View   /   "+Views[tab];
            for(int i=0;i<5;i++)
            {
                int key=ColumnKey(i);
                bool sorted=key>=0 && flat && sort==key;
                string name=ShowAltitude && i==1 ? "Altitude" : Headers[tab][i];
                headings[i].text=name+(sorted ? descending ? "   (desc)" : "   (asc)" : "");
                headings[i].color=sorted ? Accent : Muted;
                var header=headerButtons[i];
                header.gameObject.SetActive((tab!=6 || i==0) && (tab!=0 || i!=3));
                header.interactable=key>=0;
            }
            axis.gameObject.SetActive(tab==6);
            int start=pageIndex*rows.Length;
            for(int i=0;i<rows.Length;i++)
                RenderRow(rows[i],start+i<items.Count ? items[start+i] : null,i);
            back.gameObject.SetActive(items.Count>rows.Length);
            forward.gameObject.SetActive(items.Count>rows.Length);
            back.interactable=start>0;
            forward.interactable=start+rows.Length<items.Count;
            counter.gameObject.SetActive(items.Count==0 || items.Count>rows.Length);
            counter.text=items.Count==0 ? "No matches" :
                $"{start+1}-{Math.Min(start+rows.Length,items.Count)} of {items.Count}";
            hint.text=tab==6 ? "Green shows contact. Amber marks the next burn. The 90-minute forecast assumes no further burns." :
                tab==2 ? "AOS means contact begins. LOS means contact ends. Forecasts assume no further burns." : "";
            if (tab==1) hint.text="Fuel shows how much of the starting load remains. More tools > Batch fuel switches between finite and unlimited.";
            if (tab==7) hint.text=filter==6 ? "Last result per spacecraft. Ground recorded no acknowledgement. Open History for earlier orders." :
                filter==5 ? "Pending orders can still arrive. Pass times assume no further burns. Check Ground log for missed uploads." :
                Ctx.Uplinks.Progress() ?? "Ground log shows the first pending order or last result. Passes are coast estimates. Only an acknowledgement confirms delivery.";
            if (tab==6 && Ctx.Uplinks.Active) hint.text="Green contact   /   Blue upload (pale = possible pass)   /   Pink deadline   /   Amber onboard burn   /   90 min coast estimate";
            if (tab==5) hint.text="Click a satellite to see its full burn queue. Choose command to schedule another maneuver.";
            if (Time.unscaledTime<noticeUntil) hint.text=notice;
            RenderInspector();
            DrawSpacingStatus();
            UpdateSelection();
            hint.gameObject.SetActive(!selectedCount.gameObject.activeSelf && hint.text.Length>0);
        }

        private void RenderInspector()
        {
            var e=current;
            bool showArrows=!confirmRules && entries.Count>1;
            previous.gameObject.SetActive(showArrows);
            next.gameObject.SetActive(showArrows);
            title.rectTransform.sizeDelta=new Vector2(showArrows ? 320 : 448,70);
            title.rectTransform.anchoredPosition=new Vector2(showArrows ? 470 : 534,234);

            track.gameObject.SetActive(confirmRules || e!=null);
            locate.gameObject.SetActive(confirmRules || e!=null);
            track.interactable=confirmRules || !PlanLocked && e!=null && !Ctx.BodyRuntimeCoordinator.IsTrackedSpacecraftThrusting;
            locate.interactable=confirmRules || e!=null;
            Caption(track).text=confirmRules ? "Apply preset" : PlanLocked ? "Tracking locked by plan" : "Track satellite";
            Caption(locate).text=confirmRules ? "Cancel" : "Ground Track";
            details.lineSpacing=confirmRules ? 12 : tab is 5 or 7 ? 4 : tab==0 ? 98 : 20;
            details.textWrappingMode=confirmRules || tab==7 ? TMPro.TextWrappingModes.Normal : TMPro.TextWrappingModes.NoWrap;
            if (confirmRules)
            {
                title.text=Ctx.RequireUplink ? "Switch to Sandbox?" : "Switch to Ground control?";
                subtitle.text="Scenario-wide command rules";
                details.text=Ctx.RequireUplink ?
                    "Sandbox applies new commands immediately.\n\nPending uploads stay in the outbox. Their deadlines still apply, and onboard burns continue." :
                    "Fleet commands need six seconds of station contact to upload. Manual thrust needs a live link.\n\nFlexible burns can wait for delivery. Fixed burns expire at ignition. Once onboard, burns run even if contact drops.\n\nOpen Activity to check delivery and execution.";
                return;
            }
            title.text=e?.Name ?? "No matching spacecraft";
            subtitle.text=e==null ? "Adjust the filters or reset the view" : e.Member ?
                $"{e.Member.constellationName}     /     Plane {e.Member.planeIndex+1}     /     Slot {e.Member.slotIndex+1}" : "Independent spacecraft";
            if (e==null)
            {
                details.text="";
                if (tab==7 && filter is 5 or 6)
                {
                    title.text=filter==5 ? "No pending uploads" : "No missed uploads";
                    subtitle.text="Within the current fleet filters";
                    details.text=filter==5 ? "Open Ground log to check for missed uploads." : "Open Ground log to check pending orders.";
                }
                return;
            }
            if (tab==7) { DrawUploads(e); return; }
            if (tab==5)
            {
                details.text=Cyan+"BURN QUEUE</color>    "+Plan(e)+"\n";
                int index=0;
                if (Ctx.ManeuverNodeManager)
                    foreach (var burn in Ctx.ManeuverNodeManager.OrdersFor(e.Body))
                    {
                        if (index==4) { details.text+="\nSee Flight plan for remaining burns."; break; }
                        string direction=burn.usesVectorDirection ? "Vector" : burn.burnType.ToDisplayName();
                        string countdown=burn.burnTime<=now ? "Active" : "In "+FleetClock(burn.burnTime-now);
                        details.text+=$"\n{++index}.  {direction}<pos=49%>{Cyan}{countdown}</color>\nT+{burn.burnTime:F2} s<pos=49%>{burn.duration:F3} s duration\n";
                    }
                if (index==0) details.text+="\nNo scheduled burns.";
                return;
            }
            string Section(string name) => Cyan+name+"</color>\n";
            string Line(string key,string value) => key+"<pos=45%>"+value+"\n";
            var b=e.Body;
            string network=Section("CONTACT")+Line("Station",e.Station)+Line("Next change",Transition(e));
            string plan=Section("FLIGHT PLAN")+Line("Schedule",Plan(e))+Line("Next burn",NextBurn(e));
            if (tab==3)
            {
                var orbit=Orbit(e);
                details.text=Section("ORBIT")+Line("Apogee",orbit[0])+Line("Perigee",orbit[1])+
                    Line("Inclination",orbit[2])+Line("Period",orbit[3])+"\n"+plan;
            }
            else if (tab==1)
                details.text=Section("PROPELLANT")+Line("Fuel left",e.FuelDetail)+
                    Line("Starting fuel",b.UnlimitedPropellant ? "Unlimited" : $"{b.FuelReferenceKg:N2} kg")+Line("Delta-v",e.Reserve)+
                    "\n"+Section("ENGINE")+Line("State",e.Engine)+Line("Thrust",$"{b.EffectiveThrustNewtons:G6} N")+
                    Line("Specific impulse",$"{b.SpecificImpulseSeconds:N1} s")+Line("Multiplier",$"{b.ThrustScale:G4}x");
            else if (tab==4)
            {
                var attitude=Values(e);
                details.text=Section("ATTITUDE")+Line("Pointing",e.Mode)+Line("Response",attitude[1])+
                    Line("Slew limit",attitude[2])+Line("Roll hold",attitude[3])+"\n"+plan;
            }
            else if (tab is 2 or 6)
                details.text=network+Line("Elevation",e.Link.Site>0 ? $"{e.Link.Elevation:F1}°" : "-")+
                    Line("Slant range",e.Link.Site>0 ? $"{e.Link.Range:N1} km" : "-")+"\n"+
                    Section("COMMANDS")+Line("Delivery",UploadCells(e)[1])+Line("Next burn",NextBurn(e));
            else
            {
                string change=Transition(e);
                if (change.StartsWith("LOS  ") || change.StartsWith("AOS  ")) change=change.Substring(5);
                details.text=Line("Contact",map.Stations.Count==0 ? "No stations" : e.Station)+
                    (map.Stations.Count==0 ? "" : Line(e.Link.Site>0 ? "Link ends in" : "Next pass in",change))+
                    Line("Propellant",b.UnlimitedPropellant ? "Unlimited" : $"{b.FuelMassKilograms:N1} kg")+
                    (b.UnlimitedPropellant ? "" : Line("Delta-v",e.Reserve))+Line("Pointing",e.Mode)+Line("Next burn",OverviewBurn(e));
            }
        }
    }
}
