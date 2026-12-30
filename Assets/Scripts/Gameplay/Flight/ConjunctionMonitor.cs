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
        internal double When, Until;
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
    private CancellationTokenSource cancellation;
    private int version = -1;
    private double epoch;
    private bool j2, drag, rendezvous;
    internal Alert Current { get; private set; }
    internal bool PauseOnWarning = true;
    internal bool AutoPaused { get; private set; }

    internal ConjunctionMonitor(SimContext context) => ctx = context;
    private bool Coasting(NBody body) => body && body.isActiveAndEnabled && !body.isThrusting &&
        !ctx.BodyRuntimeCoordinator.IsPendingRemoval(body) && !ctx.BodyRuntimeCoordinator.IsImpactHeld(body);
    private static double Ignition(NBody body) => body.NextCommand?.burnTime ?? double.PositiveInfinity;

    private bool Changed()
    {
        if (version != ctx.BodyService.MembershipVersion || j2 != ctx.EnableJ2 || drag != ctx.DisableDrag ||
            rendezvous != ctx.ManeuverNodeManager.HasRendezvousPlan) return true;
        foreach (var s in sources)
            if (!s.body || s.coasting != Coasting(s.body) || (s.coasting &&
                (s.delivered != s.body.DeliveredDeltaVMetersPerSecond || s.ignition != Ignition(s.body)))) return true;
        return false;
    }

    internal void Invalidate()
    {
        version = -1;
        Current = null;
        cancellation?.Cancel();
        cancellation?.Dispose();
        cancellation = null;
        job = null;
    }

    public void Dispose() => Invalidate();

    internal void Tick()
    {
        double now = ctx.BodyRuntimeCoordinator.SimulationTimeSeconds;
        if (!ctx.TimeController.Paused) AutoPaused = false;
        if (now < epoch) { alerts.Clear(); announced.Clear(); }
        if (now < epoch || Changed()) Invalidate();
        if (job != null && job.IsCompleted)
        {
            if (job.IsFaulted) Debug.LogException(job.Exception);
            if (job.Status == TaskStatus.RanToCompletion) UpdateAlerts(job.Result, now);
            job = null;
            cancellation.Dispose();
            cancellation = null;
        }
        if (Current != null && Current.When <= now) Choose(now);
        if (job != null || (version >= 0 && now - epoch < 120)) return;

        var earth = ctx.BodyService.CentralBody;
        if (!earth) return;
        epoch = now;
        j2 = ctx.EnableJ2;
        drag = ctx.DisableDrag;
        rendezvous = ctx.ManeuverNodeManager.HasRendezvousPlan;
        version = ctx.BodyService.MembershipVersion;
        sources.Clear();
        foreach (var b in ctx.BodyService.Bodies)
            if (b && !b.isCentralBody && !b.isReferenceOrbit && b.radius > 0 && b.CompareTag("Satellite"))
                sources.Add((b, b.DeliveredDeltaVMetersPerSecond, Ignition(b), Coasting(b)));
        if (sources.Count < 2) { alerts.Clear(); Current = null; return; }
        var paths = new Coast[sources.Count];
        for (int i = 0; i < paths.Length; i++)
            if (sources[i].coasting) paths[i] = new Coast(sources[i].body, earth, now);
        double mu = PhysicsConstants.GDouble * earth.TotalMassKilograms, radius = earth.radius;
        if (paths.Length <= 16)
            UpdateAlerts(ConjunctionSweep.Find(paths, mu, radius, ConjunctionSweep.Horizon, default), now);
        else
        {
            cancellation = new CancellationTokenSource();
            var token = cancellation.Token;
            job = Task.Run(() => ConjunctionSweep.Find(paths, mu, radius, ConjunctionSweep.Horizon, token), token);
        }
    }

    private void UpdateAlerts(List<Pass> passes, double now)
    {
        for (int i = announced.Count - 1; i >= 0; i--)
            if (announced[i].When + 120 < now || !announced[i].A || !announced[i].B) announced.RemoveAt(i);
        alerts.Clear();
        foreach (var pass in passes)
        {
            double when = epoch + pass.Seconds;
            if (when <= now) continue;
            var a = sources[pass.A].body;
            var b = sources[pass.B].body;
            var alert = new Alert { A = a, B = b, When = when, Pass = pass,
                Until = Math.Min(epoch + ConjunctionSweep.Horizon, Math.Min(Ignition(a), Ignition(b))) };
            if (!alert.Impact && ctx.ManeuverNodeManager.RendezvousUses(a) &&
                ctx.ManeuverNodeManager.RendezvousUses(b)) continue;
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
        foreach (var a in alerts)
        {
            if (a.When <= now || !a.A || !a.B) continue;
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
