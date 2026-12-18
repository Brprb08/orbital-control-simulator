using UnityEngine;
using Unity.Mathematics;

/// <summary>Integrates a single maneuver with the native flight integrator and reusable buffers.</summary>
internal sealed class ManeuverBurnPredictor
{
    private Vector3 velocityDirectionCache = Vector3.right;
    private Vector3 angularMomentumCache = Vector3.up;

    private readonly double3[] positionBuffer = new double3[1];
    private readonly double3[] velocityBuffer = new double3[1];
    private readonly double[] massBuffer = new double[1];
    private readonly Vector3[] thrustBuffer = new Vector3[1];
    private readonly float[] dragCoefficientBuffer = new float[1];
    private readonly float[] dragAreaBuffer = new float[1];
    private readonly sbyte[] normalSignBuffer = new sbyte[1];
    private readonly byte[] isThrustingBuffer = new byte[1];
    private readonly sbyte[] latchedParityBuffer = new sbyte[1];
    private readonly double[] deltaVBuffer = new double[1];
    private readonly double[] dryMassBuffer = new double[1];
    private readonly double[] fuelMassBuffer = new double[1];
    private readonly double[] specificImpulseBuffer = new double[1];
    private readonly byte[] finiteFuelBuffer = new byte[1];

    internal void ResetDirectionCaches()
    {
        velocityDirectionCache = Vector3.right;
        angularMomentumCache = Vector3.up;
    }

    internal Prediction Predict(
        ManeuverNode node, NBody central, double currentTime,
        double burnStartTime, double burnDuration, bool useExactPreview, bool useAnalyticCoast)
    {
        var body = node.targetBody;
        const float scheduleDt = BodyRuntimeCoordinator.BaseSimulationStep;
        double mu = PhysicsConstants.GDouble * central.TotalMassKilograms;
        double3 position;
        double3 velocity;

        if (useExactPreview)
        {
            position = node.hasPredictionSeed ? node.predictionSeedPosition : body.state.position;
            velocity = node.hasPredictionSeed ? node.predictionSeedVelocity : body.state.velocity;
        }
        else
        {
            Vector3 burnStartPos;
            Vector3 burnStartVel;
            if (TrajectorySampler.TrySampleAtBurnTimeWrapped(node, out burnStartPos, out burnStartVel, out _))
            {
                position = new double3(burnStartPos.x, burnStartPos.y, burnStartPos.z);
                velocity = new double3(burnStartVel.x, burnStartVel.y, burnStartVel.z);
            }
            else
            {
                position = body.state.position;
                velocity = body.state.velocity;
            }
        }

        massBuffer[0] = node.hasPredictionSeed ? node.predictionSeedMassKg : body.state.mass;
        dryMassBuffer[0] = body.DryMassKilograms;
        fuelMassBuffer[0] = node.hasPredictionSeed ? node.predictionSeedFuelKg : body.FuelMassKilograms;
        specificImpulseBuffer[0] = body.SpecificImpulseSeconds;
        finiteFuelBuffer[0] = (byte)(body.UnlimitedPropellant ? 0 : 1);
        dragCoefficientBuffer[0] = useExactPreview ? body.dragCoefficient : 0f;
        dragAreaBuffer[0] = useExactPreview ? (float)body.DragAreaSquareUnits : 0f;
        latchedParityBuffer[0] = 0;
        double propulsiveDeltaVWorld = 0.0;

        void IntegrateOneSegment(double segmentDt, Vector3 thrustWorld, sbyte normalSign)
        {
            if (segmentDt <= 0.0)
                return;

            positionBuffer[0] = position;
            velocityBuffer[0] = velocity;
            thrustBuffer[0] = thrustWorld;
            normalSignBuffer[0] = normalSign;
            isThrustingBuffer[0] = (byte)(thrustWorld.sqrMagnitude > 0f ? 1 : 0);

            // Subdivide coast/burn segments at the same maximum step as live flight.
            const float dtMax = BodyRuntimeCoordinator.BaseSimulationStep;
            float totalDt = (float)segmentDt;
            int substeps = Mathf.Max(1, Mathf.CeilToInt(totalDt / dtMax));

            NativePhysics.BatchTwoBodyIntegrateMuExWithFuel(
                positionBuffer,
                velocityBuffer,
                massBuffer,
                thrustBuffer,
                dragCoefficientBuffer,
                dragAreaBuffer,
                normalSignBuffer,
                isThrustingBuffer,
                latchedParityBuffer,
                1,
                mu,
                totalDt,
                substeps,
                deltaVBuffer,
                dryMassBuffer, fuelMassBuffer, specificImpulseBuffer, finiteFuelBuffer
            );
            massBuffer[0] = dryMassBuffer[0] + fuelMassBuffer[0];
            propulsiveDeltaVWorld += deltaVBuffer[0];

            position = positionBuffer[0];
            velocity = velocityBuffer[0];
        }

        if (useExactPreview)
        {
            // Long coasts use Kepler propagation; failed propagation falls back to native integration.
            double coastSeconds = System.Math.Max(0, burnStartTime - currentTime);
            if (useAnalyticCoast)
            {
                if (KeplerPropagator.TryPropagateUniversal(
                        position,
                        velocity,
                        mu,
                        coastSeconds,
                        out double3 propagatedPos,
                        out double3 propagatedVel))
                {
                    position = propagatedPos;
                    velocity = propagatedVel;
                }
                else
                {
                    IntegrateOneSegment(coastSeconds, Vector3.zero, 0);
                }
            }
            else
            {
                IntegrateOneSegment(coastSeconds, Vector3.zero, 0);
            }
        }

        double3 startPosition = position, startVelocity = velocity;
        Vector3 center = new Vector3(
            (float)central.state.position.x,
            (float)central.state.position.y,
            (float)central.state.position.z
        );

        float effectiveThrustNewtons = body.EffectiveThrustNewtons;

        double remainingBurn = burnDuration;
        // Recompute orbital burn direction each step as the spacecraft moves.
        while (remainingBurn > 1e-6f)
        {
            Vector3 burnPosition = new Vector3((float)position.x, (float)position.y, (float)position.z);
            Vector3 burnVelocity = new Vector3((float)velocity.x, (float)velocity.y, (float)velocity.z);
            float burnChunkDt = (float)System.Math.Min(scheduleDt, remainingBurn);

            if (ManeuverBurnMath.TryBuildBurnCommand(
                    node.burnType,
                    node.usesVectorDirection,
                    node.vectorDirectionWorld,
                    burnPosition,
                    burnVelocity,
                    center,
                    effectiveThrustNewtons,
                    ref velocityDirectionCache,
                    ref angularMomentumCache,
                    out Vector3 thrustForce,
                    out sbyte normalSign))
            {
                IntegrateOneSegment(burnChunkDt, thrustForce, normalSign);
            }
            else
            {
                IntegrateOneSegment(burnChunkDt, Vector3.zero, 0);
            }

            remainingBurn -= burnChunkDt;
        }

        return new Prediction(position, velocity, startPosition, startVelocity,
            massBuffer[0], fuelMassBuffer[0], propulsiveDeltaVWorld);
    }

    internal readonly struct Prediction
    {
        internal readonly double3 Position;
        internal readonly double3 Velocity;
        // Includes gravity; propulsive delta-v is tracked separately by the native integrator.
        internal Vector3 NetVelocityChange => Velocity.ToVector3() - StartVelocity.ToVector3();
        internal readonly double3 StartPosition, StartVelocity;
        internal readonly double MassKg;
        internal readonly double FuelKg;
        internal readonly double PropulsiveDeltaVWorld;

        internal Prediction(double3 position, double3 velocity, double3 startPosition, double3 startVelocity,
            double massKg, double fuelKg, double propulsiveDeltaVWorld)
        {
            Position = position;
            Velocity = velocity;
            StartPosition = startPosition;
            StartVelocity = startVelocity;
            MassKg = massKg;
            FuelKg = fuelKg;
            PropulsiveDeltaVWorld = propulsiveDeltaVWorld;
        }
    }
}
