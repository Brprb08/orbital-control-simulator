using UnityEngine;
using System;
using Unity.Mathematics;

/// <summary>
/// Computes orbital parameters from position/velocity relative to semiMajorAxis central body.
/// Uses energy + angular momentum formulations for better stability near e ≈ 1,
/// and tries to fail quietly when inputs aren’t usable.
/// </summary>
public static class OrbitalCalculations
{
    // Apsides and mission targets use a fixed equatorial datum. Local surface
    // height varies with latitude and is evaluated separately by Wgs84.Height.
    public static double RadialAltitudeKm(double orbitalRadius, double equatorialRadius,
        double kilometersPerUnit = SimulationUnits.KilometersPerUnit) =>
        (orbitalRadius - equatorialRadius) * kilometersPerUnit;

    private const double MinimumRadiusUnits = 1.0;
    private const double MinimumSpeedUnits = 1e-12;
    private const double MinimumAngularMomentum = 1e-12;
    internal const double SmallEccentricity = 5e-6;

    private const double TwoPi = 2.0 * Math.PI;

    // Target direction projected into the observer's orbital plane. A positive
    // angle is ahead in the direction of travel, including retrograde orbits.
    internal static double PhaseDegrees(double3 position, double3 velocity, double3 target)
    {
        var normal = math.normalizesafe(math.cross(position, velocity));
        if (math.lengthsq(normal) == 0) return double.NaN;
        double x = math.dot(position, target);
        double y = math.dot(math.cross(normal, position), target);
        return x == 0 && y == 0 ? double.NaN : math.degrees(math.atan2(y, x));
    }

    // Instantaneous two-body period for a relative state. Perturbations can
    // change the orbit during this interval. Open orbits have no period.
    internal static double OsculatingPeriod(double3 position, double3 velocity, double mu)
    {
        double inverseAxis = 2 / math.length(position) - math.lengthsq(velocity) / mu;
        if (!(inverseAxis > 0 && mu > 0)) return double.NaN;
        double a = 1 / inverseAxis;
        return TwoPi * Math.Sqrt(a * a * a / mu);
    }

    private static double Clamp(double value, double min, double max) =>
        value < min ? min : (value > max ? max : value);

    /// <summary>
    /// Calculates classical orbital parameters (supports closed and open orbits).
    /// </summary>
    public static OrbitalParameters CalculateOrbitalParameters(
        double centralMass,
        double3 centerPos,
        double3 pos,
        double3 vel)
    {
        var result = new OrbitalParameters(false);

        double mu = PhysicsConstants.GDouble * centralMass;
        if (!(mu > 0.0))
            return result;

        double3 relativePosition = pos - centerPos;
        double3 relativeVelocity = vel;

        double radiusSquared = math.lengthsq(relativePosition);
        double speedSquared = math.lengthsq(relativeVelocity);

        if (radiusSquared < MinimumRadiusUnits * MinimumRadiusUnits || speedSquared < MinimumSpeedUnits * MinimumSpeedUnits)
        {
            return result;
        }

        double3 angularMomentum = new double3(
            relativePosition.y * relativeVelocity.z - relativePosition.z * relativeVelocity.y,
            relativePosition.z * relativeVelocity.x - relativePosition.x * relativeVelocity.z,
            relativePosition.x * relativeVelocity.y - relativePosition.y * relativeVelocity.x
        );
        double angularMomentumSquared = math.lengthsq(angularMomentum);
        if (angularMomentumSquared < MinimumAngularMomentum * MinimumAngularMomentum)
        {
            return result;
        }

        double invR = 1.0 / Math.Sqrt(radiusSquared);

        // The eccentricity vector points toward periapsis: (v cross h) / mu - r / |r|.
        double3 velocityCrossMomentum = new double3(
            relativeVelocity.y * angularMomentum.z - relativeVelocity.z * angularMomentum.y,
            relativeVelocity.z * angularMomentum.x - relativeVelocity.x * angularMomentum.z,
            relativeVelocity.x * angularMomentum.y - relativeVelocity.y * angularMomentum.x
        );
        double invMu = 1.0 / mu;
        double3 eccentricityVector = velocityCrossMomentum * invMu - relativePosition * invR;
        double eccentricitySquared = math.lengthsq(eccentricityVector);

        double eccentricity = Math.Sqrt(Math.Max(0.0, eccentricitySquared));
        bool isOpen = eccentricity >= 1.0;

        double semiMajorAxis = 0.0;
        if (!isOpen)
        {
            // Semi-latus rectum / (1 - e^2) avoids subtracting nearly equal orbital energies.
            double p = angularMomentumSquared / mu;
            double denom = Math.Max(1e-12, 1.0 - eccentricity * eccentricity);
            semiMajorAxis = p / denom;
        }

        result.eccentricity = (float)eccentricity;

        // Unity uses the XZ equatorial plane and the project's opposite-normal convention.
        double3 ascendingNode = new double3(angularMomentum.z, 0.0, -angularMomentum.x);
        double nodeLengthSquared = math.lengthsq(ascendingNode);

        double invH = 1.0 / Math.Sqrt(angularMomentumSquared);
        double cosInc = Clamp((-angularMomentum.y) * invH, -1.0, 1.0);
        double incDeg = Math.Acos(cosInc) * (180.0 / Math.PI);
        result.inclination = (float)incDeg;

        result.RAAN = (float)ComputeRaanDegrees(ascendingNode, nodeLengthSquared);

        if (isOpen)
        {
            PopulateOpenOrbit(
                ref result,
                mu,
                Vector3.zero,
                angularMomentumSquared,
                eccentricity,
                eccentricityVector,
                eccentricitySquared,
                ascendingNode,
                nodeLengthSquared
            );
            result.trueAnomaly = (float)OrientedPhase(math.normalizesafe(eccentricityVector), relativePosition, relativeVelocity);
        }
        else
        {
            PopulateClosedOrbit(
                ref result,
                mu,
                Vector3.zero,
                angularMomentumSquared,
                eccentricity,
                eccentricityVector,
                eccentricitySquared,
                ascendingNode,
                nodeLengthSquared,
                relativePosition,
                relativeVelocity,
                radiusSquared,
                semiMajorAxis
            );
        }

        result.isValid = true;
        return result;
    }

    private static double ComputeRaanDegrees(double3 ascendingNode, double nodeLengthSquared)
    {
        if (nodeLengthSquared <= MinimumAngularMomentum * MinimumAngularMomentum)
            return 0.0;

        double invN = 1.0 / Math.Sqrt(nodeLengthSquared);
        double nx_n = ascendingNode.x * invN;
        double nz_n = ascendingNode.z * invN;
        double raan = Math.Atan2(nz_n, nx_n) * (180.0 / Math.PI);
        if (raan < 0.0) raan += 360.0;

        return raan;
    }

    private static void PopulateOpenOrbit(
        ref OrbitalParameters result,
        double mu,
        Vector3 centralBodyPosition,
        double angularMomentumSquared,
        double eccentricity,
        double3 eccentricityVector,
        double eccentricitySquared,
        double3 ascendingNode,
        double nodeLengthSquared)
    {
        result.semiMajorAxis = 0f;
        result.isCircular = false;

        double openEccentricity = Math.Max(eccentricity, 1.0);
        double perigeeRadius = angularMomentumSquared / (mu * (1.0 + openEccentricity));

        result.perigeeRadius = (float)perigeeRadius;
        result.apogeeRadius = -1f;

        double3 dir = SelectPeriapsisDirectionOpen(eccentricityVector, eccentricitySquared, ascendingNode, nodeLengthSquared);

        Vector3 perigeeOffset = new Vector3(
            (float)(dir.x * perigeeRadius),
            (float)(dir.y * perigeeRadius),
            (float)(dir.z * perigeeRadius)
        );

        result.perigeePosition = centralBodyPosition + perigeeOffset;
        result.apogeePosition = Vector3.zero;
        result.orbitalPeriod = 0f;
        result.meanAnomaly = 0f;
        result.trueAnomaly = 0f;
        result.timeToPerigee = 0f;
        result.timeToApogee = 0f;
    }

    private static void PopulateClosedOrbit(
        ref OrbitalParameters result,
        double mu,
        Vector3 centralBodyPosition,
        double angularMomentumSquared,
        double eccentricity,
        double3 eccentricityVector,
        double eccentricitySquared,
        double3 ascendingNode,
        double nodeLengthSquared,
        double3 relativePosition,
        double3 relativeVelocity,
        double radiusSquared,
        double semiMajorAxis)
    {
        result.semiMajorAxis = (float)semiMajorAxis;

        double period = 2.0 * Math.PI * Math.Sqrt((semiMajorAxis * semiMajorAxis * semiMajorAxis) / mu);
        result.orbitalPeriod = (float)period;

        double p = angularMomentumSquared / mu;
        double perigeeRadius = p / (1.0 + eccentricity);
        double apogeeRadius = p / Math.Max(1e-12, (1.0 - eccentricity));

        result.perigeeRadius = (float)perigeeRadius;
        result.apogeeRadius = (float)apogeeRadius;

        double3 periapsisDirection = SelectPeriapsisDirectionClosed(eccentricity, eccentricityVector, eccentricitySquared, ascendingNode, nodeLengthSquared);
        result.isCircular = eccentricity < SmallEccentricity;

        Vector3 center = centralBodyPosition;
        Vector3 perigeeOffset = new Vector3(
            (float)(periapsisDirection.x * perigeeRadius),
            (float)(periapsisDirection.y * perigeeRadius),
            (float)(periapsisDirection.z * perigeeRadius)
        );
        Vector3 apogeeOffset = new Vector3(
            (float)(periapsisDirection.x * apogeeRadius),
            (float)(periapsisDirection.y * apogeeRadius),
            (float)(periapsisDirection.z * apogeeRadius)
        );

        result.perigeePosition = center + perigeeOffset;
        result.apogeePosition = center - apogeeOffset;

        ComputeAnomaliesAndTimes(
            ref result,
            mu,
            semiMajorAxis,
            eccentricity,
            periapsisDirection,
            relativePosition,
            relativeVelocity,
            radiusSquared
        );
    }

    private static double3 SelectPeriapsisDirectionOpen(double3 eccentricityVector, double eccentricitySquared, double3 ascendingNode, double nodeLengthSquared)
    {
        if (eccentricitySquared > 1e-18)
        {
            double invE = 1.0 / Math.Sqrt(eccentricitySquared);
            return eccentricityVector * invE;
        }

        if (nodeLengthSquared > MinimumAngularMomentum * MinimumAngularMomentum)
        {
            double invN = 1.0 / Math.Sqrt(nodeLengthSquared);
            return ascendingNode * invN;
        }

        return new double3(1.0, 0.0, 0.0);
    }

    private static double3 SelectPeriapsisDirectionClosed(
        double eccentricity,
        double3 eccentricityVector,
        double eccentricitySquared,
        double3 ascendingNode,
        double nodeLengthSquared)
    {
        if (eccentricity >= SmallEccentricity && eccentricitySquared > 0.0)
        {
            double invE = 1.0 / Math.Sqrt(eccentricitySquared);
            return eccentricityVector * invE;
        }

        if (nodeLengthSquared > MinimumAngularMomentum * MinimumAngularMomentum)
        {
            double invN = 1.0 / Math.Sqrt(nodeLengthSquared);
            return ascendingNode * invN;
        }

        return new double3(1.0, 0.0, 0.0);
    }

    // On a circle r·v vanishes everywhere. The orbit normal retains the direction of travel.
    private static double OrientedPhase(double3 reference, double3 r, double3 v)
    {
        var normal = math.normalizesafe(math.cross(r, v));
        double angle = Math.Atan2(math.dot(r, math.cross(normal, reference)), math.dot(r, reference));
        return angle < 0 ? angle + TwoPi : angle;
    }

    internal static bool HasAscendingNode(float inclination) =>
        inclination > .00001f && inclination < 179.99999f;

    // Argument of latitude minus true anomaly, in the same XZ frame as RAAN.
    internal static double ArgumentOfPerigeeDegrees(in OrbitalParameters orbit, double3 r, double3 v)
    {
        if (!orbit.isValid || orbit.isCircular || !HasAscendingNode(orbit.inclination)) return double.NaN;
        var node = math.cross(new double3(0, 1, 0), math.cross(r, v));
        double angle = OrientedPhase(node, r, v) - orbit.trueAnomaly;
        return (angle * (180.0 / Math.PI) + 720.0) % 360.0;
    }

    private static void ComputeAnomaliesAndTimes(
        ref OrbitalParameters result,
        double mu,
        double semiMajorAxis,
        double eccentricity,
        double3 periapsisDirection,
        double3 relativePosition,
        double3 relativeVelocity,
        double radiusSquared)
    {
        double meanAnomaly;
        double trueAnomaly;

        if (eccentricity < SmallEccentricity)
        {
            trueAnomaly = meanAnomaly = OrientedPhase(periapsisDirection, relativePosition, relativeVelocity);
        }
        else
        {
            double radiusMagnitude = Math.Sqrt(radiusSquared);
            double dotEr = EccentricityDotPosition(periapsisDirection, eccentricity, relativePosition, radiusMagnitude);

            double cosNu = dotEr / (eccentricity * radiusMagnitude);
            cosNu = Clamp(cosNu, -1.0, 1.0);
            trueAnomaly = Math.Acos(cosNu);

            double radialVelocityDot = relativePosition.x * relativeVelocity.x + relativePosition.y * relativeVelocity.y + relativePosition.z * relativeVelocity.z;
            if (radialVelocityDot < 0.0)
                trueAnomaly = TwoPi - trueAnomaly;

            meanAnomaly = KeplerUtils.MeanFromTrue(eccentricity, trueAnomaly);
        }

        result.trueAnomaly = (float)trueAnomaly;
        result.meanAnomaly = (float)meanAnomaly;

        // Mean anomaly advances uniformly, so angle / mean motion gives time to an apsis.
        double meanMotion = Math.Sqrt(mu / (semiMajorAxis * semiMajorAxis * semiMajorAxis));

        double meanAngleToPerigee = TwoPi - meanAnomaly;
        double timeToPeri = meanAngleToPerigee / meanMotion;

        double meanAngleToApogee = Math.PI - meanAnomaly;
        if (meanAngleToApogee < 0.0) meanAngleToApogee += TwoPi;
        double timeToApo = meanAngleToApogee / meanMotion;

        result.timeToPerigee = (float)timeToPeri;
        result.timeToApogee = (float)timeToApo;
    }

    private static double EccentricityDotPosition(double3 periapsisDirection, double eccentricity, double3 relativePosition, double radiusMagnitude)
    {
        return eccentricity * radiusMagnitude * (
            periapsisDirection.x * (relativePosition.x / radiusMagnitude) +
            periapsisDirection.y * (relativePosition.y / radiusMagnitude) +
            periapsisDirection.z * (relativePosition.z / radiusMagnitude)
        );
    }

    // First-order secular approximation evaluated at the current osculating elements.
    internal static bool TryJ2NodeRate(OrbitalParameters orbit, out double degreesPerDay)
    {
        degreesPerDay = 0;
        double p = orbit.semiMajorAxis * (1.0 - (double)orbit.eccentricity * orbit.eccentricity);
        if (!orbit.isValid || !(p > 0) || !(orbit.orbitalPeriod > 0) ||
            orbit.inclination < .001f || orbit.inclination > 179.999f) return false;
        degreesPerDay = -PhysicsConstants.EarthJ2Scale / (p * p) * (360.0 * 86400 / orbit.orbitalPeriod)
            * Math.Cos(orbit.inclination * Math.PI / 180);
        return double.IsFinite(degreesPerDay);
    }

    public static OrbitalParameters TryParams(NBody body, BodyService svc)
    {
        if (body == null || svc == null || svc.CentralBody == null)
            return default;

        var central = svc.CentralBody;

        double centralMass = central.TotalMassKilograms;
        double3 centerPos = central.state.position;

        double3 pos = body.state.position;
        double3 vel = body.state.velocity;

        bool posBad = !(double.IsFinite(pos.x) && double.IsFinite(pos.y) && double.IsFinite(pos.z));
        bool velBad = !(double.IsFinite(vel.x) && double.IsFinite(vel.y) && double.IsFinite(vel.z));

        if (posBad || velBad)
            return default;

        double3 rel = pos - centerPos;
        double radiusSquared = math.lengthsq(rel);
        double speedSquared = math.lengthsq(vel);

        const double R_MIN_TRY = 1.0;
        const double V_MIN_TRY = 1e-6;

        if (!(centralMass > 0.0) || radiusSquared < R_MIN_TRY * R_MIN_TRY || speedSquared < V_MIN_TRY * V_MIN_TRY)
            return default;

        return CalculateOrbitalParameters(
            centralMass,
            centerPos,
            pos,
            vel
        );
    }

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

        double3 center = new double3(
            svc.CentralBody.transform.position.x,
            svc.CentralBody.transform.position.y,
            svc.CentralBody.transform.position.z
        );

        double3 relativePosition = body.state.position - center;
        double3 relativeVelocity = body.state.velocity;

        double radiusSquared = math.lengthsq(relativePosition);
        double speedSquared = math.lengthsq(relativeVelocity);

        if (!(radiusSquared > 0.0) || !(speedSquared >= 0.0))
            return dbg;

        double rMag = Math.Sqrt(radiusSquared);
        double vMag = Math.Sqrt(speedSquared);

        double3 angularMomentum = new double3(
            relativePosition.y * relativeVelocity.z - relativePosition.z * relativeVelocity.y,
            relativePosition.z * relativeVelocity.x - relativePosition.x * relativeVelocity.z,
            relativePosition.x * relativeVelocity.y - relativePosition.y * relativeVelocity.x
        );
        double hMag = math.length(angularMomentum);

        double invR = 1.0 / rMag;
        double energy = 0.5 * speedSquared - mu * invR;

        double3 velocityCrossMomentum = new double3(
            relativeVelocity.y * angularMomentum.z - relativeVelocity.z * angularMomentum.y,
            relativeVelocity.z * angularMomentum.x - relativeVelocity.x * angularMomentum.z,
            relativeVelocity.x * angularMomentum.y - relativeVelocity.y * angularMomentum.x
        );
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
}

public struct OrbitalParameters
{
    public float semiMajorAxis;
    public float eccentricity;
    public float orbitalPeriod;
    public Vector3 apogeePosition;
    public Vector3 perigeePosition;
    public float inclination;
    public float RAAN;
    public bool isCircular;
    public bool isValid;

    public float meanAnomaly;
    public float trueAnomaly;
    public float timeToPerigee;
    public float timeToApogee;

    public float apogeeRadius;
    public float perigeeRadius;

    public OrbitalParameters(bool valid)
    {
        semiMajorAxis = 0;
        eccentricity = 0;
        orbitalPeriod = 0;
        apogeePosition = Vector3.zero;
        perigeePosition = Vector3.zero;
        inclination = 0;
        RAAN = 0;
        isCircular = false;
        isValid = valid;

        apogeeRadius = 0;
        perigeeRadius = 0;

        meanAnomaly = 0;
        trueAnomaly = 0;
        timeToPerigee = 0;
        timeToApogee = 0;
    }
}
