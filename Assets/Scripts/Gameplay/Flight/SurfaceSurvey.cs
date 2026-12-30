using System;
using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;
using static SurveyRegion;

// A rolling record of the last observation of each cell. A later link may
// deliver an older image. Its capture time never changes at the receiver.
internal sealed class SurfaceSurvey : IDisposable
{
    internal const int Cadence = 5;
    internal sealed class Recorder
    {
        internal readonly NBody Body;
        internal readonly long[] Images;
        // Reading Unity's name allocates a string. Refresh it on an orbit
        // edit, which can also rename a member when a plane is reformed.
        internal string SenderName;
        internal int Station, PendingCell = -1;
        internal bool Pending => PendingCell >= 0;
        internal bool Uploading;
        internal double3 Position, Velocity, FixedPosition;
        internal Recorder(NBody body, long[] images = null)
        {
            Body = body;
            SenderName = body.name;
            Images = images ?? new long[Cells];
            Snapshot();
        }

        internal void Snapshot()
        {
            Position = Body.state.position;
            Velocity = Body.state.velocity;
        }
    }

    private readonly SimContext ctx;
    private readonly double3[] normals = new double3[Cells], surfaces = new double3[Cells];
    private readonly List<Recorder> recorders = new();
    private readonly Dictionary<NBody, Recorder> byBody = new();
    private readonly long[] ground;
    private readonly long[] latest = new long[Cells];
    private readonly NBody[] source = new NBody[Cells];
    private readonly double epoch;
    private double previous;
    private long sample;
    private GroundStations.ChannelPool channels;
    private int first;
    private GroundStations Sites => ctx.Uplinks.Stations;
    private BodyRuntimeCoordinator Clock => ctx.BodyRuntimeCoordinator;
    internal readonly SurveyRegion Region;
    internal IReadOnlyList<Recorder> Recorders => recorders;
    internal Recorder Priority { get; private set; }
    internal Recorder For(NBody body) => body && byBody.TryGetValue(body, out var recorder) ? recorder : null;
    internal int Window { get; private set; }
    internal int Received { get; private set; }
    internal int InOrbit { get; private set; }
    internal double FirstExpiry { get; private set; }
    internal long Deliveries { get; private set; }
    internal long Interruptions { get; private set; }
    internal int LastStation { get; private set; }
    internal double LastReceipt { get; private set; }
    internal string LastSender { get; private set; }
    internal double NextSample => epoch + sample * (double)Cadence;

    internal SurfaceSurvey(SimContext ctx, SurveyRegion region, IReadOnlyList<NBody> members)
        : this(ctx, region, ctx.BodyRuntimeCoordinator.SimulationTimeSeconds, 3600, new long[Cells])
    {
        foreach (var body in members) Enlist(body);
        Step(previous);
    }

    private SurfaceSurvey(SimContext ctx, SurveyRegion region, double epoch, int window, long[] ground)
    {
        this.ctx = ctx;
        this.epoch = epoch;
        this.ground = ground;
        Region = region;
        Window = window;
        previous = Clock.SimulationTimeSeconds;
        region.Sites(ctx.BodyService.CentralBody.radius, normals, surfaces);
    }

    internal ScenarioData.Survey Capture()
    {
        var members = new ScenarioData.Recorder[recorders.Count];
        for (int i = 0; i < members.Length; i++)
        {
            var recorder = recorders[i];
            members[i] = new ScenarioData.Recorder {
                body = recorder.Body.ScenarioId, station = recorder.Station, images = (long[])recorder.Images.Clone()
            };
        }
        return new ScenarioData.Survey {
            epoch = epoch, sample = sample, first = first, latitude = Region.Latitude, longitude = Region.Longitude,
            ground = (long[])ground.Clone(), window = Window, recorders = members, lastSender = LastSender,
            lastStation = LastStation, lastReceipt = LastReceipt, deliveries = Deliveries, interruptions = Interruptions,
            priority = Priority?.Body.ScenarioId
        };
    }

    internal SurfaceSurvey(SimContext ctx, ScenarioData.Survey data, Dictionary<string, NBody> byId)
        : this(ctx, new SurveyRegion(data.latitude, data.longitude), data.epoch, data.window, (long[])data.ground.Clone())
    {
        sample = data.sample;
        first = data.first;
        LastStation = data.lastStation;
        LastReceipt = data.lastReceipt;
        LastSender = data.lastSender;
        Deliveries = data.deliveries;
        Interruptions = data.interruptions;
        var earth = ctx.BodyService.CentralBody;
        var local = Quaternion.Inverse(earth.transform.rotation);
        foreach (var member in data.recorders)
        {
            var body = byId[member.body];
            Add(new Recorder(body, (long[])member.images.Clone()) {
                Station = member.station, FixedPosition = (local * (body.state.position - earth.state.position).ToVector3()).ToDouble3()
            });
        }
        if (sample == 0) Step(previous);
        else
        {
            KeepReservations(previous);
            RebuildCoverage();
            if (!string.IsNullOrEmpty(data.priority) && For(byId[data.priority]) is { Pending: true } priority)
                Priority = priority;
        }
    }

    internal void Connect()
    {
        Clock.SimulationAdvanced += Advance;
        Sites.Changed += NetworkChanged;
        ctx.BodyService.BodyRemoved += Release;
    }

    public void Dispose()
    {
        Clock.SimulationAdvanced -= Advance;
        Sites.Changed -= NetworkChanged;
        ctx.BodyService.BodyRemoved -= Release;
    }

    private void Add(Recorder recorder)
    {
        recorders.Add(recorder);
        byBody.Add(recorder.Body, recorder);
    }

    internal bool Enlist(NBody body)
    {
        if (!body || body.isCentralBody || body.isReferenceOrbit || byBody.ContainsKey(body) ||
            !ctx.BodyService.IsRegistered(body) || Clock.IsPendingRemoval(body))
            return false;
        Add(new Recorder(body));
        return true;
    }

    internal void Release(NBody body)
    {
        if (!byBody.Remove(body, out var recorder)) return;
        if (recorder == Priority) Priority = null;
        Interrupt(recorder);
        int index = recorders.IndexOf(recorder);
        recorders.RemoveAt(index);
        if (index < first) first--;
        if (first >= recorders.Count) first = 0;
        RebuildCoverage();
    }

    // A single priority packet gets the first spare slot it can actually
    // use. It never interrupts a transfer or blocks a command.
    internal bool Prioritize(NBody body)
    {
        if (!body) { Priority = null; return true; }
        var recorder = For(body);
        if (recorder == null || !recorder.Pending || recorder.Station != 0) return false;
        Priority = recorder;
        return true;
    }

    internal int NewerCells(Recorder recorder)
    {
        int count = 0;
        for (int i = 0; i < Cells; i++)
            if (recorder.Images[i] > ground[i]) count++;
        return count;
    }

    internal void OrbitEdited(NBody body)
    {
        if (!byBody.TryGetValue(body, out var recorder)) return;
        Interrupt(recorder);
        recorder.SenderName = body.name;
        recorder.Snapshot();
    }

    internal void SetWindow(int seconds)
    {
        if (seconds is not (900 or 3600 or 21600)) throw new ArgumentOutOfRangeException(nameof(seconds));
        Window = seconds;
        Summarize();
    }

    private double TimeOf(long stamp) => stamp == 0 ? double.NegativeInfinity : epoch + (stamp - 1) * (double)Cadence;
    internal double GroundAge(int cell) => Clock.SimulationTimeSeconds - TimeOf(ground[cell]);
    internal double BestAge(int cell) => Clock.SimulationTimeSeconds - TimeOf(latest[cell]);
    internal NBody Carrier(int cell) => source[cell];

    // Only a restore or a disappearing recorder can make the freshest image
    // older. During flight, updates are monotonic and touch only observed cells.
    private void RebuildCoverage()
    {
        Array.Copy(ground, latest, Cells);
        Array.Clear(source, 0, Cells);
        foreach (var recorder in recorders)
        {
            recorder.PendingCell = -1;
            for (int i = 0; i < Cells; i++)
                if (recorder.Images[i] > ground[i]) MarkPending(recorder, i);
        }
        Summarize();
    }

    private void MarkPending(Recorder recorder, int i)
    {
        recorder.PendingCell = i;
        if (recorder.Images[i] <= latest[i]) return;
        source[i] = recorder.Body;
        latest[i] = recorder.Images[i];
    }

    // A second observer can beat this one to a station. One outstanding
    // cell proves that a packet is useful. Rescan only if it was superseded.
    private void CheckPending()
    {
        foreach (var recorder in recorders)
        {
            int cell = recorder.PendingCell;
            if (cell < 0 || recorder.Images[cell] > ground[cell]) continue;
            recorder.PendingCell = -1;
            for (int i = 0; i < Cells; i++)
                if (recorder.Images[i] > ground[i]) { recorder.PendingCell = i; break; }
        }
    }

    private void Summarize()
    {
        Received = InOrbit = 0;
        FirstExpiry = double.PositiveInfinity;
        long threshold = sample - Window / Cadence;
        for (int i = 0; i < Cells; i++)
        {
            if (ground[i] != 0 && ground[i] > threshold)
            {
                Received++;
                FirstExpiry = Math.Min(FirstExpiry, TimeOf(ground[i]) + Window);
            }
            else if (latest[i] != 0 && latest[i] > threshold) InOrbit++;
        }
    }

    private void Advance()
    {
        double now = Clock.SimulationTimeSeconds;
        if (now <= previous) return;
        // Commands can start between observation samples. They take the channel
        // immediately, even when a complete upload fits inside one rendered frame.
        if (ctx.GroundControl && ctx.Uplinks.Pending.Count > 0) KeepReservations(previous);
        while (NextSample <= now) Step(now);
        foreach (var recorder in recorders) recorder.Snapshot();
        previous = now;
    }

    private void Step(double now)
    {
        var earth = ctx.BodyService.CentralBody;
        double at = NextSample;
        double dt = now - previous;
        double u = dt > 0 ? (at - previous) / dt : 1;
        var local = Quaternion.Inverse(ctx.Sky?.RotationAt(at) ?? earth.transform.rotation);
        foreach (var recorder in recorders)
        {
            var body = recorder.Body;
            double3 p = BodyPhysicsStepper.Hermite(recorder.Position, recorder.Velocity,
                body.state.position, body.state.velocity, dt, u);
            recorder.FixedPosition = (local * (p - earth.state.position).ToVector3()).ToDouble3();
        }

        // Finish the previous five-second packet BEFORE taking new images.
        // The recorder cannot send a future sample or count the same packet twice.
        sample++;
        long before = Deliveries;
        foreach (var recorder in recorders)
        {
            if (Clock.LostAt(recorder.Body, at))
            {
                Interrupt(recorder);
                continue;
            }
            if (recorder.Station != 0) Receive(recorder, at);
            Observe(recorder, Sites.Mask);
        }
        if (before != Deliveries) CheckPending();
        if (Priority != null && !Priority.Pending) Priority = null;
        Summarize();
        Assign(at);
    }

    private void Observe(Recorder recorder, CoverageMask mask)
    {
        var p = recorder.FixedPosition;
        int rows = RowsAboveHorizon(p, normals, surfaces, mask);
        for (int first = 0; rows != 0; first += Columns, rows >>= 1)
        {
            if ((rows & 1) == 0) continue;
            for (int i = first; i < first + Columns; i++)
            {
                if (!mask.Linked(p, normals[i], surfaces[i])) continue;
                recorder.Images[i] = sample;
                MarkPending(recorder, i);
            }
        }
    }

    private void Receive(Recorder recorder, double at)
    {
        if (!channels.Visible(recorder.FixedPosition, recorder.Station))
        {
            Interrupt(recorder);
            return;
        }
        for (int i = 0; i < Cells; i++)
        {
            if (recorder.Images[i] <= ground[i]) continue;
            ground[i] = recorder.Images[i];
            if (ground[i] == latest[i]) source[i] = null;
        }
        recorder.PendingCell = -1;
        if (recorder == Priority) Priority = null;
        LastStation = recorder.Station;
        LastSender = recorder.SenderName;
        LastReceipt = at;
        Deliveries++;
        recorder.Station = 0;
    }

    private void Interrupt(Recorder recorder)
    {
        if (recorder.Station == 0) return;
        recorder.Station = 0;
        Interruptions++;
    }

    private void NetworkChanged()
    {
        channels = null;
        KeepReservations(Clock.SimulationTimeSeconds);
    }

    private void ReserveCommands(double at, double duration)
    {
        channels ??= new GroundStations.ChannelPool(Sites, 0, ctx.BodyService.CentralBody.radius);
        channels.Begin(at, duration, continuous: true);
        foreach (var recorder in recorders) recorder.Uploading = false;
        if (!ctx.GroundControl) return;
        var pending = ctx.Uplinks.Pending;
        for (int i = 0; i < pending.Count; i++)
        {
            var upload = pending[i];
            if (!upload.ReservesChannel(at, at - previous)) continue;
            channels.Reserve(upload.Data.station);
            if (byBody.TryGetValue(upload.Body, out var recorder)) recorder.Uploading = true;
        }
    }

    private void KeepReservations(double at)
    {
        ReserveCommands(at, NextSample - at);
        foreach (var recorder in recorders)
            if (recorder.Station != 0 && (recorder.Uploading ||
                channels.Claim(recorder.FixedPosition, recorder.Station) == 0))
                Interrupt(recorder);
    }

    private void Assign(double at)
    {
        if (Sites.Count == 0 || recorders.Count == 0) return;
        ReserveCommands(at, Cadence);
        if (Priority != null) TryStart(Priority, at);
        // Give the next radio slot to the next spacecraft in turn. A busy
        // transmitter near the poles must not starve the rest of its plane.
        int cursor = first;
        for (int i = 0; i < recorders.Count && channels.Available > 0; i++)
        {
            var recorder = recorders[cursor];
            cursor = (cursor + 1) % recorders.Count;
            if (recorder != Priority && TryStart(recorder, at)) first = cursor;
        }
    }

    private bool TryStart(Recorder recorder, double at)
    {
        if (recorder.Uploading || !recorder.Pending ||
            Clock.LostAt(recorder.Body, at)) return false;
        recorder.Station = channels.Claim(recorder.FixedPosition);
        return recorder.Station != 0;
    }
}
