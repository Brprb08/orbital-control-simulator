using System;
using Unity.Mathematics;

// A copyable snapshot for unpowered previews. Sample consecutive times on the
// same copy to advance only the intervening arc. No Unity objects reach workers.
internal struct CoastPath
{
    private double3 position, velocity;
    private double epoch;
    private readonly double mass, j2Scale;
    private readonly float drag, area;

    internal CoastPath(double3 position, double3 velocity, NBody body, double? massKg = null)
        : this(position, velocity, massKg ?? body.TotalMassKilograms, body.J2Scale,
            body.EffectiveDrag, (float)body.DragAreaSquareUnits) { }

    internal CoastPath(double3 position, double3 velocity, double massKg, double scale, float cd, float areaUnits)
    {
        this.position = position;
        this.velocity = velocity;
        epoch = 0;
        mass = massKg;
        j2Scale = scale;
        drag = cd;
        area = areaUnits;
    }

    internal bool At(double mu, double time, out double3 point) => At(mu, time, out point, out _);

    internal bool At(double mu, double time, out double3 point, out double3 speed)
    {
        if (j2Scale == 0 && (drag == 0 || area == 0))
            return KeplerPropagator.TryPropagateUniversal(position, velocity, mu, time, out point, out speed);

        point = speed = default;
        if (!double.IsFinite(time) || Math.Abs(time - epoch) > 2 * 86400 || !(mass > 0)) return false;
        if (time != epoch)
            NativePhysics.CoastEarth(ref position, ref velocity, mu, time - epoch, mass, drag, area, j2Scale);
        epoch = time;
        point = position;
        speed = velocity;
        return math.all(math.isfinite(point)) && math.all(math.isfinite(speed));
    }
}
