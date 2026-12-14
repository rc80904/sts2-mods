namespace OpeningHand;

internal enum EntryGroup { Retained, Generated, Drawn, Appended, LateDrawn }

// A UI-only ledger. Keys are card instances, never names/IDs (duplicates are distinct).
// Nothing in this class can change a game pile or a card model.
internal sealed class HandOrder<T> where T : class
{
    internal sealed record Entry(T Card, EntryGroup Group, int Type, int CostKind, int Cost, long Sequence, string? Identity);
    private readonly Dictionary<T, Entry> _entries = new(ReferenceEqualityComparer.Instance);
    private readonly List<T> _display = [];
    private T[]? _beforeManualSort;
    private long _manualGroupEnd;
    private long _previousManualGroupEnd;
    private long _sequence;
    public bool Opening { get; private set; }
    public bool Committed { get; private set; }
    public bool LateSortPending { get; private set; }
    public IReadOnlyList<T> Display => _display;

    public void Begin(IEnumerable<T> retained)
    {
        _beforeManualSort = null;
        _manualGroupEnd = 0;
        LateSortPending = false;
        var previous = retained.Select(card => _entries.GetValueOrDefault(card)
            ?? new Entry(card, EntryGroup.Retained, 5, 2, 0, 0, null)).ToArray();
        _entries.Clear();
        _display.Clear();
        _sequence = 0;
        Opening = true;
        Committed = false;
        foreach (var entry in previous)
            Enter(entry.Card, entry.Type, entry.CostKind, entry.Cost, EntryGroup.Retained, entry.Identity);
    }

    public void Enter(T card, int type, int costKind, int cost, EntryGroup? group = null, string? identity = null)
    {
        // Actual re-entry always replaces its old snapshot and receives a new sequence.
        Leave(card);
        _beforeManualSort = null;
        _entries.Add(card, new(card, group ?? (Opening ? EntryGroup.Generated : EntryGroup.Appended),
            type, costKind, cost, _sequence++, identity));
        _display.Add(card);
    }

    public void MarkDrawn(T card, bool sortLate = false)
    {
        if (!_entries.TryGetValue(card, out var entry)) return;
        if (Opening && entry.Group == EntryGroup.Generated)
            _entries[card] = entry with { Group = EntryGroup.Drawn };
        else if (!Opening && sortLate && entry.Group == EntryGroup.Appended)
        {
            _entries[card] = entry with { Group = EntryGroup.LateDrawn };
            LateSortPending = true;
        }
    }

    public void Leave(T card)
    {
        if (_entries.Remove(card)) _beforeManualSort = null;
        _display.RemoveAll(c => ReferenceEquals(c, card));
    }

    public bool Contains(T card) => _entries.ContainsKey(card);

    public void Finish(bool autoSort = true)
    {
        if (!Opening) return;
        Opening = false;
        if (!autoSort) return;
        var draws = SortedCards(_entries.Values.Where(e => e.Group == EntryGroup.Drawn));
        ReplaceDisplay(_entries.Values.Where(e => e.Group is EntryGroup.Retained or EntryGroup.Generated).OrderBy(e => e.Group)
            .ThenBy(e => e.Sequence).Select(e => e.Card).Concat(draws));
    }

    public bool TryToggleSort(IReadOnlyList<T> visible, out bool restored)
    {
        restored = false;
        // A card can be entering or leaving the UI while its pile has already changed.
        if (Opening || visible.Count < 2 || !Matches(visible))
            return false;

        if (_beforeManualSort is { } previous)
        {
            ReplaceDisplay(previous);
            _beforeManualSort = null;
            _manualGroupEnd = _previousManualGroupEnd;
            restored = true;
        }
        else
        {
            _beforeManualSort = visible.ToArray();
            _previousManualGroupEnd = _manualGroupEnd;
            _manualGroupEnd = _sequence;
            ReplaceDisplay(SortedCards(_entries.Values));
        }
        LateSortPending = false;
        return true;
    }

    private bool Matches(IReadOnlyList<T> visible) => visible.Count == _entries.Count
        && new HashSet<T>(visible, ReferenceEqualityComparer.Instance).SetEquals(_entries.Keys);

    public bool TryApplyLateSort(IReadOnlyList<T> visible, bool insert)
    {
        if (!LateSortPending || Opening || !Matches(visible)) return false;
        LateSortPending = false;
        bool InGroup(Entry entry) => entry.Group == EntryGroup.LateDrawn
            || (insert && (entry.Group == EntryGroup.Drawn || entry.Sequence < _manualGroupEnd));
        var ordered = visible.Select(card => _entries[card]).ToArray();
        var group = ordered.Where(InGroup).ToArray();
        if (!group.Any(e => e.Group == EntryGroup.LateDrawn)) return false;
        var untouched = ordered.Where(e => !InGroup(e)).Select(e => e.Card).ToList();
        int index = insert ? Array.FindIndex(ordered, InGroup) : untouched.Count;
        untouched.InsertRange(index, SortedCards(group));
        ReplaceDisplay(untouched);
        return true;
    }

    public void ClearPendingLateSort() => LateSortPending = false;

    private void ReplaceDisplay(IEnumerable<T> order)
    {
        Committed = true;
        _display.Clear();
        _display.AddRange(order);
    }

    private static IEnumerable<T> SortedCards(IEnumerable<Entry> group)
    {
        var entries = group.ToArray();
        bool Known(Entry e) => e.Type < 5;
        // Group identical models only inside the same known type AND entry-cost bucket.
        // Order groups by first occurrence, never by localized name or alphabetically.
        var firstInGroup = entries
            .Where(e => Known(e) && !string.IsNullOrEmpty(e.Identity))
            .GroupBy(e => (e.Type, e.CostKind, Cost: e.CostKind == 0 ? e.Cost : 0, e.Identity))
            .ToDictionary(g => g.Key, g => g.Min(e => e.Sequence));
        return entries.OrderBy(e => e.Type)
            .ThenBy(e => Known(e) ? e.CostKind : 0)
            .ThenBy(e => Known(e) && e.CostKind == 0 ? e.Cost : 0)
            .ThenBy(e => Known(e) && !string.IsNullOrEmpty(e.Identity)
                ? firstInGroup[(e.Type, e.CostKind, e.CostKind == 0 ? e.Cost : 0, e.Identity)] : e.Sequence)
            .ThenBy(e => e.Sequence)
            .Select(e => e.Card);
    }

    // Ignore holders temporarily absent from the normal hand container: selected, dragged or queued.
    public int InsertIndex(T card, IEnumerable<T> present)
    {
        int index = _display.FindIndex(c => ReferenceEquals(c, card));
        if (index < 0) return -1;
        var live = new HashSet<T>(present, ReferenceEqualityComparer.Instance);
        return _display.Take(index).Count(live.Contains);
    }

    // Finished signal handlers clear the gap before NCardPlay is queued for deletion.
    // The play object can therefore still exist while dragging has already ended.
    public int DragIndex(T card, IEnumerable<T> present, int currentGap) =>
        currentGap < 0 ? -1 : InsertIndex(card, present);

    public IEnumerable<T> InDisplayOrder(IEnumerable<T> cards)
    {
        var live = new HashSet<T>(cards, ReferenceEqualityComparer.Instance);
        return _display.Where(live.Contains).ToArray();
    }
}
