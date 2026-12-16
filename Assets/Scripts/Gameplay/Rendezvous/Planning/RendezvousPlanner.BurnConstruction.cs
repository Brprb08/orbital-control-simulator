using System;
using Unity.Mathematics;
using Burn = TrajectoryMatchedPredictor.EncounterBurn;

public static partial class RendezvousPlanner
{
    private static bool BuildVectorBurns(
        double[] x,
        Propulsion engine,
        double epoch,
        Settings settings,
        out Burn[] burns,
        out double used,
        out double totalDv,
        out double[] deltaVs)
    {
        // Vector parameters: 3 components per burn, burn centers, then arrival/route data.
        int count = (x.Length - 1) / 4;
        if (count < (settings.Goal.Mode == ArrivalMode.Intercept ? 1 : 2) || count > 4 || x.Length != count * 4 + (settings.Goal.Mode == ArrivalMode.Intercept ? 2 : 1))
        {
            burns = Array.Empty<Burn>();
            deltaVs = Array.Empty<double>();
            used = totalDv = 0;
            return false;
        }

        burns = new Burn[count];
        deltaVs = new double[count];
        used = 0;
        totalDv = 0;
        double mass = engine.DryMass + engine.FuelMass;
        for (int i = 0; i < count; i++)
        {
            double3 vector = new double3(x[i * 3], x[i * 3 + 1], x[i * 3 + 2]);
            double requested = math.length(vector);
            if (!(requested > 1e-4) || requested > settings.MaxBurnDeltaV)
                return false;
            // Invert the rocket equation to find propellant for the requested delta-v.
            double consumed = engine.Finite ? mass * (1 - Math.Exp(-requested / (engine.Isp * 9.80665))) : 0;
            if (consumed > engine.FuelMass - used)
                return false;
            double duration = engine.Finite ? consumed * engine.Isp * 9.80665 / engine.Thrust : requested * mass / engine.Thrust;
            if (!(duration > 0) || duration > settings.MaxBurnDuration)
                return false;
            double start = x[count * 3 + i] - duration * .5;
            // Use the same double-precision absolute boundaries as live flight.
            double absoluteStart = epoch + start, absoluteEnd = absoluteStart + duration;
            if (!double.IsFinite(absoluteStart) || !double.IsFinite(absoluteEnd))
                return false;
            if (absoluteEnd <= absoluteStart)
                return false;
            start = (double)absoluteStart - epoch;
            duration = (double)absoluteEnd - absoluteStart;
            if (start < 10 || (i > 0 && start < burns[i - 1].End + 10))
                return false;
            consumed = engine.Finite ? duration * engine.Thrust / (engine.Isp * 9.80665) : 0;
            if (consumed > engine.FuelMass - used)
                return false;
            deltaVs[i] = engine.Finite ? engine.Isp * 9.80665 * Math.Log(mass / (mass - consumed)) : duration * engine.Thrust / mass;
            if (!double.IsFinite(deltaVs[i]) || deltaVs[i] > settings.MaxBurnDeltaV || duration > settings.MaxBurnDuration)
                return false;
            totalDv += deltaVs[i];
            burns[i] = new Burn(start, duration, vector, engine.Thrust, engine.DryMass, engine.FuelMass, engine.Isp, engine.Finite);
            used += consumed;
            mass -= consumed;
        }

        return totalDv <= settings.MaxVectorDeltaV;
    }

    private static bool BuildBurns(
        double[] x,
        Propulsion engine,
        double epoch,
        Settings settings,
        out Burn[] burns,
        out double used,
        out double dv,
        out double[] deltaVs,
        out string failureReason)
    {
        // Scalar parameters: signed prograde delta-v values, then burn-center times.
        int count = x.Length / 2;
        burns = new Burn[count];
        deltaVs = new double[count];
        used = 0;
        dv = 0;
        failureReason = null;
        double mass = engine.DryMass + engine.FuelMass;
        for (int i = 0; i < count; i++)
        {
            int burnNumber = i + 1;
            if (!double.IsFinite(x[i]))
            {
                failureReason = $"burn {burnNumber} delta-v is not finite.";
                return false;
            }

            if (Math.Abs(x[i]) > settings.MaxBurnDeltaV)
            {
                failureReason = $"burn {burnNumber} requires " + $"{Math.Abs(x[i]):F1} m/s delta-v " + $"but the limit is {settings.MaxBurnDeltaV:F0} m/s.";
                return false;
            }

            double deltaV = Math.Abs(x[i]);
            if (!(deltaV > 1e-4))
            {
                failureReason = $"burn {burnNumber} has negligible delta-v.";
                return false;
            }

            double consumed = engine.Finite ? mass * (1 - Math.Exp(-deltaV / (engine.Isp * 9.80665))) : 0;
            double fuelRemaining = engine.FuelMass - used;
            if (consumed > fuelRemaining)
            {
                failureReason = $"burn {burnNumber} requires " + $"{consumed:F1} kg fuel but only " + $"{fuelRemaining:F1} kg remains.";
                return false;
            }

            double duration = engine.Finite ? consumed * engine.Isp * 9.80665 / engine.Thrust : deltaV * mass / engine.Thrust;
            if (!double.IsFinite(duration))
            {
                failureReason = $"burn {burnNumber} produced an invalid duration.";
                return false;
            }

            if (duration > settings.MaxBurnDuration)
            {
                failureReason = $"burn {burnNumber} requires " + $"{duration:F1}s but the burn-duration " + $"limit is {settings.MaxBurnDuration:F0}s.";
                return false;
            }

            if (duration <= 0)
            {
                failureReason = $"burn {burnNumber} has a non-positive duration.";
                return false;
            }

            double center = x[count + i];
            double start = center - duration * 0.5;
            double absoluteStart = epoch + start;
            double absoluteEnd = absoluteStart + duration;
            if (!double.IsFinite(absoluteStart) || !double.IsFinite(absoluteEnd))
            {
                failureReason = $"burn {burnNumber} has an invalid absolute time.";
                return false;
            }

            if (absoluteEnd <= absoluteStart)
            {
                return false;
            }

            start = (double)absoluteStart - epoch;
            duration = (double)absoluteEnd - absoluteStart;
            if (start < 10)
            {
                failureReason = $"burn {burnNumber} starts too early " + $"at {start:F1}s.";
                return false;
            }

            if (i > 0 && start < burns[i - 1].End + 10)
            {
                failureReason = $"burn {burnNumber} overlaps or is less than " + $"10s after burn {burnNumber - 1}.";
                return false;
            }

            consumed = engine.Finite ? duration * engine.Thrust / (engine.Isp * 9.80665) : 0;
            fuelRemaining = engine.FuelMass - used;
            if (consumed > fuelRemaining)
            {
                failureReason = $"burn {burnNumber} requires " + $"{consumed:F1} kg after timing quantization, " + $"but only {fuelRemaining:F1} kg remains.";
                return false;
            }

            deltaVs[i] = engine.Finite ? engine.Isp * 9.80665 * Math.Log(mass / (mass - consumed)) : duration * engine.Thrust / mass;
            if (!double.IsFinite(deltaVs[i]) || deltaVs[i] > settings.MaxBurnDeltaV || duration > settings.MaxBurnDuration)
            {
                failureReason = $"burn {burnNumber} exceeds flight limits after timing quantization.";
                return false;
            }

            dv += deltaVs[i];
            burns[i] = new Burn(start, duration, x[i] >= 0 ? BurnType.Prograde : BurnType.Retrograde, engine.Thrust, engine.DryMass, engine.FuelMass, engine.Isp, engine.Finite);
            used += consumed;
            mass -= consumed;
        }

        if (dv > settings.MaxVectorDeltaV)
        {
            failureReason = $"plan exceeds the {settings.MaxVectorDeltaV:F0} m/s total delta-v limit.";
            return false;
        }

        return true;
    }
}
