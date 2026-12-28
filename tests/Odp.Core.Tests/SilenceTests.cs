using static Odp.Core.ControlId;
using M = Odp.Core.Tests.FakeMonitor;

namespace Odp.Core.Tests;

[TestClass]
public sealed class SilenceTests
{
    [TestMethod] // R-17.6, R-17.7
    public async Task NeverReadMeansNoValue()
    {
        await using var b = await Bench.StartAsync(new M { Dead = true });
        Assert.AreEqual(ConnectionState.NotResponding, b.Service.State.Connection);
        Assert.IsNull(b.Shown(Brightness));
        Assert.AreEqual(ReadingState.Unknown, b.Service.State[Contrast].State);
    }

    [TestMethod] // R-17.8
    public async Task ValuesBecomeLastKnownAndReturn()
    {
        await using var b = await Bench.StartAsync();
        b.Monitor.Dead = true;
        Assert.AreEqual(ChangeOutcome.NotResponding, (await b.Set(Contrast, 60)).Outcome);
        Assert.AreEqual(new Reading(50, 100, ReadingState.LastKnown), b.Service.State[Contrast]);
        Assert.IsFalse(await b.Service.RefreshAsync());
        b.Monitor.Dead = false;
        Assert.IsTrue(await b.Service.RefreshAsync());
        Assert.AreEqual(ReadingState.Live, b.Service.State[Contrast].State);
    }

    [TestMethod] // 03, 5.8
    public async Task OneSilentControlDoesNotStopTheRest()
    {
        await using var b = await Bench.StartAsync();
        b.Monitor.Unreadable.Add(0x87);
        Assert.AreEqual(ConnectionState.Ready, b.Service.State.Connection);
        await b.Service.RefreshAsync();
        Assert.AreEqual(ReadingState.LastKnown, b.Service.State[Sharpness].State);
        Assert.AreEqual(ChangeOutcome.Applied, (await b.Set(Contrast, 60)).Outcome);
    }

    /// <summary>R-16.12, D15: silence before every single call of a profile, a change and an undo.</summary>
    [TestMethod]
    public async Task SilenceAtEveryStepLosesNothing()
    {
        int partial = 0;
        for (int kind = 0; kind < 3; kind++)
            for (int calls = 0; calls < 60; calls++)
            {
                await using var b = await Bench.StartAsync();
                await b.Set(Brightness, 20);
                if (kind == 2) await b.Set(Preset, M.Normal);
                b.Monitor.DieAfterCalls = calls;
                var profile = Bench.P((Preset, M.Cool), (Contrast, 70), (Game, M.Gamer1), (Brightness, 60));
                var r = kind switch
                {
                    0 => await b.Use(profile),
                    1 => await b.Set(Preset, M.Cool),
                    _ => await b.Undo.UndoAsync() ? ChangeResult.Of(ChangeOutcome.Applied) : ChangeResult.Of(ChangeOutcome.NotResponding),
                };
                b.Monitor.Dead = false;
                b.Monitor.DieAfterCalls = null;
                string at = $"kind {kind}, silent after {calls} calls";
                Assert.IsTrue(await b.Service.RefreshAsync(), at);
                if (r.Outcome == ChangeOutcome.NotResponding)
                {
                    Assert.AreEqual(20, b.Service.State.OwnBrightness, at);
                    if (kind == 2) Assert.IsTrue(await b.Undo.UndoAsync(), at);
                    else if (r.Record is not null) { partial++; Assert.IsTrue(await b.Undo.UndoAsync(), at); }
                    Assert.AreEqual((M.Warm, 20, 50, 0), (b.Monitor.Get(0x14), b.Monitor.Get(0x10), b.Monitor.Get(0x12), b.Monitor.Get(0xDC)), at);
                    Assert.AreEqual(20, b.Service.State.OwnBrightness, at);
                    Assert.IsFalse(b.Memory.Interrupted, at);
                }
                Assert.IsEmpty(b.Monitor.WritesToFixed, at);
            }
        Assert.IsGreaterThan(20, partial);
    }

    [TestMethod] // R-17.5
    public async Task HangingCallEndsTheWaitAndBlocksNothing()
    {
        await using var b = await Bench.StartAsync();
        bool lost = false;
        b.Service.ConnectionLost += () => lost = true;
        var entered = new TaskCompletionSource();
        b.Monitor.OnCall = () => entered.TrySetResult();
        b.Monitor.Hang = true;
        var first = b.Service.ChangeAsync(Contrast, 60);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var second = b.Service.ChangeAsync(Volume, 10);
        await Task.Delay(50);
        b.Clock.Advance(Timing.NativeCallLimit + TimeSpan.FromMilliseconds(1));
        Assert.AreEqual(ChangeOutcome.NotResponding, (await first.WaitAsync(TimeSpan.FromSeconds(5))).Outcome);
        Assert.AreEqual(ChangeOutcome.NotResponding, (await second.WaitAsync(TimeSpan.FromSeconds(5))).Outcome);
        Assert.AreEqual(ConnectionState.NotResponding, b.Service.State.Connection);
        b.Monitor.Hang = false;
        await Until(() => lost && b.Monitor.Disposed);
        Assert.AreEqual(50, b.Monitor.Get(0x12));
    }

    [TestMethod] // R-17.1, R-17.2
    public async Task SlowMonitorShowsWaitingOnlyAfterOneSecond()
    {
        await using var b = await Bench.StartAsync();
        var slow = new List<ControlId?>();
        b.Service.StateChanged += s => { if (slow.LastOrDefault() != s.Slow) slow.Add(s.Slow); };
        await b.Set(Contrast, 60);
        Assert.IsEmpty(slow);
        b.Monitor.OnCall = () => b.Clock.Advance(TimeSpan.FromMilliseconds(1200));
        Assert.AreEqual(ChangeOutcome.Applied, (await b.Set(Contrast, 61)).Outcome);
        Assert.AreEqual(Contrast, slow[0]);
        Assert.IsNull(b.Service.State.Slow);
    }

    [TestMethod] // R-10.3 to R-10.6
    public async Task InputReturnsAfterTheWait()
    {
        await using var b = await Bench.StartAsync();
        long start = b.Clock.GetTimestamp();
        Assert.AreEqual(InputReturn.Returned, await b.Service.SwitchInputAsync(0x11, TimeSpan.FromSeconds(15)));
        Assert.IsGreaterThanOrEqualTo(15, b.Clock.GetElapsedTime(start).TotalSeconds);
        CollectionAssert.AreEqual(new (byte, int)[] { (0x60, 0x11), (0x60, 0x0F) }, b.Monitor.Writes);
        Assert.AreEqual(InputReturn.Stayed, await b.Service.SwitchInputAsync(0x12, null));
        Assert.HasCount(3, b.Monitor.Writes);
        b.Monitor.Buttons(0x60, 0x0F);
        b.Monitor.Refuse.Add(0x60);
        Assert.AreEqual(InputReturn.Rejected, await b.Service.SwitchInputAsync(0x11, TimeSpan.FromSeconds(15)));
        Assert.HasCount(4, b.Monitor.Writes);
    }

    [TestMethod] // Found on the real display: asking again every 2 seconds made the screen go black repeatedly
    public async Task TheInputIsAskedToReturnOnlyOnce()
    {
        await using var b = await Bench.StartAsync(new() { SilentReadsAfterInput = 11 });
        Assert.AreEqual(InputReturn.Returned, await b.Service.SwitchInputAsync(0x11, TimeSpan.FromSeconds(15)));
        CollectionAssert.AreEqual(new (byte, int)[] { (0x60, 0x11), (0x60, 0x0F) }, b.Monitor.Writes);
        Assert.AreEqual(ConnectionState.Ready, b.Service.State.Connection);
    }

    [TestMethod]
    public async Task NothingIsSentWhenTheInputIsAlreadyBack()
    {
        await using var b = await Bench.StartAsync();
        int calls = 0;
        b.Monitor.OnCall = () => { if (++calls == 4) b.Monitor.Buttons(0x60, 0x0F); }; // first call after the wait
        Assert.AreEqual(InputReturn.Returned, await b.Service.SwitchInputAsync(0x11, TimeSpan.FromSeconds(15)));
        CollectionAssert.AreEqual(new (byte, int)[] { (0x60, 0x11) }, b.Monitor.Writes);
    }

    [TestMethod]
    public async Task InputReturnGivesUpHonestly()
    {
        await using var b = await Bench.StartAsync();
        int calls = 0;
        b.Monitor.OnCall = () => { if (++calls == 3) b.Monitor.Dead = true; }; // silent once the input has changed
        Assert.AreEqual(InputReturn.NoAnswer, await b.Service.SwitchInputAsync(0x11, TimeSpan.FromSeconds(15)));
        Assert.AreEqual(ConnectionState.NotResponding, b.Service.State.Connection);
    }

    static async Task Until(Func<bool> done)
    {
        for (int i = 0; i < 100 && !done(); i++) await Task.Delay(20);
        Assert.IsTrue(done());
    }
}
