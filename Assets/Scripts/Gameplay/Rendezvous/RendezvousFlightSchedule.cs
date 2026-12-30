using System;
using Burn = TrajectoryMatchedPredictor.EncounterBurn;

/// <summary>Timing of the burns still ahead in an active rendezvous plan.</summary>
public static class RendezvousFlightSchedule
{
    // Snapshot the entire onboard queue before leaving the main thread.
    // A pilot's draft augments this copy only, never the stored program.
    internal static Burn[] Snapshot(NBody body, double epoch, ManeuverNode draft = null, double draftTime = 0)
    {
        int count = body.Onboard.Count + (draft == null ? 0 : 1);
        if (count == 0) return Array.Empty<Burn>();
        var burns = new Burn[count];
        int index = 0;
        foreach (var node in body.Onboard) burns[index++] = Capture(node, node.burnTime - epoch);
        if (draft != null) burns[index] = Capture(draft, draftTime - epoch);
        return burns;

        Burn Capture(ManeuverNode node, double start) => node.usesVectorDirection
            ? new Burn(start, node.duration, node.vectorDirectionWorld.ToDouble3(), body.EffectiveThrustNewtons,
                body.DryMassKilograms, body.FuelMassKilograms, body.SpecificImpulseSeconds, !body.UnlimitedPropellant)
            : new Burn(start, node.duration, node.burnType, body.EffectiveThrustNewtons, body.DryMassKilograms,
                body.FuelMassKilograms, body.SpecificImpulseSeconds, !body.UnlimitedPropellant);
    }

    public static bool TryGetLastBurnEnd(
        TrajectoryMatchedPredictor.EncounterBurn[] remainingBurns, out double end)
    {
        end = 0;
        if (remainingBurns == null || remainingBurns.Length == 0)
            return false;

        end = remainingBurns[remainingBurns.Length - 1].End;
        return double.IsFinite(end);
    }
}
