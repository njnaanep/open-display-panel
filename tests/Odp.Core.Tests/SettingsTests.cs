using static Odp.Core.ControlId;
using M = Odp.Core.Tests.FakeMonitor;

namespace Odp.Core.Tests;

[TestClass]
public sealed class SettingsTests
{
    static void AssertHonest(Bench b) => Assert.IsEmpty(b.Monitor.WritesToFixed, string.Join("; ", b.Monitor.WritesToFixed));

    [TestMethod]
    public async Task ConnectReadsEverythingAndWritesNothing()
    {
        await using var b = await Bench.StartAsync();
        Assert.AreEqual(ConnectionState.Ready, b.Service.State.Connection);
        Assert.AreEqual(0, b.Shown(Brightness));
        Assert.AreEqual(80, b.Shown(Br));
        Assert.AreEqual(0x0F, b.Shown(Input));
        Assert.IsEmpty(b.Monitor.Writes);
    }

    [TestMethod] // R-05.1, R-05.3, R-06.1
    [DataRow(Preset, M.Normal, 90)]
    [DataRow(Preset, M.Cool, 90)]
    [DataRow(Preset, M.Custom, 90)]
    [DataRow(Game, M.Gamer1, 100)]
    [DataRow(Game, M.Gamer2, 100)]
    public async Task ModeKeepsTheUsersBrightness(ControlId id, int value, int jump)
    {
        await using var b = await Bench.StartAsync();
        await b.Set(Brightness, 37);
        var r = await b.Set(id, value);
        Assert.AreEqual(ChangeOutcome.Applied, r.Outcome);
        Assert.AreEqual(37, b.Monitor.Get(0x10));
        Assert.AreEqual(value, b.Shown(id));
        Assert.AreEqual(new SideEffect(Brightness, 37, jump, 37), r.SideEffects.Single());
        AssertHonest(b);
    }

    [TestMethod] // R-05.5 to R-05.9
    [DataRow(Game, M.Fps, M.Off, 100)]
    [DataRow(Game, M.Rts, M.Off, 100)]
    [DataRow(Game, M.Racing, M.Off, 100)]
    [DataRow(Preset, M.Srgb, M.Warm, 90)]
    public async Task HeldBrightnessIsNeverWrittenAndComesBack(ControlId id, int mode, int leave, int held)
    {
        await using var b = await Bench.StartAsync();
        await b.Set(Brightness, 20);
        b.Keep = false; // D3: held brightness always comes back
        int writes = b.Monitor.Writes.Count;
        var r = await b.Set(id, mode);
        Assert.AreEqual(1, b.Monitor.Writes.Count - writes);
        Assert.AreEqual(held, b.Shown(Brightness));
        Assert.AreEqual(20, b.Service.State.OwnBrightness);
        Assert.AreEqual(id, b.Service.GetLock(Brightness)!.Cause);
        Assert.AreEqual(new SideEffect(Brightness, 20, held, held), r.SideEffects.Single());
        Assert.AreEqual(ChangeOutcome.Fixed, (await b.Set(Brightness, 55)).Outcome);
        await b.Set(id, leave);
        Assert.AreEqual(20, b.Monitor.Get(0x10));
        AssertHonest(b);
    }

    [TestMethod] // R-05.10
    public async Task BrightnessComesBackAlsoWhenItWasLowered()
    {
        await using var b = await Bench.StartAsync();
        await b.Set(Preset, M.Normal);
        await b.Set(Brightness, 50);
        var r = await b.Set(Preset, M.Warm);
        Assert.AreEqual(50, b.Monitor.Get(0x10));
        Assert.AreEqual(0, r.SideEffects.Single().Observed);
    }

    [TestMethod] // R-05.11, R-08.1
    public async Task KeepOffLeavesTheJumpAndUndoRemovesIt()
    {
        await using var b = await Bench.StartAsync();
        b.Keep = false;
        var r = await b.Set(Preset, M.Normal);
        Assert.AreEqual(90, b.Monitor.Get(0x10));
        Assert.AreEqual(new SideEffect(Brightness, 0, 90, 90), r.SideEffects.Single());
        Assert.IsTrue(await b.Undo.UndoAsync());
        Assert.AreEqual((M.Warm, 0), (b.Monitor.Get(0x14), b.Monitor.Get(0x10)));
        Assert.IsNull(b.Undo.Next);
    }

    [TestMethod] // R-05.12
    public async Task RememberedBrightnessSurvivesARestart()
    {
        var monitor = new M();
        var memory = new DisplayMemory();
        await using (var first = await Bench.StartAsync(monitor, memory)) await first.Set(Game, M.Fps);
        await using var b = await Bench.StartAsync(monitor, memory);
        Assert.AreEqual(100, b.Shown(Brightness));
        await b.Set(Game, M.Off);
        Assert.AreEqual(0, b.Monitor.Get(0x10));
    }

    [TestMethod] // R-05.13
    public async Task UnknownBrightnessIsNotInvented()
    {
        var monitor = new M();
        monitor.Buttons(0xDC, M.Fps);
        await using var b = await Bench.StartAsync(monitor);
        Assert.IsNull(b.Service.State.OwnBrightness);
        var r = await b.Set(Game, M.Off);
        Assert.AreEqual(100, b.Monitor.Get(0x10));
        Assert.IsEmpty(r.SideEffects);
        Assert.HasCount(1, b.Monitor.Writes);
    }

    [TestMethod] // R-05.14
    public async Task ButtonsOnTheMonitorCauseNoWrites()
    {
        await using var b = await Bench.StartAsync();
        b.Monitor.Buttons(0x14, M.Normal);
        await b.Service.RefreshAsync();
        Assert.AreEqual((M.Normal, 90), (b.Shown(Preset)!.Value, b.Shown(Brightness)!.Value));
        Assert.AreEqual(90, b.Service.State.OwnBrightness);
        Assert.IsEmpty(b.Monitor.Writes);
    }

    [TestMethod] // R-05.15
    public async Task FailedPutBackIsReported()
    {
        await using var b = await Bench.StartAsync();
        await b.Set(Brightness, 30);
        b.Monitor.Refuse.Add(0x10);
        var r = await b.Set(Preset, M.Normal);
        Assert.AreEqual((ChangeOutcome.Applied, Brightness), (r.Outcome, r.Failed));
        Assert.AreEqual(new SideEffect(Brightness, 30, 90, 90), r.SideEffects.Single());
        Assert.AreEqual(90, b.Shown(Brightness));
    }

    [TestMethod] // R-02.3, R-03.2, R-08.6
    public async Task ColorLevelSwitchesToCustomAndUndoReturns()
    {
        await using var b = await Bench.StartAsync();
        var r = await b.Set(R, 45);
        Assert.AreEqual((45, M.Custom, 0), (b.Monitor.Get(0x16), b.Monitor.Get(0x14), b.Monitor.Get(0x10)));
        Assert.AreEqual(M.Warm, b.Service.State.CustomBase);
        Assert.AreEqual(new SideEffect(Preset, M.Warm, M.Custom, M.Custom), r.SideEffects.Single(e => e.Control == Preset));
        Assert.IsTrue(await b.Undo.UndoAsync());
        Assert.AreEqual((50, M.Warm, 0), (b.Monitor.Get(0x16), b.Monitor.Get(0x14), b.Monitor.Get(0x10)));
        Assert.IsNull(b.Service.State.CustomBase);
    }

    [TestMethod] // R-07.1, D6
    public async Task LocksNameTheCauseAndAWayOutThatWorks()
    {
        await using var b = await Bench.StartAsync();
        await b.Set(Preset, M.Srgb);
        Assert.AreEqual(new LockInfo(Preset, M.Srgb, Preset, M.Warm), b.Service.GetLock(Brightness));
        await b.Set(Game, M.Gamer1);
        Assert.AreEqual(new LockInfo(Preset, M.Srgb, Game, M.Off), b.Service.GetLock(Brightness));
        Assert.AreEqual(new LockInfo(Game, M.Gamer1, Game, M.Off), b.Service.GetLock(Preset));
        Assert.IsNull(b.Service.GetLock(Contrast));
        AssertHonest(b);
    }

    [TestMethod] // R-17.3, R-08.8
    [DataRow(Contrast, 0x12, 60)]
    [DataRow(Preset, 0x14, M.Normal)]
    [DataRow(Game, 0xDC, M.Fps)]
    [DataRow(R, 0x16, 40)]
    public async Task RejectedValueKeepsTheOldOne(ControlId id, int code, int value)
    {
        await using var b = await Bench.StartAsync();
        int old = b.Monitor.Get((byte)code);
        b.Monitor.Refuse.Add((byte)code);
        var r = await b.Set(id, value);
        Assert.AreEqual((ChangeOutcome.Rejected, id), (r.Outcome, r.Failed));
        Assert.AreEqual(old, b.Shown(id));
        Assert.IsNull(b.Undo.Next);
        Assert.AreEqual(ConnectionState.Ready, b.Service.State.Connection);
        Assert.HasCount(3, b.Monitor.Writes);
    }

    [TestMethod] // R-17.4
    public async Task AdjustedValueIsShownAsRead()
    {
        await using var b = await Bench.StartAsync();
        b.Monitor.Instead[0x12] = 64;
        var r = await b.Set(Contrast, 60);
        Assert.AreEqual((ChangeOutcome.Adjusted, 64), (r.Outcome, b.Shown(Contrast)!.Value));
        Assert.IsNotNull(r.Record);
    }

    [TestMethod]
    public async Task LostWritesAreRepeated()
    {
        await using var b = await Bench.StartAsync();
        b.Monitor.LoseEveryFifthWrite = true;
        for (int v = 1; v <= 30; v++) Assert.AreEqual(ChangeOutcome.Applied, (await b.Set(Contrast, v)).Outcome);
    }

    [TestMethod] // R-01.6
    public async Task SameValueWritesNothing()
    {
        await using var b = await Bench.StartAsync();
        Assert.AreEqual(ChangeOutcome.Unchanged, (await b.Set(Contrast, 50)).Outcome);
        Assert.IsEmpty(b.Monitor.Writes);
        Assert.IsNull(b.Undo.Next);
    }

    [TestMethod]
    [DataRow(Contrast, 101)]
    [DataRow(Contrast, -1)]
    [DataRow(Preset, 2)]
    [DataRow(Game, 99)]
    [DataRow(Input, 0x11)]
    [DataRow(Reset, 1)]
    [DataRow(Overdrive, 1)]
    public async Task ValuesOutsideTheListAreNeverSent(ControlId id, int value)
    {
        await using var b = await Bench.StartAsync();
        Assert.AreEqual(ChangeOutcome.Rejected, (await b.Set(id, value)).Outcome);
        Assert.IsEmpty(b.Monitor.Writes);
    }

    [TestMethod] // R-01.2, R-08.4
    public async Task DragEndsAtTheLastValueAndIsOneUndoStep()
    {
        await using var b = await Bench.StartAsync();
        await b.Set(Brightness, 5);
        for (int v = 6; v <= 79; v++) b.Service.Preview(Brightness, v);
        await b.Set(Brightness, 80);
        Assert.AreEqual(80, b.Monitor.Get(0x10));
        Assert.AreEqual((0x10, 80), b.Monitor.Writes[^1]);
        CollectionAssert.AreEqual(b.Monitor.Writes.Select(w => w.Value).Order().ToList(), b.Monitor.Writes.Select(w => w.Value).ToList());
        await b.Undo.UndoAsync();
        Assert.AreEqual(5, b.Monitor.Get(0x10));
    }

    [TestMethod]
    public async Task DragBackToTheStartAddsNoUndoStep()
    {
        await using var b = await Bench.StartAsync();
        b.Service.Preview(Contrast, 70);
        var r = await b.Set(Contrast, 50);
        Assert.AreEqual(50, b.Monitor.Get(0x12));
        Assert.IsNull(r.Record);
    }

    [TestMethod]
    public async Task DragOnAFixedControlWritesNothing()
    {
        await using var b = await Bench.StartAsync();
        b.Monitor.Buttons(0xDC, M.Fps); // the app has not noticed yet
        b.Clock.Advance(TimeSpan.FromSeconds(3));
        b.Service.Preview(Brightness, 40);
        Assert.AreEqual(ChangeOutcome.Fixed, (await b.Set(Brightness, 41)).Outcome);
        Assert.AreEqual(M.Fps, b.Monitor.Get(0xDC));
        AssertHonest(b);
    }

    [TestMethod] // R-20.3, R-20.4
    public async Task ResetReadsEverythingAgain()
    {
        await using var b = await Bench.StartAsync();
        await b.Set(Contrast, 70);
        Assert.AreEqual(ChangeOutcome.Applied, (await b.Service.ResetMonitorAsync()).Outcome);
        Assert.AreEqual((50, 90), (b.Shown(Contrast)!.Value, b.Service.State.OwnBrightness!.Value));
    }
}
