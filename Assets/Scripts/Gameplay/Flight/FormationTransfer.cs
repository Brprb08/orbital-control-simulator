using System;
using System.Collections.Generic;
using Unity.Mathematics;

// A slot is a moving target, not a copy of the leader's current position.
// Keep Walker spacing in mean anomaly (time around the ellipse). The Y/Z
// swap in FrameUtils makes a positive RAAN offset a negative Unity yaw.
internal sealed class FormationTransfer
{
    private const double Limit=172800;
    private readonly ManeuverBurnPredictor.Inputs anchor, vehicle;
    private readonly double radius;
    private readonly double epoch, mu, phase, yaw, period;
    private readonly bool followJ2;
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

    internal FormationTransfer(NBody leader,NBody craft,NBody earth,double epoch,ConstellationDefinition layout,
        bool maintainSpacing=false)
    {
        anchor=new ManeuverBurnPredictor.Inputs(leader);
        vehicle=new ManeuverBurnPredictor.Inputs(craft);
        radius=earth.radius;
        this.epoch=epoch;
        mu=PhysicsConstants.GDouble*earth.TotalMassKilograms;
        var a=leader.GetComponent<ConstellationMember>();
        var b=craft.GetComponent<ConstellationMember>();
        int planes=b.planeIndex-a.planeIndex;
        followJ2=maintainSpacing && planes==0 && anchor.J2!=0;
        yaw=math.radians(layout.RaanSpreadDeg*planes/layout.Planes);
        phase=layout.SlotTurns(b.slotIndex,b.planeIndex)-layout.SlotTurns(a.slotIndex,a.planeIndex);
        phase-=Math.Floor(phase);
        period=Period(anchor.Position,anchor.Velocity,mu);
    }

    internal static double Period(double3 p,double3 v,double mu)
    {
        double a=1/(2/math.length(p)-math.lengthsq(v)/mu);
        return 2*Math.PI*Math.Sqrt(a*a*a/mu);
    }

    private double3 Rotate(double3 p) => Rotate(p,yaw);

    private static double3 Rotate(double3 p,double angle) => new(
        p.x*Math.Cos(angle)-p.z*Math.Sin(angle),p.y,p.x*Math.Sin(angle)+p.z*Math.Cos(angle));

    internal const double SlotMeters=100, SlotMps=.05;
    internal static bool WithinSlot(double meters,double metersPerSecond) =>
        meters<SlotMeters && metersPerSecond<SlotMps;

    internal bool Target(double at,out double3 p,out double3 v)
    {
        p=v=default;
        var coast=anchor.Coast(anchor.Position,anchor.Velocity);
        if (!double.IsFinite(period) || !coast.At(mu,at-epoch,out var r,out var u)) return false;
        return TargetFrom(r,u,out p,out v);
    }

    // The integrator can supply a reference state at an exact cutoff inside
    // a warp tick, before either spacecraft's scene state has been updated.
    internal bool TargetFrom(double3 r,double3 u,out double3 p,out double3 v)
    {
        p=v=default;
        double orbitPeriod=Period(r,u,mu);
        if (!double.IsFinite(orbitPeriod)) return false;
        if (followJ2) return SpacedTarget(r,u,orbitPeriod,out p,out v);
        return KeplerPropagator.TryPropagateUniversal(Rotate(r),Rotate(u),mu,phase*orbitPeriod,out p,out v);
    }

    // Different latitudes on a J2 orbit have different instantaneous energy.
    // Match the monitor's mean phase on the perturbed orbit, undoing the
    // extra nodal precession. A phase offset adds no elapsed drag exposure.
    private bool SpacedTarget(double3 r,double3 u,double orbitPeriod,out double3 p,out double3 v)
    {
        p=v=default;
        var normal=math.normalize(math.cross(r,u));
        double shift=phase*orbitPeriod;
        double angle=2*Math.PI*phase+FormationSpacing.MeanPhaseOffset(r,u,mu);
        if (!double.IsFinite(angle)) return false;
        var direction=math.normalize(r*Math.Cos(angle)+math.cross(normal,r)*Math.Sin(angle));
        var path=new CoastPath(r,u,anchor.DryMass+anchor.Fuel,anchor.J2,0,0);
        for(int i=0;i<4;i++)
        {
            if (!path.At(mu,shift,out var point,out var speed)) return false;
            var h=math.cross(point,speed);
            double turn=math.lengthsq(normal.xz)<1e-12 ? 0 :
                Math.Atan2(normal.z,normal.x)-Math.Atan2(h.z,h.x);
            p=Rotate(point,turn);
            v=Rotate(speed,turn);
            double error=Math.Atan2(math.dot(math.cross(direction,p),normal),math.dot(direction,p))
                + FormationSpacing.MeanPhaseOffset(p,v,mu);
            if (!double.IsFinite(error)) return false;
            if (Math.Abs(error)<1e-9) return true;
            shift-=error*orbitPeriod/(2*Math.PI);
        }
        return false;
    }

    internal bool Clear(double3 p,double3 v)
    {
        var h=math.cross(p,v);
        double e=math.length(math.cross(v,h)/mu-math.normalize(p));
        return e<1 && math.lengthsq(h)/mu/(1+e)>radius;
    }

    // Screen impulsive candidates before running the much more expensive finite burns.
    // Extra revolutions let small differences in period recover large slot errors.
    internal bool FuelLimited { get; private set; }
    internal List<Arc> Search(double3 p,double3 v,double time,double earliest,double mass,double fuel,bool preferEarlier)
    {
        var best=new List<Arc>();
        foreach (var step in SearchSteps(p,v,time,earliest,mass,fuel,preferEarlier,best)) { }
        return best;
    }

    // The onboard search yields between departure samples. Keep both initial
    // states at the same epoch even when the live simulation advances.
    internal IEnumerable<int> SearchSteps(double3 p,double3 v,double time,double earliest,double mass,double fuel,
        bool preferEarlier,List<Arc> best)
    {
        var initialP=Rotate(anchor.Position);
        var initialV=Rotate(anchor.Velocity);
        double own=Period(p,v,mu), span=(period+own)*.5;
        if (!double.IsFinite(span) || span<=0) yield break;
        double acceleration=vehicle.Thrust/mass/SimulationUnits.MetersPerUnit;
        double budget=vehicle.Unlimited ? double.PositiveInfinity :
            vehicle.Isp*NBody.StandardGravityMetersPerSecondSquared*Math.Log(mass/(mass-fuel));
        void Sample(double depart,double flight,int laps)
        {
            if (depart<=earliest || depart+flight>epoch+Limit || flight<=0) return;
            if (!KeplerPropagator.TryPropagateUniversal(p,v,mu,depart-time,out var r,out var u) ||
                !KeplerPropagator.TryPropagateUniversal(initialP,initialV,mu,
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
            {
                foreach(double fraction in new[]{.31,.48,.62,.84})
                    Sample(depart,span*(laps+fraction),laps);
                yield return i;
            }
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
            yield return 10;
        }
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
            vehicle.Coast(first.predictedPostBurnPosition,first.predictedPostBurnVelocity+offset,
                first.predictedPostBurnMassKg).At(mu,dt,out r,out u);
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
