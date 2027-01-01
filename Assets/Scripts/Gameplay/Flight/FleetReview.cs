using System;
using System.Collections.Generic;
using System.Linq;

// One draft and one fixed recipient list. The UI supplies the frame budget and
// chooses which rows to display. Approval always uses the whole reviewed batch.
internal sealed class FleetReview
{
    private readonly NBody[] targets;
    private readonly FormationCorrections corrections;
    private readonly FormationCorrections.Comparison comparison;
    private readonly FormationCorrections.Result[] spacingRows;
    private readonly List<FleetCommand.Review> rows = new();
    private readonly List<FleetCommand.Review> blocked = new();
    private double forecastLifetime = double.NaN;
    private int stationRevision;
    private FleetTiming forecastTiming;
    private bool common;

    internal FleetCommand Order { get; }
    internal IReadOnlyList<NBody> Recipients => targets;
    internal IReadOnlyList<FormationCorrections.Result> Corrections => spacingRows;
    internal IReadOnlyList<FleetCommand.Review> Rows => rows;
    internal IReadOnlyList<FleetCommand.Review> Blocked => blocked;
    internal int Ready { get; private set; }
    internal double Fuel { get; private set; }
    internal bool Computing { get; private set; }
    internal bool Complete { get; private set; }
    internal bool CanSubmit => Complete && Ready > 0 && (!common || Ready == targets.Length);

    internal UplinkForecast Coverage { get; private set; }
    internal double LastReceipt { get; private set; }
    internal int Missing { get; private set; }

    internal FleetReview(FleetCommand order, NBody[] targets)
    {
        Order = order;
        this.targets = targets;
    }

    // Station keeping has already solved each recipient against a different reference.
    internal FleetReview(FormationCorrections corrections, FormationCorrections.Comparison comparison)
    {
        this.corrections = corrections;
        this.comparison = comparison;
        spacingRows = corrections.Recipients(comparison);
        Order = spacingRows[0].Command;
        targets = spacingRows.Select(r => r.Body).ToArray();
        rows.AddRange(spacingRows.Select(r => r.Review));
        Ready = rows.Count;
        Fuel = rows.Sum(r => r.Fuel);
        Complete = true;
    }

    internal int Submit(SimContext ctx)
    {
        if (!CanSubmit) return 0;
        return corrections == null ? Order.Submit(ctx, rows) : corrections.Approve(spacingRows, comparison);
    }

    internal int IndexOf(NBody body, bool blockedOnly) =>
        (blockedOnly ? blocked : rows).FindIndex(r => r.Body == body);

    internal void Invalidate()
    {
        Coverage = null;
        rows.Clear();
        blocked.Clear();
        Fuel = Ready = Missing = 0;
        common = Computing = Complete = false;
    }

    internal void Begin(SimContext ctx)
    {
        Invalidate();
        Computing = targets.Length > 0;
        if (!Computing || !ctx.GroundControl || Order.Action != FleetCommand.Kind.Burn) return;

        var radio = ctx.Uplinks;
        common = Order.Timing == FleetTiming.Coordinated;
        // Reuse the coast forecast for edits to thrust or duration. Changing the
        // deadline or station layout changes which spacecraft can receive a packet.
        if (Order.Flexible && Order.EstimatedReceipts != null && forecastTiming == Order.Timing &&
            forecastLifetime == Order.Lifetime && stationRevision == radio.StationRevision) return;

        Order.EstimatedReceipts = null;
        if (!common && !Order.Flexible && Order.Delay <= GroundUplinks.Seconds) return;
        var eligible = targets.Where(b => Order.Blocked(ctx, b) == null &&
            (!Order.IsTransfer || b != Order.Reference)).ToArray();
        double lifetime = common ? 0 : Order.Flexible ? Order.Lifetime : Order.Delay;
        Coverage = new UplinkForecast(radio, eligible, lifetime);
        forecastLifetime = Order.Lifetime;
        forecastTiming = Order.Timing;
        stationRevision = radio.StationRevision;
    }

    // Advance one radio slice or one spacecraft. No wall clock or Unity controls here.
    internal void Step(SimContext ctx)
    {
        if (!Computing) return;
        if (Coverage != null)
        {
            if ((common || Coverage.Completion < 5400) && Coverage.Step()) return;
            LastReceipt = Coverage.Completion;
            Order.EstimatedReceipts = Coverage.Receipts;
            Missing = Coverage.Missing;
            Coverage = null;
            if (common && Missing > 0)
            {
                Computing = false;
                return;
            }
            if (common) Order.CoordinatedDelay = LastReceipt + Order.Delay;
        }

        var result = Order.Preview(ctx, targets[rows.Count], allowMinimumPreview: true);
        rows.Add(result);
        if (result.Error == null)
        {
            Ready++;
            Fuel += result.Fuel;
        }
        else if (!result.IsLeader && !result.InSlot) blocked.Add(result);
        Complete = rows.Count == targets.Length;
        Computing = !Complete;
    }
}
