using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Unity.Mathematics;

// Version 2 wire format. Distances are SI, axes are the simulator's inertial X/Y/Z.
// Never put Unity objects in these records. IO and validation run on a worker.
public sealed class ScenarioData
{
    public int saveVersion;
    // Absent flags in older saves preserve point gravity and enabled drag.
    public bool enableJ2, disableDrag;
    public ScenarioPlan plan;
    public Workspace workspace;
    public Formation formation;
    public sealed class Formation
    {
        public string controlled, target;
        public double arrival;
    }
    public sealed class Workspace
    {
        public bool folded, overlays, trajectory, origin, apsides, vectors;
        public int telemetry, panel;
        public string rendezvousTarget;
        public bool framePair;
        public PairCamera pairCamera;
        public int plotView, plotSpan;
    }
    // Optional in v2. The ordinary orbit camera remains the return pose.
    public sealed class PairCamera
    {
        public float yaw, pitch, zoom;
        public float[] side;
    }
    public string name, createdUtc, modifiedUtc, gameVersion, selectedId;
    public double simulationSeconds;
    // Absolute UTC at the saved instant. Zero identifies pre-astronomy saves.
    public long utcTicks;
    public bool sidereal, dynamicSun;
    public int step, cameraMode;
    public bool paused;
    public float warp, distance;
    public float[] earthRotation, pivotRotation, cameraRotation, cameraPosition;
    public Craft[] satellites;
    public Layout[] constellations;
    public Communications communications;

    public sealed class Craft
    {
        public string id, name, group;
        public ScenarioPlan.Command[] orders;
        public string[] history;
        public double[] positionM, velocityMps;
        public double dryKg, fuelKg, fuelReferenceKg, deltaVMps;
        public float radiusM, thrustN, ispS, throttle, dragAreaM2, dragCoefficient, density;
        public bool unlimited, departed, snap;
        public int plane, slot, pointing, resumePointing;
        public SpacingTimer spacing;
        public bool maintenanceExcluded;
        public float[] rotation, direction;
        public float slew, roll;
    }

    // Optional in v2. Recompute the signed error from live states on load.
    public sealed class SpacingTimer
    {
        public double since;
        public bool ahead, confirmed;
    }

    public sealed class Layout
    {
        public string id, name;
        public int planes, slots, phase;
        // Absent in saves that deployed elliptical fleets at equal angles.
        public bool timeSpaced;
        public double massKg, fuelKg, axisM, eccentricity, inclinationDeg, perigeeDeg, raanDeg, spreadDeg, anomalyDeg;

        internal static Layout FromDefinition(string id, ConstellationDefinition d) => new()
        {
            id=id, name=d.NamePrefix, planes=d.Planes, slots=d.SatellitesPerPlane, phase=d.WalkerPhase,
            massKg=d.Mass, fuelKg=d.FuelMassKg, axisM=d.SemiMajorAxisMeters, eccentricity=d.Eccentricity,
            inclinationDeg=d.InclinationDeg, perigeeDeg=d.ArgumentOfPerigeeDeg, raanDeg=d.RaanStartDeg,
            spreadDeg=d.RaanSpreadDeg, anomalyDeg=d.TrueAnomalyOffsetDeg, timeSpaced=!d.LegacyAngleSpacing
        };

        internal ConstellationDefinition Definition() => new(name, massKg, axisM, eccentricity,
            inclinationDeg, perigeeDeg, raanDeg, spreadDeg, planes, slots, phase, anomalyDeg, fuelKg,
            legacyAngleSpacing: !timeSpaced);
    }

    public sealed class Site
    {
        public int id;
        public float[] normal;
        public string name;
        public int channels;
        public bool disabled, localMask;
        public float elevation;
        public double offlineFrom, offlineUntil;
        internal Site Copy()
        {
            var copy = (Site)MemberwiseClone();
            copy.normal = (float[])normal?.Clone();
            return copy;
        }
        internal int Capacity => channels==0 ? 1 : channels;
    }

    // Accepted station keeping intent. Rebuild all transient search and
    // clearance work from the loaded flight state.
    public sealed class Maintenance
    {
        public string body, reference, batch;
        public double nextAttempt, fuelLimit, delay;
        public int attempts;
        public bool wholePlane, preferEarlier;
        // Immutable starting guesses only. Never scheduled without a new prediction.
        public ScenarioPlan.Command[] estimate;
        internal Maintenance Copy() => (Maintenance)MemberwiseClone();
    }

    public sealed class Upload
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
        internal Upload Snapshot() => (Upload)MemberwiseClone();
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

    // One-based sample numbers. Zero means that a cell has never been observed.
    public sealed class Survey
    {
        public double epoch, latitude, longitude, lastReceipt;
        public int window, first, lastStation;
        public long[] ground;
        public long sample, deliveries, interruptions;
        public string lastSender, priority;
        public Recorder[] recorders;

        internal bool Valid(double now, HashSet<string> ids, HashSet<int> sites)
        {
            // New scenario templates may start exactly at the first sample.
            if (!Range(epoch, now) || sample < 0 || sample > 1 + 1e13 / SurfaceSurvey.Cadence ||
                (sample == 0 && (now != epoch || deliveries != 0 || interruptions != 0)) ||
                (sample > 0 && (epoch + (sample - 1) * (double)SurfaceSurvey.Cadence > now ||
                    epoch + sample * (double)SurfaceSurvey.Cadence <= now)) ||
                !Range(Math.Abs(latitude), SurveyRegion.LatitudeLimit) || !Range(Math.Abs(longitude), 180) ||
                window is not (900 or 3600 or 21600) || recorders == null || recorders.Length > ids.Count ||
                !Range(first, Math.Max(0, recorders.Length - 1)) || deliveries < 0 || interruptions < 0 ||
                !Range(lastReceipt, now) || lastStation < 0 || lastStation >= 100000000 ||
                (deliveries > 0 && (lastStation == 0 || !TextOK(lastSender, 128)))) return false;

            bool ValidStamps(long[] stamps) => stamps?.Length == SurveyRegion.Cells && stamps.All(t => t >= 0 && t <= sample);
            var seen = new HashSet<string>();
            return ValidStamps(ground) && recorders.All(r => r != null && ids.Contains(r.body) && seen.Add(r.body) &&
                (r.station == 0 || sample > 0 && sites.Contains(r.station)) && ValidStamps(r.images)) &&
                (string.IsNullOrEmpty(priority) || seen.Contains(priority));
        }
    }

    public sealed class Recorder
    {
        public string body;
        public int station;
        public long[] images;
    }

    public sealed class Communications
    {
        public float beamDeg = 180, elevationDeg;
        public int cones, links, layer = 1, globe, focus = -1, nextId = 1, scope;
        public bool beamOutline, requireUplink;
        public int stationBudget;
        public Upload[] outbox;
        public GroundReport[] lastReports;
        public Maintenance[] maintenance;
        public FleetOperation[] operations;
        public string lastBatch;
        public int batchSize, batchDelivered, batchCompleted;
        public FleetView fleet;
        public Survey survey;
        public string selectedId;
        public Site[] stations = Array.Empty<Site>();
    }

    public sealed class FleetView
    {
        public string body, search, groupKey;
        public int tab, filter, sort, page;
        public bool flat, descending;
        public string[] expanded;
    }

    internal static bool TextOK(string s, int limit) => SimulationLimits.ValidText(s, limit);
    private static bool Range(double n, double max, double min = 0) => n >= min && n <= max;
    private static bool Vector(float[] v, int size, bool unit = true) =>
        v != null && v.Length == size && v.All(x => Math.Abs(x) < 1e7) &&
        (!unit || Math.Abs(v.Sum(x => x * x) - 1) < .002);
    private static double Length(double[] v) => v?.Length == 3 ? Math.Sqrt(v.Sum(x => x*x)) : double.NaN;

    private static bool Valid(Layout g) =>
        g != null && TextOK(g.id, 100) && g.Definition().ValidationError() == null;

    private static string Invalid(Craft c)
    {
        if (c == null || !TextOK(c.id,100) || !TextOK(c.name,128)) return "invalid name or identifier";
        if (!Range(Length(c.positionM), 4.01e8)) return "position outside simulation bounds";
        if (!Range(Length(c.velocityMps), 1e7)) return "invalid velocity";
        if (!SimulationLimits.ValidMasses(c.dryKg,c.fuelKg) || !Range(c.deltaVMps,1e15)) return "invalid mass, fuel or delta-v";
        if (!Range(c.radiusM,301,1) || !Range(c.dragAreaM2,SimulationLimits.MaxDragAreaM2) || !Range(c.dragCoefficient,1e6) ||
            !Range(c.density,1e16)) return "invalid size or drag";
        // Use the same Earth-relative axes and physical radii as live collision checks.
        var offset = new double3(c.positionM[0], c.positionM[1], c.positionM[2]) / SimulationUnits.MetersPerUnit;
        if (Wgs84.Inside(offset, (float)PhysicsConstants.EarthRadiusUnits, c.radiusM / SimulationUnits.MetersPerUnit))
            return "position outside simulation bounds";
        if (!Range(c.thrustN,NBody.MaxThrustNewtons) || !Range(c.ispS,SimulationLimits.MaxIspSeconds,SimulationLimits.MinIspSeconds) ||
            !Range(c.throttle,SimulationLimits.MaxThrustScale) || !Range(c.thrustN*c.throttle,NBody.MaxThrustNewtons)) return "invalid engine";
        if (!Vector(c.rotation,4) || !Vector(c.direction,3,false) || !Range(c.pointing,8) ||
            !Range(c.resumePointing,7) || !Range(c.slew,1e6) || !Range(c.roll,1)) return "invalid attitude";
        return null;
    }

    // Called on a detached snapshot only. Loading may recover individual records.
    internal List<string> Validate()
    {
        if (saveVersion == 1) { plan=null; saveVersion=2; }
        if (saveVersion != 2) throw new InvalidDataException($"Unsupported scenario version {saveVersion}.");
        if (utcTicks < 0 || utcTicks > DateTime.MaxValue.Ticks)
            throw new InvalidDataException("Invalid simulation UTC.");
        if (!TextOK(name,80) || !Range(simulationSeconds,1e13) || step < 0 || !Range(warp,TimeController.MaxWarp,TimeController.MinWarp) ||
            !Vector(earthRotation,4) || !Range(cameraMode,2) || !Vector(pivotRotation,4) ||
            !Vector(cameraRotation,4) || !Vector(cameraPosition,3,false) || !Range(distance,1e7,.001))
            throw new InvalidDataException("Invalid scenario header, clock or camera.");
        if (satellites == null || constellations == null || satellites.Length > SimulationLimits.MaxSatellites ||
            constellations.Length > SimulationLimits.MaxSatellites)
            throw new InvalidDataException("Missing or oversized satellite or constellation list.");
        var issues = new List<string>();
        var groups = new Dictionary<string,Layout>();
        foreach (var layout in constellations)
            if (!Valid(layout) || !groups.TryAdd(layout.id,layout))
                issues.Add("Invalid or duplicate constellation design skipped.");
        var ids = new HashSet<string>();
        var slots = new HashSet<(string,int,int)>();
        var keep = new List<Craft>();
        foreach (var c in satellites)
        {
            string reason = Invalid(c);
            if (reason != null || !ids.Add(c.id))
            {
                issues.Add($"{(TextOK(c?.name,128) ? c.name : "Satellite")} skipped - {reason ?? "duplicate ID"}.");
                continue;
            }
            if (!string.IsNullOrEmpty(c.group) && (!groups.TryGetValue(c.group,out var g) ||
                c.plane < 0 || c.slot < 0 || c.plane >= g.planes || c.slot >= g.slots ||
                !slots.Add((c.group,c.plane,c.slot))))
            {
                c.group = null;
                issues.Add($"{c.name} kept as an independent satellite. Invalid slot.");
            }
            if (string.IsNullOrEmpty(c.group)) c.maintenanceExcluded = false;
            if (c.spacing != null && (c.maintenanceExcluded || string.IsNullOrEmpty(c.group) || !Range(c.spacing.since, simulationSeconds)))
                c.spacing = null;
            keep.Add(c);
        }
        if (keep.Count == 0 && satellites.Length > 0) throw new InvalidDataException("No valid satellites remain.");
        satellites = keep.ToArray();
        var used = new HashSet<string>(keep.Select(c => c.group));
        constellations = groups.Values.Where(g => used.Contains(g.id)).ToArray();
        if (selectedId != null && !ids.Contains(selectedId))
        {
            selectedId = null;
            issues.Add("Tracked satellite unavailable. Camera selection reset.");
        }
        if (workspace?.rendezvousTarget != null &&
            (selectedId == null || selectedId == workspace.rendezvousTarget || !ids.Contains(workspace.rendezvousTarget)))
            workspace.rendezvousTarget = null;
        if (workspace?.pairCamera is { } view && (!workspace.framePair || workspace.rendezvousTarget == null ||
            !float.IsFinite(view.yaw) || !float.IsFinite(view.pitch) || !float.IsFinite(view.zoom) ||
            view.zoom <= 0 || (view.side != null && !Vector(view.side, 3))))
            workspace.pairCamera = null;
        if (formation != null && (formation.controlled == formation.target ||
            !ids.Contains(formation.controlled) || !ids.Contains(formation.target) ||
            !Range(formation.arrival, simulationSeconds) ||
            simulationSeconds - formation.arrival >= RendezvousPlanner.SafeCoastSeconds))
            formation = null;
        var comm = communications;
        if (comm == null || comm.stations == null || comm.stations.Length > 64 || !Range(comm.beamDeg,180,1) ||
            !Range(comm.elevationDeg,89) || !Range(comm.cones,2) || !Range(comm.links,2) ||
            !Range(comm.layer,3) || !Range(comm.globe,2) || !Range(comm.scope,2))
            throw new InvalidDataException("Invalid communications settings.");
        comm.stationBudget=Math.Clamp(comm.stationBudget,0,64);
        var sites = new HashSet<int>();
        comm.stations = comm.stations.Where(s =>
        {
            if (s != null && s.id > 0 && s.id < 100000000 && Vector(s.normal,3) && GroundNetwork.Valid(s) && sites.Add(s.id)) return true;
            issues.Add("Invalid or duplicate ground station skipped.");
            return false;
        }).ToArray();
        if (!sites.Contains(comm.focus)) comm.focus = comm.stations.FirstOrDefault()?.id ?? -1;
        comm.nextId = Math.Max(sites.Count == 0 ? 1 : sites.Max()+1, Math.Clamp(comm.nextId,1,100000000));
        if (comm.survey != null && !comm.survey.Valid(simulationSeconds, ids, sites))
        {
            comm.survey = null;
            issues.Add("Invalid survey record skipped.");
        }
        if (comm.outbox!=null)
        {
            var packets=new HashSet<string>();
            comm.outbox=comm.outbox.Where(p=>{
                if (!GroundUplinks.Valid(p,ids,simulationSeconds) || !packets.Add(p.id))
                { issues.Add("Invalid or duplicate uplink skipped."); return false; }
                if (!sites.Contains(p.station)) p.station=0;
                if (p.lastStation is <0 or >=100000000) p.lastStation=0;
                return true;
            }).ToArray();
        }
        if (comm.lastReports!=null)
        {
            var reported=new HashSet<string>();
            comm.lastReports=comm.lastReports.Where(r=>r!=null && ids.Contains(r.body) &&
                r.ended>=0 && r.ended<=simulationSeconds && r.station is >=0 and <100000000 &&
                r.state is FleetState.Onboard or FleetState.Expired or FleetState.Failed or FleetState.Withdrawn &&
                TextOK(r.command,128) && !(r.reason?.Length>512) && reported.Add(r.body)).ToArray();
        }
        if (plan != null && !plan.Valid(ids,simulationSeconds))
        {
            issues.Add("Invalid schedule or missing spacecraft. Entire flight plan skipped.");
            plan=null;
        }
        foreach (var craft in satellites)
        {
            if (craft.orders!=null && (craft.id==plan?.body || craft.id==plan?.target ||
                !new ScenarioPlan {body=craft.id,burns=craft.orders}.Valid(ids,simulationSeconds)))
            {
                craft.orders=null;
                issues.Add("Conflicting or invalid onboard schedule skipped.");
            }
            if (craft.history!=null)
                craft.history=craft.history.Where(s=>!string.IsNullOrEmpty(s) && s.Length<=256).Take(32).ToArray();
        }
        FleetJournal.Reconcile(this,issues);
        return issues;
    }
}
