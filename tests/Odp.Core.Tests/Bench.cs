using Microsoft.Extensions.Time.Testing;

namespace Odp.Core.Tests;

/// <summary>A settings service connected to a fake monitor, with a clock that makes all waits instant.</summary>
sealed class Bench : IAsyncDisposable
{
    public static readonly ModelProfile Aoc = ModelProfile.Find("AOC2402", "24G2W1G4")!;

    public FakeTimeProvider Clock { get; } = new();
    public FakeMonitor Monitor { get; private set; } = new();
    public DisplayMemory Memory { get; private init; } = new();
    public SettingsService Service { get; private set; } = null!;
    public UndoService Undo { get; private set; } = null!;
    public bool Keep { get; set; } = true;
    public int Saves;

    public static async Task<Bench> StartAsync(FakeMonitor? monitor = null, DisplayMemory? memory = null, bool aoc = true, bool connect = true)
    {
        var b = new Bench { Memory = memory ?? new() };
        b.Monitor = monitor ?? new();
        b.Service = new(b.Clock, () => b.Keep, t => b.Clock.Advance(t));
        b.Undo = new(b.Clock);
        if (connect) await b.Service.ConnectAsync(b.Monitor, aoc ? Aoc : null, b.Memory, () => Interlocked.Increment(ref b.Saves));
        return b;
    }

    public async Task<ChangeResult> Set(ControlId id, int value)
    {
        var r = await Service.ChangeAsync(id, value);
        Track(r);
        return r;
    }

    public async Task<ChangeResult> Use(Profile p)
    {
        var r = await Service.UseProfileAsync(p);
        Track(r);
        return r;
    }

    void Track(ChangeResult r)
    {
        if (r.Record is { } record)
            Undo.Add(new("x", "", null, true, async () => (await Service.RevertAsync(record)).Outcome is ChangeOutcome.Applied or ChangeOutcome.Unchanged));
    }

    public int? Shown(ControlId id) => Service.State[id].Value;
    public static Profile P(params (ControlId, int)[] values) => new("p", "24G2W1G4", null, values.ToDictionary(v => v.Item1, v => v.Item2));
    public ValueTask DisposeAsync() { Monitor.Hang = false; return Service.DisposeAsync(); }
}
