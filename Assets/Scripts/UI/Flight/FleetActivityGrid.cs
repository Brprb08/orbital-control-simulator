using System.Collections.Generic;
using System.Linq;
using Entry = FleetRoster.Entry;
using Result = FleetOperation.Result;

// Activity can display live spacecraft, historical recipients or every slot in a layout.
// Filtering changes which cells can be selected, but never moves a spacecraft to another slot.
internal sealed class FleetActivityGrid
{
    internal const int Columns = 10;
    internal const int RowsPerPage = 5;
    internal enum Status { All, Attention, Waiting, Onboard, Successful, Missed, Partial, Canceled }

    internal sealed class Row
    {
        internal string Group;
        internal int Plane, Offset;
        internal readonly Cell[] Slots = new Cell[Columns];
    }

    internal sealed class Cell
    {
        internal Entry Live;
        internal Result Order;
        internal (string name, int plane, int slot)? Vacancy;
        internal int Row;
        internal bool Highlighted;
        internal string Id => Vacancy is { } v ? VacancyId(v.plane, v.slot) : Order?.body ?? Live.Body.ScenarioId;
        internal string Group => Vacancy?.name ?? (Order != null ? Order.group : Live.Member ? Live.Member.constellationName : null);
        internal int Plane => Vacancy?.plane ?? Order?.plane ?? (Live.Member ? Live.Member.planeIndex : -1);
        internal int Slot => Vacancy?.slot ?? Order?.slot ?? (Live.Member ? Live.Member.slotIndex : -1);
    }

    private readonly List<Row> rows = new();
    private readonly List<Cell> matches = new();
    internal IReadOnlyList<Row> Rows => rows;
    internal IReadOnlyList<Cell> Matches => matches;
    internal Status Filter { get; private set; }
    internal string FocusId { get; set; }
    internal Cell Focus { get; private set; }
    internal int FocusIndex => matches.IndexOf(Focus);
    internal int Page => (Focus?.Row ?? 0) / RowsPerPage;
    internal int FirstRow => Page * RowsPerPage;
    internal int PageCount => (rows.Count + RowsPerPage - 1) / RowsPerPage;
    internal Cell NextPage => matches.FirstOrDefault(c => c.Row >= FirstRow + RowsPerPage) ?? matches.FirstOrDefault();

    internal static string VacancyId(int plane, int slot) => $"vacant/{plane}/{slot}";

    internal static bool Includes(Result result, Status filter) => filter switch
    {
        Status.Attention => result.Issue,
        Status.Waiting => result.Pending,
        Status.Onboard => result.Planning || result.state is FleetState.Onboard or FleetState.Executing,
        Status.Successful => result.Successful,
        Status.Missed => result.MissedUpload,
        Status.Partial => result.state == FleetState.Partial,
        Status.Canceled => result.state is FleetState.Canceled or FleetState.Withdrawn,
        _ => true
    };

    internal void SetFilter(Status filter)
    {
        Filter = filter;
        FocusId = null;
    }

    internal void Clear()
    {
        rows.Clear();
        matches.Clear();
        Focus = null;
    }

    internal void Rebuild(FleetRoster roster, FleetOperation operation, ConstellationRecord layout)
    {
        Clear();
        var cells = new List<Cell>();
        if (layout != null)
            CollectSlots(cells, roster, layout);
        else if (operation == null)
            foreach (var entry in roster.Matches) cells.Add(new Cell { Live = entry });
        else
        {
            // Keep the historical result even when its recipient no longer exists.
            var byId = roster.All.ToDictionary(e => e.Body.ScenarioId);
            foreach (var result in operation.results)
            {
                byId.TryGetValue(result.body, out var live);
                cells.Add(new Cell { Live = live, Order = result });
            }
        }

        Row row = null;
        int solo = 0;
        foreach (var cell in cells.OrderBy(c => c.Group).ThenBy(c => c.Plane).ThenBy(c => c.Slot))
        {
            int index = cell.Slot < 0 ? solo++ : cell.Slot;
            int offset = index / Columns * Columns;
            int column = index % Columns;
            if (row == null || row.Group != cell.Group || row.Plane != cell.Plane ||
                row.Offset != offset || row.Slots[column] != null)
            {
                row = new Row { Group = cell.Group, Plane = cell.Plane, Offset = offset };
                rows.Add(row);
            }
            row.Slots[column] = cell;
            cell.Row = rows.Count - 1;
            cell.Highlighted = cell.Order == null || Includes(cell.Order, Filter);
            if (cell.Highlighted) matches.Add(cell);
        }
        Focus = matches.FirstOrDefault(c => c.Id == FocusId) ?? matches.FirstOrDefault();
        FocusId = Focus?.Id;
    }

    private static void CollectSlots(List<Cell> cells, FleetRoster roster, ConstellationRecord group)
    {
        var layout = group.Definition;
        var occupied = new bool[layout.TotalSatellites];
        foreach (var entry in roster.All)
        {
            var member = entry.Member;
            if (!member || member.constellationId != group.Id) continue;
            cells.Add(new Cell { Live = entry });
            occupied[member.planeIndex * layout.SatellitesPerPlane + member.slotIndex] = true;
        }
        for (int i = 0; i < occupied.Length; i++)
        {
            if (occupied[i]) continue;
            cells.Add(new Cell { Vacancy = (group.Name, i / layout.SatellitesPerPlane, i % layout.SatellitesPerPlane) });
        }
    }

    internal void Select(int index)
    {
        int row = FirstRow + index / Columns;
        if (index < 0 || index >= RowsPerPage * Columns || row >= rows.Count) return;
        var cell = rows[row].Slots[index % Columns];
        if (cell?.Highlighted == true) FocusId = cell.Id;
    }

    internal void Step(int direction)
    {
        if (matches.Count == 0) return;
        FocusId = matches[(FocusIndex + direction + matches.Count) % matches.Count].Id;
    }
}
