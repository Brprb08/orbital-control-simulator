using System;
using Unity.Mathematics;

// Resolve live bodies here. OrbitalMath only takes masses, vectors and scalars.
internal static class BodyOrbit
{
    internal static OrbitalParameters Parameters(NBody body, BodyService service)
    {
        if (!body || !service || !service.CentralBody) return default;

        var central = service.CentralBody;
        var position = body.state.position;
        var velocity = body.state.velocity;
        const double minRadius = 1, minSpeed = 1e-6;
        if (!math.all(math.isfinite(position)) || !math.all(math.isfinite(velocity)) ||
            !(central.TotalMassKilograms > 0) ||
            math.lengthsq(position - central.state.position) < minRadius * minRadius ||
            math.lengthsq(velocity) < minSpeed * minSpeed) return default;

        return OrbitalCalculations.CalculateOrbitalParameters(
            central.TotalMassKilograms, central.state.position, position, velocity);
    }

#if UNITY_EDITOR
    // Independent invariant diagnostics used by the editor accuracy tests.
    public struct OrbitalInvariantDebug
    {
        public bool valid;
        public double specificEnergy;
        public double angularMomentumMag;
        public double eccentricity;
        public double semiMajorAxis;
        public double radius;
        public double speed;
        public double apogeeRadius;
        public double perigeeRadius;
    }

    public static OrbitalInvariantDebug GetInvariantDebug(NBody body, BodyService svc)
    {
        var dbg = new OrbitalInvariantDebug { valid = false };

        if (body == null || svc?.CentralBody == null)
            return dbg;

        double mu = PhysicsConstants.GDouble * svc.CentralBody.TotalMassKilograms;
        if (!(mu > 0.0))
            return dbg;

        double3 relativePosition = body.state.position - svc.CentralBody.state.position;
        double3 relativeVelocity = body.state.velocity;

        double radiusSquared = math.lengthsq(relativePosition);
        double speedSquared = math.lengthsq(relativeVelocity);

        if (!(radiusSquared > 0.0) || !(speedSquared >= 0.0))
            return dbg;

        double rMag = Math.Sqrt(radiusSquared);
        double vMag = Math.Sqrt(speedSquared);

        double3 angularMomentum = math.cross(relativePosition, relativeVelocity);
        double hMag = math.length(angularMomentum);

        double invR = 1.0 / rMag;
        double energy = 0.5 * speedSquared - mu * invR;

        double3 velocityCrossMomentum = math.cross(relativeVelocity, angularMomentum);
        double3 eccentricityVector = velocityCrossMomentum * (1.0 / mu) - relativePosition * invR;
        double eccentricity = math.length(eccentricityVector);

        double semiMajorAxis = double.NaN;
        double perigeeRadius = double.NaN;
        double apogeeRadius = double.NaN;

        if (eccentricity < 1.0)
        {
            double p = hMag * hMag / mu;
            double denom = Math.Max(1e-12, 1.0 - eccentricity * eccentricity);
            semiMajorAxis = p / denom;
            perigeeRadius = p / (1.0 + eccentricity);
            apogeeRadius = p / Math.Max(1e-12, 1.0 - eccentricity);
        }

        dbg.valid = true;
        dbg.specificEnergy = energy;
        dbg.angularMomentumMag = hMag;
        dbg.eccentricity = eccentricity;
        dbg.semiMajorAxis = semiMajorAxis;
        dbg.radius = rMag;
        dbg.speed = vMag;
        dbg.apogeeRadius = apogeeRadius;
        dbg.perigeeRadius = perigeeRadius;
        return dbg;
    }
#endif
}
