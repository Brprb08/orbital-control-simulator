using System;
using System.Linq;
using Objective = MissionDefinition.Objective;
using Unity.Mathematics;
using UnityEngine;

/// <summary>Sample delivered thrust and osculating elements on the physics clock.</summary>
internal sealed class MissionFlight
{
    public readonly MissionDefinition Mission;
    public readonly NBody Ship;
    public readonly string ShipName;
    public bool UnlimitedFuel { get; private set; }
    public float ThrustNewtons { get; private set; }
    public float IspSeconds { get; private set; }
    internal readonly NBody Partner;
    public readonly RendezvousHold Hold;
    internal readonly CoverageSurvey Coverage;
    internal readonly EncounterFlight Encounter;
    private readonly System.Collections.Generic.IReadOnlyList<NBody> fleet;
    public double Inclination => current.inclination;
    public double Eccentricity => current.eccentricity;
    public double Period => current.orbitalPeriod;
    private readonly SimContext ctx;
    private readonly double radius;
    private double highBurnDeltaV, lowBurnDeltaV;
    private double ignitionFraction;
    private bool awaitingCoast;

    public int Burns { get; private set; }
    public double Apogee { get; private set; }
    public double Perigee { get; private set; }
    public bool Bound { get; private set; }
    public double Time { get; private set; }
    public double DeltaV { get; private set; }
    public double FuelLeft { get; private set; }
    private OrbitalParameters current;
    public double Metric => Encounter?.Minimum ?? Mission.Metric(current);
    public double InitialError { get; }
    public bool OnTarget => Encounter != null ? Complete : Coverage?.Passes(Mission.Target) ?? Hold?.Complete ?? (Bound && Mission.MeetsGoal(Apogee, Perigee, current));
    public bool Complete { get; private set; }
    public string Failure { get; private set; }
    public bool Ended => Complete || Failure != null;
    public double Error => Encounter != null ? Math.Max(0, Mission.Target - Encounter.Minimum)
        : Coverage != null ? Math.Max(0, Mission.Target - Coverage.Percent(Coverage.WorstHour))
        : Hold?.RangeKm ?? Mission.Error(Apogee, Perigee, current);

    internal MissionFlight(SimContext context, SatelliteSpawner spawner, MissionDefinition mission)
        : this(context, mission, Spawn(context, spawner, mission))
    {
        // Earth view keeps the entire objective in sight without changing which
        // spacecraft receives commands, telemetry or constellation overlays.
        var earth = ctx.BodyService.CentralBody;
        ctx.CameraController.TrackEarth(earth);
        ctx.CameraController.TrackBodyPreservingCameraMode(Ship);
        if (mission.IsCoverage) ctx.CameraMovement.FrameSurvey();
        else
        {
            int outer = mission.AltitudeGoal || mission.IsRendezvous
                ? Math.Max(mission.Apogee, mission.Target) : mission.Apogee;
            ctx.CameraMovement.FrameOrbit(earth.radius + outer / SimulationUnits.KilometersPerUnit,
                mission.IsEncounter ? 2f : 1.6f, Encounter?.Relay);
        }
        var target = Partner ? Partner : Encounter?.Relay;
        if (target) ctx.UIRoot.FlightUI.Rendezvous.SetMissionTarget(target);
    }

    private static (NBody ship, NBody relay) Spawn(SimContext context, SatelliteSpawner spawner, MissionDefinition mission)
    {
        var earth = context.BodyService.CentralBody;
        double mu = PhysicsConstants.GDouble * earth.TotalMassKilograms;
        if (mission.Rules.UsesWorkspace)
            context.Sky = new SimulationSky(context.BodyRuntimeCoordinator, SimulationSky.FindSun(), mission.Rules.StartUtc);

        // A seeded fleet already has a lead spacecraft. Keep its exact state and propulsion.
        NBody ship;
        if (mission.Rules.Constellation is { } design)
        {
            var members = ConstellationGenerator.Generate(design, PhysicsConstants.MuMeters(earth.TotalMassKilograms),
                SimulationUnits.MetersPerUnit, spawner.RemainingSatelliteSlots);
            ship = spawner.SpawnConstellation(new PlacementSpawnBuilder.ConstellationSpawnData(design, members), out var error);
            if (!ship) throw new InvalidOperationException(error);
        }
        else if (mission.IsEncounter) ship = EncounterFlight.SpawnLead(spawner, mu);
        else
        {
            mission.InitialState(earth.radius, mu, out var pos, out var vel);
            ship = spawner.SpawnSatellite("Survey 01", pos.ToVector3(), MissionDefinition.DryMass, vel.ToVector3(),
                false, fuelMassKg: mission.Fuel);
            if (!ship || !ship.TryConfigurePropulsion(MissionDefinition.Thrust, MissionDefinition.Isp) ||
                !ship.TrySetUnlimitedPropellant(!mission.Finite))
                throw new InvalidOperationException("Could not configure the mission spacecraft.");
        }
        if (mission.IsEncounter)
        {
            foreach (var member in context.BodyService.Satellites)
                if (!member.TrySetUnlimitedPropellant(false) || !member.TryConfigurePropulsion(1000, MissionDefinition.Isp))
                    throw new InvalidOperationException("Could not configure the encounter fleet.");
            return (ship, EncounterFlight.SpawnTraffic(context, spawner, ship, mu));
        }
        NBody relay = null;
        if (mission.IsRendezvous)
        {
            mission.TargetState(earth.radius, mu, out var targetPos, out var targetVel);
            relay = spawner.SpawnSatellite("Relay", targetPos.ToVector3(), 600, targetVel.ToVector3(), false, fuelMassKg: 0);
            if (!relay || !relay.TryConfigurePropulsion(0, MissionDefinition.Isp))
                throw new InvalidOperationException("Could not configure the rendezvous target.");
        }
        return (ship, relay);
    }

    internal MissionFlight(SimContext context, MissionDefinition mission, (NBody ship, NBody relay) crew)
    {
        ctx = context;
        Mission = mission;
        Ship = crew.ship;
        ShipName = Ship.name;
        radius = context.BodyService.CentralBody.radius;
        ctx.BodyRuntimeCoordinator.ObservationInterval = ObservationInterval;
        if (mission.IsEncounter)
        {
            Encounter = new EncounterFlight(ctx, mission, Ship, crew.relay);
            Sample();
            return;
        }
        Partner = crew.relay;
        if (mission.IsCoverage)
        {
            // Coverage is scored against the original fleet, including lost spacecraft.
            fleet = ctx.BodyService.Satellites.ToArray();
            Coverage = new CoverageSurvey(mission.Rules, ctx.Uplinks.Stations, (float)radius);
            if (fleet.Count != Coverage.Total) throw new InvalidOperationException("Starting fleet is incomplete.");
            // The challenge is to design the orbits before launch. Fly passive payloads.
            foreach (var member in fleet)
                if (!member.TryConfigurePropulsion(0, MissionDefinition.Isp))
                    throw new InvalidOperationException("Could not configure the survey payload.");
            Sample();
            return;
        }
        if (Partner) Hold = new RendezvousHold(mission);
        Ship.ImpulseDelivered += RecordImpulse;
        Sample();
        InitialError = Error;
    }

    private double ObservationInterval()
    {
        if (Ended || !Ship) return double.PositiveInfinity;
        if (Encounter != null) return Encounter.Duration - Time;
        if (Coverage != null) return CoverageSurvey.Day - Time;
        // A warp tick can contain the end of one burn and the start of the
        // next. Score the intervening coast at the first unpowered sample.
        if (awaitingCoast && !Ship.isThrusting) return BodyRuntimeCoordinator.BaseSimulationStep;
        double interval = Ship.NextCommand is { } node
            ? ManeuverBurnMath.GetBurnEndTime(node) - Time : double.PositiveInfinity;
        if (Hold != null)
        {
            // Refine the approach near the capture envelope. A 50 s warp tick
            // must not skip a 30 s hold or grant credit across a gap.
            if (Hold.Holding || Hold.RangeKm <= 2 * Mission.Tolerance)
                interval = Math.Min(interval, Math.Min(RendezvousHold.SampleInterval, MissionDefinition.HoldSeconds - Hold.Seconds));
        }
        return interval;
    }

    internal void Disconnect()
    {
        if (Ship) Ship.ImpulseDelivered -= RecordImpulse;
        if (ctx.BodyRuntimeCoordinator && ctx.BodyRuntimeCoordinator.ObservationInterval == ObservationInterval)
            ctx.BodyRuntimeCoordinator.ObservationInterval = null;
    }

    // Several ignitions may be integrated between two mission samples.
    private void RecordImpulse(bool ignition, double deltaV, double3 position, double3 velocity)
    {
        if (Ended) return;
        if (ignition)
        {
            Burns++;
            var earth = ctx.BodyService.CentralBody;
            var orbit = OrbitalCalculations.CalculateOrbitalParameters(earth.TotalMassKilograms,
                earth.state.position, position, velocity);
            double span = orbit.apogeeRadius - orbit.perigeeRadius;
            ignitionFraction = orbit.isValid && span * SimulationUnits.KilometersPerUnit > 30
                ? (math.length(position - earth.state.position) - orbit.perigeeRadius) / span : .5;
        }
        if (ignitionFraction > .85) highBurnDeltaV += deltaV;
        if (ignitionFraction < .15) lowBurnDeltaV += deltaV;
    }

    public void Sample()
    {
        if (Ended) return;
        SampleFlight();
        if (Ended) ctx.BodyRuntimeCoordinator.EndTickAtCurrentSample();
    }

    private void SampleFlight()
    {
        Time = ctx.BodyRuntimeCoordinator.SimulationTimeSeconds;
        if (Encounter != null)
        {
            Failure = Encounter.Sample(Time);
            Time = Math.Min(Time, Encounter.Duration);
            Complete = Failure == null && Time >= Encounter.Duration;
            if (Ship) DeltaV = Ship.DeliveredDeltaVMetersPerSecond;
            return;
        }
        if (Coverage != null)
        {
            SampleCoverage();
            return;
        }
        if (!Ship || ctx.BodyRuntimeCoordinator.IsPendingRemoval(Ship))
        {
            Failure = Hold != null && (!Partner || ctx.BodyRuntimeCoordinator.IsPendingRemoval(Partner))
                ? "Collision with Relay" : "Spacecraft lost";
            return;
        }

        FuelLeft = Ship.FuelMassKilograms;
        UnlimitedFuel = Ship.UnlimitedPropellant;
        ThrustNewtons = Ship.EffectiveThrustNewtons;
        IspSeconds = Ship.SpecificImpulseSeconds;
        var orbit = BodyOrbit.Parameters(Ship, ctx.BodyService);
        double delivered = Ship.DeliveredDeltaVMetersPerSecond;
        double increment = delivered - DeltaV;
        current = orbit;
        Bound = orbit.isValid && orbit.eccentricity < 1 && orbit.apogeeRadius > 0;
        Apogee = OrbitalCalculations.RadialAltitudeKm(orbit.apogeeRadius, radius);
        Perigee = OrbitalCalculations.RadialAltitudeKm(orbit.perigeeRadius, radius);
        DeltaV = delivered;

        // Recovery begins on an unsafe orbit. Fail on actual entry into the
        // exclusion zone, not on the prediction the player is here to fix.
        if (Mission.Task == Objective.Recovery &&
            (math.length(Ship.state.position - ctx.BodyService.CentralBody.state.position) - radius)
                * SimulationUnits.KilometersPerUnit < MissionDefinition.Floor)
        {
            Failure = "Below 250 km";
            return;
        }

        bool empty = !UnlimitedFuel && FuelLeft <= 0;
        bool burning = increment > 0 || Ship.isThrusting;
        awaitingCoast = burning;
        if (Hold != null)
        {
            if (!Partner || ctx.BodyRuntimeCoordinator.IsPendingRemoval(Partner))
            {
                Failure = "Relay lost";
                return;
            }
            Hold.Sample(Time, Partner.state.position - Ship.state.position, Partner.state.velocity - Ship.state.velocity,
                !burning && Bound && Perigee >= MissionDefinition.Floor);
            if (burning || (Hold.Holding && !Hold.Complete)) return;
        }
        else if (!empty && burning) return;
        Complete = OnTarget;
        if (!Complete && empty) Failure = "Propellant exhausted";
    }

    private void SampleCoverage()
    {
        var earth = ctx.BodyService.CentralBody;
        for (int i = 0; i < fleet.Count; i++)
        {
            var body = fleet[i];
            if (!body || ctx.BodyRuntimeCoordinator.IsPendingRemoval(body))
            {
                Failure = "Spacecraft lost";
                return;
            }
            Coverage.Positions[i] = body.state.position - earth.state.position;
            Coverage.Velocities[i] = body.state.velocity - earth.state.velocity;
        }
        Coverage.Advance(Time);
        if (Time < CoverageSurvey.Day) return;
        Time = CoverageSurvey.Day;
        Complete = OnTarget;
        if (!Complete) Failure = Coverage.Reached < fleet.Count ? "Missed ground contact" : "Coverage below target";
    }

    public string Analysis()
    {
        if (Failure == "Collision with Relay")
            return "The paths crossed before the speed match. Leave a little separation at the return point and center the matching burn there. You only need to fly alongside Relay.";
        if (Failure == "Spacecraft lost") return "Keep perigee above 250 km. Watch the low point of the predicted orbit before committing a maneuver.";
        if (Mission.Task == Objective.Recovery)
            return Complete ? "The spacecraft stayed clear of the 250 km limit. Speeding up near apogee raised the next low point before the descent."
                : "Use the first apogee. A short prograde burn there raises perigee while keeping the high point near 1,100 km.";
        if (Mission.Task == Objective.LongExposure)
            return Complete ? "The period sets the size of the orbit. You kept the same schedule while stretching the orbit enough to spend longer near apogee."
                : "Aim for about 552 × 1,437 km. Set the high point first, then adjust the low point from there. Check both readings in the preview.";
        if (Mission.Task == Objective.InclinedArrival)
            return Complete ? "You matched the direction of Relay’s tilted orbit and braked into formation. Matching altitude alone would have left a sideways drift."
                : "Change planes at the first equator crossing opposite your starting position. Descend in Relay’s plane and keep enough fuel to brake again.";
        if (Hold != null && Mission.Task != Objective.Phase)
            return Complete ? "You arrived alongside Relay with matching velocity. Departure timing controlled the gap, and the arrival burn kept it from growing."
                : "Check the arrival altitude and plane first. If you missed along the orbit, shift departure time. Save enough fuel to circularize at Relay.";
        if (Hold != null)
            return Complete ? "You matched Relay’s motion and stayed nearby for 30 seconds. A fast flyby would have covered the same distance without holding formation."
                : "Reserve fuel to match Relay’s speed. A longer phasing maneuver lets you close the same gap with a smaller change in period.";
        if (Mission.Task == Objective.TimedOrbit)
            return Complete ? "Your orbit is nearly circular and on schedule. Period fixes the size of the orbit, while eccentricity limits its shape."
                : "Aim for a 519 km low point first. Finish with a second retrograde burn there, checking both period and eccentricity.";
        if (Mission.HasPlaneGoal)
            return Complete ? "Changing the plane at high altitude kept the cost down. Opposite in-plane burns set the two ends of the orbit."
                : Math.Abs(Inclination - Mission.TargetTilt) > Mission.TiltTolerance
                    ? "Check your inclination at the highest crossing. Turn the plane before lowering apogee, when speed is lowest."
                    : "Your tilt is in range. Adjust the low point at apogee and the high point at perigee.";
        if (Mission.Task == Objective.Transfer)
            return Complete ? "The entire new orbit lies above the old one. The arrival burn lifted the low point while preserving an elliptical path."
                : "Check the two burns separately. Reach 1,200 km from perigee, then lift the opposite side to 800 km from the new apogee.";
        if (Mission.Task == Objective.Shape)
            return Complete ? "The orbit now has the requested shape. Eccentricity depends on the ratio of the two orbital radii, measured from Earth’s center."
                : "Try lifting apogee with a prograde burn at perigee. Lowering perigee instead can breach the 250 km floor.";
        if (Mission.Task == Objective.Period)
            return Complete ? "Each revolution now takes about 100 minutes. Orbits with the same semi-major axis share a period even if their shapes differ."
                : Metric > Mission.MetricTarget ? "The period is too long. Shorten the prograde burn and check the predicted period before ignition."
                : "To lengthen the period with limited fuel, add speed near perigee. Circularization would cost extra fuel and change the period again.";
        if (Mission.Task == Objective.Tilt)
            return Complete ? "Thrust perpendicular to the orbital plane turned your velocity vector. The slower you travel, the less thrust it takes to change its direction."
                : "Plan a Normal burn near apogee, where speed is lowest. Adjust duration using inclination and keep perigee above 250 km.";
        if (Mission.Task == Objective.Climb)
            return Complete ? "You reached the higher orbit and stayed there. The arrival burn raised the low point so the spacecraft no longer falls back to its starting altitude."
                : Math.Abs(Apogee - Mission.Target) > Mission.Tolerance
                    ? "Aim the first burn at perigee and check for a 1,000 km apogee before planning the arrival burn."
                    : "The high point is in range. Reserve enough fuel to raise perigee with a prograde burn at the new apogee.";
        if (Mission.Task == Objective.Widen && Complete)
            return "Your orbit now spans 700 km in altitude. Speeding up at the low point lifts the high point, while slowing down at the high point lowers the low point.";
        if (Mission.Task == Objective.Trim)
            return Complete ? "You lowered apogee while preserving perigee. A retrograde burn at the low point lets you trim the high point precisely."
                : "Keep the low point at 400 km. Center retrograde thrust there and stop when the predicted high point reaches 700 km.";
        if (Mission.Task is Objective.Reshape or Objective.Widen)
            return Complete ? "Both ends are in range. The orbit now stays between the two altitude limits without needing to be circular."
                : Math.Abs(Perigee - Mission.LowTarget) > Math.Abs(Apogee - Mission.Target)
                    ? "Perigee had the larger error. Adjust it at apogee. Use prograde to raise it or retrograde to lower it."
                    : "Apogee had the larger error. Adjust it at perigee. Use retrograde to lower it or prograde to raise it.";
        if (Mission.Task == Objective.Descend)
            return Complete ? "Both ends of the orbit are now near 400 km. Slowing down at the low point kept the spacecraft from climbing back out."
                : "Reserve fuel for the second burn. Lower perigee to 400 km, coast there, then slow down again to lower apogee.";
        if (Mission.Task == Objective.Circularize)
            return Complete ? "The low point now matches the high point within tolerance. Speeding up near apogee raised the opposite side of the orbit."
                : "Center a prograde burn on apogee. Watch both altitudes. Once they meet, extra speed stretches the orbit again.";
        if (!Complete && highBurnDeltaV > DeltaV * .5)
            return "Most of your delta-v went into burns starting near apogee. Prograde thrust there lifts perigee first. Wait for the low point to raise the far side.";
        if (Bound && Apogee > MissionDefinition.Goal + Mission.Tolerance)
            return "You overshot the target. Try a shorter burn and make the final adjustment at 1x speed.";
        if (Complete && lowBurnDeltaV > DeltaV * .5)
            return "You concentrated thrust near perigee. At higher orbital speed, each prograde impulse adds more orbital energy and lifts the far side efficiently.";
        return Complete ? "Your orbit now reaches the observation altitude. Only the high point needed to change, so no circularization burn was required."
            : "Try a short prograde burn near perigee. Check the predicted apogee and remaining fuel before committing.";
    }
}
