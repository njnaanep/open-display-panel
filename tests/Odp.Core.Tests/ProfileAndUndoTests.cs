using static Odp.Core.ControlId;
using M = Odp.Core.Tests.FakeMonitor;

namespace Odp.Core.Tests;

[TestClass]
public sealed class ProfileAndUndoTests
{
    static readonly byte[] Codes = [0x10, 0x12, 0x14, 0x16, 0x18, 0x1A, 0xDC, 0x87, 0x6C, 0x6E, 0x70, 0x62];
    static Dictionary<byte, int> Snap(Bench b) => Codes.ToDictionary(c => c, b.Monitor.Get);

    [TestMethod] // R-16.4, R-16.6
    public async Task ProfileSetsModeThenBrightness()
    {
        await using var b = await Bench.StartAsync();
        var start = Snap(b);
        var r = await b.Use(Bench.P((Game, M.Gamer1), (Brightness, 40)));
        Assert.AreEqual(ChangeOutcome.Applied, r.Outcome);
        Assert.AreEqual((M.Gamer1, 40), (b.Monitor.Get(0xDC), b.Monitor.Get(0x10)));
        Assert.IsTrue(await b.Undo.UndoAsync());
        CollectionAssert.AreEquivalent(start, Snap(b));
    }

    [TestMethod] // Review case b
    [DataRow(M.Warm)]
    [DataRow(M.Cool)]
    public async Task ProfileChangesContrastBetweenTwoFixedModes(int preset)
    {
        await using var b = await Bench.StartAsync();
        if (preset != M.Warm) await b.Set(Preset, preset);
        await b.Set(Game, M.Fps);
        var start = Snap(b);
        await b.Use(Bench.P((Preset, M.Cool), (Contrast, 55), (Game, M.Racing), (Brightness, 30)));
        Assert.AreEqual((M.Cool, 55, M.Racing), (b.Monitor.Get(0x14), b.Monitor.Get(0x12), b.Monitor.Get(0xDC)));
        Assert.AreEqual(30, b.Service.State.OwnBrightness);
        Assert.IsTrue(await b.Undo.UndoAsync());
        CollectionAssert.AreEquivalent(start, Snap(b));
        Assert.AreEqual(0, b.Service.State.OwnBrightness);
        Assert.IsEmpty(b.Monitor.WritesToFixed);
    }

    [TestMethod] // R-16.7
    public async Task MatchingProfileWritesNothing()
    {
        await using var b = await Bench.StartAsync();
        Assert.AreEqual(ChangeOutcome.Unchanged, (await b.Use(Bench.P((Game, 0), (Preset, M.Warm), (Brightness, 0)))).Outcome);
        Assert.IsEmpty(b.Monitor.Writes);
    }

    [TestMethod] // R-16.8
    [DataRow(0x12)]
    [DataRow(0xDC)]
    [DataRow(0x14)]
    [DataRow(0x10)]
    public async Task RejectedProfileIsPutBack(int refused)
    {
        await using var b = await Bench.StartAsync();
        await b.Set(Brightness, 25);
        var start = Snap(b);
        b.Monitor.Refuse.Add((byte)refused);
        var r = await b.Use(Bench.P((Preset, M.Cool), (Contrast, 70), (Game, M.Gamer1), (Brightness, 60)));
        Assert.AreEqual(ChangeOutcome.Rejected, r.Outcome);
        CollectionAssert.AreEquivalent(start, Snap(b));
        Assert.IsNull(r.Record);
    }

    [TestMethod] // R-16.8: what could not be put back is reported and can be undone later
    public async Task RejectedProfileReportsWhatIsDifferent()
    {
        await using var b = await Bench.StartAsync();
        await b.Set(Brightness, 25);
        b.Monitor.Refuse.Add(0x10);
        var r = await b.Use(Bench.P((Game, M.Gamer1), (Brightness, 60)));
        Assert.AreEqual((ChangeOutcome.Rejected, 25, 100), (r.Outcome, r.Before[Brightness], r.After[Brightness]));
        b.Monitor.Refuse.Clear();
        Assert.IsTrue(await b.Undo.UndoAsync());
        Assert.AreEqual(25, b.Monitor.Get(0x10));
    }

    [TestMethod] // R-08.10
    public async Task FailedUndoStaysInTheHistory()
    {
        await using var b = await Bench.StartAsync();
        await b.Set(Contrast, 70);
        b.Monitor.Refuse.Add(0x12);
        Assert.IsFalse(await b.Undo.UndoAsync());
        Assert.IsNotNull(b.Undo.Next);
        b.Monitor.Refuse.Clear();
        Assert.IsTrue(await b.Undo.UndoAsync());
        Assert.AreEqual(50, b.Monitor.Get(0x12));
    }

    [TestMethod] // R-08.3
    public void QuickStepsOnOneSliderAreOneEntry()
    {
        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider();
        var undo = new UndoService(clock);
        UndoEntry Step(string label, ControlId? slider) => new(label, "", slider, true, () => Task.FromResult(true));
        undo.Add(Step("first", Brightness));
        for (int i = 0; i < 5; i++) { clock.Advance(TimeSpan.FromMilliseconds(900)); undo.Add(Step("later", Brightness)); }
        Assert.AreEqual("first", undo.Next!.What);
        undo.Add(Step("other", Contrast));
        Assert.AreEqual("other", undo.Next!.What);
        clock.Advance(TimeSpan.FromSeconds(2));
        undo.Add(Step("new", Contrast));
        Assert.AreEqual("new", undo.Next!.What);
        undo.Add(Step("mode", null));
        undo.Add(Step("mode 2", null));
        Assert.AreEqual("mode 2", undo.Next!.What);
    }

    [TestMethod] // R-08.2, R-16: the whole service against every unmeasured possibility
    [DataRow(false, 90, 0)]
    [DataRow(false, 100, 90)]
    [DataRow(true, 90, 90)]
    [DataRow(true, 100, 0)]
    public async Task RandomSessionsReachTargetsAndUndoExactly(bool perPreset, int srgbWithGame, int custom)
    {
        var random = new Random(11);
        int[] presets = [M.Warm, M.Normal, M.Cool, M.Srgb, M.Custom], games = [0, 11, 12, 13, 14, 15, 16];
        ControlId[] ids = [Brightness, Contrast, Preset, R, G, B, Game, Sharpness];
        for (int run = 0; run < 250; run++)
        {
            await using var b = await Bench.StartAsync(new M { GainsPerPreset = perPreset, SrgbWithGame = srgbWithGame, CustomBrightness = custom });
            var history = new Stack<(Dictionary<byte, int> Values, int? Own, int? Base)>();
            for (int i = 0; i < 8; i++)
            {
                b.Keep = random.Next(4) > 0;
                var before = (Snap(b), b.Service.State.OwnBrightness, b.Service.State.CustomBase);
                Dictionary<ControlId, int> want;
                ChangeResult r;
                if (random.Next(4) == 0)
                {
                    int preset = presets[random.Next(5)];
                    want = new() { [Game] = games[random.Next(7)], [Preset] = preset, [Brightness] = random.Next(101), [Contrast] = random.Next(101) };
                    if (preset == M.Custom) foreach (var g in new[] { R, G, B }) want[g] = random.Next(101);
                    r = await b.Service.UseProfileAsync(new("p", "x", null, want));
                    Assert.AreEqual(want[Brightness], b.Service.State.OwnBrightness);
                }
                else
                {
                    var id = ids[random.Next(ids.Length)];
                    want = new() { [id] = id == Preset ? presets[random.Next(5)] : id == Game ? games[random.Next(7)] : random.Next(101) };
                    r = await b.Service.ChangeAsync(id, want[id]);
                }
                if (r.Outcome == ChangeOutcome.Fixed) continue;
                foreach (var (id, value) in want)
                    if (id != Brightness || b.Service.GetLock(Brightness) is null) Assert.AreEqual(value, b.Shown(id), $"run {run} {id}");
                if (b.Service.GetLock(Brightness) is null) Assert.AreEqual(b.Monitor.Get(0x10), b.Service.State.OwnBrightness);
                if (r.Record is { } record)
                {
                    history.Push(before);
                    b.Undo.Add(new("x", "", null, true, async () => (await b.Service.RevertAsync(record)).Outcome <= ChangeOutcome.Unchanged));
                }
            }
            while (history.TryPop(out var was))
            {
                Assert.IsTrue(await b.Undo.UndoAsync(), $"run {run}");
                bool held = b.Service.GetLock(Brightness) is not null, isCustom = b.Monitor.Get(0x14) == M.Custom;
                foreach (var (code, value) in was.Values)
                    if (!(code == 0x10 && held) && !(code is 0x16 or 0x18 or 0x1A && (!isCustom || perPreset)))
                        Assert.AreEqual(value, b.Monitor.Get(code), $"run {run} code {code:X2}");
                Assert.AreEqual((was.Own, was.Base), (b.Service.State.OwnBrightness, b.Service.State.CustomBase), $"run {run}");
            }
            Assert.IsNull(b.Undo.Next);
            Assert.IsEmpty(b.Monitor.WritesToFixed, string.Join("; ", b.Monitor.WritesToFixed));
        }
    }
}
