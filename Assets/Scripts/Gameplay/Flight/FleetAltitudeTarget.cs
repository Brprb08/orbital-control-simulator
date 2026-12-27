using System;

// Find a common delta-v from one spacecraft's predicted apsis. Only a usable
// finite-burn preview can become the draft. Nothing is added to the flight queue.
internal sealed class FleetAltitudeTarget
{
    internal FleetCommand Draft { get; }
    internal FleetCommand.Review Result { get; private set; }
    internal string Error { get; private set; }

    private readonly NBody body;
    private readonly bool apogee, raising;
    private readonly double targetKm, limit;
    private double lower, lowerError, upper = double.PositiveInfinity, upperError;
    private int trials;

    internal FleetAltitudeTarget(FleetCommand source, FleetCommand.Review focus, bool apogee, double targetKm)
    {
        Draft = source.NodeDraft();
        Draft.ByDuration = false;
        body = focus.Body;
        this.apogee = apogee;
        this.targetKm = targetKm;
        raising = source.Direction == BurnType.Prograde;
        // Stay inside both boundaries when converting back to seconds.
        Draft.Amount = focus.MinDeltaV * (1 + 1e-8);
        limit = focus.MaxDeltaV * (1 - 1e-10);
        if (!double.IsFinite(targetKm) || targetKm <= 0)
            Error = "Enter an altitude above zero in km.";
        else if (source.IsTransfer || !raising && source.Direction != BurnType.Retrograde)
            Error = "Choose prograde or retrograde for a single burn.";
        else if (!focus.CanInspect || !(Draft.Amount > 0 && limit >= Draft.Amount))
            Error = "No usable burn range for this spacecraft.";
    }

    // One prediction per call so the UI can yield between trials. Search out
    // from minimum thrust time, then use a safeguarded secant inside the bracket.
    internal bool Step(SimContext ctx)
    {
        if (Error != null || Result != null) return true;
        var review = Draft.Preview(ctx, body);
        if (review.Error != null)
        {
            Error = review.Error;
            return true;
        }
        var earth = ctx.BodyService.CentralBody;
        var burn = review.Node;
        var orbit = OrbitalCalculations.CalculateOrbitalParameters(earth.TotalMassKilograms,
            earth.state.position, burn.predictedPostBurnPosition, burn.predictedPostBurnVelocity);
        double altitude = ((apogee ? orbit.apogeeRadius : orbit.perigeeRadius) - earth.radius)
            * SimulationUnits.KilometersPerUnit;
        bool usable = orbit.isValid && orbit.eccentricity < 1 && !review.Crossing && double.IsFinite(altitude);
        double error = usable ? (altitude - targetKm) * (raising ? 1 : -1) : double.PositiveInfinity;
        if (Math.Abs(error) <= .025)
        {
            Result = review;
            return true;
        }
        if (++trials == 1 && error > 0)
        {
            Error = "Target beyond this direction or below the minimum burn. Try another direction or timing.";
            return true;
        }
        if (error < 0)
        {
            lower = Draft.Amount;
            lowerError = error;
        }
        else
        {
            upper = Draft.Amount;
            upperError = error;
        }
        if (trials >= 36 || lower >= limit || upper - lower < 1e-9)
        {
            Error = "No solution with this timing and available thrust. Try burning at the opposite apsis.";
            return true;
        }
        if (double.IsPositiveInfinity(upper))
            Draft.Amount = Math.Min(limit, Math.Max(1, lower * 3));
        else
        {
            double fraction = double.IsFinite(upperError) ? -lowerError / (upperError - lowerError) : .5;
            Draft.Amount = lower + (upper - lower) * Math.Clamp(fraction, .1, .9);
        }
        return false;
    }
}
