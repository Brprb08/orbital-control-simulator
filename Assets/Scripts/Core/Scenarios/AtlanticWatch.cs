using System;
using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;
using Craft = ScenarioData.Craft;
using Spawn = PlacementSpawnBuilder.SpawnData;

// A sandbox starting state. There are no scripted events or state checks
// after launch. Even the crossing orbits are ordinary coasting bodies.
internal static class AtlanticWatch
{
    private const double Units = SimulationUnits.MetersPerUnit;
    private const double Axis = PhysicsConstants.EarthRadiusMeters + 950000;
    private const float Area = 4, Drag = 2.2f;
    private const double Fuel = 65, DryMass = 750;
    internal const int FirstPass = 3600, SecondPass = 7050;
    private static readonly DateTime Start = new(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc);

    internal static ScenarioData Create(double muMeters)
    {
        // Put the lead over the Svalbard station when the first crossing
        // enters the warning horizon. The real elevation mask decides contact.
        double lead = FirstPass - ConjunctionSweep.Horizon;
        double raan = SimulationSky.Greenwich(Start.AddSeconds(lead)) + 15.4 - 90;
        double anomaly = 90 - math.degrees(Math.Sqrt(muMeters / (Axis * Axis * Axis)) * lead);
        // With an odd number of slots, phase 1 puts the two opposing
        // planes at their common node simultaneously.
        var design = new ConstellationDefinition("Tern", DryMass, Axis, 0, 70, 0, raan, 360, 4, 3, 2, anomaly, Fuel);
        var fleet = ConstellationGenerator.Generate(design, muMeters, Units);
        double mu = muMeters / (Units * Units * Units);
        var bodies = new List<Craft>(fleet.Count + 3);

        // Rotate a single perturbed orbit into each plane. Giving every
        // latitude the same circular speed creates unequal periods with J2.
        Spawn AtPhase(string name, int plane, double turns)
        {
            var reference = fleet[0].Spawn;
            double yaw = math.radians(design.RaanSpreadDeg * plane / design.Planes);
            if (!FormationSpacing.TryPhaseOffset(reference.ExactPosition, reference.ExactVelocity, mu,
                turns % 1, PhysicsConstants.EarthJ2Scale, DryMass + Fuel, out var p, out var v))
                throw new InvalidOperationException("Could not place the survey slots.");
            return new Spawn(name, DryMass, FormationSpacing.RotateNode(p, yaw), FormationSpacing.RotateNode(v, yaw), Fuel);
        }

        var secondObserver = default(Spawn);
        var survey = new ScenarioData.Survey {
            latitude = SurveyRegion.Atlantic.Latitude, longitude = SurveyRegion.Atlantic.Longitude,
            window = 3600, ground = new long[SurveyRegion.Cells], recorders = new ScenarioData.Recorder[fleet.Count]
        };
        const string group = "tern";
        for (int i = 0; i < fleet.Count; i++)
        {
            var member = fleet[i];
            var spawn = AtPhase(member.Spawn.Name, member.PlaneIndex, design.SlotTurns(member.SlotIndex, member.PlaneIndex));
            if (i == 4) secondObserver = spawn;
            var p = spawn.ExactPosition;
            var v = spawn.ExactVelocity;
            // One spacecraft was deployed 10 km high. Its period, and hence
            // the time before the spacing monitor flags drift, follow from r.
            if (i == fleet.Count - 1)
            {
                double scale = (Axis + 10000) / Axis;
                p *= scale;
                v /= Math.Sqrt(scale);
            }
            var craft = Satellite(spawn.Name, p, v, Fuel);
            craft.group = group;
            craft.plane = member.PlaneIndex;
            craft.slot = member.SlotIndex;
            bodies.Add(craft);
            survey.recorders[i] = new ScenarioData.Recorder { body = craft.id, images = new long[SurveyRegion.Cells] };
        }
        bodies.Add(Crossing("Spent stage", fleet[0].Spawn, mu, FirstPass, 3, 52));
        bodies.Add(Crossing("Drifter", secondObserver, mu, SecondPass, 390, -66));
        var spare = AtPhase("Tern spare", 0, -2.5 / 360);
        bodies.Add(Satellite(spare.Name, spare.ExactPosition, spare.ExactVelocity, Fuel));

        var stations = new[] {
            GroundNetwork.Make("Svalbard", 78.23f, 15.4f),
            GroundNetwork.Make("Goose Bay", 53.32f, -60.42f),
            GroundNetwork.Make("Faial", 38.58f, -28.72f)
        };
        for (int i = 0; i < stations.Length; i++) stations[i].id = i + 1;
        stations[1].offlineFrom = 1800;
        stations[1].offlineUntil = 5400;
        var light = SimulationSky.Direction(Start);
        var pivot = Quaternion.Euler(54, Mathf.Atan2(-light.x, -light.z) * Mathf.Rad2Deg, 0);
        return new ScenarioData {
            saveVersion = 2, name = "Atlantic Watch", selectedId = bodies[0].id, gameVersion = Application.version,
            enableJ2 = true, sidereal = true, dynamicSun = true, utcTicks = Start.Ticks,
            paused = true, warp = 1, cameraMode = (int)CameraMode.Earth, distance = 2320,
            cameraPosition = new float[3], cameraRotation = ScenarioSnapshot.Rot(Quaternion.identity),
            pivotRotation = ScenarioSnapshot.Rot(pivot), earthRotation = ScenarioSnapshot.Rot(Quaternion.identity),
            satellites = bodies.ToArray(), constellations = new[] { ScenarioData.Layout.FromDefinition(group, design) },
            communications = new ScenarioData.Communications {
                requireUplink = true, beamDeg = 150, elevationDeg = 10, selectedId = bodies[0].id,
                stations = stations, nextId = stations.Length + 1, focus = 1, survey = survey
            }
        };
    }

    private static Craft Satellite(string name, double3 p, double3 v, double fuel) => new() {
        id = Guid.NewGuid().ToString("N"), name = name, positionM = ScenarioSnapshot.SI(p), velocityMps = ScenarioSnapshot.SI(v),
        dryKg = DryMass, fuelKg = fuel, fuelReferenceKg = fuel, radiusM = 4, density = 1.225e9f,
        thrustN = fuel > 0 ? 1000 : 0, ispS = 320, throttle = 1, dragAreaM2 = Area, dragCoefficient = Drag,
        direction = ScenarioSnapshot.Vec(Vector3.right), slew = 30, roll = 1,
        rotation = ScenarioSnapshot.Rot(Quaternion.LookRotation(v.ToVector3(), p.ToVector3()))
    };

    // Propagate the observer to the crossing, rotate the velocity around
    // the local radial axis, then fly the other orbit back to the start.
    private static Craft Crossing(string name, Spawn observer, double mu, double time, double offsetMeters, double angle)
    {
        const float areaUnits = (float)(Area / (Units * Units));
        var coast = new CoastPath(observer.ExactPosition, observer.ExactVelocity,
            DryMass + Fuel, PhysicsConstants.EarthJ2Scale, Drag, areaUnits);
        if (!coast.At(mu, time, out var p, out var v)) throw new InvalidOperationException("Could not propagate the survey orbit.");
        var radial = math.normalize(p);
        var normal = math.normalize(math.cross(p, v));
        var along = math.cross(normal, radial);
        double radians = math.radians(angle);
        var direction = along * Math.Cos(radians) + normal * Math.Sin(radians);
        var position = p + radial * (offsetMeters / Units);
        var velocity = radial * math.dot(v, radial) + direction * Math.Sqrt(mu / math.length(position));
        var traffic = new CoastPath(position, velocity, DryMass, PhysicsConstants.EarthJ2Scale, Drag, areaUnits);
        if (!traffic.At(mu, -time, out p, out v)) throw new InvalidOperationException("Could not propagate the crossing orbit.");
        return Satellite(name, p, v, 0);
    }
}
