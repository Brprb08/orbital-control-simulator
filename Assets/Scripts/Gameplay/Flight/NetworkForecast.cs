using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Unity.Mathematics;
using Site=ScenarioData.Site;

// Compare two networks over identical coast samples. A coverage sample counts a
// spacecraft once even when several antennas can see it. No scene objects on workers.
internal static class NetworkForecast
{
    internal const int UploadSeconds=(int)GroundUplinks.Seconds;
    internal const int HorizonSeconds=24*60*60;
    // Use the same grid for contact and test orders so an upload cannot
    // appear to arrive before the forecast's first contact.
    internal const int SampleSeconds=UploadSeconds;

    // A miss has no assigned station. Keep the last blocked opportunity as
    // evidence, preferring a full upload window over a partial link.
    internal struct Upload
    {
        internal Site Station;
        internal int DeliveredAt;
        internal bool Busy;
    }

    internal sealed class Result
    {
        internal double Mean,Redundant;
        internal int Reached,FirstLinkSum,LastReached=-1;
        internal int AllReachedAt => Reached==FirstAt.Length ? FirstAt[LastReached] : -1;
        internal int AverageFirstAt => Reached>0 ? (int)Math.Round(FirstLinkSum/(double)Reached) : -1;
        internal readonly int[] FirstAt;
        internal readonly Site[] FirstStation;
        internal int Gap,Passes,Delivered,Last,Contended;
        internal readonly int[] First,Contact,Longest,Ends;
        internal readonly int[] Current;
        internal readonly Upload[] Uploads;
        internal bool AnyOnline;
        internal Result(int n,int sites)
        {
            Contact=new int[n]; Longest=new int[n];
            FirstAt=Enumerable.Repeat(-1,n).ToArray();
            FirstStation=new Site[n];
            First=Enumerable.Repeat(-1,sites).ToArray();
            Ends=Enumerable.Repeat(-1,sites).ToArray();
            Current=new int[sites];
            Uploads=new Upload[n];
        }
    }

    // One bit per station (the planner supports up to 64), for both layouts.
    private struct Point
    {
        internal double3 Position;
        internal ulong Live,Draft;
    }

    private sealed class Sample
    {
        internal readonly Result Stats;
        private readonly int[] gaps,busy;
        private readonly StationRule[] rules;
        private readonly double3[] up,surface;
        private readonly bool[] linked;
        private readonly Site[] stations;
        private readonly bool[] stationLinked;
        private int total,overlap;

        internal Sample(Site[] sites,int count,float radius,CoverageMask mask,double epoch)
        {
            Stats=new Result(count,sites.Length);
            stations=sites;
            gaps=new int[count]; linked=new bool[count];
            busy=new int[sites.Length]; stationLinked=new bool[sites.Length];
            rules=sites.Select(s=>new StationRule(s,mask,epoch)).ToArray();
            up=sites.Select(s=>new double3(s.normal[0],s.normal[1],s.normal[2])).ToArray();
            surface=up.Select(n=>Wgs84.Surface(n,radius)).ToArray();
        }

        internal ulong Links(double3 point,int t)
        {
            ulong sites=0;
            for(int j=0;j<rules.Length;j++)
                if (rules[j].Linked(point,up[j],surface[j],t)) sites|=1UL<<j;
            return sites;
        }

        internal void Observe(int t,Point[] points,int offset,bool draft,int deadlineSeconds)
        {
            int n=Stats.Contact.Length;
            bool canFinish=t+UploadSeconds<deadlineSeconds && Stats.Delivered<n;
            if (canFinish) Array.Clear(busy,0,busy.Length);
            if (canFinish && !Stats.AnyOnline)
                for(int j=0;j<rules.Length;j++)
                    if (rules[j].Online(t)) { Stats.AnyOnline=true; break; }
            Array.Clear(stationLinked,0,stationLinked.Length);
            for(int i=0;i<n;i++)
            {
                ref var point=ref points[offset+i];
                ulong links=draft ? point.Draft : point.Live;
                ref var upload=ref Stats.Uploads[i];
                bool send=canFinish && upload.DeliveredAt==0;
                int visible=0,choice=-1;
                double high=-1;
                bool waiting=false;
                for(ulong remaining=links;remaining!=0;remaining&=remaining-1)
                {
                    int j=math.tzcnt(remaining);
                    visible++;
                    if (t==0) Stats.Current[j]++;
                    if (Stats.First[j]<0) Stats.First[j]=t;
                    stationLinked[j]=true;
                    if (Stats.FirstAt[i]<0)
                    {
                        Stats.FirstAt[i]=t;
                        Stats.FirstStation[i]=stations[j];
                        Stats.Reached++;
                        Stats.FirstLinkSum+=t;
                        Stats.LastReached=i;
                    }
                    if (!send) continue;
                    ref var next=ref points[offset+n+i];
                    if (!rules[j].Available(t,UploadSeconds) || ((draft ? next.Draft : next.Live)&(1UL<<j))==0)
                    {
                        if (!upload.Busy) upload.Station=stations[j];
                        continue;
                    }
                    if (busy[j]>=rules[j].Capacity)
                    {
                        waiting=true;
                        upload.Busy=true;
                        upload.Station=stations[j];
                        continue;
                    }
                    double elevation=math.dot(math.normalize(point.Position-surface[j]),up[j]);
                    if (elevation>high) { high=elevation; choice=j; }
                }
                if (choice>=0)
                {
                    busy[choice]++;
                    upload.Station=stations[choice];
                    upload.DeliveredAt=t+UploadSeconds;
                    upload.Busy=false;
                    Stats.Delivered++;
                    Stats.Last=upload.DeliveredAt;
                }
                else if (waiting) Stats.Contended++;
                if (visible>0)
                {
                    total++;
                    if (visible>1) overlap++;
                    if (!linked[i]) Stats.Passes++;
                    Stats.Contact[i]+=SampleSeconds;
                    gaps[i]=0;
                }
                else
                {
                    gaps[i]+=SampleSeconds;
                    Stats.Longest[i]=Math.Max(Stats.Longest[i],gaps[i]);
                    Stats.Gap=Math.Max(Stats.Gap,gaps[i]);
                }
                linked[i]=visible>0;
            }
            for(int j=0;j<rules.Length;j++)
                if (Stats.First[j]>=0 && Stats.Ends[j]<0 && !stationLinked[j]) Stats.Ends[j]=t;
        }

        internal Result Finish(int n)
        {
            double samples=(double)HorizonSeconds/SampleSeconds*n;
            Stats.Mean=total/samples;
            Stats.Redundant=overlap/samples;
            return Stats;
        }
    }

    // Names and the site-count limit do not affect contacts or channel allocation.
    internal static bool SameLayout(IReadOnlyList<Site> live,IReadOnlyList<Site> draft)
    {
        if (live.Count!=draft.Count) return false;
        for(int i=0;i<live.Count;i++)
        {
            var a=live[i];
            var b=draft[i];
            if (a.id!=b.id || a.Capacity!=b.Capacity || a.disabled!=b.disabled ||
                a.localMask!=b.localMask || a.localMask && a.elevation!=b.elevation ||
                a.offlineFrom!=b.offlineFrom || a.offlineUntil!=b.offlineUntil ||
                !a.normal.SequenceEqual(b.normal)) return false;
        }
        return true;
    }

    internal static Result[] Compare(CoastPath[] paths,Site[] existing,Site[] proposed,CoverageMask mask,
        float radius,double mu,double epoch,CancellationToken token,int deadlineSeconds=0)
    {
        if (deadlineSeconds<0 || deadlineSeconds>HorizonSeconds)
            throw new ArgumentOutOfRangeException(nameof(deadlineSeconds));
        int n=paths.Length;
        if (n==0) throw new InvalidOperationException("Select spacecraft on the map first.");
        var a=new Sample(existing,n,radius,mask,epoch);
        var b=ReferenceEquals(existing,proposed) ? null : new Sample(proposed,n,radius,mask,epoch);
        // Project independent coast paths in bounded batches. Consume the results
        // in time and spacecraft order so station contention stays deterministic.
        const int batch=120;
        var points=new Point[(batch+1)*n];
        var rotation=new double2[batch+1];
        var options=new ParallelOptions {
            CancellationToken=token,
            MaxDegreeOfParallelism=Math.Clamp(Environment.ProcessorCount-1,1,4)
        };
        for(int start=0;start<HorizonSeconds;start+=batch*SampleSeconds)
        {
            token.ThrowIfCancellationRequested();
            int count=Math.Min(batch,(HorizonSeconds-start)/SampleSeconds);
            // Keep the next slot for uploads crossing the batch boundary.
            int end=start+count*SampleSeconds<HorizonSeconds ? count+1 : count;
            int first=start==0 ? 0 : 1;
            if (start>0) Array.Copy(points,batch*n,points,0,n);
            for(int k=first;k<end;k++)
            {
                double yaw=math.radians(SimulationSky.EarthRotationRate*(double)(start+k*SampleSeconds));
                rotation[k]=new double2(Math.Cos(yaw),Math.Sin(yaw));
            }
            var loop=Parallel.For(0,n,options,(i,state)=>{
                var path=paths[i];
                for(int k=first;k<end;k++)
                {
                    int t=start+k*SampleSeconds;
                    if (!path.At(mu,t,out var r) || Wgs84.Inside(r,radius) || !math.all(math.isfinite(r)))
                    {
                        state.Stop();
                        return;
                    }
                    var rot=rotation[k];
                    var p=new double3(rot.x*r.x+rot.y*r.z,r.y,-rot.y*r.x+rot.x*r.z);
                    points[k*n+i]=new Point { Position=p, Live=a.Links(p,t), Draft=b?.Links(p,t) ?? 0 };
                }
                paths[i]=path;
            });
            if (!loop.IsCompleted)
                throw new InvalidOperationException("A coast path intersects Earth or cannot be projected. Choose a smaller forecast group.");
            for(int k=0;k<count;k++)
            {
                int t=start+k*SampleSeconds;
                a.Observe(t,points,k*n,false,deadlineSeconds);
                b?.Observe(t,points,k*n,true,deadlineSeconds);
            }
        }
        var current=a.Finish(n);
        return new[]{current,b?.Finish(n) ?? current};
    }
}
