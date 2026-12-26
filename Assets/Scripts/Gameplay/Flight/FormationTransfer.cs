using System;
using System.Collections.Generic;
using Unity.Mathematics;

// A slot is a moving target, not a copy of the leader's current position.
// Keep Walker spacing in mean anomaly (time around the ellipse). The Y/Z
// swap in FrameUtils makes a positive RAAN offset a negative Unity yaw.
internal sealed class FormationTransfer
{
    private const double Limit=172800;
    private readonly NBody leader, craft, earth;
    private readonly double epoch, mu, phase, yaw, period;
    internal readonly struct Arc
    {
        internal readonly double Departure, Arrival, Score;
        internal readonly double3 First, Last;
        internal Arc(double departure,double arrival,double3 first,double3 last,double score)
        {
            Departure=departure; Arrival=arrival; First=first; Last=last; Score=score;
        }
    }

    internal static bool Shared(SimContext ctx,NBody leader,NBody craft,out ConstellationRecord layout)
    {
        layout=null;
        return leader && craft && ctx.ConstellationRegistry &&
            ctx.ConstellationRegistry.TryGetPlaneForBody(leader,out layout,out _) &&
            ctx.ConstellationRegistry.TryGetPlaneForBody(craft,out var other,out _) && layout==other;
    }

    internal FormationTransfer(NBody leader,NBody craft,NBody earth,double epoch,ConstellationDefinition layout)
    {
        this.leader=leader;
        this.craft=craft;
        this.earth=earth;
        this.epoch=epoch;
        mu=PhysicsConstants.GDouble*earth.TotalMassKilograms;
        var a=leader.GetComponent<ConstellationMember>();
        var b=craft.GetComponent<ConstellationMember>();
        int planes=b.planeIndex-a.planeIndex;
        yaw=math.radians(layout.RaanSpreadDeg*planes/layout.Planes);
        phase=(b.slotIndex-a.slotIndex)/(double)layout.SatellitesPerPlane+
            planes*(double)(layout.WalkerPhase%layout.TotalSatellites)/layout.TotalSatellites;
        phase-=Math.Floor(phase);
        period=Period(leader.state.position,leader.state.velocity);
    }

    private double Period(double3 p,double3 v)
    {
        double a=1/(2/math.length(p)-math.lengthsq(v)/mu);
        return 2*Math.PI*Math.Sqrt(a*a*a/mu);
    }

    private double3 Rotate(double3 p) => new(
        p.x*Math.Cos(yaw)-p.z*Math.Sin(yaw),p.y,p.x*Math.Sin(yaw)+p.z*Math.Cos(yaw));

    internal static bool WithinSlot(double meters,double metersPerSecond) =>
        meters<100 && metersPerSecond<.05;

    internal bool Target(double at,out double3 p,out double3 v)
    {
        p=v=default;
        var coast=new CoastPath(leader.state.position,leader.state.velocity,leader);
        if (!double.IsFinite(period) || !coast.At(mu,at-epoch,out var r,out var u)) return false;
        double shift=phase*Period(r,u);
        return double.IsFinite(shift) && KeplerPropagator.TryPropagateUniversal(Rotate(r),Rotate(u),mu,shift,out p,out v);
    }

    internal bool Clear(double3 p,double3 v)
    {
        var h=math.cross(p,v);
        double e=math.length(math.cross(v,h)/mu-math.normalize(p));
        return e<1 && math.lengthsq(h)/mu/(1+e)>earth.radius;
    }

    // Screen impulsive candidates before running the much more expensive finite burns.
    // Extra revolutions let small differences in period recover large slot errors.
    internal bool FuelLimited { get; private set; }
    internal List<Arc> Search(double3 p,double3 v,double time,double earliest,double mass,double fuel,bool preferEarlier)
    {
        var best=new List<Arc>();
        double own=Period(p,v), span=(period+own)*.5;
        if (!double.IsFinite(span) || span<=0) return best;
        double acceleration=craft.EffectiveThrustNewtons/mass/SimulationUnits.MetersPerUnit;
        double budget=craft.UnlimitedPropellant ? double.PositiveInfinity :
            craft.SpecificImpulseSeconds*NBody.StandardGravityMetersPerSecondSquared*Math.Log(mass/(mass-fuel));
        void Sample(double depart,double flight,int laps)
        {
            if (depart<=earliest || depart+flight>epoch+Limit || flight<=0) return;
            if (!KeplerPropagator.TryPropagateUniversal(p,v,mu,depart-time,out var r,out var u) ||
                !KeplerPropagator.TryPropagateUniversal(Rotate(leader.state.position),Rotate(leader.state.velocity),mu,
                    depart+flight-epoch+period*phase,out var q,out var w)) return;
            bool longWay=math.dot(math.cross(r,q),math.cross(r,u))<0;
            for(int branch=0;branch<=(laps==0 ? 0 : 1);branch++)
            {
                if (!RendezvousPlanner.TrySolveLambert(r,q,mu,flight,longWay,out var from,out var to,laps,branch==1) ||
                    !Clear(r,from)) continue;
                var first=from-u;
                var last=w-to;
                double d1=math.length(first)/acceleration,d2=math.length(last)/acceleration;
                if (d1*.5>depart-earliest || d1+d2>=2*flight || depart+flight+.5*d2>epoch+Limit) continue;
                double cost=(math.length(first)+math.length(last))*SimulationUnits.MetersPerUnit;
                if (cost>budget) { FuelLimited=true; continue; }
                // Trade a small amount of delta-v for shorter coasts. In earlier
                // arrival mode time carries a much higher weight.
                double score=cost+(depart+flight-earliest)/3600*(preferEarlier ? 120 : .25);
                if (!double.IsFinite(score) || best.Count==6 && score>=best[5].Score) continue;
                best.Add(new Arc(depart,depart+flight,first,last,score));
                best.Sort((x,y)=>x.Score.CompareTo(y.Score));
                if (best.Count>6) best.RemoveAt(6);
            }
        }
        for(int i=0;i<10;i++)
        {
            double depart=earliest+own*(.055+i*.1);
            foreach(int laps in new[]{0,1,3,7,15})
                foreach(double fraction in new[]{.31,.48,.62,.84})
                    Sample(depart,span*(laps+fraction),laps);
        }
        // Refine time and duration around the lowest cost arc.
        for(double step=.045;step>.002;step*=.45)
        {
            if (best.Count==0) break;
            var seed=best[0];
            double flight=seed.Arrival-seed.Departure;
            for(int i=-1;i<=1;i++)
                for(int j=-1;j<=1;j++)
                    if (i!=0 || j!=0) Sample(seed.Departure+i*step*own,flight+j*step*span,(int)(flight/span));
        }
        return best;
    }

    // Correct the departure vector against the propagated position error. The
    // arrival vector absorbs the associated velocity change. Use the same coast
    // model as the burn predictor, including the spacecraft's J2 and drag settings.
    internal bool Refine(ManeuverNode first,ManeuverNode end,double3 dp,double3 dv,
        ref double3 departure,ref double3 arrival)
    {
        double dt=end.predictedBurnEndTime-first.predictedBurnEndTime;
        double3x3 positions=default, velocities=default;
        const double h=1e-8;
        bool Sample(double3 offset,out double3 r,out double3 u) =>
            new CoastPath(first.predictedPostBurnPosition,first.predictedPostBurnVelocity+offset,
                craft,first.predictedPostBurnMassKg).At(mu,dt,out r,out u);
        if (!Sample(default,out var p,out var v)) return false;
        for(int i=0;i<3;i++)
        {
            double3 delta=default;
            delta[i]=h;
            if (!Sample(delta,out var r,out var u)) return false;
            positions[i]=(r-p)/h;
            velocities[i]=(u-v)/h;
        }
        double3 change=math.mul(math.inverse(positions),dp);
        departure+=change;
        arrival+=dv-math.mul(velocities,change);
        return math.all(math.isfinite(departure)) && math.all(math.isfinite(arrival));
    }
}
