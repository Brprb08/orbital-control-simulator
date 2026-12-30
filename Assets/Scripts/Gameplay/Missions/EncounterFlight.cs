using System;
using System.Linq;
using Unity.Mathematics;
using Objective = MissionDefinition.Objective;

internal sealed class EncounterFlight
{
    internal const double PassTime = 915;
    internal const double CoastMeters = 80;
    private const double OrbitRadius = 700;
    private readonly SimContext ctx;
    private readonly MissionDefinition mission;
    internal readonly NBody Ship, Relay;
    private readonly NBody[] fleet;
    internal readonly CoverageSurvey Survey;
    internal double Duration => Survey == null ? 1050 : CoverageSurvey.Hour;
    internal double Minimum { get; private set; } = double.PositiveInfinity;
    internal double ClosestTime { get; private set; }
    // Delivery completes after the sample at the radio boundary. Retain the
    // ticket so a pause there and even a burn on receipt see the actual ACK.
    internal readonly GroundUplinks.Ticket Routine;
    internal GroundUplinks.Ticket Avoidance { get; private set; }
    internal bool Received => Avoidance?.Result?.state == FleetState.Onboard;
    private double last;
    private double3 offset, velocity;

    internal static MissionRules Rules(Objective task)
    {
        if (task == Objective.KnockOnEffect)
        {
            // The lead covers the last edge of the grid near the hour boundary.
            // At this Earth rotation angle an inward avoidance burn misses one cell.
            var start = new DateTime(2000, 1, 1, 11, 42, 0, DateTimeKind.Utc);
            var layout = new ConstellationDefinition("Atlas", 600, PhysicsConstants.EarthRadiusMeters + 700000,
                0, 70, 0, 240, 360, 6, 2, 1, 270, 100);
            return new MissionRules(disableDrag: true, fleetCommands: true, satelliteLimit: 13,
                constellation: layout, startUtc: start, beamWidth: FillTheGaps.Beam, minimumElevation: FillTheGaps.Elevation);
        }
        if (task == Objective.CloseCall)
            return new MissionRules(disableDrag: true, fleetCommands: true, satelliteLimit: 2);

        // Place the station on the outbound limb at T+38.5. It comes online at
        // T+30. Loss of signal follows from the rotating Earth and the flown orbit.
        var utc = new DateTime(2000, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        double rate = Math.Sqrt(PhysicsConstants.EarthMuMeters / Math.Pow(OrbitRadius * SimulationUnits.MetersPerUnit, 3));
        double relative = rate - math.radians(SimulationSky.GreenwichDegreesPerDay) / 86400;
        double lon = math.degrees(relative * 38.5 - Math.Acos(PhysicsConstants.EarthRadiusUnits / OrbitRadius))
            - SimulationSky.Greenwich(utc);
        var site = GroundNetwork.Make("Equator", 0, (float)lon);
        site.id = 1;
        site.localMask = false;
        site.offlineUntil = 30;
        return new MissionRules(disableDrag: true, groundControl: true, fleetCommands: true, satelliteLimit: 3,
            stations: new[] { site }, startUtc: utc);
    }

    internal static NBody SpawnLead(SatelliteSpawner spawner, double mu) =>
        Spawn(spawner, "Survey 01", new double3(OrbitRadius, 0, 0), new double3(0, 0, Math.Sqrt(mu / OrbitRadius)), 100);

    private static NBody Spawn(SatelliteSpawner spawner, string name, double3 p, double3 v, int fuel)
    {
        var data = new PlacementSpawnBuilder.SpawnData(name, MissionDefinition.DryMass, p, v, fuel);
        var body = spawner.SpawnOrbit(data, false);
        if (!body || !body.TryConfigurePropulsion(fuel > 0 ? 1000 : 0, MissionDefinition.Isp) ||
            !body.TrySetUnlimitedPropellant(false))
            throw new InvalidOperationException("Could not initialize " + name);
        return body;
    }

    // Rotate the crossing velocity into a second plane at the shared node,
    // then rewind that circular orbit to the start of the mission.
    internal static (double3 position, double3 velocity) Crossing(double3 p, double3 v, double mu)
    {
        double a = math.length(p), b = a + CoastMeters / SimulationUnits.MetersPerUnit;
        double angle = Math.Sqrt(mu / (a*a*a)) * PassTime;
        var x = p / a;
        var z = math.normalize(v);
        var node = x * Math.Cos(angle) + z * Math.Sin(angle);
        var along = z * Math.Cos(angle) - x * Math.Sin(angle);
        var cross = .5 * along + Math.Sqrt(.75) * math.cross(node, along);
        double back = Math.Sqrt(mu / (b*b*b)) * PassTime;
        return (b * (node * Math.Cos(back) - cross * Math.Sin(back)),
            Math.Sqrt(mu / b) * (node * Math.Sin(back) + cross * Math.Cos(back)));
    }

    internal static NBody SpawnTraffic(SimContext ctx, SatelliteSpawner spawner, NBody ship, double mu)
    {
        var (p, v) = Crossing(ship.state.position, ship.state.velocity, mu);
        var relay = Spawn(spawner, "Relay", p, v, 0);
        if (!ctx.GroundControl) return relay;
        const double lag = .002;
        var routine = Spawn(spawner, "Atlas 02", OrbitRadius * new double3(Math.Cos(lag), 0, -Math.Sin(lag)),
            Math.Sqrt(mu / OrbitRadius) * new double3(Math.Sin(lag), 0, Math.Cos(lag)), 100);
        var order = new FleetCommand { Epoch = ctx.BodyRuntimeCoordinator.SimulationTimeSeconds,
            Delay = 37, Amount = .5, Direction = BurnType.Prograde };
        var review = order.Preview(ctx, routine);
        if (!order.Apply(ctx, review))
            throw new InvalidOperationException("Could not queue the spacing correction. " + review.Error);
        return relay;
    }

    internal EncounterFlight(SimContext context, MissionDefinition definition, NBody ship, NBody relay)
    {
        ctx = context;
        mission = definition;
        Ship = ship;
        Relay = relay;
        fleet = ctx.BodyService.GetSatellites().Where(b => b != relay).ToArray();
        if (definition.Task == Objective.LastWindow)
            Routine = ctx.Uplinks.Pending.FirstOrDefault(t => t.Body != ship && t.Action == FleetCommand.Kind.Burn);
        if (definition.Task != Objective.KnockOnEffect) return;
        Survey = new CoverageSurvey(mission.Rules, ctx.Uplinks.Stations, ctx.BodyService.CentralBody.radius);
        if (fleet.Length != Survey.Total) throw new InvalidOperationException("Incomplete survey fleet.");
    }

    private bool Lost(NBody body) => !body || ctx.BodyRuntimeCoordinator.IsPendingRemoval(body);

    // Only a lone avoidance proposal has a known coast on every other
    // survey vessel. Never give a reassuring score over unknown follow-up burns.
    internal int? ProjectSurvey(ManeuverNode proposed)
    {
        if (Survey == null || last >= Duration || proposed is not { hasPredictedPostBurnState: true } ||
            proposed.burnTime < last || proposed.targetBody != Ship) return null;

        var earth = ctx.BodyService.CentralBody;
        double mu = PhysicsConstants.GDouble * earth.TotalMassKilograms;
        var coasts = new CoastPath[fleet.Length];
        for (int i = 0; i < fleet.Length; i++)
        {
            var body = fleet[i];
            if (Lost(body) || body.isThrusting || body.NextCommand != null) return null;
            coasts[i] = new CoastPath(body.state.position - earth.state.position,
                body.state.velocity - earth.state.velocity, body);
        }
        var after = new CoastPath(proposed.predictedPostBurnPosition - earth.state.position,
            proposed.predictedPostBurnVelocity - earth.state.velocity, Ship, proposed.predictedPostBurnMassKg);
        return Survey.ProjectCurrentHour(PositionAt);

        bool PositionAt(int member, int second, out double3 p)
        {
            if (fleet[member] != Ship || second <= proposed.burnTime)
                return coasts[member].At(mu, second - last, out p);
            if (second >= proposed.predictedBurnEndTime)
                return after.At(mu, second - proposed.predictedBurnEndTime, out p);

            // A sample inside a finite burn must use only the impulse delivered
            // up to that time. No interpolation across ignition or cutoff.
            var partial = new ManeuverBurnPredictor().Predict(proposed, earth, last,
                proposed.burnTime, second - proposed.burnTime, true, true);
            p = partial.Position - earth.state.position;
            return math.all(math.isfinite(p));
        }
    }

    internal string Sample(double time)
    {
        if (Lost(Relay) || Lost(Ship)) return "Spacecraft lost";
        var p = Ship.state.position - Relay.state.position;
        var v = Ship.state.velocity - Relay.state.velocity;
        if (time > last)
        {
            double dt = time - last;
            double distance = ConjunctionSweep.Closest(offset, velocity, p, v, dt, out double u,
                Math.Min(1, (Duration - last) / dt)) * SimulationUnits.MetersPerUnit;
            if (distance < Minimum) { Minimum = distance; ClosestTime = last + u * dt; }
        }
        else if (time == 0) Minimum = math.length(p) * SimulationUnits.MetersPerUnit;
        offset = p;
        velocity = v;
        last = time;
        if (ctx.GroundControl && !Received && ctx.Uplinks.First(Ship) is { Action: FleetCommand.Kind.Burn } packet)
            Avoidance = packet;
        var earth = ctx.BodyService.CentralBody;
        for (int i = 0; i < fleet.Length; i++)
        {
            if (Lost(fleet[i])) return "Spacecraft lost";
            if (Survey == null) continue;
            Survey.Positions[i] = fleet[i].state.position - earth.state.position;
            Survey.Velocities[i] = fleet[i].state.velocity - earth.state.velocity;
        }
        // The sampler interpolates between the actual two physics epochs. It
        // partitions hours itself, including a final tick that straddles 01:00.
        Survey?.Advance(time);
        if (Minimum < mission.Target && math.dot(p, v) >= 0) return "Too close to Relay";
        if (time < Duration) return null;
        if (Minimum < mission.Target) return "Too close to Relay";
        if (ctx.GroundControl && (!Received || Ship.DeliveredDeltaVMetersPerSecond <= 0)) return "Missed uplink";
        if (Survey != null && Survey.Percent(0) < mission.CoverageTarget) return "Coverage below target";
        // The propulsion integrator uses float time steps. Allow roundoff at the cap.
        if (Ship.DeliveredDeltaVMetersPerSecond > mission.AvoidanceBudget + .0001) return "Burn budget exceeded";
        return null;
    }
}
