using System;
using System.Collections.Generic;
using System.Linq;
using Unity.Mathematics;
using UnityEngine;
using Ticket = GroundUplinks.Ticket;
using Kind = FleetCommand.Kind;

// A read-only replay of the radio queue. Coast ephemerides remain estimates.
internal sealed class UplinkForecast
{
    private sealed class Radio
    {
        internal readonly NBody Body;
        internal readonly CoastPath Path;
        internal Packet Head, Tail;
        private double epoch = -1;
        private double3 position;
        private bool valid;

        internal Radio(NBody body, CoastPath path) { Body = body; Path = path; }

        internal bool At(double mu, double time, out double3 p)
        {
            if (epoch != time)
            {
                epoch = time;
                valid = Path.At(mu, time, out var point);
                if (valid)
                {
                    double a = math.radians(SimulationSky.EarthRotationRate * time);
                    double c = Math.Cos(a), s = Math.Sin(a);
                    position = new double3(c * point.x + s * point.z, point.y, -s * point.x + c * point.z);
                }
            }
            p = position;
            return valid;
        }
    }

    private sealed class Packet
    {
        internal Radio Radio;
        internal Packet Next;
        internal int Station;
        internal double Left, Deadline, Wait;
        internal Ticket Order;
        internal bool Target, Burn, Expired;
    }

    internal readonly Dictionary<NBody,double> Receipts = new();
    private readonly List<Packet> packets = new();
    private readonly List<Packet> transmitting = new();
    private readonly GroundStations.ChannelPool pool;
    private readonly double mu;
    private double elapsed;
    internal int Missing { get; private set; }
    internal double Completion => elapsed;

    private Radio watch;
    internal Ticket Competing { get; private set; }
    internal double ContactStart { get; private set; } = -1;
    internal double ContactEnd { get; private set; } = -1;
    private double lastLinked;

    internal UplinkForecast(GroundUplinks network, NBody[] members, double lifetime = 0,
        NBody inspect = null, Ticket defer = null, double deferSeconds = 0)
    {
        var earth = network.Earth;
        var local = Quaternion.Inverse(earth.transform.rotation);
        mu = PhysicsConstants.GDouble * earth.TotalMassKilograms;
        double epoch = network.Now;
        pool = new GroundStations.ChannelPool(network.Stations, epoch, earth.radius);
        var radios = new Dictionary<NBody,Radio>();
        void Add(NBody body, double deadline, Ticket ticket = null)
        {
            if (!radios.TryGetValue(body, out var radio))
            {
                var path = CoastPath.ForGroundForecast(body, earth, local);
                radios.Add(body, radio = new Radio(body, path));
            }
            var packet = new Packet {
                Radio = radio, Deadline = deadline, Station = ticket?.Data.station ?? 0, Order = ticket,
                Wait = ticket == null ? 0 : ticket == defer ? deferSeconds : ticket.Data.deferUntil - epoch,
                Left = GroundUplinks.Seconds - (ticket?.Data.progress ?? 0), Target = ticket == null,
                Burn = ticket == null || ticket.Action == Kind.Burn
            };
            if (radio.Tail == null) radio.Head = packet;
            else radio.Tail.Next = packet;
            radio.Tail = packet;
            packets.Add(packet);
        }
        foreach (var ticket in network.Pending) Add(ticket.Body, ticket.Data.deadline - epoch, ticket);
        foreach (var body in members.Distinct())
        {
            Add(body, lifetime > 0 ? lifetime : GroundUplinks.Never - epoch);
            Missing++;
        }
        if (inspect) radios.TryGetValue(inspect, out watch);
        // Stable ties match submission order. Only each radio's head is eligible.
        packets = packets.OrderBy(p => p.Deadline).ToList();
    }

    private void Allocate(Packet p, bool retain)
    {
        var radio = p.Radio;
        if (!radio.At(mu, elapsed, out var point)) { p.Station = 0; return; }
        p.Station = pool.Claim(point, retain ? p.Station : 0);
        if (p.Station != 0) transmitting.Add(p);
    }

    internal bool Step()
    {
        if (pool.Count == 0 || Missing == 0 || elapsed >= 86400) return false;
        double dt = pool.Begin(elapsed, Math.Min(1, 86400 - elapsed));
        transmitting.Clear();
        foreach (var p in packets)
        {
            if (p.Deadline <= elapsed + 1e-7 && !p.Expired)
            {
                p.Expired = true;
                if (p.Burn)
                    for (var later = p.Next; later != null; later = later.Next)
                        if (later.Burn) later.Expired = true;
            }
            if (!p.Expired) dt = Math.Min(dt, p.Deadline - elapsed);
        }
        foreach (var p in packets)
        {
            var radio = p.Radio;
            while (radio.Head?.Expired == true) radio.Head = radio.Head.Next;
            if (radio.Head == p && p.Station != 0) Allocate(p, true);
        }
        bool targetsLeft = false;
        foreach (var p in packets)
        {
            if (p.Expired) continue;
            targetsLeft |= p.Target;
            if (p.Wait > elapsed) { dt = Math.Min(dt, p.Wait - elapsed); continue; }
            if (pool.Available > 0 && p.Radio.Head == p && p.Station == 0) Allocate(p, false);
        }
        if (!targetsLeft) return false;
        if (watch != null && watch.At(mu, elapsed, out var current))
        {
            if (pool.Linked(current, elapsed))
            {
                if (ContactStart < 0) ContactStart = elapsed;
                lastLinked = elapsed;
                if (watch.Head?.Station == 0 && Competing == null)
                    foreach (var busy in transmitting)
                        if (busy.Order != null && busy.Radio != watch && busy.Order.Data.progress == 0 &&
                            busy.Order.Data.station == 0 && busy.Order.Action == Kind.Burn &&
                            pool.Visible(current, busy.Station)) { Competing = busy.Order; break; }
            }
            else if (ContactStart >= 0 && ContactEnd < 0) ContactEnd = lastLinked;
        }
        foreach (var p in transmitting) dt = Math.Min(dt, p.Left);
        elapsed += dt;
        foreach (var p in transmitting)
        {
            if (!p.Radio.At(mu, elapsed, out var end) || !pool.Visible(end, p.Station))
            {
                p.Station = 0;
                continue;
            }
            p.Left -= dt;
            if (p.Left > 1e-7 || p.Deadline <= elapsed + 1e-7) continue;
            p.Radio.Head = p.Next;
            if (p.Target) { Receipts[p.Radio.Body] = elapsed; Missing--; }
        }
        packets.RemoveAll(p => p.Expired || (p.Left <= 1e-7 && p.Radio.Head != p));
        return Missing > 0 && elapsed < 86400;
    }
}
