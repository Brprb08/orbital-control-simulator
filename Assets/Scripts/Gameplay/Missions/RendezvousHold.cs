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
