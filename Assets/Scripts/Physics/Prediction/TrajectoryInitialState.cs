using Unity.Mathematics;

// Capture on the main thread. Orbit sampling and rendezvous planning can then
// propagate the same starting state without reading any Unity objects.
public readonly struct TrajectoryInitialState
{
    public readonly double3 StartPosition, StartVelocity;
    public readonly double Mass, Mu, J2Scale;
    public readonly float DragCoefficient, CrossSectionArea;
    internal readonly BurnAxis Pointing;

    public TrajectoryInitialState(double3 startPosition, double3 startVelocity, double mass,
        float dragCoefficient, float crossSectionArea, double mu, double j2Scale = 0)
    {
        StartPosition = startPosition;
        StartVelocity = startVelocity;
        Mass = mass;
        DragCoefficient = dragCoefficient;
        CrossSectionArea = crossSectionArea;
        Mu = mu;
        J2Scale = j2Scale;
        Pointing = default;
    }

    private TrajectoryInitialState(NBody body, NBody earth)
        : this(body.state.position, body.state.velocity, body.TotalMassKilograms, body.EffectiveDrag,
            (float)body.DragAreaSquareUnits, PhysicsConstants.GDouble * earth.TotalMassKilograms, body.J2Scale)
    {
        Pointing = BurnAxis.Capture(body.GetComponent<AttitudeController>(), StartVelocity);
    }

    public static bool TryCapture(NBody body, NBody earth, out TrajectoryInitialState state)
    {
        state = default;
        if (!body || !earth) return false;
        state = new TrajectoryInitialState(body, earth);
        return true;
    }
}
