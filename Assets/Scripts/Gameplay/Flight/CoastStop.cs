using System;
using System.Threading;
using UnityEngine;

// A clock target is a prediction for a particular coast, never a replacement
// state for the spacecraft. Every intervening tick still goes through physics.
internal sealed class CoastStop
{
    internal enum Event { Ignition, Perigee, Apogee, Ascending, Descending, Period, Contact, Pass, Arrival, Upload }
    internal const double BurnLead = 10;
    internal const double ApproachLead = 10;
    private const double MaxCoast = 48 * 3600;

    // The last clipped tick is a float of up to 50 seconds. Reopening the
    // menu must not offer the same stop again for a sub-tick rounding error.
    internal static bool Reached(double at, double now) => at - now <= .00001;
    internal readonly Event Kind;
    internal readonly double At;
    internal readonly NBody Body;
    internal readonly NBody Other;
    private readonly double otherImpulse;
    private readonly ManeuverNode command;
    private readonly int stationRevision;

    internal CoastStop(Event kind, double at, NBody body, int revision = 0, NBody other = null)
    {
        Kind = kind;
        At = at;
        Body = body;
        Other = other;
        otherImpulse = other ? other.DeliveredDeltaVMetersPerSecond : 0;
        command = body.NextCommand;
        stationRevision = revision;
    }

    // An order can arrive, ignite and finish within the same 50 s batch.
    // Follow the actual packets so that a later, dependent failure can't
    // overwrite the receipt that interrupted this coast.
    private GroundUplinks.Ticket primary, partner;
    internal GroundUplinks.Ticket Receipt => primary?.Result != null ? primary :
        partner?.Result != null ? partner : null;
    internal Func<bool> StopAfterRadio { get; private set; }

    internal void WatchRadio(GroundUplinks network)
    {
        primary = network?.First(Body);
        partner = Other ? network?.First(Other) : null;
        StopAfterRadio = primary != null || partner != null ? () => Receipt != null : null;
    }

    internal bool StillValid(SimContext ctx) =>
        Body && ctx.CameraController?.CurrentBody == Body && ctx.BodyService.IsRegistered(Body) &&
        !ctx.BodyRuntimeCoordinator.IsPendingRemoval(Body) &&
        !Body.isThrusting && !ctx.IsMissionReview &&
        Body.NextCommand == command && (command == null || At < command.burnTime) &&
        (Kind != Event.Arrival || ctx.ManeuverNodeManager.HasRendezvousPlan) &&
        (Kind is not (Event.Pass or Event.Arrival) ||
            (Other && ctx.BodyService.IsRegistered(Other) && !Other.isThrusting && Other.NextCommand == null &&
                !ctx.BodyRuntimeCoordinator.IsPendingRemoval(Other) && Other.DeliveredDeltaVMetersPerSecond == otherImpulse)) &&
        (Kind != Event.Upload || (ctx.GroundControl && ctx.Uplinks.First(Body) != null)) &&
        (Kind is not (Event.Contact or Event.Upload) || ctx.Uplinks.StationRevision == stationRevision);

    internal static double Limit(NBody body, double now) =>
        Math.Min(now + MaxCoast, body.NextCommand?.burnTime - BurnLead ?? double.PositiveInfinity);

    internal static string Find(Event kind, NBody body, NBody earth, double now, out double at)
    {
        at = Limit(body, now);
        if (kind == Event.Ignition)
        {
            if (body.NextCommand == null) return "No burn";
            at = body.NextCommand.burnTime - BurnLead;
            return Reached(at, now) ? "Imminent" : null;
        }

        if (kind == Event.Period)
        {
            double period = OrbitalCalculations.OsculatingPeriod(body.state.position - earth.state.position,
                body.state.velocity - earth.state.velocity, PhysicsConstants.GDouble * earth.TotalMassKilograms);
            if (!double.IsFinite(period) || period <= 0) return "Unbound";
            if (period > MaxCoast) return "Over 48 h";
            at = now + period;
            return at > Limit(body, now) ? "Burn first" : null;
        }

        var crossing = kind switch
        {
            Event.Perigee => FleetTiming.Perigee,
            Event.Apogee => FleetTiming.Apogee,
            Event.Ascending => FleetTiming.Ascending,
            Event.Descending => FleetTiming.Descending,
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };
        double end = at;
        if (end <= now + 1) return "Burn first";
        var error = FleetEvents.Find(body, earth, body.TotalMassKilograms,
            body.state.position - earth.state.position, body.state.velocity - earth.state.velocity,
            now, now + 1, end, crossing, 0, out at, out _, out _);
        return error switch
        {
            null => null,
            FleetEvents.Circular => "Circular",
            FleetEvents.Equatorial => "Equatorial",
            FleetEvents.NoCrossing when end < now + MaxCoast => "Burn first",
            _ => "Unavailable"
        };
    }

    // Capture scene inputs before the caller starts its background search.
    internal static Func<CancellationToken, double> ContactSearch(NBody body, NBody earth, GroundStations stations, double now)
    {
        var local = Quaternion.Inverse(earth.transform.rotation);
        var path = CoastPath.ForGroundForecast(body, earth, local);
        var sites = stations.SampleAt(now, earth.radius);
        double mu = PhysicsConstants.GDouble * earth.TotalMassKilograms;
        double horizon = Math.Min(NetworkForecast.HorizonSeconds, Limit(body, now) - now);
        return token => now + ContactStrip.NextAcquisition(path, mu, sites, horizon, token);
    }
}
