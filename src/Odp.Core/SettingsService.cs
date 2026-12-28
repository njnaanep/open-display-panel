using System.Collections.Immutable;

namespace Odp.Core;

/// <summary>
/// Owns the current monitor values and carries out changes, side effects and checks.
/// After every write it reads again, and shows what it read, never what it asked for.
/// </summary>
/// <remarks>
/// Public members are called from one thread (the UI). Work runs on the <see cref="MonitorQueue"/> worker.
/// <see cref="StateChanged"/> is raised from either.
/// </remarks>
public sealed class SettingsService(TimeProvider clock, Func<bool> keepBrightness, Action<TimeSpan>? sleep = null) : IAsyncDisposable
{
    static readonly ControlId[] Gains = [ControlId.R, ControlId.G, ControlId.B];
    static readonly ControlId[] Modes = [ControlId.Game, ControlId.Preset, ControlId.Brightness];
    static readonly ControlId[] Daily = [ControlId.Brightness, ControlId.Contrast, ControlId.Preset, ControlId.Game, ControlId.Volume, ControlId.Input];
    static readonly ControlId[] Rest = [.. Enum.GetValues<ControlId>().Except(Daily)];
    const int MaxWrites = 16;

    readonly Lock _gate = new();
    MonitorState _state = MonitorState.Empty;
    Session? _session;
    ControlId? _running;

    /// <summary>One connected monitor. Replaced as a whole when the display changes.</summary>
    sealed class Session(MonitorQueue queue, ControlTable table, DisplayMemory memory, Action save, Func<IMonitorTransport?>? reopen)
    {
        public MonitorQueue Queue { get; } = queue;
        public ControlTable Table { get; } = table;
        public DisplayMemory Memory { get; } = memory;
        public Action Save { get; } = save;
        public Func<IMonitorTransport?>? Reopen { get; } = reopen;
        public Dictionary<ControlId, int> Maximum { get; } = [];
        public Dictionary<ControlId, int> Drag { get; } = [];   // values from before the running drag
        public int? DragOwn { get; set; }
        public ControlId? Dragging { get; set; }
        public long LocksRead { get; set; } = long.MinValue;
    }

    /// <summary>Ends a job because the monitor gave no answer at all.</summary>
    sealed class SilentException : Exception;

    enum WriteEnd { Done, Adjusted, Rejected }

    public MonitorState State { get { lock (_gate) return _state; } }
    /// <summary>What the display offers. Kept while it is silent, so its settings stay on screen.</summary>
    public ControlTable? Table { get; private set; }
    /// <summary>The monitor answers, but some values are old or missing. Common right after a display change.</summary>
    public bool HasGaps => State is { Connection: ConnectionState.Ready } s && s.Readings.Values.Any(r => r.State != ReadingState.Live);
    public event Action<MonitorState>? StateChanged;
    /// <summary>The monitor call that hung has returned, or the handle is useless. Match the display again.</summary>
    public event Action? ConnectionLost;

    // ---- Connection ----

    /// <summary>Starts work with one monitor. Reads values, writes nothing.</summary>
    /// <param name="keepValues">The same display again: keep showing the last known values while reading.</param>
    public async Task<bool> ConnectAsync(IMonitorTransport transport, ModelProfile? model, DisplayMemory memory, Action save,
        Func<IMonitorTransport?>? reopen = null, bool keepValues = false)
    {
        await CloseSessionAsync();
        var queue = new MonitorQueue(transport, clock, sleep);
        var session = new Session(queue, new ControlTable(model, memory.Capabilities), memory, save, reopen);
        queue.SlowChanged += slow => Publish(session, s => s with { Slow = slow ? _running : null });
        queue.StalledChanged += stalled =>
        {
            if (stalled) SetSilent(session);
            else if (_session == session) ConnectionLost?.Invoke();
        };
        _session = session;
        Table = session.Table;
        lock (_gate) _state = (keepValues ? _state : MonitorState.Empty) with { OwnBrightness = memory.OwnBrightness, CustomBase = memory.CustomBase };

        // An unknown model needs its capability text first, because that decides what is offered.
        if (model is null && memory.Capabilities is null)
        {
            if (!await ReadCapabilitiesAsync(repeat: false) || _session != session) { SetSilent(session); return false; }
            _session = session = new Session(queue, new ControlTable(null, memory.Capabilities), memory, save, reopen);
            Table = session.Table;
        }
        return await RefreshAsync(Daily) && await RefreshAsync(Rest);
    }

    /// <summary>Drops waiting work. Values stay on screen as last known.</summary>
    public async Task DisconnectAsync(ConnectionState reason)
    {
        await CloseSessionAsync();
        if (reason == ConnectionState.Refused) Table = null;
        SetState(s => s with { Connection = reason, Readings = LastKnown(s.Readings), Slow = null });
    }

    async Task CloseSessionAsync()
    {
        var old = _session;
        _session = null;
        if (old is not null) await old.Queue.DisposeAsync();
    }

    public async ValueTask DisposeAsync() => await CloseSessionAsync();

    /// <summary>
    /// Reads the capability text once per display. A marker is saved first, because a crash inside this Windows call
    /// was reported. If the marker is found at startup, only a repeat by the user reads it again.
    /// </summary>
    public async Task<bool> ReadCapabilitiesAsync(bool repeat)
    {
        if (_session is not { } session) return false;
        var memory = session.Memory;
        if (memory.Capabilities is not null) return true;
        if (memory.ReadingCapabilities && !repeat) return false;
        memory.ReadingCapabilities = true;
        session.Save();
        var result = await session.Queue.RunAsync(t => t.ReadCapabilities());
        if (result.Outcome != JobOutcome.Done) return false;
        memory.ReadingCapabilities = false;
        memory.Capabilities = result.Value;
        session.Save();
        return result.Value is not null;
    }

    // ---- Reading ----

    public Task<bool> RefreshAsync() => RefreshAsync(null);

    async Task<bool> RefreshAsync(ControlId[]? only)
    {
        if (_session is not { } session) return false;
        var result = await session.Queue.RunAsync(t =>
        {
            var ids = session.Table.Readable.Where(id => only is null || only.Contains(id)).OrderBy(id => Array.IndexOf(Daily, id) is var i and >= 0 ? i : 99);
            var values = new Dictionary<ControlId, int>();
            var missing = new List<ControlId>();
            foreach (var id in ids)
            {
                if (only is null && values.Count > 0 && session.Queue.HasWaiting) break; // the user goes first
                if (session.Dragging == id) continue;
                if (Read(session, t, id) is { } value) values[id] = value;
                else if (values.Count == 0 && only != Rest) return false; // no first answer: do not wait for a dozen more
                else missing.Add(id);
            }
            Adopt(session, values);
            Publish(session, values, ConnectionState.Ready, missing);
            return values.Count > 0 || only == Rest; // the daily values have answered already, and some monitors have no others
        }, replaceKey: "refresh");
        if (result.Outcome == JobOutcome.Superseded) return true;
        if (result is { Outcome: JobOutcome.Done, Value: true }) return true;
        if (result.Outcome != JobOutcome.Closed) SetSilent(session);
        return false;
    }

    /// <summary>A brightness that no mode holds is the user's own, whoever set it.</summary>
    static void Adopt(Session session, IReadOnlyDictionary<ControlId, int> values)
    {
        // Without the modes nobody knows whose brightness this is. A refresh cut short by a click has not read them.
        if (Modes.Any(m => session.Table.Offers(m) && !values.ContainsKey(m))) return;
        if (session.Memory.Interrupted || session.Table.IsLocked(values, ControlId.Brightness)) return;
        if (!Remember(session, values)) return;
        session.Save();
    }

    static bool Remember(Session session, IReadOnlyDictionary<ControlId, int> values)
    {
        if (!values.TryGetValue(ControlId.Brightness, out var b) || session.Memory.OwnBrightness == b) return false;
        session.Memory.OwnBrightness = b;
        return true;
    }

    public LockInfo? GetLock(ControlId id) => Table?.LockOf(Values(State), id);

    static Dictionary<ControlId, int> Values(MonitorState state) =>
        state.Readings.Where(r => r.Value.Value is not null).ToDictionary(r => r.Key, r => r.Value.Value!.Value);

    // ---- Changing ----

    /// <summary>A slider is being dragged. Writes the newest value and does not read back.</summary>
    public void Preview(ControlId id, int value)
    {
        if (_session is not { } session || !CanChange(session, id, value)) return;
        _ = session.Queue.RunAsync(t =>
        {
            if (session.Dragging != id)
            {
                var before = ReadAll(session, t, Modes.Append(id), []);
                if (session.Table.IsLocked(before, id)) { Publish(session, before); return false; }
                // The first color level switches the preset to Custom and moves brightness. Leave that to ChangeAsync, which puts it back.
                if (Gains.Contains(id) && before.TryGetValue(ControlId.Preset, out var preset) && preset != ChangePlanner.Custom) return false;
                session.Drag.Clear();
                foreach (var (k, v) in before) session.Drag[k] = v;
                session.DragOwn = session.Memory.OwnBrightness;
                session.Dragging = id;
            }
            t.Write((byte)(int)session.Table.Spec(id).Code, value);
            session.Queue.Sleep(Timing.BetweenPreviews - Timing.AfterWrite);
            return true;
        }, replaceKey: PreviewKey(id));
    }

    static string PreviewKey(ControlId id) => "preview " + id;

    /// <summary>Changes one setting, checks it, and puts the user's brightness back if a mode moved it.</summary>
    public Task<ChangeResult> ChangeAsync(ControlId id, int value)
    {
        if (_session is not { } session || !CanChange(session, id, value)) return Task.FromResult(Unavailable(id));
        return RunAsync(session, id, t =>
        {
            var table = session.Table;
            bool gain = Gains.Contains(id), mode = id is ControlId.Preset or ControlId.Game;
            var before = ReadAll(session, t, Needed(session, gain ? Gains.Append(ControlId.Contrast).Append(id) : [id]), FreshLocks(session));
            int? own = session.Memory.OwnBrightness;
            bool dragged = session.Dragging == id;
            if (dragged)
            {
                before[id] = session.Drag[id];
                own = session.DragOwn;
            }
            session.Dragging = null;
            if (table.IsLocked(before, id))
            {
                Publish(session, before);
                return ChangeResult.Of(ChangeOutcome.Fixed, before);
            }
            bool held = table.IsLocked(before, ControlId.Brightness);
            if (!held && !session.Memory.Interrupted && before.TryGetValue(ControlId.Brightness, out var b)) own = b;

            var target = new Dictionary<ControlId, int> { [id] = value };
            bool putBack = gain || (mode && (keepBrightness() || held));
            if (putBack && own is { } o && !HoldsAfter(table, before, target)) target[ControlId.Brightness] = o;
            return Execute(session, t, Kind.Change, id, before, own, target, wantedOwn: null, dragged);
        }, dropKey: PreviewKey(id));
    }

    /// <summary>Uses a profile. If the monitor refuses one value, everything already changed is put back.</summary>
    public Task<ChangeResult> UseProfileAsync(Profile profile)
    {
        if (_session is not { } session || State.Connection != ConnectionState.Ready) return Task.FromResult(Unavailable(null));
        var wanted = profile.Values.Where(v => session.Table.Offers(v.Key)).ToDictionary();
        if (wanted.Any(v => !session.Table.Accepts(v.Key, v.Value, State[v.Key].Maximum))) return Task.FromResult(ChangeResult.Of(ChangeOutcome.Rejected));
        return RunAsync(session, null, t =>
        {
            var before = ReadAll(session, t, Needed(session, [.. Gains, ControlId.Contrast, .. wanted.Keys]), []);
            session.Dragging = null;
            int? own = OwnNow(session, before);
            var target = new Dictionary<ControlId, int>(wanted);
            int? wantedOwn = target.TryGetValue(ControlId.Brightness, out var b) ? b : null;
            if (HoldsAfter(session.Table, before, target)) target.Remove(ControlId.Brightness);
            else if (wantedOwn is null && own is { } o) target[ControlId.Brightness] = o;
            var result = Execute(session, t, Kind.Profile, null, before, own, target, wantedOwn, dragged: false);
            if (result.Record is not null && result.Outcome == ChangeOutcome.Applied && profile.Base is { } custom) SetBase(session, custom);
            return result;
        });
    }

    /// <summary>Undo. Puts back what a change had moved. The result never holds a record.</summary>
    public Task<ChangeResult> RevertAsync(ChangeRecord record)
    {
        if (_session is not { } session || State.Connection != ConnectionState.Ready) return Task.FromResult(Unavailable(null));
        return RunAsync(session, null, t =>
        {
            var before = ReadAll(session, t, Needed(session, [.. record.Restore.Any(Gains.Contains) ? Gains : [], ControlId.Contrast, .. record.Restore]), []);
            session.Dragging = null;
            var target = record.Before.Where(v => record.Restore.Contains(v.Key)).ToDictionary();
            if (session.Table.IsLocked(record.Before, ControlId.Brightness)) target.Remove(ControlId.Brightness);
            var result = Execute(session, t, Kind.Undo, null, before, session.Memory.OwnBrightness, target, record.OwnBrightness, dragged: false);
            if (result.Outcome is ChangeOutcome.Applied or ChangeOutcome.Unchanged)
            {
                session.Memory.OwnBrightness = record.OwnBrightness;
                session.Memory.Interrupted = false;
                SetBase(session, record.CustomBase);
            }
            return result with { Record = null };
        });
    }

    enum Kind { Change, Profile, Undo }

    /// <summary>The shared procedure: compare, write one value, read back, repeat until nothing is left.</summary>
    ChangeResult Execute(Session session, IMonitorTransport t, Kind kind, ControlId? main, Dictionary<ControlId, int> before, int? own,
        Dictionary<ControlId, int> target, int? wantedOwn, bool dragged)
    {
        var table = session.Table;
        var memory = session.Memory;
        // After a drag the monitor already shows a newer value than "before".
        var now = new Dictionary<ControlId, int>(before);
        if (dragged && Read(session, t, main!.Value) is { } shown) now[main.Value] = shown;

        var written = new HashSet<ControlId>();
        var moved = new Dictionary<ControlId, int>(); // brightness as the monitor set it by itself
        bool risky = target.Keys.Any(k => k is ControlId.Preset or ControlId.Game || Gains.Contains(k));
        bool wasInterrupted = memory.Interrupted;
        int? oldBase = memory.CustomBase;
        WriteEnd end = WriteEnd.Done;
        ControlId? failed = null;
        try
        {
            for (int i = 0; i < MaxWrites && ChangePlanner.Next(now, target, written, table.IsLocked) is { } step; i++)
            {
                if (i == 0 && risky && !memory.Interrupted) { memory.Interrupted = true; session.Save(); }
                bool wasCustom = now.TryGetValue(ControlId.Preset, out var preset) && preset == ChangePlanner.Custom;
                written.Add(step.Control); // counted before the write: silence leaves its result unknown
                (end, var read) = Write(session, t, step.Control, step.Value, now[step.Control]);
                now[step.Control] = read;
                if (end != WriteEnd.Done) { failed = step.Control; break; }
                AfterWrite(session, t, step.Control, target, now, moved);
                if (Gains.Contains(step.Control) && !wasCustom && kind == Kind.Change) memory.CustomBase = preset;
            }
            if (failed is not null && kind == Kind.Profile)
            {
                var back = before.Where(v => v.Key != ControlId.Brightness || !table.IsLocked(before, ControlId.Brightness)).ToDictionary();
                PutBack(session, t, back, now);
            }
            // The rest of the group is read once, at the end.
            foreach (var id in before.Keys)
                if (written.Overlaps(Modes) || written.Overlaps(Gains) || id == failed)
                    now[id] = Read(session, t, id) ?? throw new SilentException();
        }
        catch (SilentException)
        {
            memory.CustomBase = oldBase;
            memory.OwnBrightness = own;
            if (written.Count == 0) memory.Interrupted = wasInterrupted;
            session.Save();
            var partial = written.Count == 0 ? null : Record(before, now, own, oldBase, written, afterSilence: true);
            SetSilent(session);
            return new(ChangeOutcome.NotResponding, before, now, [], kind == Kind.Undo ? null : partial);
        }

        bool heldNow = table.IsLocked(now, ControlId.Brightness);
        bool applied = failed is null || (kind == Kind.Change && failed != main);
        if (kind == Kind.Profile && applied) memory.OwnBrightness = heldNow && wantedOwn is not null ? wantedOwn : heldNow ? own : now.GetValueOrDefault(ControlId.Brightness, own ?? 0);
        else if (!heldNow && now.TryGetValue(ControlId.Brightness, out var b)) memory.OwnBrightness = b;
        else memory.OwnBrightness = own;
        // Settled again if the user chose a brightness, or the remembered one is back.
        memory.Interrupted = wasInterrupted && !target.ContainsKey(ControlId.Brightness);
        session.Save();
        Publish(session, now);

        var effects = new List<SideEffect>();
        foreach (var id in before.Keys.Intersect(now.Keys))
        {
            if (kind != Kind.Change || id == main) continue;
            int observed = moved.GetValueOrDefault(id, now[id]);
            if (observed != before[id] || now[id] != before[id]) effects.Add(new(id, before[id], observed, now[id]));
        }
        bool changed = now.Any(v => before.TryGetValue(v.Key, out var old) && old != v.Value) || memory.OwnBrightness != own;
        var outcome = failed is null ? (written.Count > 0 || changed ? ChangeOutcome.Applied : ChangeOutcome.Unchanged)
            : applied ? ChangeOutcome.Applied
            : end == WriteEnd.Adjusted && kind == Kind.Change ? ChangeOutcome.Adjusted : ChangeOutcome.Rejected;
        bool record = kind != Kind.Undo && changed;
        return new(outcome, before, now, effects, record ? Record(before, now, own, oldBase, written, afterSilence: false) : null, failed);
    }

    static ChangeRecord Record(Dictionary<ControlId, int> before, Dictionary<ControlId, int> now, int? own, int? customBase,
        HashSet<ControlId> written, bool afterSilence)
    {
        // Gains are put back only if this job wrote them, so undo cannot overwrite saved Custom levels.
        var restore = new HashSet<ControlId>(written);
        foreach (var (id, value) in now)
            if (!Gains.Contains(id) && before.TryGetValue(id, out var old) && old != value) restore.Add(id);
        if (written.Overlaps(Gains) || written.Contains(ControlId.Preset) || written.Contains(ControlId.Game)) restore.UnionWith(Modes);
        if (afterSilence) restore.UnionWith(before.Keys.Where(k => !Gains.Contains(k)));
        restore.IntersectWith(before.Keys);
        return new(new Dictionary<ControlId, int>(before), own, customBase, restore);
    }

    /// <summary>Tries to return to earlier values. Stops at the first refusal; the caller reads the real values.</summary>
    void PutBack(Session session, IMonitorTransport t, Dictionary<ControlId, int> target, Dictionary<ControlId, int> now)
    {
        var written = new HashSet<ControlId>();
        for (int i = 0; i < MaxWrites && ChangePlanner.Next(now, target, written, session.Table.IsLocked) is { } step; i++)
        {
            written.Add(step.Control);
            (var end, now[step.Control]) = Write(session, t, step.Control, step.Value, now[step.Control]);
            if (end != WriteEnd.Done) return;
            AfterWrite(session, t, step.Control, target, now, []);
        }
    }

    /// <summary>Preset, game mode and gains change other values. Wait until they stop moving, then read what matters next.</summary>
    void AfterWrite(Session session, IMonitorTransport t, ControlId id, Dictionary<ControlId, int> target,
        Dictionary<ControlId, int> now, Dictionary<ControlId, int> moved)
    {
        bool gain = Gains.Contains(id);
        if (id is not (ControlId.Preset or ControlId.Game) && !gain) return;
        var watch = gain ? ControlId.Preset : id;
        long start = clock.GetTimestamp();
        session.Queue.Sleep(Timing.SettleFirst);
        (int?, int?) last = default;
        while (true)
        {
            var read = (now.ContainsKey(ControlId.Brightness) ? MustRead(session, t, ControlId.Brightness) : (int?)null,
                now.ContainsKey(watch) ? MustRead(session, t, watch) : (int?)null);
            bool stable = read == last;
            last = read;
            if (stable || clock.GetElapsedTime(start) >= Timing.SettleLimit) break;
            session.Queue.Sleep(Timing.SettleStep);
        }
        if (last.Item1 is { } brightness) { now[ControlId.Brightness] = brightness; moved[ControlId.Brightness] = brightness; }
        if (last.Item2 is { } value) now[watch] = value;
        if (gain) return;
        foreach (var other in Gains.Append(ControlId.Contrast))
            if (target.ContainsKey(other)) now[other] = MustRead(session, t, other);
    }

    // ---- Single reads and writes ----

    int? Read(Session session, IMonitorTransport t, ControlId id)
    {
        var spec = session.Table.Spec(id);
        for (int i = 0; i < Timing.Attempts; i++)
        {
            var reply = t.Read((byte)(int)spec.Code);
            if (reply.Status != VcpStatus.Ok) continue;
            // For lists only the low byte counts, and the maximum is undefined.
            if (spec.Kind == "list") return reply.Current & 0xFF;
            if (reply.Maximum > 0) session.Maximum[id] = reply.Maximum;
            return reply.Current;
        }
        return null;
    }

    int MustRead(Session session, IMonitorTransport t, ControlId id) => Read(session, t, id) ?? throw new SilentException();

    Dictionary<ControlId, int> ReadAll(Session session, IMonitorTransport t, IEnumerable<ControlId> ids, Dictionary<ControlId, int> known)
    {
        var values = new Dictionary<ControlId, int>();
        foreach (var id in ids.Distinct().Where(session.Table.Offers))
            values[id] = known.TryGetValue(id, out var v) ? v : MustRead(session, t, id);
        if (known.Count == 0 && values.ContainsKey(ControlId.Game)) session.LocksRead = clock.GetTimestamp();
        return values;
    }

    static IEnumerable<ControlId> Needed(Session session, IEnumerable<ControlId> ids) => Modes.Concat(ids).Where(session.Table.Offers);

    /// <summary>During a drag or repeated key presses, game mode and preset were read a moment ago.</summary>
    Dictionary<ControlId, int> FreshLocks(Session session)
    {
        if (session.LocksRead == long.MinValue || clock.GetElapsedTime(session.LocksRead) > Timing.LockCheckFresh) return [];
        return Values(State).Where(v => v.Key is ControlId.Game or ControlId.Preset).ToDictionary();
    }

    /// <summary>
    /// Writes and reads back, up to three times. A successful return value proves nothing:
    /// this monitor accepted a brightness write in sRGB and ignored it.
    /// </summary>
    (WriteEnd End, int Read) Write(Session session, IMonitorTransport t, ControlId id, int value, int old)
    {
        byte code = (byte)(int)session.Table.Spec(id).Code;
        long start = clock.GetTimestamp();
        int? last = null;
        for (int i = 0; i < Timing.Attempts && (i == 0 || clock.GetElapsedTime(start) < Timing.WriteLimit); i++)
        {
            t.Write(code, value);
            int? read = Read(session, t, id);
            if (read == value) return (WriteEnd.Done, value);
            if (read is null) break;
            if (read != old && read == last) return (WriteEnd.Adjusted, read.Value);
            last = read;
        }
        if (last is null)
        {
            // Is only this control silent, or the whole monitor?
            if (id == ControlId.Brightness || !session.Table.Offers(ControlId.Brightness)) throw new SilentException();
            MustRead(session, t, ControlId.Brightness);
            return (WriteEnd.Rejected, old);
        }
        return (last == old ? WriteEnd.Rejected : WriteEnd.Adjusted, last.Value);
    }

    // ---- Input and reset ----

    /// <summary>
    /// Switches the input once. With a return time it waits, then switches back, whether or not the monitor answers meanwhile.
    /// Cancelling ends the wait early and still switches back.
    /// </summary>
    public async Task<InputReturn> SwitchInputAsync(int input, TimeSpan? returnAfter, CancellationToken returnNow = default)
    {
        if (_session is not { } session || State.Connection != ConnectionState.Ready
            || !session.Table.Accepts(ControlId.Input, input, null)) return InputReturn.Rejected;
        byte code = (byte)(int)session.Table.Spec(ControlId.Input).Code;
        var result = await session.Queue.RunAsync(t =>
        {
            int old = MustRead(session, t, ControlId.Input);
            if (old == input) return InputReturn.Stayed;
            var sent = t.Write(code, input);
            for (int i = 0; i < Timing.Attempts; i++)
            {
                session.Queue.Sleep(Timing.SettleFirst);
                var reply = t.Read(code);
                // No answer is normal here: the picture has left this PC.
                if (reply.Status != VcpStatus.Ok || (reply.Current & 0xFF) != old) break;
                if (i == Timing.Attempts - 1) return InputReturn.Rejected;
            }
            if (sent != VcpStatus.Ok) return InputReturn.Rejected;
            if (returnAfter is null) return InputReturn.Stayed;

            long start = clock.GetTimestamp();
            while (clock.GetElapsedTime(start) < returnAfter && !returnNow.IsCancellationRequested) session.Queue.Sleep(Timing.SettleStep);
            IMonitorTransport link = t;
            IMonitorTransport? opened = null;
            try
            {
                if (IsBack()) return InputReturn.Returned; // by itself, or with the monitor's buttons
                for (int i = 0; i < Timing.InputReturnWrites; i++)
                {
                    if (link.Write(code, old) != VcpStatus.Ok && session.Reopen?.Invoke() is { } again)
                    {
                        opened?.Dispose();
                        link = opened = again;
                        link.Write(code, old);
                    }
                    for (int j = 0; j < Timing.InputReturnReads; j++)
                    {
                        session.Queue.Sleep(Timing.InputReturnStep);
                        if (IsBack()) return InputReturn.Returned;
                    }
                }
            }
            finally { opened?.Dispose(); }
            return InputReturn.NoAnswer;

            bool IsBack() => link.Read(code) is { Status: VcpStatus.Ok } reply && (reply.Current & 0xFF) == old;
        });
        if (result.Outcome != JobOutcome.Done || result.Value == InputReturn.NoAnswer)
        {
            SetSilent(session);
            return InputReturn.NoAnswer;
        }
        if (result.Value != InputReturn.Stayed || returnAfter is not null) await RefreshAsync();
        return result.Value;
    }

    /// <summary>Sends the monitor's factory reset once, waits, and reads every value again. The caller clears the undo history.</summary>
    public async Task<ChangeResult> ResetMonitorAsync()
    {
        if (_session is not { } session || State.Connection != ConnectionState.Ready || !session.Table.Offers(ControlId.Reset)
            || session.Table.Spec(ControlId.Reset) is not { WriteValue: { } value } spec) return Unavailable(ControlId.Reset);
        var result = await session.Queue.RunAsync<(bool Sent, bool Answered)>(t =>
        {
            if (t.Write((byte)(int)spec.Code, value) != VcpStatus.Ok) return (false, true);
            session.Queue.Sleep(Timing.AfterReset);
            for (int i = 0; i < Timing.ResetReads; i++)
            {
                if (Read(session, t, ControlId.Brightness) is not null) return (true, true);
                session.Queue.Sleep(Timing.ResetReadStep);
            }
            return (true, false);
        });
        if (result.Outcome != JobOutcome.Done || !result.Value.Answered) { SetSilent(session); return ChangeResult.Of(ChangeOutcome.NotResponding); }
        if (!result.Value.Sent) return ChangeResult.Of(ChangeOutcome.Rejected);
        session.Memory.OwnBrightness = null;
        session.Memory.Interrupted = false;
        SetBase(session, null);
        return await RefreshAsync() ? ChangeResult.Of(ChangeOutcome.Applied) : ChangeResult.Of(ChangeOutcome.NotResponding);
    }

    // ---- Helpers ----

    bool CanChange(Session session, ControlId id, int value) => State.Connection == ConnectionState.Ready
        && id is not (ControlId.Input or ControlId.Reset) && session.Table.Accepts(id, value, State[id].Maximum);

    ChangeResult Unavailable(ControlId? id) =>
        ChangeResult.Of(State.Connection == ConnectionState.Ready ? ChangeOutcome.Rejected : ChangeOutcome.NotResponding, failed: id);

    static int? OwnNow(Session session, IReadOnlyDictionary<ControlId, int> now) =>
        !session.Memory.Interrupted && !session.Table.IsLocked(now, ControlId.Brightness) && now.TryGetValue(ControlId.Brightness, out var b)
            ? b : session.Memory.OwnBrightness;

    static bool HoldsAfter(ControlTable table, IReadOnlyDictionary<ControlId, int> now, IReadOnlyDictionary<ControlId, int> target)
    {
        var after = now.ToDictionary();
        foreach (var id in new[] { ControlId.Preset, ControlId.Game })
            if (target.TryGetValue(id, out var v)) after[id] = v;
        return table.IsLocked(after, ControlId.Brightness);
    }

    void SetBase(Session session, int? preset)
    {
        session.Memory.CustomBase = preset;
        session.Save();
        Publish(session, s => s);
    }

    async Task<ChangeResult> RunAsync(Session session, ControlId? main, Func<IMonitorTransport, ChangeResult> work, string? dropKey = null)
    {
        var result = await session.Queue.RunAsync(t =>
        {
            _running = main;
            try { return work(t); }
            catch (SilentException) { SetSilent(session); return ChangeResult.Of(ChangeOutcome.NotResponding, failed: main); }
            finally { _running = null; }
        }, dropKey: dropKey);
        if (result.Outcome == JobOutcome.Done) return result.Value!;
        if (result.Outcome == JobOutcome.TimedOut) SetSilent(session);
        return ChangeResult.Of(ChangeOutcome.NotResponding, failed: main);
    }

    static ImmutableDictionary<ControlId, Reading> LastKnown(ImmutableDictionary<ControlId, Reading> readings) =>
        readings.ToImmutableDictionary(r => r.Key, r => r.Value.State == ReadingState.Live ? r.Value with { State = ReadingState.LastKnown } : r.Value);

    void SetSilent(Session session)
    {
        session.Dragging = null;
        Publish(session, s => s with { Connection = ConnectionState.NotResponding, Readings = LastKnown(s.Readings), Slow = null });
    }

    void Publish(Session session, IReadOnlyDictionary<ControlId, int> values, ConnectionState connection = ConnectionState.Ready,
        IReadOnlyList<ControlId>? missing = null) => Publish(session, s =>
    {
        var readings = s.Readings.ToBuilder();
        foreach (var (id, value) in values)
            readings[id] = new(value, session.Maximum.TryGetValue(id, out var max) ? max : null, ReadingState.Live);
        foreach (var id in missing ?? [])
            readings[id] = readings.TryGetValue(id, out var r) && r.Value is not null ? r with { State = ReadingState.LastKnown } : new(null, null, ReadingState.Unknown);
        return s with { Connection = connection, Readings = readings.ToImmutable() };
    });

    void Publish(Session session, Func<MonitorState, MonitorState> change)
    {
        if (_session != session) return; // an older monitor must not change what is shown
        SetState(s => change(s) with { OwnBrightness = session.Memory.OwnBrightness, CustomBase = session.Memory.CustomBase });
    }

    void SetState(Func<MonitorState, MonitorState> change)
    {
        MonitorState state;
        ConnectionState before;
        lock (_gate)
        {
            before = _state.Connection;
            state = _state = change(_state);
        }
        if (state.Connection != before) Log.Write($"connection {state.Connection}");
        StateChanged?.Invoke(state);
    }
}
