using Unity.Mathematics;

/// <summary>Require sustained proximity and matched inertial velocity, sampled on the simulation clock.</summary>
public sealed class RendezvousHold
{
    private readonly MissionDefinition mission;
    private double? since;
    public double RangeKm { get; private set; }
    public double Speed { get; private set; }
    public double Seconds { get; private set; }
    public bool Holding => since.HasValue;
    public bool Complete => Seconds >= MissionDefinition.HoldSeconds;

    public RendezvousHold(MissionDefinition mission) => this.mission = mission;

    internal const double SampleInterval = .25;

    // A later, closer flyby may occur hours after the goal is met. For a
    // velocity match, show what the two craft would do through the hold.
    // Use copies so previewing can never start or reset the actual score.
    internal ConjunctionSweep.Pass? PreviewHold(ManeuverNode node, NBody other, NBody earth, double epoch)
    {
        if (!ConjunctionSweep.AtCutoff(node, other, earth, epoch, out var a, out var b) ||
            b.Until <= MissionDefinition.HoldSeconds) return null;
        var orbit = OrbitalCalculations.CalculateOrbitalParameters(earth.TotalMassKilograms,
            earth.state.position, node.predictedPostBurnPosition, node.predictedPostBurnVelocity);
        if (!orbit.isValid || orbit.eccentricity >= 1 ||
            OrbitalCalculations.RadialAltitudeKm(orbit.perigeeRadius, earth.radius) < MissionDefinition.Floor) return null;
        double mu = PhysicsConstants.GDouble * earth.TotalMassKilograms;
        double start = node.predictedBurnEndTime - epoch;
        var preview = new RendezvousHold(mission);
        for (double time = 0; time <= MissionDefinition.HoldSeconds; time += SampleInterval)
        {
            if (!a.Advance(mu, time) || !b.Advance(mu, time)) break;
            var gap = a.Position - b.Position;
            preview.Sample(time, gap, a.Velocity - b.Velocity, math.length(gap) > a.Radius + b.Radius);
            if (!preview.Holding) break;
            if (preview.Complete)
                return new ConjunctionSweep.Pass(0, 1, start + time, gap, a.Velocity, b.Velocity);
        }
        return null;
    }

    public void Sample(double time, double3 separation, double3 relativeVelocity, bool safeCoast)
    {
        RangeKm = math.length(separation) * SimulationUnits.KilometersPerUnit;
        Speed = math.length(relativeVelocity) * SimulationUnits.MetersPerUnit;
        if (safeCoast && RangeKm <= mission.Tolerance && Speed <= mission.SpeedLimit)
            since ??= time;
        else
            since = null;
        Seconds = time - (since ?? time);
    }
}
