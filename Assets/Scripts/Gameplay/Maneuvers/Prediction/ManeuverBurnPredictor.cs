using UnityEngine;
using Unity.Mathematics;
using Mode = AttitudeController.PointingMode;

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

    // Capture Unity state once. The numerical path below can then run on a
    // worker with a private predictor and private maneuver nodes.
    internal readonly struct Inputs
    {
        internal readonly double3 Position, Velocity;
        internal readonly double Mass, DryMass, Fuel, Flow, J2;
        internal readonly float Isp, Thrust, Drag, Area;
        internal readonly bool Unlimited;
        internal readonly BurnAxis Pointing;
        private readonly Mode mode;
        private readonly double3 inertial;

        internal Inputs(NBody b)
        {
            Position = b.state.position;
            Velocity = b.state.velocity;
            Mass = b.state.mass;
            DryMass = b.DryMassKilograms;
            Fuel = b.FuelMassKilograms;
            Flow = b.FuelFlowKilogramsPerSecond;
            J2 = b.J2Scale;
            Isp = b.SpecificImpulseSeconds;
            Thrust = b.EffectiveThrustNewtons;
            Drag = b.EffectiveDrag;
            Area = (float)b.DragAreaSquareUnits;
            Unlimited = b.UnlimitedPropellant;
            var attitude = b.GetComponent<AttitudeController>();
            Pointing = BurnAxis.Capture(attitude, Velocity);
            mode = attitude ? attitude.mode : Mode.Manual;
            inertial = attitude ? attitude.inertialDirection.ToDouble3() : default;
        }

        internal CoastPath Coast(double3 p, double3 v, double? mass = null) =>
            new(p, v, mass ?? (DryMass + Fuel), J2, Drag, Area);

        // A radio packet has no authority over the spacecraft in transit.
        // Estimate the existing pointing mode at the expected receipt epoch.
        internal BurnAxis AtReceipt(double mu, double3 center, double seconds)
        {
            var axis = Pointing;
            if (!(seconds > 0) || mode is Mode.Manual or Mode.HoldCurrent ||
                !Coast(Position - center, Velocity).At(mu, seconds, out var r, out var v)) return axis;
            var type = mode switch
            {
                Mode.Retrograde => BurnType.Retrograde,
                Mode.Normal => BurnType.Normal,
                Mode.AntiNormal => BurnType.AntiNormal,
                Mode.Nadir => BurnType.RadialIn,
                Mode.Zenith => BurnType.RadialOut,
                _ => BurnType.Prograde
            };
            var target = BurnAxis.Target(type, mode == Mode.Inertial, inertial, r, v);
            axis.Prepare(target, seconds);
            axis.StartFrom(axis.Direction(target));
            return axis;
        }
    }

    internal Prediction Predict(
        ManeuverNode node, NBody central, double currentTime,
        double burnStartTime, double burnDuration, bool useExactPreview, bool useProjectedCoast,
        double? pointingSeconds = null)
    {
        return Predict(node, new Inputs(node.targetBody), central.TotalMassKilograms, central.state.position,
            currentTime, burnStartTime, burnDuration, useExactPreview, useProjectedCoast, pointingSeconds);
    }

    internal Prediction Predict(ManeuverNode node, Inputs body, double centralMass, double3 centralPosition,
        double currentTime, double burnStartTime, double burnDuration, bool useExactPreview, bool useProjectedCoast,
        double? pointingSeconds = null)
    {
        const float scheduleDt = BodyRuntimeCoordinator.BaseSimulationStep;
        double mu = PhysicsConstants.GDouble * centralMass;
        double3 position;
        double3 velocity;

        if (useExactPreview)
        {
            position = node.hasPredictionSeed ? node.predictionSeedPosition : body.Position;
            velocity = node.hasPredictionSeed ? node.predictionSeedVelocity : body.Velocity;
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
                position = body.Position;
                velocity = body.Velocity;
            }
        }

        massBuffer[0] = node.hasPredictionSeed ? node.predictionSeedMassKg : body.Mass;
        dryMassBuffer[0] = body.DryMass;
        fuelMassBuffer[0] = node.hasPredictionSeed ? node.predictionSeedFuelKg : body.Fuel;
        specificImpulseBuffer[0] = body.Isp;
        finiteFuelBuffer[0] = (byte)(body.Unlimited ? 0 : 1);
        dragCoefficientBuffer[0] = useExactPreview ? body.Drag : 0f;
        dragAreaBuffer[0] = useExactPreview ? body.Area : 0f;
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

            // Preserve the live fixed-step fallback for editors with the older DLL.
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
                dryMassBuffer, fuelMassBuffer, specificImpulseBuffer, finiteFuelBuffer, body.J2
            );
            massBuffer[0] = dryMassBuffer[0] + fuelMassBuffer[0];
            propulsiveDeltaVWorld += deltaVBuffer[0];

            position = positionBuffer[0];
            velocity = velocityBuffer[0];
        }

        if (useExactPreview)
        {
            double coastSeconds = System.Math.Max(0, burnStartTime - currentTime);
            if (useProjectedCoast && body.Coast(position, velocity, massBuffer[0])
                .At(mu, coastSeconds, out var p, out var v))
            {
                position = p;
                velocity = v;
            }
            else IntegrateOneSegment(coastSeconds, Vector3.zero, 0);
        }

        double3 startPosition = position, startVelocity = velocity;
        var axis = body.Pointing;
        double available = math.max(0, pointingSeconds ?? burnStartTime - currentTime);
        if (node.hasPredictionSeed) axis.StartFrom(node.predictionSeedForward);
        else if (available < axis.HalfTurnSeconds && burnStartTime - currentTime > available)
            axis = body.AtReceipt(mu, centralPosition, burnStartTime - currentTime - available);
        double error = axis.Prepare(BurnAxis.Target(node, position - centralPosition, velocity), available);

        double remainingBurn = burnDuration;
        // Recompute orbital burn direction each step as the spacecraft moves.
        while (remainingBurn > 0)
        {
            axis.CheckTracking(node.burnType, node.usesVectorDirection, position - centralPosition, velocity,
                mu, body.Thrust, massBuffer[0]);
            float burnChunkDt = (float)math.min(math.min(scheduleDt, axis.StepLimit), remainingBurn);
            if (!(burnChunkDt > 0)) break;

            if (axis.TryCommand(node.burnType, node.usesVectorDirection, node.vectorDirectionWorld,
                    position, velocity, centralPosition, body.Thrust, burnChunkDt,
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

        double3 forward = axis.Direction(BurnAxis.Target(node, position - centralPosition, velocity));
        return new Prediction(position, velocity, startPosition, startVelocity,
            massBuffer[0], fuelMassBuffer[0], propulsiveDeltaVWorld, forward, error);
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
        internal readonly double3 Forward;
        internal readonly double IgnitionErrorDegrees;

        internal Prediction(double3 position, double3 velocity, double3 startPosition, double3 startVelocity,
            double massKg, double fuelKg, double propulsiveDeltaVWorld, double3 forward, double error)
        {
            Position = position;
            Velocity = velocity;
            StartPosition = startPosition;
            StartVelocity = startVelocity;
            MassKg = massKg;
            FuelKg = fuelKg;
            PropulsiveDeltaVWorld = propulsiveDeltaVWorld;
            Forward = forward;
            IgnitionErrorDegrees = error;
        }
    }
}
