namespace Odp.Core;

/// <summary>
/// Keeps the settings service connected to the right display: at startup, after sleep, after display changes,
/// and when the user presses "Check again". Reads only. Used from one thread.
/// </summary>
public sealed class DisplayConnection(SettingsService service, JsonFile<Dictionary<string, DisplayMemory>> memories,
    Func<Task<IReadOnlyList<DisplayMatch>>> find, Func<DisplayMatch, IMonitorTransport> open, Func<TimeSpan, CancellationToken, Task>? delay = null)
{
    readonly Func<TimeSpan, CancellationToken, Task> _delay = delay ?? Task.Delay;
    CancellationTokenSource _run = new();

    /// <summary>The controlled display, also if monitor control is refused. Windows settings use it as well.</summary>
    public DisplayMatch? Current { get; private set; }
    public IReadOnlyList<DisplayMatch> All { get; private set; } = [];
    public DisplayMemory Memory { get; private set; } = new();
    /// <summary>Set while the picture is on another input on purpose. Display changes are ignored then.</summary>
    public bool Paused { get; set; }
    public event Action? Changed;
    /// <summary>Another monitor took the place of the last one. Its history does not apply.</summary>
    public event Action? OtherDisplay;

    public void SaveMemory() => memories.SaveSoon();

    static string Key(DisplayIdentity id) => $"{id.EdidId} {id.DevicePath}";

    CancellationToken Begin()
    {
        _run.Cancel();
        _run = new();
        return _run.Token;
    }

    /// <summary>One try, now.</summary>
    public Task<bool> ConnectAsync() => ConnectAsync(Begin());

    /// <summary>After sleep the monitor needs time. Tries for about 30 seconds before calling it not responding.</summary>
    public async Task ResumeAsync()
    {
        if (Paused) return;
        var stop = Begin();
        await service.DisconnectAsync(ConnectionState.Waiting);
        await RetryAsync(stop);
    }

    /// <summary>Windows reported a display change. Waits until the reports stop, then matches again before any write.</summary>
    public async Task DisplaysChangedAsync()
    {
        if (Paused) return;
        var stop = Begin();
        await service.DisconnectAsync(ConnectionState.Waiting);
        if (!await WaitAsync(Timing.DisplayChangeQuiet, stop) || await ConnectAsync(stop) || stop.IsCancellationRequested) return;
        if (service.State.Connection == ConnectionState.NotResponding)
        {
            await service.DisconnectAsync(ConnectionState.Waiting);
            await RetryAsync(stop);
        }
    }

    /// <summary>A monitor that has just changed its mode may miss a question or two, so single values are asked for again.</summary>
    async Task FillGapsAsync(CancellationToken stop)
    {
        foreach (var wait in Timing.ResumeTries.Take(3))
        {
            if (!service.HasGaps || !await WaitAsync(wait, stop) || Paused || !service.HasGaps) return;
            if (await service.RefreshAsync() || stop.IsCancellationRequested) continue;
            await service.DisconnectAsync(ConnectionState.Waiting);
            await RetryAsync(stop);
            return;
        }
    }

    async Task RetryAsync(CancellationToken stop)
    {
        for (int i = 0; i < Timing.ResumeTries.Length; i++)
        {
            if (!await WaitAsync(Timing.ResumeTries[i], stop) || await ConnectAsync(stop) || stop.IsCancellationRequested) return;
            if (i < Timing.ResumeTries.Length - 1) await service.DisconnectAsync(ConnectionState.Waiting);
        }
    }

    async Task<bool> WaitAsync(TimeSpan time, CancellationToken stop)
    {
        try { await _delay(time, stop); } catch (OperationCanceledException) { }
        return !stop.IsCancellationRequested;
    }

    async Task<bool> ConnectAsync(CancellationToken stop)
    {
        IReadOnlyList<DisplayMatch> all;
        try { all = await find(); }
        catch (Exception e) when (e is not OutOfMemoryException) { Log.Error("find displays", e); all = []; }
        if (stop.IsCancellationRequested) return false;
        All = all;
        var chosen = DisplayMatcher.Choose(all);
        bool same = chosen is not null && Current is not null && Key(chosen.Identity) == Key(Current.Identity);
        bool other = !same && chosen is not null && Current is not null;
        Current = chosen;
        if (chosen is null || chosen.Access != WriteAccess.Allowed)
        {
            await service.DisconnectAsync(ConnectionState.Refused);
            Changed?.Invoke();
            return false;
        }
        var store = memories.Value;
        if (!store.TryGetValue(Key(chosen.Identity), out var memory) || memory is null) store[Key(chosen.Identity)] = memory = new();
        Memory = memory;
        if (other) OtherDisplay?.Invoke();
        bool ok = await service.ConnectAsync(open(chosen), chosen.Model, memory, SaveMemory, () => open(chosen), keepValues: same);
        if (stop.IsCancellationRequested) return false;
        Changed?.Invoke();
        if (ok) _ = FillGapsAsync(stop);
        return ok;
    }
}
