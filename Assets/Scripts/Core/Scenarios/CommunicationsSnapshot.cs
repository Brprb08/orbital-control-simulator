using System;
using System.Collections.Generic;
using System.Linq;

// The v2 file combines radio state and view preferences. The simulation can
// round-trip independently, even before the map has ever been constructed.
internal static class CommunicationsSnapshot
{
    internal static ScenarioData.Communications Capture(SimContext ctx)
    {
        var radio = ctx.Uplinks;
        var stations = radio.Stations;
        return new ScenarioData.Communications
        {
            requireUplink = ctx.GroundControl, survey = ctx.Survey?.Capture(),
            stationBudget = stations.Budget, nextId = stations.NextId,
            stations = stations.Capture(),
            beamDeg = stations.Mask.Width, elevationDeg = stations.Mask.Elevation,
            operations = ctx.Journal.Capture(), maintenance = ctx.Maintenance.Capture(),
            lastReports = radio.CaptureReports(), outbox = radio.Capture(),
            lastBatch = ctx.Journal.LastBatch, batchSize = ctx.Journal.BatchSize,
            batchDelivered = ctx.Journal.Delivered, batchCompleted = ctx.Journal.Completed
        };
    }

    internal static void Restore(SimContext ctx, ScenarioData.Communications data, Dictionary<string,NBody> byId)
    {
        var radio = ctx.Uplinks;
        ctx.GroundControl = data.requireUplink;
        radio.Stations.Restore(data.stations, data.stationBudget, data.nextId,
            new CoverageMask(data.beamDeg, data.elevationDeg));
        radio.Restore(data.outbox, byId, data.lastReports);
        ctx.SetSurvey(data.survey == null ? null : new SurfaceSurvey(ctx, data.survey, byId));
        // Maintenance jobs refer to rows in the restored journal.
        ctx.Journal.Restore(data.operations);
        if (data.lastReports==null) radio.RecoverReports(byId);
        ctx.Maintenance.Restore(data.maintenance, byId);
        ctx.Journal.RestoreProgress(data.lastBatch, data.batchSize, data.batchDelivered, data.batchCompleted);
    }

    // A two-burn transfer can be restored before departure or during the coast.
    // The remaining legs must be consecutive and start at the next unflown leg.
    private static bool ValidOnboard(FleetJournal journal, string body, ScenarioPlan.Command[] nodes)
    {
        for (int i = 0; i < nodes.Length; i++)
        {
            var node = nodes[i];
            if (node.batch == null) continue;
            if (node.leg is < 0 or > 1) return false;
            var row = journal.Find(node.batch, body);
            if (row != null && (row.state is not (FleetState.Onboard or FleetState.Executing) ||
                node.leg != row.completed)) return false;
            // There are at most four commands per spacecraft.
            for (int j = 0; j < i; j++)
                if (nodes[j].batch == node.batch) return false;
            if (!node.moreInBatch) continue;
            if (node.leg != 0 || i + 1 == nodes.Length) return false;
            var arrival = nodes[++i];
            if (arrival.batch != node.batch || arrival.leg != 1 || arrival.moreInBatch) return false;
        }
        return true;
    }

    // Validation can drop invalid packets or schedules independently of history.
    // Never recreate flight orders from a history row or leave that row waiting forever.
    internal static void Reconcile(ScenarioData data,List<string> issues)
    {
        var comm=data.communications;
        if (comm == null) return;
        var journal=new FleetJournal();
        journal.Restore(comm.operations);
        if (journal.Records.Count != (comm.operations?.Length ?? 0)) issues.Add("Invalid or excess fleet history skipped.");
        var onboard=new HashSet<(string,string,int)>();
        foreach(var craft in data.satellites)
        {
            bool tracked = data.plan?.body == craft.id;
            var nodes = tracked ? data.plan.burns : craft.orders;
            if (nodes==null) continue;
            if (!ValidOnboard(journal, craft.id, nodes))
            {
                // Later burns depend on the earlier trajectory. Keep other spacecraft intact.
                if (tracked) data.plan = null;
                else craft.orders = null;
                issues.Add($"Conflicting fleet orders on {craft.name}. Schedule skipped.");
                continue;
            }
            foreach(var n in nodes) if (n.batch!=null) onboard.Add((n.batch,craft.id,n.leg));
        }
        // Packet IDs identify transmissions. A fleet approval authorizes only one delivery
        // per spacecraft, even if the file contains another copy with a different packet ID.
        var packets=new Dictionary<(string,string),UplinkPacket>();
        if (comm.outbox != null)
        {
            var perBody = new Dictionary<string,int>();
            comm.outbox = comm.outbox.Where(p =>
            {
                if (p.batch != null && (journal.Find(p.batch, p.body) is { Pending: false } ||
                    onboard.Contains((p.batch, p.body, 0)) || onboard.Contains((p.batch, p.body, 1)) ||
                    packets.ContainsKey((p.batch, p.body))))
                {
                    issues.Add("Duplicate or already processed fleet upload skipped.");
                    return false;
                }
                // Rejected copies must not occupy a slot ahead of a genuine order.
                perBody.TryGetValue(p.body, out int count);
                if (count >= GroundUplinks.MaxPending)
                {
                    issues.Add("Excess uplink skipped.");
                    return false;
                }
                perBody[p.body] = count + 1;
                if (p.batch != null) packets.Add((p.batch, p.body), p);
                return true;
            }).ToArray();
        }
        var objectives=new HashSet<string>();
        if (comm.maintenance!=null)
        {
            var ids=data.satellites.Select(b=>b.id).ToHashSet();
            comm.maintenance=comm.maintenance.Where(m=>
            {
                if (m!=null && m.body!=null && m.reference!=null && m.body!=m.reference &&
                    m.attempts>=0 && m.attempts<OnboardMaintenance.MaxAttempts &&
                    m.nextAttempt>=0 && double.IsFinite(m.nextAttempt) && m.fuelLimit>=0 &&
                    double.IsFinite(m.fuelLimit) && m.delay>=0 && m.delay<=172800 &&
                    ids.Contains(m.body) && ids.Contains(m.reference) &&
                    (m.estimate==null || m.estimate.Length==2 &&
                     new ScenarioPlan {body=m.body,burns=m.estimate}.Valid(ids,0)) &&
                    journal.Find(m.batch,m.body) is {Planning:true} row && row.reference==m.reference &&
                    journal.Records.Any(op=>op.id==m.batch && op.maintainSpacing) &&
                    !onboard.Any(key=>key.Item2==m.body) && objectives.Add(m.body))
                    return true;
                issues.Add("Invalid station keeping objective skipped.");
                return false;
            }).ToArray();
        }
        foreach(var op in journal.Records)
            foreach(var r in op.results)
            {
                if (!r.Active) continue;
                if (r.Planning && objectives.Contains(r.body) &&
                    comm.maintenance.Any(m=>m.batch==op.id && m.body==r.body)) continue;
                if (r.Pending && packets.TryGetValue((op.id,r.body),out var packet))
                {
                    if (packet.station==0 && r.state==FleetState.Uploading) r.state=FleetState.Interrupted;
                    continue;
                }
                if (!r.Pending && !r.Planning && onboard.Contains((op.id,r.body,r.completed))) continue;
                r.state=FleetState.Unverified;
                r.reason="The saved command is missing or invalid. Check the flight plan before issuing another order.";
                r.ended=data.simulationSeconds;
            }
        if (comm.operations != null) comm.operations=journal.Capture();
    }
}
