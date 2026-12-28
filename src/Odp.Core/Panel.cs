namespace Odp.Core;

/// <summary>The outside world, handed in by the app or by a test.</summary>
public sealed record PanelParts(string Folder, TimeProvider Clock, Action<Action> Post, IWindowsDisplay Windows,
    Func<Task<IReadOnlyList<DisplayMatch>>> Find, Func<DisplayMatch, IMonitorTransport> Open,
    Func<string, TimeSpan, IDisposable?> StartGuard, string AppVersion, string WindowsVersion,
    Action<TimeSpan>? Sleep = null, Func<TimeSpan, CancellationToken, Task>? Delay = null);

/// <summary>
/// Everything the window and the flyout share: one state, one history, one message. Because both use this object,
/// they cannot disagree. All members are used from one thread; <see cref="PanelParts.Post"/> brings events back to it.
/// </summary>
public sealed class Panel : IAsyncDisposable
{
    readonly PanelParts _parts;
    readonly JsonFile<AppSettings> _settings;
    readonly JsonFile<List<Profile>> _profiles;
    readonly JsonFile<Dictionary<string, DisplayMemory>> _memories;
    ChangeResult? _undoResult;
    CancellationTokenSource? _returnNow;
    Task? _inputTask;
    int _change;
    Task _changes = Task.CompletedTask;
    long _lastRefresh = long.MinValue;

    public SettingsService Monitor { get; }
    public UndoService Undo { get; }
    public ProfileStore Profiles { get; }
    public ModeChangeService Modes { get; }
    public DisplayConnection Display { get; }
    public AppSettings Settings => _settings.Value;

    public Note? Note { get; private set; }
    /// <summary>
    /// A color, game mode or profile change is running. That takes a second or two, so another one is refused until it is
    /// done. Otherwise quick clicks pile up and the monitor is still working through them long after the last one.
    /// </summary>
    public bool IsSwitching { get; private set; }
    /// <summary>The row where that change was started.</summary>
    public ControlId? SwitchingRow { get; private set; }
    /// <summary>What the last "Try again" should repeat.</summary>
    Func<Task>? _tryAgain;
    public DisplayMode? Mode { get; private set; }
    public IReadOnlyList<DisplayMode> AllModes { get; private set; } = [];

    public MonitorState State => Monitor.State;
    public ControlTable? Table => Monitor.Table;
    public bool Ready => State.Connection == ConnectionState.Ready;
    public bool SettingsDamaged => _settings.Result != LoadResult.Ok;
    public bool ProfilesDamaged => _profiles.Result != LoadResult.Ok;
    public bool CannotSave => _settings.CannotSave || _profiles.CannotSave || _memories.CannotSave;

    /// <summary>Something visible changed. Draw again.</summary>
    public event Action? Changed;
    /// <summary>A sentence for screen readers.</summary>
    public event Action<string>? Announced;

    public Panel(PanelParts parts)
    {
        _parts = parts;
        _settings = new(parts.Folder, "settings.json", parts.Clock);
        _profiles = new(parts.Folder, "profiles.json", parts.Clock);
        _memories = new(parts.Folder, "displays.json", parts.Clock);
        Profiles = new(_profiles);
        Profiles.DropInvalid();
        Monitor = new(parts.Clock, () => Settings.KeepBrightness, parts.Sleep);
        Undo = new(parts.Clock);
        Modes = new(parts.Windows, parts.Clock, parts.StartGuard, parts.Post);
        Display = new(Monitor, _memories, parts.Find, parts.Open, parts.Delay);

        Monitor.StateChanged += _ => parts.Post(Redraw);
        Monitor.ConnectionLost += () => parts.Post(() => _ = Display.ResumeAsync());
        Undo.Changed += Redraw;
        Profiles.Changed += Redraw;
        Modes.Started += Redraw;
        Modes.Ended += OnModeEnded;
        Display.OtherDisplay += Undo.Clear;
        Display.Changed += () => _ = OnDisplayAsync();
        foreach (var failed in new Action<Action>[] { a => _settings.SaveFailed += a, a => _profiles.SaveFailed += a, a => _memories.SaveFailed += a })
            failed(() => parts.Post(Redraw));
    }

    void Redraw() => Changed?.Invoke();
    void Say(string text) => Announced?.Invoke(text);

    void Show(Note? note, string? announce = null)
    {
        Note = note;
        if (announce is not null || note is not null) Say(string.Join(" ", new[] { announce, note?.Text }.Where(t => t is not null)));
        Redraw();
    }

    public void ClearNote()
    {
        if (Note is null) return;
        Note = null;
        Redraw();
    }

    // ---- Connection ----

    public Task<bool> StartAsync() => Display.ConnectAsync();

    /// <summary>"Check again" and "Check now".</summary>
    public async Task<bool> CheckAsync()
    {
        Display.Memory.ReadingCapabilities = false; // the user asked, so a text that failed once may be read again
        bool ok = await Display.ConnectAsync();
        Say(ok ? "The monitor is responding" : "Still no reply from the monitor");
        return ok;
    }

    async Task OnDisplayAsync()
    {
        if (Table?.Model is { } model) Profiles.AddSamplesOnce(model, Display.Memory, Display.SaveMemory);
        await ReadModesAsync();
        if (Ready && Display.Memory.Capabilities is null) await Monitor.ReadCapabilitiesAsync(repeat: false);
    }

    public async Task ReadModesAsync()
    {
        if (Display.Current is not { } display) { Mode = null; AllModes = []; Redraw(); return; }
        (Mode, AllModes) = await Task.Run(() => (_parts.Windows.GetCurrent(display.GdiName), _parts.Windows.GetModes(display.GdiName)));
        Redraw();
    }

    /// <summary>The window or flyout came to the front. The monitor's buttons or Windows may have changed something.</summary>
    public async Task ActivatedAsync()
    {
        if (Display.Paused || Modes.Running is not null || State.Connection is ConnectionState.Searching or ConnectionState.Waiting) return;
        if (_lastRefresh != long.MinValue && _parts.Clock.GetElapsedTime(_lastRefresh) < Timing.SlowAfter) return;
        _lastRefresh = _parts.Clock.GetTimestamp();
        await ReadModesAsync();
        if (Ready) await Monitor.RefreshAsync();
        else await Display.ConnectAsync();
    }

    /// <summary>
    /// Windows reported a display change. A trial causes such messages itself. They are left alone until it ends,
    /// because matching the display again would get in the way of the countdown.
    /// </summary>
    public Task DisplaysChangedAsync()
    {
        Log.Write("display change message");
        return Modes.Running is null ? Display.DisplaysChangedAsync() : Task.CompletedTask;
    }

    // ---- Monitor settings ----

    public LockInfo? LockOf(ControlId id) => Monitor.GetLock(id);
    public string Name(ControlId id) => Texts.Name(Table, id);
    public string ValueText(ControlId id, int value) => Texts.Value(Table, id, value);

    /// <param name="row">Where to show the message. A "Turn off game mode" link sits in the row it frees.</param>
    public Task ChangeAsync(ControlId id, int value, ControlId? row = null) =>
        Track(id is ControlId.Preset or ControlId.Game ? SwitchAsync(row ?? id, () => ApplyAsync(id, value, row)) : ApplyAsync(id, value, row));

    async Task SwitchAsync(ControlId? row, Func<Task> work)
    {
        if (IsSwitching) { Say(Texts.StillChanging); Redraw(); return; }
        (IsSwitching, SwitchingRow) = (true, row);
        Redraw();
        try { await work(); }
        finally
        {
            (IsSwitching, SwitchingRow) = (false, null);
            Redraw();
        }
    }

    /// <summary>Remembers running changes, so that an undo right after a click reverts that click and not the step before it.</summary>
    Task Track(Task change) { _changes = _changes.IsCompleted ? change : Task.WhenAll(_changes, change); return change; }

    async Task ApplyAsync(ControlId id, int value, ControlId? row)
    {
        if (Table is not { } table) return;
        int change = ++_change;
        int? own = State.OwnBrightness;
        Note = null;
        var result = await Monitor.ChangeAsync(id, value);
        if (result.Record is { } record)
        {
            string name = Name(id), old = ValueText(id, result.Before[id]);
            Undo.Add(new(name.ToLowerInvariant(), $"{name} is back to {old}.", table.IsList(id) ? null : id, true, () => RevertAsync(record)));
        }
        if (change != _change) return; // a newer change has its own message
        var note = Texts.ForChange(table, row ?? id, id, value, result, own, State.CustomBase);
        _tryAgain = result.Failed == ControlId.Brightness && id != ControlId.Brightness && own is { } o
            ? () => ChangeAsync(ControlId.Brightness, o, row ?? id) : () => ChangeAsync(id, value, row);
        string? said = result.Outcome == ChangeOutcome.Applied && result.Before.TryGetValue(id, out var from)
            ? $"{Name(id)}: {ValueText(id, from)} to {ValueText(id, result.After[id])}." : null;
        Show(note, said);
    }

    public void Preview(ControlId id, int value) => Monitor.Preview(id, value);

    /// <summary>The link in a fixed control's strip.</summary>
    public Task LeaveLockAsync(ControlId row) => LockOf(row) is { } info ? ChangeAsync(info.WayOut, info.WayOutValue, row) : Task.CompletedTask;

    public async Task RunAsync(NoteAction action)
    {
        var row = Note?.Row;
        switch (action)
        {
            case NoteAction.Undo: await UndoAsync(); break;
            case NoteAction.TryAgain when _tryAgain is { } again: await again(); break;
            case NoteAction.ReturnToBase when State.CustomBase is { } preset: await ChangeAsync(ControlId.Preset, preset, row); break;
        }
    }

    // ---- Undo ----

    public bool CanUndo => Undo.Next is { } next && (!next.NeedsMonitor || Ready) && Modes.Running is null;
    public string UndoText => Undo.Next is not { } next ? "Nothing to undo" : next.NeedsMonitor && !Ready ? "Undo needs the monitor" : $"Undo {next.What}";

    async Task<bool> RevertAsync(ChangeRecord record)
    {
        _undoResult = await Monitor.RevertAsync(record);
        return _undoResult.Outcome is ChangeOutcome.Applied or ChangeOutcome.Unchanged;
    }

    public async Task UndoAsync()
    {
        await _changes;
        if (!CanUndo || IsSwitching) return;
        var entry = Undo.Next!;
        await (entry is { NeedsMonitor: true, Slider: null } ? SwitchAsync(null, () => UndoAsync(entry)) : UndoAsync(entry));
    }

    async Task UndoAsync(UndoEntry entry)
    {
        var row = Note?.Row;
        ++_change;
        Note = null;
        _undoResult = null;
        if (await Undo.UndoAsync()) Show(null, $"Undone. {entry.Back}");
        else if (_undoResult is { Outcome: ChangeOutcome.Rejected or ChangeOutcome.Adjusted } r && Table is { } table) Show(Texts.ForUndo(table, r.Failed ?? row, r));
        else if (!entry.NeedsMonitor) Show(new(null, true, "Windows didn’t accept the undo."));
        else Redraw();
    }

    // ---- Profiles ----

    string ModelName => Display.Current?.Identity is { } id ? id.EdidName ?? id.EdidId : "";
    public bool CanUse(Profile p) => Ready && p.Model == ModelName;

    public Task UseProfileAsync(Profile profile) => Track(SwitchAsync(null, () => ApplyAsync(profile)));

    async Task ApplyAsync(Profile profile)
    {
        if (Table is not { } table || !CanUse(profile)) return;
        int change = ++_change;
        Note = null;
        var result = await Monitor.UseProfileAsync(profile);
        if (result.Record is { } record)
            Undo.Add(new($"profile {profile.Name}", "Your earlier settings are back.", null, true, () => RevertAsync(record)));
        if (change == _change) Show(Texts.ForProfile(table, profile, result));
    }

    /// <summary>Returns a message if the profile was not saved.</summary>
    public string? SaveProfile(string name)
    {
        name = name.Trim();
        if (name.Length > ProfileStore.MaxName) name = name[..ProfileStore.MaxName];
        string? problem = name.Length == 0 ? "Type a profile name first."
            : Profiles.Exists(name) ? $"You already have a profile called {name}."
            : State[ControlId.Brightness].Value is null ? "The monitor has not answered yet, so there is nothing to save." : null;
        if (problem is not null) { Say(problem); return problem; }
        var profile = ProfileStore.Capture(name, ModelName, State);
        Profiles.Add(profile);
        Undo.Add(new($"save {name}", $"Profile {name} was removed.", null, false, () => { Profiles.Remove(name); return Task.FromResult(true); }));
        Show(new(null, false, $"{name} was saved.", NoteAction.Undo));
        return null;
    }

    public void DeleteProfile(Profile profile)
    {
        int index = Profiles.Remove(profile.Name);
        if (index < 0) return;
        Undo.Add(new($"delete {profile.Name}", $"Profile {profile.Name} is back.", null, false, () => { Profiles.Insert(index, profile); return Task.FromResult(true); }));
        Show(new(null, false, $"{profile.Name} was deleted.", NoteAction.Undo));
    }

    // ---- Windows display modes ----

    TimeSpan Limit => TimeSpan.FromSeconds(Settings.ConfirmSeconds);

    public async Task TryModeAsync(ControlId control, DisplayMode mode)
    {
        if (Display.Current is not { } display || Mode is not { } old || mode == old) { Redraw(); return; }
        ++_change;
        Note = null;
        var result = await Modes.TryAsync(display.GdiName, control, mode, Limit);
        if (result != ModeResult.Ok)
        {
            _tryAgain = null;
            Show(new(control, true, $"Windows didn’t accept {Texts.Mode(control, mode)}. {Name(control)} is still {Texts.Mode(control, old)}."));
        }
        await ReadModesAsync();
    }

    void OnModeEnded(ModeTrial trial, ModeEnd end)
    {
        string name = Name(trial.Control), to = Texts.Mode(trial.Control, trial.New), from = Texts.Mode(trial.Control, trial.Old);
        Mode = end is ModeEnd.Kept or ModeEnd.KeptNotSaved ? trial.New : trial.Old;
        if (end is ModeEnd.Kept or ModeEnd.KeptNotSaved)
        {
            Undo.Add(new(name.ToLowerInvariant(), $"{name} is back to {from}.", null, false, async () =>
            {
                bool ok = await Modes.ReturnToAsync(trial.GdiName, trial.Old);
                await ReadModesAsync();
                return ok;
            }));
            Show(end == ModeEnd.KeptNotSaved ? new(trial.Control, true, "Windows couldn’t save this. It lasts until you sign out or restart.", NoteAction.Undo)
                : trial.Control == ControlId.Res && trial.New.Hertz != trial.Old.Hertz
                    ? new(trial.Control, false, $"Refresh rate also changed: {trial.Old.Hertz} Hz to {trial.New.Hertz} Hz.", NoteAction.Undo) : null, $"Kept {to}.");
        }
        else Show(null, $"{name} went back to {from}.");
        _ = ReadModesAsync();
        _ = Display.DisplaysChangedAsync(); // makes up for the messages ignored during the trial
    }

    // ---- Input and reset ----

    /// <summary>The timed return belongs to the app: closing the window does not stop it.</summary>
    public Task SwitchInputAsync(int input, bool comeBack) => _inputTask = SwitchAsync(input, comeBack);

    async Task SwitchAsync(int input, bool comeBack)
    {
        if (Table is null || State[ControlId.Input].Value is not { } from) return;
        ++_change;
        Note = null;
        Display.Paused = comeBack;
        using var now = _returnNow = new();
        InputReturn result;
        try { result = await Monitor.SwitchInputAsync(input, comeBack ? Limit : null, now.Token); }
        finally { Display.Paused = false; _returnNow = null; }
        switch (result)
        {
            case InputReturn.Returned: Show(null, $"Back on {ValueText(ControlId.Input, from)}."); break;
            case InputReturn.Rejected:
                _tryAgain = () => SwitchInputAsync(input, comeBack);
                Show(new(ControlId.Input, true, $"The monitor didn’t accept {ValueText(ControlId.Input, input)}. Input is still {ValueText(ControlId.Input, from)}.", NoteAction.TryAgain));
                break;
            case InputReturn.NoAnswer when comeBack:
                Show(new(ControlId.Input, true, "The monitor didn’t come back by itself. Press Source on the monitor to choose the input."));
                break;
        }
        if (comeBack) await Display.DisplaysChangedAsync(); // changes were ignored during the wait
    }

    public async Task ResetAsync()
    {
        ++_change;
        Note = null;
        var result = await Monitor.ResetMonitorAsync();
        if (result.Outcome is ChangeOutcome.Applied or ChangeOutcome.NotResponding) Undo.Clear();
        _tryAgain = ResetAsync;
        Show(result.Outcome switch
        {
            ChangeOutcome.Applied => new(ControlId.Reset, false, "The monitor was reset."),
            ChangeOutcome.Rejected => new(ControlId.Reset, true, "The monitor didn’t accept the reset.", NoteAction.TryAgain),
            _ => null,
        });
    }

    // ---- App settings and report ----

    public void SetKeepBrightness(bool on) { Settings.KeepBrightness = on; SaveSettings(); }
    public void SetConfirmSeconds(int seconds) { Settings.ConfirmSeconds = seconds; SaveSettings(); }
    public void SetTipShown() { Settings.TipShown = true; SaveSettings(); }
    void SaveSettings() { _settings.SaveSoon(); Redraw(); }

    public string Report() => DiagnosticsReport.Build(State, Table, Display.Memory.Capabilities, Display.Current,
        [.. Display.All.Where(d => d != Display.Current)], Mode, _parts.AppVersion, _parts.WindowsVersion);

    /// <summary>End of the app. Goes back from an unconfirmed mode, finishes a timed input return, and saves.</summary>
    public async ValueTask DisposeAsync()
    {
        Modes.GoBackNow();
        _returnNow?.Cancel();
        if (_inputTask is { IsCompleted: false } task) await Task.WhenAny(task, Task.Delay(Timing.InputReturnStep * Timing.InputReturnTries));
        await Monitor.DisposeAsync();
        _settings.Dispose();
        _profiles.Dispose();
        _memories.Dispose();
    }
}
