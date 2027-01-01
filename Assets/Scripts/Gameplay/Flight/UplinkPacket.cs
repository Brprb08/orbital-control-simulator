using System;
using System.Collections.Generic;
using System.Linq;
using Kind = FleetCommand.Kind;

// The flight computer receives a packet only after acknowledgement. Its public
// fields also form the v2 outbox record. Keep it independent of live Unity objects.
public sealed class UplinkPacket
{
    public string id, body;
    public int kind, pointing, station, lastStation;
    public double created, deadline, progress, deferUntil;
    // Missing timing in legacy saves means a fixed ignition.
    public int timing;
    public double delay, amount, angle;
    public bool byDuration, preferEarlier, maintainSpacing, wholePlane;
    public double fuelLimit;
    public string cancelMaintenance;
    public string batch;
    internal bool Flexible => timing!=0 && timing!=(int)FleetTiming.Coordinated;
    public float thrust, isp, scale;
    public bool unlimited;
    public ScenarioPlan.Command[] burns, prior;
    public ScenarioPlan guided;
    public string partner;
    public double replacesArrival;
    public double[] departure;

    // Burn arrays are immutable once queued. Only radio state changes.
    internal UplinkPacket Snapshot() => (UplinkPacket)MemberwiseClone();

    internal static bool Valid(UplinkPacket p, HashSet<string> ids, double now)
    {
        if (p==null || !Guid.TryParseExact(p.id,"N",out _) || !ids.Contains(p.body) ||
            !Enum.IsDefined(typeof(Kind),p.kind) || !(p.created>=0 && p.created<=now &&
            p.deadline>p.created && double.IsFinite(p.deadline) && p.progress>=0 && p.progress<GroundUplinks.Seconds)) return false;
        if (!(p.deferUntil >= 0 && p.deferUntil <= p.deadline) ||
            p.deferUntil > 0 && (p.progress != 0 || p.station != 0 || (Kind)p.kind != Kind.Burn)) return false;
        bool Plan(ScenarioPlan.Command[] burns) =>
            new ScenarioPlan {body=p.body,burns=burns}.Valid(ids,p.created);
        if (p.prior!=null && !Plan(p.prior)) return false;
        if (!Enum.IsDefined(typeof(FleetTiming),p.timing) || p.timing!=0 && (Kind)p.kind!=Kind.Burn) return false;
        if (p.wholePlane && !p.maintainSpacing || p.maintainSpacing &&
            (p.timing!=(int)FleetTiming.Formation || p.burns?.Length!=2 || p.prior!=null ||
             !Guid.TryParseExact(p.batch,"N",out _))) return false;
        if (p.Flexible)
        {
            bool match=(FleetTiming)p.timing is FleetTiming.Reference or FleetTiming.ReferenceAltitude or FleetTiming.Formation;
            if (!(p.delay>=0 && p.delay<=172800 && Math.Abs(p.angle)<=360) ||
                (match ? !ids.Contains(p.partner) || p.partner==p.body : !(p.amount>0 && double.IsFinite(p.amount)))) return false;
        }
        if (p.cancelMaintenance!=null) return (Kind)p.kind==Kind.Cancel && p.prior==null &&
            p.batch==null && Guid.TryParseExact(p.cancelMaintenance,"N",out _);
        if ((Kind)p.kind==Kind.Cancel) return p.prior!=null && p.deadline==p.prior[0].start;
        if (p.maintainSpacing && !(p.fuelLimit>=0 && double.IsFinite(p.fuelLimit))) return false;
        if ((Kind)p.kind is Kind.Guidance or Kind.AbortGuidance)
        {
            if (!ids.Contains(p.partner) || p.body==p.partner || !(p.replacesArrival>=0 && double.IsFinite(p.replacesArrival))) return false;
            if ((Kind)p.kind==Kind.AbortGuidance) return p.replacesArrival>0 && p.deadline<=p.replacesArrival;
            if (p.guided==null || p.guided.body!=p.body || p.guided.target!=p.partner ||
                !p.guided.Valid(ids,p.created) || p.guided.burns.Length==0 || p.guided.burns[0].start-5!=p.deadline ||
                p.departure?.Length!=12 || !p.departure.All(double.IsFinite)) return false;
        }
        if ((Kind)p.kind==Kind.Point) return Enum.IsDefined(typeof(AttitudeController.PointingMode),p.pointing);
        if (!(p.thrust>=0 && p.thrust<=NBody.MaxThrustNewtons && p.isp>=SimulationLimits.MinIspSeconds &&
            p.isp<=SimulationLimits.MaxIspSeconds && p.scale>=0 && p.scale<=SimulationLimits.MaxThrustScale &&
            p.thrust*p.scale<=NBody.MaxThrustNewtons)) return false;
        return (Kind)p.kind is Kind.Engine or Kind.Guidance || (p.burns?.Length is 1 or 2 && Plan(p.burns) &&
            (p.Flexible || p.deadline==p.burns[0].start) && (p.prior?.Length ?? 0)+p.burns.Length<=SpacecraftPlan.Capacity);
    }
}

public sealed class GroundReport
{
    public string body, command, reason;
    public FleetState state;
    public int station;
    public double ended;
    internal bool Missed => state is FleetState.Expired or FleetState.Failed;
    internal GroundReport Snapshot() => (GroundReport)MemberwiseClone();
}
