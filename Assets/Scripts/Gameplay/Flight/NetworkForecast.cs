using System;
using System.Linq;
using System.Threading;
using Unity.Mathematics;
using Site=ScenarioData.Site;

// Compare two networks over identical coast samples. A coverage sample counts a
// spacecraft once even when several antennas can see it. No scene objects on workers.
internal static class NetworkForecast
{
    internal sealed class Result
    {
        internal double Mean,Redundant;
        internal int Gap,Passes,Delivered,Last,Contended;
        internal readonly int[] First,Contact,Longest,Ends;
        internal readonly int[] Current;
        internal Result(int n,int sites)
        {
            Contact=new int[n]; Longest=new int[n];
            First=Enumerable.Repeat(-1,sites).ToArray();
            Ends=Enumerable.Repeat(-1,sites).ToArray();
            Current=new int[sites];
        }
    }

    private sealed class Sample
    {
        internal readonly Result Stats;
        private readonly int[] gaps,busy;
        private readonly StationRule[] rules;
        private readonly double3[] up,surface;
        private readonly bool[] received,linked;
        private readonly double[] best;
        private int total,overlap;

        internal Sample(Site[] sites,int count,float radius,CoverageMask mask,double epoch)
        {
            Stats=new Result(count,sites.Length);
            gaps=new int[count]; received=new bool[count]; linked=new bool[count];
            busy=new int[sites.Length]; best=new double[sites.Length];
            rules=sites.Select(s=>new StationRule(s,mask,epoch)).ToArray();
            up=sites.Select(s=>new double3(s.normal[0],s.normal[1],s.normal[2])).ToArray();
            surface=up.Select(n=>Wgs84.Surface(n,radius)).ToArray();
        }

        internal void Observe(int t,double3[] positions,double3[] next)
        {
            bool coverage=t%30==0;
            Array.Clear(busy,0,busy.Length);
            if (coverage) Array.Clear(best,0,best.Length);
            for(int i=0;i<positions.Length;i++)
            {
                bool send=t+6<1800 && !received[i];
                if (!coverage && !send) continue;
                int visible=0,choice=-1;
                double high=-1;
                bool waiting=false;
                for(int j=0;j<rules.Length;j++)
                {
                    if (!rules[j].Linked(positions[i],up[j],surface[j],t)) continue;
                    visible++;
                    if (coverage)
                    {
                        if (t==0) Stats.Current[j]++;
                        if (Stats.First[j]<0) Stats.First[j]=t;
                        best[j]=1;
                    }
                    if (!send || !rules[j].Available(t,6) || !rules[j].Linked(next[i],up[j],surface[j],t+6)) continue;
                    if (busy[j]>=rules[j].Capacity) { waiting=true; continue; }
                    double elevation=math.dot(math.normalize(positions[i]-surface[j]),up[j]);
                    if (elevation>high) { high=elevation; choice=j; }
                }
                if (choice>=0)
                {
                    busy[choice]++;
                    received[i]=true;
                    Stats.Delivered++;
                    Stats.Last=t+6;
                }
                else if (waiting) Stats.Contended++;
                if (!coverage) continue;
                if (visible>0)
                {
                    total++;
                    if (visible>1) overlap++;
                    if (!linked[i]) Stats.Passes++;
                    Stats.Contact[i]+=30;
                    gaps[i]=0;
                }
                else
                {
                    gaps[i]+=30;
                    Stats.Longest[i]=Math.Max(Stats.Longest[i],gaps[i]);
                    Stats.Gap=Math.Max(Stats.Gap,gaps[i]);
                }
                linked[i]=visible>0;
            }
            if (coverage)
                for(int j=0;j<rules.Length;j++)
                    if (Stats.First[j]>=0 && Stats.Ends[j]<0 && best[j]==0) Stats.Ends[j]=t;
        }

        internal Result Finish(int n)
        {
            Stats.Mean=total/(2880d*n);
            Stats.Redundant=overlap/(2880d*n);
            return Stats;
        }
    }

    internal static Result[] Compare(CoastPath[] paths,Site[] existing,Site[] proposed,CoverageMask mask,
        float radius,double mu,double epoch,CancellationToken token)
    {
        int n=paths.Length;
        if (n==0) throw new InvalidOperationException("Select spacecraft on the map first.");
        var a=new Sample(existing,n,radius,mask,epoch);
        var b=new Sample(proposed,n,radius,mask,epoch);
        var p=new double3[n]; var q=new double3[n];
        void Project(int t,double3[] dest)
        {
            double yaw=math.radians(BodyPhysicsStepper.EarthRotationRate*(double)t);
            double c=Math.Cos(yaw),s=Math.Sin(yaw);
            for(int i=0;i<n;i++)
            {
                if (!paths[i].At(mu,t,out var r) || Wgs84.Inside(r,radius) || !math.all(math.isfinite(r)))
                    throw new InvalidOperationException("A coast path intersects Earth or cannot be projected. Narrow map scope.");
                dest[i]=new double3(c*r.x+s*r.z,r.y,-s*r.x+c*r.z);
            }
        }
        Project(0,p);
        for(int t=0;t<86400;)
        {
            token.ThrowIfCancellationRequested();
            int step=t<1800 ? 6 : 30;
            if (t+step<86400) Project(t+step,q);
            a.Observe(t,p,q); b.Observe(t,p,q);
            (p,q)=(q,p);
            t+=step;
        }
        return new[]{a.Finish(n),b.Finish(n)};
    }
}
