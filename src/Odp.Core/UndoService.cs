namespace Odp.Core;

/// <param name="What">Short name for the button, for example "brightness".</param>
/// <param name="Back">What to say afterward, for example "Brightness is back to 0."</param>
/// <param name="Slider">Set for range controls only. Quick steps on the same slider become one entry.</param>
/// <param name="NeedsMonitor">False for changes that work without the monitor.</param>
/// <param name="Revert">Puts the old values back. Returns false if something did not return.</param>
public sealed record UndoEntry(string What, string Back, ControlId? Slider, bool NeedsMonitor, Func<Task<bool>> Revert);

/// <summary>This session's history. Used from one thread.</summary>
public sealed class UndoService(TimeProvider clock)
{
    readonly Stack<UndoEntry> _entries = new();
    long _lastAdded;
    bool _busy;

    public UndoEntry? Next => _entries.TryPeek(out var e) ? e : null;
    public event Action? Changed;

    public void Add(UndoEntry entry)
    {
        bool merge = entry.Slider is not null && Next?.Slider == entry.Slider
            && clock.GetElapsedTime(_lastAdded) <= Timing.UndoMerge;
        _lastAdded = clock.GetTimestamp();
        if (merge) return; // the older entry already returns to the older value
        _entries.Push(entry);
        Changed?.Invoke();
    }

    /// <summary>Reverts the newest entry. It stays in the history if something did not return.</summary>
    public async Task<bool> UndoAsync()
    {
        if (_busy || Next is not { } entry) return false;
        _busy = true;
        try
        {
            if (!await entry.Revert()) return false;
            if (Next == entry) _entries.Pop();
            _lastAdded = clock.GetTimestamp() - 2 * clock.TimestampFrequency; // a later step never merges across an undo
            return true;
        }
        finally
        {
            _busy = false;
            Changed?.Invoke();
        }
    }

    public void Clear()
    {
        _entries.Clear();
        Changed?.Invoke();
    }
}
