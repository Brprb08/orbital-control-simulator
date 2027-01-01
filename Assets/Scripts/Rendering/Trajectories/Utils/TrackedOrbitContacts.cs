using System;
using System.Collections.Generic;
using UnityEngine;
using Coast = SatelliteContactForecast.Coast;

// Clip only the displayed orbit. The maneuver editor keeps its timed samples.
internal sealed class TrackedOrbitContacts
{
    private readonly List<(NBody body, double delivered)> targets = new();
    private readonly ForecastJob<SatelliteContactForecast.Hit> job = new();
    private int revision = -1;
    private NBody tracked;
    private double requestedSeconds;
    private bool single;
    private double epoch, delivered, contactTime;
    private float nextRefresh;
    private (NBody body, double delivered) partner;
    internal Vector3[] Line { get; private set; }

    internal void Reset()
    {
        job.Cancel();
        targets.Clear();
        revision = -1;
        tracked = null;
        Line = null;
        partner = default;
    }

    private static bool CanCoast(NBody body, BodyRuntimeCoordinator runtime) =>
        body && body.isActiveAndEnabled && !body.isCentralBody && !body.isReferenceOrbit &&
        body.radius > 0 && !body.isThrusting && !runtime.IsPendingRemoval(body);

    private static bool Unchanged((NBody body, double delivered) source, BodyRuntimeCoordinator runtime, double end) =>
        CanCoast(source.body, runtime) && source.body.DeliveredDeltaVMetersPerSecond == source.delivered &&
        (source.body.NextCommand == null || source.body.NextCommand.burnTime > end);

    internal void Update(NBody ship, BodyService service, BodyRuntimeCoordinator runtime,
        TrajectoryPredictionRequest request, bool singleOrbit)
    {
        double horizon = request.Steps * (double)request.DeltaTime;
        if (!(horizon > 0) || !service || !service.CentralBody || !runtime || !CanCoast(ship, runtime))
        {
            Reset();
            return;
        }

        double now = runtime.SimulationTimeSeconds;
        if (revision != service.CoastRevision || tracked != ship || now < epoch ||
            single != singleOrbit || (now == epoch && requestedSeconds != horizon) ||
            delivered != ship.DeliveredDeltaVMetersPerSecond ||
            (Line != null && (now > contactTime || !Unchanged(partner, runtime, contactTime) ||
                !Unchanged((ship, delivered), runtime, contactTime))))
            Reset();

        if (job.Pending)
        {
            if (!job.TryTake(out var hit, out var error)) return;
            if (error != null) Debug.LogException(error);
            Line = null;
            partner = default;
            if (hit.Points != null && epoch + hit.Seconds >= now &&
                Unchanged(targets[hit.Index], runtime, epoch + hit.Seconds) &&
                Unchanged((ship, delivered), runtime, epoch + hit.Seconds))
            {
                partner = targets[hit.Index];
                contactTime = epoch + hit.Seconds;
                Line = hit.Points;
            }
            targets.Clear();
        }

        // Don't rescan a paused fleet. At high warp, a half-second of wall
        // time can move the craft a substantial fraction of an orbit.
        if (revision >= 0 && (now == epoch || (Time.unscaledTime < nextRefresh && now - epoch < 300))) return;
        revision = service.CoastRevision;
        tracked = ship;
        single = singleOrbit;
        requestedSeconds = horizon;
        epoch = now;
        delivered = ship.DeliveredDeltaVMetersPerSecond;
        nextRefresh = Time.unscaledTime + .5f;
        var earth = service.CentralBody;
        var bodies = service.Bodies;
        for (int i = 0; i < bodies.Count; i++)
        {
            var other = bodies[i];
            if (other != ship && CanCoast(other, runtime))
                targets.Add((other, other.DeliveredDeltaVMetersPerSecond));
        }
        if (targets.Count == 0) return;
        if (singleOrbit)
        {
            double period = BodyOrbit.Parameters(ship, service).orbitalPeriod;
            if (period > 0) horizon = Math.Min(horizon, period);
        }
        var others = new Coast[targets.Count];
        for (int i = 0; i < others.Length; i++)
            others[i] = new Coast(targets[i].body, earth, now);

        var source = new Coast(ship, earth, now);
        var center = earth.state.position;
        double mu = PhysicsConstants.GDouble * earth.TotalMassKilograms;
        double radius = earth.radius;
        job.Start(token => SatelliteContactForecast.Predict(source, others, center, mu, radius, horizon, token));
    }
}
