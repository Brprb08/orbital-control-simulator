using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using Coast = SatelliteContactForecast.Coast;
using Pass = ConjunctionSweep.Pass;

// Scene-side owner. Only unpowered state snapshots go to the screening worker.
internal sealed class ConjunctionMonitor : IDisposable
{
    internal sealed class Alert
    {
        internal NBody A, B;
        internal Pass Pass;
        internal double When;
        // A maneuver can delay the crossing. The warning lead is a delivery
        // time, not a hard stop for the subsequent two-spacecraft comparison.
        internal double ReviewSeconds(double now)
        {
            const double afterPass = 5 * 60;
            double end = Math.Max(now + ConjunctionSweep.Horizon, When + afterPass);
            return Math.Min(end, Math.Min(Ignition(A), Ignition(B))) - now;
        }
        internal bool Dismissed;
        internal bool Impact => Pass.Meters <= (A.radius + B.radius) * SimulationUnits.MetersPerUnit;
        internal bool Same(NBody a, NBody b, double when) =>
            ((A == a && B == b) || (A == b && B == a)) && Math.Abs(When - when) < 120;
    }

    private readonly SimContext ctx;
    private readonly List<Alert> alerts = new();
    // The next ignition temporarily hides a pass from coast screening. Keep
    // the acknowledgement until after closest approach, even across that gap.
    private readonly List<Alert> announced = new();
    private readonly List<(NBody body, double delivered, double ignition, bool coasting)> sources = new();
    private Task<List<Pass>> job;
    private ConjunctionSweep.CoastWindow window;
    private ConjunctionSweep.ClearPrefix clear;
    private double firstIgnition;
    private List<Pass> forecast;
    private CoastStop route;
    private int environment;
    private CancellationTokenSource cancellation;
    private int version = -1;
    private double epoch;
    private double span = ConjunctionSweep.Horizon;
    internal double NextWarningTime { get; private set; } = double.PositiveInfinity;
    private bool rendezvous;
    private (NBody a, NBody b, double dvA, double dvB, double start, double clearance, int environment) arrival;

    // The most recent Safe approach already checked a day of passive flight.
    // Still screen both spacecraft, including each other. Only the expected
    // non-threatening passes of the unchanged pair are exempt from alerts.
    internal void ExpectFormation(NBody a, NBody b, double time, double clearance)
    {
        arrival = (a, b, a.DeliveredDeltaVMetersPerSecond, b.DeliveredDeltaVMetersPerSecond,
            time, clearance, ctx.BodyService.CoastEnvironmentRevision);
    }

    internal ScenarioData.Formation CaptureFormation(double now) => FormationCurrent(now)
        ? new ScenarioData.Formation {
            controlled = arrival.a.ScenarioId, target = arrival.b.ScenarioId, arrival = arrival.start
        } : null;

    internal void RestoreFormation(ScenarioData.Formation saved, IReadOnlyDictionary<string, NBody> bodies)
    {
        arrival = default;
        if (saved == null || !bodies.TryGetValue(saved.controlled, out var a) ||
            !bodies.TryGetValue(saved.target, out var b) || !a || !b || a == b) return;

        // Only the pair and original epoch survive. Always recompute the
        // clearance from live radii and re-screen the actual restored orbits.
        double contact = ((double)a.radius + b.radius) * SimulationUnits.MetersPerUnit;
        var goal = new RendezvousPlanner.ArrivalGoal(RendezvousPlanner.ArrivalMode.Safe, default, 0, contact);
        ExpectFormation(a, b, saved.arrival, goal.ClearanceMeters);
    }

    private bool FormationCurrent(double now)
    {
        if (!arrival.a || !arrival.b || now < arrival.start ||
            now >= arrival.start + RendezvousPlanner.SafeCoastSeconds ||
            arrival.environment != ctx.BodyService.CoastEnvironmentRevision ||
            arrival.dvA != arrival.a.DeliveredDeltaVMetersPerSecond ||
            arrival.dvB != arrival.b.DeliveredDeltaVMetersPerSecond)
        {
            arrival = default;
            return false;
        }
        return true;
    }

    private bool Expected(Alert alert, double now)
    {
        return FormationCurrent(now) && alert.When <= arrival.start + RendezvousPlanner.SafeCoastSeconds &&
            alert.Pass.Meters >= arrival.clearance &&
            ((arrival.a == alert.A && arrival.b == alert.B) || (arrival.a == alert.B && arrival.b == alert.A));
    }
    internal Alert Current { get; private set; }
    internal bool PauseOnWarning = true;
    internal bool AutoPaused { get; private set; }

    internal ConjunctionMonitor(SimContext context) => ctx = context;
    private bool Coasting(NBody body) => body && body.isActiveAndEnabled && !body.isThrusting &&
        !ctx.BodyRuntimeCoordinator.IsPendingRemoval(body);
    private static double Ignition(NBody body) => body.NextCommand?.burnTime ?? double.PositiveInfinity;

    private bool Changed()
    {
        if (version != ctx.BodyService.CoastRevision ||
            rendezvous != ctx.ManeuverNodeManager.HasRendezvousPlan) return true;
        foreach (var s in sources)
            if (!s.body || s.coasting != Coasting(s.body) || (s.coasting &&
                (s.delivered != s.body.DeliveredDeltaVMetersPerSecond || s.ignition != Ignition(s.body)))) return true;
        return false;
    }

    internal void Invalidate()
    {
        ReleaseWindow();
        version = -1;
        Current = null;
        NextWarningTime = double.PositiveInfinity;
        alerts.Clear();
        cancellation?.Cancel();
        cancellation?.Dispose();
        cancellation = null;
        job = null;
    }

    public void Dispose() => Invalidate();

    private void ReleaseWindow()
    {
        window = null;
        clear = null;
        forecast = null;
        route = null;
    }

    private bool ReviseWindow(double now)
    {
        var service = ctx.BodyService;
        double elapsed = now - epoch;
        if (window == null || forecast == null || job != null || elapsed < 0 ||
            elapsed + ConjunctionSweep.Horizon >= span || environment != service.CoastEnvironmentRevision ||
            rendezvous != ctx.ManeuverNodeManager.HasRendezvousPlan) return false;

        var earth = service.CentralBody;
        var indices = new List<int>();
        for (int i = 0; i < sources.Count; i++)
        {
            var source = sources[i];
            var body = source.body;
            if (!body) return false;
            bool coast = Coasting(body);
            double ignition = Ignition(body);
            if (source.coasting == coast && source.ignition == ignition &&
                source.delivered == body.DeliveredDeltaVMetersPerSecond) continue;
            // For a whole-fleet change the sorted sweep is cheaper.
            if (indices.Count >= sources.Count / 16) return false;
            indices.Add(i);
            sources[i] = (body, body.DeliveredDeltaVMetersPerSecond, ignition, coast);
        }
        if (indices.Count == 0) return false;

        version = service.CoastRevision;
        Current = null;
        NextWarningTime = double.PositiveInfinity;
        alerts.Clear();
        var active = window;
        var previous = forecast;
        var paths = Snapshot(earth, now);
        double mu = PhysicsConstants.GDouble * earth.TotalMassKilograms, radius = earth.radius;
        cancellation = new CancellationTokenSource();
        var token = cancellation.Token;
        job = Task.Run(() => active.Revise(previous, indices.ToArray(), paths,
            mu, radius, elapsed, token), token);
        return true;
    }

    private Coast[] Snapshot(NBody earth, double now)
    {
        var paths = new Coast[sources.Count];
        for (int i = 0; i < paths.Length; i++)
            if (sources[i].coasting) paths[i] = new Coast(sources[i].body, earth, now);
        return paths;
    }

    // An event warp can cross many ordinary ticks in a single frame. Never
    // outrun an unfinished screen or a newly raised warning between frames.
    internal bool ReadyForWarp()
    {
        Tick();
        if (ctx.TimeController.Destination == null) return false;
        if (job == null) return true;
        if (clear == null) return false;
        // Do not outrun the warning horizon, or invalidate a window by
        // starting a burn before its complete pre-burn screen is available.
        double next = ctx.BodyRuntimeCoordinator.SimulationTimeSeconds + ctx.TimeController.EventStepSeconds;
        return next < firstIgnition && clear.Covers(next - epoch);
    }

    internal void Tick()
    {
        double now = ctx.BodyRuntimeCoordinator.SimulationTimeSeconds;
        if (!ctx.TimeController.Paused) AutoPaused = false;
        if (now < epoch) { alerts.Clear(); announced.Clear(); }
        if (route != ctx.TimeController.Destination) ReleaseWindow();
        if (now < epoch || Changed())
        {
            if (ReviseWindow(now)) return;
            Invalidate();
        }
        if (job != null && job.IsCompleted)
        {
            if (job.IsFaulted)
            {
                ReleaseWindow();
                Debug.LogException(job.Exception);
                if (ctx.TimeController.Destination != null)
                {
                    ctx.TimeController.SetTimeScale(1);
                    ctx.Notify("Event warp stopped. Approach forecast unavailable.");
                }
            }
            if (job.Status == TaskStatus.RanToCompletion) UpdateAlerts(job.Result, now);
            job = null;
            clear = null;
            cancellation.Dispose();
            cancellation = null;
        }
        if (now >= NextWarningTime || (Current != null && Current.When <= now)) Choose(now);
        if (job != null || (version >= 0 && now - epoch < Math.Max(120, span - ConjunctionSweep.Horizon))) return;

        var earth = ctx.BodyService.CentralBody;
        if (!earth) return;
        epoch = now;
        // Batch adjacent search windows on the same coast. Warnings still
        // appear only when the encounter enters the normal 45 minute horizon.
        ReleaseWindow();
        route = ctx.TimeController.Destination;
        double trip = (route?.At ?? now) - now;
        double first = double.PositiveInfinity, last = double.NegativeInfinity;
        rendezvous = ctx.ManeuverNodeManager.HasRendezvousPlan;
        version = ctx.BodyService.CoastRevision;
        sources.Clear();
        foreach (var b in ctx.BodyService.Bodies)
            if (b && !b.isCentralBody && !b.isReferenceOrbit && b.radius > 0 && b.CompareTag("Satellite"))
            {
                double ignition = Ignition(b);
                sources.Add((b, b.DeliveredDeltaVMetersPerSecond, ignition, Coasting(b)));
                if (ignition <= now + trip)
                {
                    first = Math.Min(first, ignition);
                    last = Math.Max(last, ignition);
                }
            }
        bool staggered = trip > 0 && sources.Count >= 128 && last - first > ctx.TimeController.EventStepSeconds;
        if (staggered)
        {
            span = ConjunctionSweep.Horizon + Math.Min(trip, ConjunctionSweep.Horizon);
            window = new ConjunctionSweep.CoastWindow(sources.Count, span);
            environment = ctx.BodyService.CoastEnvironmentRevision;
        }
        else
        {
            // A single ignition invalidates the ordinary forecast. Keep the
            // full warning horizon through that tick, then screen again.
            double limit = trip > 0 ? Math.Min(trip, first - now + ctx.TimeController.EventStepSeconds) : 0;
            // A clear low orbit usually fits into one search. Keep longer
            // jumps bounded to three hours per search, including the warning lead.
            span = ConjunctionSweep.Horizon + Math.Clamp(limit, 0, 3 * ConjunctionSweep.Horizon);
        }
        if (sources.Count < 2) { alerts.Clear(); Current = null; return; }
        var paths = Snapshot(earth, now);
        double mu = PhysicsConstants.GDouble * earth.TotalMassKilograms, radius = earth.radius;
        if (paths.Length <= 16 && span == ConjunctionSweep.Horizon)
            UpdateAlerts(ConjunctionSweep.Find(paths, mu, radius, span, default), now);
        else
        {
            cancellation = new CancellationTokenSource();
            var token = cancellation.Token;
            double horizon = span;
            var active = window;
            firstIgnition = first;
            var progress = clear = trip > 0 && paths.Length >= 128 ? new ConjunctionSweep.ClearPrefix() : null;
            job = Task.Run(() => ConjunctionSweep.Find(paths, mu, radius, horizon, token,
                window: active, clear: progress), token);
        }
    }

    private void UpdateAlerts(List<Pass> passes, double now)
    {
        forecast = window == null ? null : passes;
        for (int i = announced.Count - 1; i >= 0; i--)
            if (announced[i].When + 120 < now || !announced[i].A || !announced[i].B) announced.RemoveAt(i);
        alerts.Clear();
        foreach (var pass in passes)
        {
            double when = epoch + pass.Seconds;
            if (when <= now) continue;
            var a = sources[pass.A].body;
            var b = sources[pass.B].body;
            var alert = new Alert { A = a, B = b, When = when, Pass = pass };
            if (!alert.Impact && (Expected(alert, now) ||
                (ctx.ManeuverNodeManager.RendezvousUses(a) && ctx.ManeuverNodeManager.RendezvousUses(b)))) continue;
            var old = Previous(alert);
            if (old != null && !Worse(alert, old)) alert.Dismissed = old.Dismissed;
            alerts.Add(alert);
        }
        Choose(now);
    }

    internal void Dismiss()
    {
        if (Current == null) return;
        Current.Dismissed = true;
        var old = Previous(Current);
        if (old != null) old.Dismissed = true;
        Choose(ctx.BodyRuntimeCoordinator.SimulationTimeSeconds);
    }

    private Alert Previous(Alert next)
    {
        foreach (var old in announced)
            if (old.Same(next.A, next.B, next.When)) return old;
        return null;
    }

    private static bool Worse(Alert next, Alert old) => (next.Impact && !old.Impact) ||
        (next.Pass.Meters < old.Pass.Meters * .5 && old.Pass.Meters - next.Pass.Meters > 1);

    private void Choose(double now)
    {
        Alert next = null;
        NextWarningTime = double.PositiveInfinity;
        foreach (var a in alerts)
        {
            if (a.When <= now || !a.A || !a.B) continue;
            double opens = a.When - ConjunctionSweep.Horizon;
            if (opens > now)
            {
                NextWarningTime = Math.Min(NextWarningTime, opens);
                continue;
            }
            if (next == null || (next.Dismissed && !a.Dismissed) ||
                (next.Dismissed == a.Dismissed && a.When < next.When)) next = a;
        }
        Current = next;
        if (next == null || next.Dismissed) return;
        var last = Previous(next);
        if (last != null && !Worse(next, last)) return;
        if (last != null) announced.Remove(last);
        announced.Add(next);
        var clock = ctx.TimeController;
        if (clock.Paused || clock.IsPlanningHeld) return;
        if (PauseOnWarning) clock.TogglePause();
        AutoPaused = clock.Paused;
        if (!AutoPaused && clock.RequestedScale > 1) clock.SetTimeScale(1);
    }
}
