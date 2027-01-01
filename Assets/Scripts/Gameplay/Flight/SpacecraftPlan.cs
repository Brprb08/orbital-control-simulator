using System;
using System.Collections;
using System.Collections.Generic;

// One committed plan per spacecraft. Only the head may finish, even if the
// solver reports a boundary twice. Selection, drafts and save files live elsewhere.
internal sealed class SpacecraftPlan : IReadOnlyList<ManeuverNode>
{
    internal const int Capacity = 4;
    private readonly NBody owner;
    private readonly List<ManeuverNode> orders = new();
    private readonly Queue<string> history = new();
    private BodyService bodies;
    private BodyRuntimeCoordinator clock;
    private FleetJournal journal;
    private ScenarioChanges changes;

    internal SpacecraftPlan(NBody owner) => this.owner = owner;

    // Registration may run again for an existing craft. Keep its orders and history.
    internal void Initialize(BodyService bodies, BodyRuntimeCoordinator clock, FleetJournal journal, ScenarioChanges changes)
    {
        this.bodies = bodies;
        this.clock = clock;
        this.journal = journal;
        this.changes = changes;
    }

    public int Count => orders.Count;
    public ManeuverNode this[int index] => orders[index];
    public List<ManeuverNode>.Enumerator GetEnumerator() => orders.GetEnumerator();
    IEnumerator<ManeuverNode> IEnumerable<ManeuverNode>.GetEnumerator() => GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    internal ManeuverNode Next => Count == 0 ? null : orders[0];
    internal IReadOnlyCollection<string> History => history;
    internal event Action<ManeuverNode> Completed;

    internal void Schedule(ManeuverNode node)
    {
        if (node == null || node.targetBody != owner || !node.isFinalized)
            throw new InvalidOperationException("A flight plan requires a finalized command for this spacecraft.");

        if (Count >= Capacity)
            throw new InvalidOperationException($"A spacecraft can hold at most {Capacity} burns.");

        // A committed burn uses its absolute time and pinned position. Release the drag samples.
        node.trajectorySnapshot = null;
        orders.Add(node);
        if (Count == 1) bodies?.FlightPlanChanged();
    }

    internal void RecordDelivery(ManeuverNode node, double metersPerSecond)
    {
        if (node.batch != null && node.deliveredMps == 0)
            journal?.Start(node.batch, owner.ScenarioId);
        node.deliveredMps += metersPerSecond;
    }

    internal void Complete(ManeuverNode node)
    {
        if (node == null || node != Next) return;
        orders.RemoveAt(0);
        bodies?.FlightPlanChanged();
        owner.StopThrust();

        if (node.batch != null) journal?.Finish(node, owner.ScenarioId);
        string label = node.usesVectorDirection ? "Vector" : node.burnType.ToDisplayName();
        string reason = owner.HasUsableThrust ? "" :
            owner.EffectiveThrustNewtons <= 0 ? " / no thrust" : " / tank empty";
        Log($"{label} ended / {node.deliveredMps:N3} m/s delivered" + reason, node.CompletionTime);
        Completed?.Invoke(node);
    }

    internal void CancelAll()
    {
        if (Count == 0) return;
        CancelFrom(0);
        bodies?.FlightPlanChanged();
        owner.StopThrust();
        Log("Schedule canceled");
    }

    internal void CancelFollowing()
    {
        if (Count > 1) CancelFrom(1);
    }

    private void CancelFrom(int index)
    {
        for (int i = index; i < Count; i++)
        {
            var node = orders[i];
            if (node.batch != null)
                journal?.Finish(node, owner.ScenarioId, clock?.SimulationTimeSeconds ?? 0);
        }
        orders.RemoveRange(index, Count - index);
    }

    internal const int HistoryLimit = 32;
    internal void Log(string message, double? epoch = null)
    {
        if (history.Count >= HistoryLimit) history.Dequeue();
        history.Enqueue($"T+{epoch ?? clock?.SimulationTimeSeconds ?? 0:F1}s   {message}");
        changes?.Modified();
    }

    internal void RestoreHistory(string[] entries)
    {
        history.Clear();
        if (entries == null) return;
        for (int i = Math.Max(0, entries.Length - HistoryLimit); i < entries.Length; i++)
            history.Enqueue(entries[i]);
    }
}
