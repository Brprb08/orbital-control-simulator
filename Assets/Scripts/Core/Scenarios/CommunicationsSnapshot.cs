using System;
using System.Collections.Generic;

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
            requireUplink = ctx.RequireUplink, survey = ctx.Survey?.Capture(),
            stationBudget = stations.Budget, nextId = stations.NextId,
            stations = stations.Capture(),
            beamDeg = stations.Mask.Width, elevationDeg = stations.Mask.Elevation,
            operations = radio.Journal.Capture(), maintenance = ctx.Maintenance.Capture(),
            lastReports = radio.CaptureReports(), outbox = radio.Capture(),
            lastBatch = radio.LastBatch, batchSize = radio.BatchSize,
            batchDelivered = radio.Delivered, batchCompleted = radio.Completed
        };
    }

    internal static void Restore(SimContext ctx, ScenarioData.Communications data, Dictionary<string,NBody> byId)
    {
        var radio = ctx.Uplinks;
        ctx.RequireUplink = data.requireUplink;
        radio.Stations.Restore(data.stations, data.stationBudget, data.nextId,
            new CoverageMask(data.beamDeg, data.elevationDeg));
        radio.Restore(data.outbox, byId, data.lastReports);
        ctx.SetSurvey(data.survey == null ? null : new SurfaceSurvey(ctx, data.survey, byId));
        // Maintenance jobs refer to rows in the restored journal.
        radio.Journal.Restore(data.operations);
        if (data.lastReports==null) radio.RecoverReports(byId);
        ctx.Maintenance.Restore(data.maintenance, byId);
        radio.StartBatch(data.lastBatch, Guid.TryParseExact(data.lastBatch, "N", out _) ? Math.Max(0, data.batchSize) : 0);
        radio.Delivered = Math.Clamp(data.batchDelivered, 0, radio.BatchSize);
        radio.Completed = Math.Clamp(data.batchCompleted, 0, radio.Delivered);
    }
}
