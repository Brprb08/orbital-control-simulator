using Unity.Mathematics;
using Sample = TrajectoryMatchedPredictor.EncounterSample;

// Project a simultaneous pair into the target's local orbital frame.
// Subtract in double precision before converting to metres. The horizontal
// axis excludes the target's radial velocity even in an eccentric orbit.
internal readonly struct RelativeMotion
{
    internal readonly double Along, Radial, Normal, Range, Speed;

    internal RelativeMotion(Sample pair)
    {
        double3 offset = (pair.A - pair.B) * SimulationUnits.MetersPerUnit;
        double3 up = math.normalizesafe(pair.B);
        double3 normal = math.normalizesafe(math.cross(pair.VB, up));
        double3 along = math.cross(up, normal);
        Along = math.dot(offset, along);
        Radial = math.dot(offset, up);
        Normal = math.dot(offset, normal);
        Range = math.length(offset);
        Speed = math.distance(pair.VA, pair.VB) * SimulationUnits.MetersPerUnit;
    }
}
