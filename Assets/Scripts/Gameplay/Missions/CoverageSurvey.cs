using System;
using Unity.Mathematics;

// One scorekeeper for the coast estimate and the flown states. In flight the
// inputs are the integrator's position and velocity, never the forecast.
internal sealed class CoverageSurvey
{
    internal const int Hours = 24, Hour = 3600, Day = Hours * Hour, ContactDeadline = 5400;
    internal const int Columns = 16, Rows = 8, Cells = Columns * Rows;
    internal const int West = -75, East = 0, South = 25, North = 60;
    private const int AreaStep = 5, TrackStep = 60;
    internal const int TrackPoints = Hour / TrackStep;

    internal readonly double3[] Positions, Velocities;
    private readonly double3[] previous, previousVelocity;
    private readonly double3[] normals = new double3[Cells], surfaces = new double3[Cells];
    private readonly bool[] seen = new bool[Cells * Hours];
    private readonly int[] counts = new int[Hours];
    private readonly double3[] tracks;
    private readonly int[] contacts, firstStation;
    private readonly CoverageMask mask;
    private readonly double initialYaw;
    internal readonly GroundStations.Sample[] Stations;
    internal readonly string[] StationNames;
    private double lastTime;
    private int next;
    internal readonly int ContactStart;
    internal int Deadline => ContactStart + ContactDeadline;
    internal int Reached { get; private set; }
    internal int Total => Positions.Length;
    internal int FinishedHours => (int)(lastTime / Hour);
    internal int CurrentHour => Math.Min(Hours - 1, FinishedHours);
    internal int WorstHour { get; private set; }
    internal int FirstMiss => Array.IndexOf(contacts, -1);
    internal int ContactTime(int member) => contacts[member];
    internal int FirstStation(int member) => firstStation[member];
    internal bool Seen(int hour, int cell) => seen[hour * Cells + cell];
    internal double Percent(int hour) => 100.0 * counts[hour] / Cells;
    internal bool Passes(int target) => FinishedHours == Hours && Reached == Total && Percent(WorstHour) >= target;
    internal double3 Track(int hour, int minute, int member) =>
        tracks[(hour * TrackPoints + minute) * Total + member];

    internal CoverageSurvey(MissionRules rules, GroundStations network, float radius)
    {
        int n = rules.Constellation.Value.TotalSatellites;
        ContactStart = rules.ContactStart;
        Positions = new double3[n];
        Velocities = new double3[n];
        previous = new double3[n];
        previousVelocity = new double3[n];
        tracks = new double3[Hours * TrackPoints * n];
        contacts = new int[n];
        Array.Fill(contacts, -1);
        firstStation = new int[n];
        Array.Fill(firstStation, -1);
        mask = network.Mask;
        Stations = network.SampleAt(0, radius);
        StationNames = new string[Stations.Length];
        for (int i = 0; i < Stations.Length; i++) StationNames[i] = network.Name(i);
        initialYaw = math.radians(SimulationSky.Greenwich(rules.StartUtc) - 180);
        for (int i = 0; i < Cells; i++)
        {
            double lon = math.radians(West + (East - West) * ((i % Columns + .5) / Columns));
            double y = RowSine(i / Columns + .5);
            double horizontal = Math.Sqrt(1 - y * y);
            normals[i] = new double3(-Math.Cos(lon) * horizontal, y, -Math.Sin(lon) * horizontal);
            surfaces[i] = Wgs84.Surface(normals[i], radius);
        }
    }

    // Equal increments in sine latitude give each sample the same area on the map's sphere.
    private static double RowSine(double row) => math.lerp(Math.Sin(math.radians((double)South)),
        Math.Sin(math.radians((double)North)), row / Rows);
    internal static double Latitude(int row) => math.degrees(Math.Asin(RowSine(row)));

    // Hermite interpolation between consecutive physics snapshots preserves the curvature
    // of a coast even at 50 seconds per tick. Never use the render-frame globe rotation,
    // which can still be one tick behind when SimulationAdvanced fires.
    internal void Advance(double time)
    {
        if (lastTime >= Day) return;
        double dt = time - lastTime;
        while (next <= time && next < Day)
        {
            double u = dt > 0 ? (next - lastTime) / dt : 1;
            double yaw = initialYaw + math.radians(SimulationSky.GreenwichDegreesPerDay) * next / Day;
            double c = Math.Cos(yaw), s = Math.Sin(yaw);
            for (int i = 0; i < Total; i++)
            {
                var p = BodyPhysicsStepper.Hermite(previous[i], previousVelocity[i], Positions[i], Velocities[i], dt, u);
                Observe(i, new double3(c * p.x + s * p.z, p.y, -s * p.x + c * p.z), next);
            }
            next += next >= ContactStart && next < Deadline && Reached != Total ? 1 : AreaStep - next % AreaStep;
        }
        // Buckets are half open. A sample at 01:00 belongs solely to hour two.
        int completed = Math.Min(Hours, (int)(time / Hour));
        for (int h = FinishedHours; h < completed; h++)
            if (counts[h] < counts[WorstHour]) WorstHour = h;
        lastTime = Math.Min(time, Day);
        Array.Copy(Positions, previous, Total);
        Array.Copy(Velocities, previousVelocity, Total);
    }

    private void Observe(int member, double3 p, int t)
    {
        if (t >= ContactStart && t <= Deadline && contacts[member] < 0)
            for (int i = 0; i < Stations.Length; i++)
                if (Stations[i].Linked(p, t))
                {
                    firstStation[member] = i;
                    contacts[member] = t;
                    Reached++;
                    break;
                }

        if (t % TrackStep == 0) tracks[t / TrackStep * Total + member] = p;
        if (t % AreaStep != 0) return;
        int h = t / Hour;
        if (counts[h] == Cells) return;
        for (int i = 0; i < Cells; i++)
        {
            int index = h * Cells + i;
            if (seen[index] || !mask.Linked(p, normals[i], surfaces[i])) continue;
            seen[index] = true;
            counts[h]++;
        }
    }
}
