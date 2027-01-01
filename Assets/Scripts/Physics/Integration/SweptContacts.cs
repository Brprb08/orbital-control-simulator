using System;
using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;
using static ContactGeometry;

// The broad phase uses conservative acceleration bounds. Only plausible
// contacts need the actual integrated motion and time-ordered resolution.
internal sealed class SweptContacts
{
    private readonly FlightBatch fleet;
    private readonly List<SweptBounds> sweptBounds = new();
    private double[] sweepKeys;
    private int[] sweepOrder;
    private readonly List<(int A, int B, double Fraction, double3 Position)> contacts = new();

    internal SweptContacts(FlightBatch fleet) => this.fleet = fleet;

    private readonly struct SweptBounds
    {
        public readonly int Index;
        public readonly double3 Min, Max;
        public readonly double Reach;
        public readonly bool HighCoast;
        public SweptBounds(int index, double3 min, double3 max, double reach = 0, bool highCoast = false)
        {
            Index = index;
            Min = min;
            Max = max;
            Reach = reach;
            HighCoast = highCoast;
        }
    }

    internal bool Resolve(BodyRuntimeCoordinator runtime, double integrationTime, double stepDt, bool checkPairs, bool checkEarth)
    {
        if (runtime == null) return false;
        var earth = fleet.Earth;
        sweptBounds.Clear();
        contacts.Clear();
        for (int i = 0; i < fleet.Bodies.Count; i++)
        {
            NBody body = fleet.Bodies[i];
            if (body == null || !body.isActiveAndEnabled || body.isReferenceOrbit ||
                runtime.IsPendingRemoval(body) ||
                !math.all(math.isfinite(fleet.StartPositions[i])) || !math.all(math.isfinite(fleet.Positions[i])) ||
                !math.all(math.isfinite(fleet.StartVelocities[i])) || !math.all(math.isfinite(fleet.Velocities[i]))) continue;
            double3 p0 = fleet.StartPositions[i];
            double3 p1 = fleet.Positions[i];
            double3 c1 = p0 + fleet.StartVelocities[i] * (stepDt / 3);
            double3 c2 = p1 - fleet.Velocities[i] * (stepDt / 3);
            if (checkEarth)
            {
                double3 center = earth.state.position;
                double padding = Math.Max(0, body.radius);
                double surface = earth.radius + padding;
                // Transform all Bezier controls into the same spherical contact space.
                var stretch = new double3(1, Wgs84.ContactScaleY(earth.radius, padding), 1);
                if (ContactOnCurve((p0 - center) * stretch, (c1 - center) * stretch,
                    (c2 - center) * stretch, (p1 - center) * stretch,
                    surface, 0, 1, out double entry))
                    contacts.Add((i, -1, entry, default));
            }
            if (!checkPairs || !(body.radius > 0)) continue;
            double3 radius = new double3(body.radius);
            sweptBounds.Add(new SweptBounds(i, math.min(math.min(p0, p1), math.min(c1, c2)) - radius,
                math.max(math.max(p0, p1), math.max(c1, c2)) + radius));
        }
        // Cubic Hermite motion lies inside these Bezier control-point bounds.
        // Sorting one axis avoids checking distant satellite pairs at each physics step.
        sweptBounds.Sort((a, b) => a.Min.x.CompareTo(b.Min.x));
        for (int i = 0; i < sweptBounds.Count; i++)
        {
            SweptBounds a = sweptBounds[i];
            NBody bodyA = fleet.Bodies[a.Index];
            for (int j = i + 1; j < sweptBounds.Count && sweptBounds[j].Min.x <= a.Max.x; j++)
            {
                SweptBounds b = sweptBounds[j];
                NBody bodyB = fleet.Bodies[b.Index];
                if (runtime.IsPendingRemoval(bodyB) ||
                    b.Min.y > a.Max.y || b.Max.y < a.Min.y ||
                    b.Min.z > a.Max.z || b.Max.z < a.Min.z) continue;
                double radius = bodyA.radius + bodyB.radius;
                if (TrySweptContact(a.Index, b.Index, stepDt, radius, out double fraction, out double3 position))
                    contacts.Add((a.Index, b.Index, fraction, position));
            }
        }
        // A body can participate in several candidate pairs. Resolve its earliest
        // contact before deciding which later pairs still exist.
        contacts.Sort((x, y) => {
            int time = x.Fraction.CompareTo(y.Fraction);
            if (time != 0)
                return time;
            int a = x.A.CompareTo(y.A);
            return a != 0 ? a : x.B.CompareTo(y.B);
        });
        foreach (var contact in contacts)
        {
            var body = fleet.Bodies[contact.A];
            double at = integrationTime + contact.Fraction * stepDt;
            if (contact.B >= 0)
            {
                double3 dv = math.lerp(fleet.StartVelocities[contact.A] - fleet.StartVelocities[contact.B],
                    fleet.Velocities[contact.A] - fleet.Velocities[contact.B], contact.Fraction);
                runtime.ResolveCollision(body, fleet.Bodies[contact.B], contact.Position, at,
                    math.length(dv) * SimulationUnits.MetersPerUnit);
            }
            else if (!runtime.IsPendingRemoval(body))
                runtime.HandleEarthImpact(body, at);
        }
        return contacts.Count != 0;
    }

    private bool TrySweptContact(int a, int b, double duration, double radius,
        out double fraction, out double3 position)
    {
        bool hit = RelativeContact(fleet.StartPositions[a] - fleet.StartPositions[b],
            fleet.StartVelocities[a] - fleet.StartVelocities[b],
            fleet.Positions[a] - fleet.Positions[b], fleet.Velocities[a] - fleet.Velocities[b],
            duration, radius, out fraction);
        if (!hit)
        {
            position = default;
            return false;
        }

        var centerA = Hermite(fleet.StartPositions[a], fleet.StartVelocities[a],
            fleet.Positions[a], fleet.Velocities[a], duration, fraction);
        var centerB = Hermite(fleet.StartPositions[b], fleet.StartVelocities[b],
            fleet.Positions[b], fleet.Velocities[b], duration, fraction);
        // Put the effect at the touching surfaces, independent of sweep order.
        position = math.lerp(centerA, centerB, fleet.Bodies[a].radius / radius);
        return true;
    }

    private double ContactAcceleration(int i, double duration, double gravity, out bool highCoast)
    {
        highCoast = false;
        double bound = fleet.AccelerationBound(i, gravity, out double withoutDrag);
        if (duration <= 1) return bound;

        // First prove altitude for the ENTIRE interval using the unrestricted
        // drag cap. Tangential travel cannot shorten the radial projection.
        const double km = SimulationUnits.KilometersPerUnit;
        const double floor = PhysicsConstants.EarthRadiusUnits + 300 / km;
        double radius = math.length(fleet.Positions[i]);
        if (radius <= floor) return bound;
        double inward = math.max(0, -math.dot(fleet.Positions[i], fleet.Velocities[i]) / radius);
        if (radius - duration * (inward + .5 * duration * bound) < floor) return bound;
        highCoast = true;
        if (fleet.Drag[i] <= 0 || fleet.DragArea[i] <= 0) return withoutDrag;

        // Dopri54Physics.cpp has monotonically decreasing density above 300 km
        // (0.019159 kg/km³ there). Bound relative speed including co-rotation
        // at the 1,100 km cutoff. Only collision culling uses this envelope.
        const double densityBound = .1, rotationSpeedKm = .56;
        double speedKm = (math.length(fleet.Velocities[i]) + duration * bound) * km + rotationSpeedKm;
        double drag = .5 * fleet.Drag[i] * fleet.DragArea[i] * km * densityBound *
            speedKm * speedKm / math.max(1e-9, fleet.DryMass[i]);
        return withoutDrag + math.min(FlightBatch.DragCap, drag);
    }

    internal bool MayReachEarth(double duration, BodyRuntimeCoordinator runtime)
    {
        var earth = fleet.Earth;
        if (!earth || !(earth.radius > 0) || runtime == null) return false;
        double gravity = fleet.SurfaceGravity(earth.radius);
        double halfTimeSquared = .5 * duration * duration;
        for (int i = 0; i < fleet.Bodies.Count; i++)
        {
            var body = fleet.Bodies[i];
            if (!body || body.isReferenceOrbit || runtime.IsPendingRemoval(body)) continue;
            double3 r = fleet.Positions[i] - earth.state.position;
            double distance = math.length(r);
            double surface = earth.radius + Math.Max(0, body.radius);
            if (distance <= surface) return true;
            // Project onto the starting radial axis. Tangential motion cannot
            // reduce that projection, even when both endpoints are above ground.
            double inward = Math.Max(0, -math.dot(r, fleet.Velocities[i])) / distance;
            if (distance - surface <= inward * duration +
                halfTimeSquared * fleet.AccelerationBound(i, gravity, out _) + ContactTolerance)
                return true;
        }
        return false;
    }

    // Each center stays within 1/2 a t² of its unaccelerated path.
    internal bool MayContact(double duration, BodyRuntimeCoordinator runtime)
    {
        if (runtime == null || fleet.Bodies.Count < 2)
            return false;
        sweptBounds.Clear();
        double earthRadius = fleet.Earth != null ? fleet.Earth.radius : PhysicsConstants.EarthRadiusUnits;
        double gravity = fleet.SurfaceGravity(earthRadius);
        double halfTimeSquared = 0.5 * duration * duration;
        double3 min = new double3(double.PositiveInfinity), max = new double3(double.NegativeInfinity);
        double3 frameVelocity = default;
        for (int i = 0; i < fleet.Bodies.Count; i++)
        {
            var body = fleet.Bodies[i];
            if (body == null || !body.isActiveAndEnabled || body.isReferenceOrbit ||
                runtime.IsPendingRemoval(body) || !(body.radius > 0) ||
                !math.all(math.isfinite(fleet.Positions[i])) || !math.all(math.isfinite(fleet.Velocities[i])))
                continue;
            double accel = ContactAcceleration(i, duration, gravity, out bool highCoast);
            double reach = body.radius + ContactTolerance + halfTimeSquared * accel;
            // A common translation preserves every pair's separation and keeps convoy
            // bounds tight even when the group travels much farther than its spacing.
            if (sweptBounds.Count == 0) frameVelocity = fleet.Velocities[i];
            double3 end = fleet.Positions[i] + (fleet.Velocities[i] - frameVelocity) * duration;
            min = math.min(min, fleet.Positions[i]);
            max = math.max(max, fleet.Positions[i]);
            sweptBounds.Add(new SweptBounds(i, math.min(fleet.Positions[i], end) - reach,
                math.max(fleet.Positions[i], end) + reach, reach, highCoast));
        }
        // Sweep along the widest axis so a tightly spaced column doesn't degenerate
        // into comparing every pair when its x coordinates nearly coincide.
        double3 span = max - min;
        int axis = span.x >= span.y && span.x >= span.z ? 0 : span.y >= span.z ? 1 : 2;
        // Sort compact axis keys instead of repeatedly copying both 3D bounds.
        if (sweepKeys == null || sweepKeys.Length < sweptBounds.Count)
        {
            int capacity = Mathf.NextPowerOfTwo(Math.Max(1, sweptBounds.Count));
            sweepKeys = new double[capacity];
            sweepOrder = new int[capacity];
        }
        for (int i = 0; i < sweptBounds.Count; i++)
        {
            sweepKeys[i] = sweptBounds[i].Min[axis];
            sweepOrder[i] = i;
        }
        Array.Sort(sweepKeys, sweepOrder, 0, sweptBounds.Count);
        double polarRadius = earthRadius * Wgs84.AxisRatio;
        double pointGravity = fleet.Mu / (polarRadius * polarRadius);
        for (int i = 0; i < sweptBounds.Count; i++)
        {
            var a = sweptBounds[sweepOrder[i]];
            double end = a.Max[axis];
            for (int j = i + 1; j < sweptBounds.Count && sweepKeys[j] <= end; j++)
            {
                var b = sweptBounds[sweepOrder[j]];
                if (b.Min.z > a.Max.z || b.Max.z < a.Min.z ||
                    b.Min.y > a.Max.y || b.Max.y < a.Min.y ||
                    b.Min.x > a.Max.x || b.Max.x < a.Min.x) continue;
                // Swept boxes can overlap at different times, especially in a convoy.
                double3 r = fleet.Positions[a.Index] - fleet.Positions[b.Index];
                double3 v = fleet.Velocities[a.Index] - fleet.Velocities[b.Index];
                double speedSq = math.lengthsq(v);
                double t = speedSq > 0 ? math.clamp(-math.dot(r, v) / speedSq, 0, duration) : 0;
                double reach = a.Reach + b.Reach;
                double closestSq = math.lengthsq(r + t * v);
                if (closestSq > reach * reach) continue;
                if (a.HighCoast && b.HighCoast)
                {
                    // The point-gravity difference for two radii >= R is at most
                    // 2 mu |r1-r2| / R³ (resolve the radial and angular terms).
                    // Bound their separation by the larger linear endpoint plus
                    // the original reaches. Retain both full J2 and drag margins.
                    double separation = math.sqrt(math.max(math.lengthsq(r), math.lengthsq(r + duration * v))) + reach;
                    if (separation < polarRadius)
                        reach -= duration * duration * pointGravity * (1 - separation / polarRadius);
                }
                if (closestSq <= reach * reach) return true;
            }
        }
        return false;
    }
}
