using Microsoft.Extensions.Time.Testing;
using static Odp.Core.ControlId;
using M = Odp.Core.Tests.FakeMonitor;

namespace Odp.Core.Tests;

/// <summary>The whole panel with a fake monitor, a fake Windows and a real folder.</summary>
sealed class PanelBench : IAsyncDisposable
{
    public static readonly RawDisplay Aoc = new(@"\\?\DISPLAY#AOC2402#5&1&0&UID1#{x}", "AOC2402", "24G2W1G4", @"\\.\DISPLAY1", "0:1:0", OutputKind.External, "DisplayPort", "AMD Radeon RX 6700 XT", true, 1, true);
    public static readonly RawDisplay Parsec = new(@"\\?\DISPLAY#PSCCDD0#1&2&3&UID9#{x}", "PSCCDD0", "ParsecVDA", @"\\.\DISPLAY9", "0:9:0", OutputKind.Virtual, "virtual or wireless", "Parsec Virtual Display Adapter", false, 1, true);

    public FakeTimeProvider Clock { get; } = new();
    public M Monitor { get; set; } = new();
    public FakeWindows Windows { get; } = new();
    public List<RawDisplay> Displays { get; } = [Aoc, Parsec];
    public List<string> Said { get; } = [];
    public string Folder { get; }
    public bool GuardReady = true;
    public int GuardsEnded;
    public Panel Panel { get; private set; }
    readonly bool _ownsFolder;

    sealed class Guard(PanelBench b) : IDisposable { public void Dispose() => b.GuardsEnded++; }

    public PanelBench(string? folder = null)
    {
        _ownsFolder = folder is null;
        Folder = folder ?? Directory.CreateTempSubdirectory("odp-test").FullName;
        Panel = new(new(Folder, Clock, a => { lock (Said) a(); }, Windows,
            () => Task.FromResult(DisplayMatcher.Classify(Displays, false)), _ => Monitor,
            (_, _) => GuardReady ? new Guard(this) : null, "0.1.0", "10.0.26300", t => Clock.Advance(t),
            (t, _) => { Clock.Advance(t); return Task.CompletedTask; }));
        Panel.Announced += Said.Add;
    }

    public static async Task<PanelBench> StartAsync(string? folder = null)
    {
        var b = new PanelBench(folder);
        await b.Panel.StartAsync();
        await b.Settled(() => b.Panel.Mode is not null);
        return b;
    }

    public async Task Settled(Func<bool> done)
    {
        for (int i = 0; i < 250 && !done(); i++) await Task.Delay(10);
        Assert.IsTrue(done());
    }

    public async ValueTask DisposeAsync()
    {
        await Panel.DisposeAsync();
        if (_ownsFolder) Directory.Delete(Folder, true);
    }
}

[TestClass]
public sealed class PanelTests
{
    [TestMethod] // 02, 9.2
    [DataRow(Preset, M.Normal, "The monitor changed brightness to 90. It was set back to 20.")]
    [DataRow(Preset, M.Srgb, "sRGB set brightness to 90 and holds it there. Yours (20) comes back when you leave sRGB.")]
    [DataRow(Game, M.Fps, "FPS mode set brightness to 100 and holds it there. Yours (20) comes back when you turn it off.")]
    [DataRow(Game, M.Gamer1, "The monitor changed brightness to 100. It was set back to 20.")]
    [DataRow(R, 40, "Color warmth is now Custom, based on Warm.")]
    [DataRow(Contrast, 60, null)]
    public async Task NotesUseTheRealNumbers(ControlId id, int value, string? expected)
    {
        await using var b = await PanelBench.StartAsync();
        await b.Panel.ChangeAsync(Brightness, 20);
        await b.Panel.ChangeAsync(id, value);
        Assert.AreEqual(expected, b.Panel.Note?.Text);
        if (expected is not null) CollectionAssert.Contains(b.Panel.Note!.Actions, NoteAction.Undo);
        await b.Panel.UndoAsync();
        Assert.AreEqual((20, M.Warm, 0), (b.Monitor.Get(0x10), b.Monitor.Get(0x14), b.Monitor.Get(0xDC)));
        Assert.IsNull(b.Panel.Note);
    }

    [TestMethod]
    public async Task LeavingAModeSaysBrightnessIsBack()
    {
        await using var b = await PanelBench.StartAsync();
        await b.Panel.ChangeAsync(Game, M.Racing);
        Assert.AreEqual("Contrast is fixed while Racing mode is on.", Texts.LockReason(b.Panel.Table!, Contrast, b.Panel.LockOf(Contrast)!, 50));
        Assert.AreEqual("Color is fixed while Racing mode is on.", Texts.LockReason(b.Panel.Table!, Preset, b.Panel.LockOf(Preset)!, 5));
        await b.Panel.LeaveLockAsync(Contrast);
        Assert.AreEqual((Contrast, "Brightness is back to 0."), (b.Panel.Note!.Row!.Value, b.Panel.Note.Text));
        b.Panel.SetKeepBrightness(false);
        await b.Panel.ChangeAsync(Preset, M.Cool);
        Assert.AreEqual("Brightness also changed: 0 to 90.", b.Panel.Note.Text);
    }

    [TestMethod] // R-17.3, MSG-01, MSG-02
    public async Task ProblemsAreNamed()
    {
        await using var b = await PanelBench.StartAsync();
        b.Monitor.Refuse.Add(0x14);
        await b.Panel.ChangeAsync(Preset, M.Cool);
        Assert.AreEqual("The monitor didn’t accept Cool. Color warmth is still Warm.", b.Panel.Note!.Text);
        b.Monitor.Refuse.Clear();
        await b.Panel.RunAsync(NoteAction.TryAgain);
        Assert.AreEqual(M.Cool, b.Monitor.Get(0x14));
        b.Monitor.Refuse.Add(0x10);
        await b.Panel.ChangeAsync(Preset, M.Normal);
        Assert.AreEqual("The monitor changed brightness to 90. It could not be set back to 0.", b.Panel.Note.Text);
        b.Monitor.Refuse.Clear();
        await b.Panel.RunAsync(NoteAction.TryAgain);
        Assert.AreEqual((M.Normal, 0), (b.Monitor.Get(0x14), b.Monitor.Get(0x10)));
        b.Monitor.Instead[0x12] = 64;
        await b.Panel.ChangeAsync(Contrast, 60);
        Assert.AreEqual("The monitor chose 64 instead of 60.", b.Panel.Note.Text);
        b.Monitor.Refuse.Add(0x12);
        await b.Panel.UndoAsync();
        Assert.AreEqual("The monitor didn’t accept the undo. Contrast is still 64.", b.Panel.Note.Text);
        Assert.IsTrue(b.Panel.CanUndo);
    }

    [TestMethod] // R-02.3
    public async Task ReturnToBaseLeavesCustom()
    {
        await using var b = await PanelBench.StartAsync();
        await b.Panel.ChangeAsync(R, 45);
        Assert.AreEqual("Custom (based on Warm)", Texts.Custom(b.Panel.Table!, b.Panel.State.CustomBase));
        await b.Panel.RunAsync(NoteAction.ReturnToBase);
        Assert.AreEqual(M.Warm, b.Monitor.Get(0x14));
    }

    [TestMethod] // R-08.9, R-16.10, R-09.12
    public async Task SilenceBlocksOnlyWhatNeedsTheMonitor()
    {
        await using var b = await PanelBench.StartAsync();
        await b.Panel.ChangeAsync(Contrast, 60);
        b.Monitor.Dead = true;
        await b.Panel.ChangeAsync(Contrast, 70);
        Assert.AreEqual((false, "Undo needs the monitor"), (b.Panel.CanUndo, b.Panel.UndoText));
        Assert.IsFalse(b.Panel.CanUse(b.Panel.Profiles.Profiles[0]));
        Assert.IsNull(b.Panel.SaveProfile("Evening"));
        Assert.AreEqual((true, "Undo save Evening"), (b.Panel.CanUndo, b.Panel.UndoText));
        await b.Panel.TryModeAsync(Refresh, FakeWindows.Best with { Hertz = 120 });
        Assert.IsNotNull(b.Panel.Modes.Running);
        await b.Panel.Modes.KeepAsync();
        Assert.IsTrue(b.Panel.CanUndo);
        Assert.IsFalse(await b.Panel.CheckAsync());
        b.Monitor.Dead = false;
        Assert.IsTrue(await b.Panel.CheckAsync());
        Assert.IsTrue(b.Panel.Ready);
    }

    [TestMethod] // The slider sends live values first, then the final one
    [DataRow(Brightness, 0x10)]
    [DataRow(Contrast, 0x12)]
    [DataRow(R, 0x16)]
    public async Task DraggingIsOneStepWithItsSideEffects(ControlId id, int code)
    {
        await using var b = await PanelBench.StartAsync();
        int old = b.Monitor.Get((byte)code);
        foreach (int start in new[] { 10, 40 }) // for red, the second drag starts in Custom
        {
            for (int v = start; v < start + 5; v++) b.Panel.Preview(id, v);
            await b.Panel.ChangeAsync(id, start + 5);
            Assert.AreEqual(start + 5, b.Monitor.Get((byte)code));
            if (id == R)
            {
                Assert.AreEqual((M.Custom, 0), (b.Monitor.Get(0x14), b.Monitor.Get(0x10)));
                Assert.AreEqual(M.Custom, b.Panel.State[Preset].Value);
                if (start == 10) Assert.AreEqual("Color warmth is now Custom, based on Warm.", b.Panel.Note?.Text);
            }
            b.Clock.Advance(TimeSpan.FromSeconds(3));
        }
        await b.Panel.UndoAsync();
        Assert.AreEqual(15, b.Monitor.Get((byte)code));
        await b.Panel.UndoAsync();
        Assert.AreEqual((old, M.Warm, 0), (b.Monitor.Get((byte)code), b.Monitor.Get(0x14), b.Monitor.Get(0x10)));
        Assert.IsNull(b.Panel.Undo.Next);
    }

    [TestMethod] // Undo pressed before the monitor has finished the change
    public async Task UndoRevertsTheClickJustMade()
    {
        await using var b = await PanelBench.StartAsync();
        await b.Panel.ChangeAsync(Brightness, 20);
        b.Clock.Advance(TimeSpan.FromSeconds(3));
        var change = b.Panel.ChangeAsync(Preset, M.Srgb);
        await b.Panel.UndoAsync();
        await change;
        Assert.AreEqual((M.Warm, 20), (b.Monitor.Get(0x14), b.Monitor.Get(0x10)));
        await b.Panel.UndoAsync();
        Assert.AreEqual(0, b.Monitor.Get(0x10));
        Assert.IsNull(b.Panel.Undo.Next);
    }

    [TestMethod] // A click right after the window opens does not wait for a full reading
    public async Task RefreshMakesWayForTheUser()
    {
        await using var b = await PanelBench.StartAsync();
        await b.Settled(() => b.Panel.Display.Memory.Capabilities is not null);
        int reads = 0;
        b.Monitor.OnCall = () => { Interlocked.Increment(ref reads); Thread.Sleep(20); };
        var refresh = b.Panel.Monitor.RefreshAsync();
        await b.Settled(() => reads > 0);
        var change = b.Panel.ChangeAsync(Contrast, 60);
        Assert.IsTrue(await refresh);
        Assert.IsLessThan(6, reads);
        await change;
        Assert.AreEqual(60, b.Monitor.Get(0x12));
    }

    [TestMethod] // Found on the real display: the click that brings the window back also leaves sRGB
    [DataRow(Preset, M.Srgb, 90)]
    [DataRow(Game, M.Fps, 100)]
    public async Task ARefreshCutShortDoesNotForgetTheUsersBrightness(ControlId mode, int value, int held)
    {
        await using var b = await PanelBench.StartAsync();
        await b.Settled(() => b.Panel.Display.Memory.Capabilities is not null);
        await b.Panel.ChangeAsync(Brightness, 20);
        await b.Panel.ChangeAsync(mode, value);
        Assert.AreEqual(held, b.Monitor.Get(0x10));
        using var clicked = new ManualResetEventSlim();
        int reads = 0;
        b.Monitor.OnCall = () => { if (Interlocked.Increment(ref reads) == 1) clicked.Wait(5000); };
        var refresh = b.Panel.Monitor.RefreshAsync();
        await b.Settled(() => reads > 0);
        var leave = b.Panel.LeaveLockAsync(Brightness);
        clicked.Set();
        await refresh;
        await leave;
        Assert.AreEqual((M.Warm, 0, 20), (b.Monitor.Get(0x14), b.Monitor.Get(0xDC), b.Monitor.Get(0x10)));
        Assert.AreEqual(20, b.Panel.State.OwnBrightness);
    }

    [TestMethod] // Quick clicks used to queue up, each taking more than a second
    public async Task OnlyOneColorOrGameChangeRunsAtATime()
    {
        await using var b = await PanelBench.StartAsync();
        await b.Panel.ChangeAsync(Brightness, 20);
        b.Clock.Advance(TimeSpan.FromSeconds(3));
        var said = new List<string>();
        b.Panel.Announced += said.Add;
        using var clicked = new ManualResetEventSlim();
        b.Monitor.OnCall = () => clicked.Wait(5000);
        var first = b.Panel.ChangeAsync(Preset, M.Cool);
        Assert.IsTrue(b.Panel.IsSwitching);
        Assert.AreEqual(Preset, b.Panel.SwitchingRow);
        Task[] refused = [b.Panel.ChangeAsync(Preset, M.Srgb), b.Panel.ChangeAsync(Game, M.Fps), b.Panel.UseProfileAsync(b.Panel.Profiles.Profiles[0])];
        Assert.IsTrue(refused.All(t => t.IsCompleted));
        Assert.AreEqual(3, said.Count(s => s == Texts.StillChanging));
        var slider = b.Panel.ChangeAsync(Brightness, 35); // sliders are quick and still count
        clicked.Set();
        await first;
        await slider;
        Assert.IsFalse(b.Panel.IsSwitching);
        Assert.AreEqual((M.Cool, 0, 35), (b.Monitor.Get(0x14), b.Monitor.Get(0xDC), b.Monitor.Get(0x10)));
        await b.Panel.ChangeAsync(Preset, M.Normal); // free again
        Assert.AreEqual(M.Normal, b.Monitor.Get(0x14));
        clicked.Reset();
        var undo = b.Panel.UndoAsync();
        Assert.IsTrue(b.Panel.IsSwitching);
        clicked.Set();
        await undo;
        Assert.AreEqual((M.Cool, false), (b.Monitor.Get(0x14), b.Panel.IsSwitching));
    }

    [TestMethod]
    public async Task ASilentMonitorDoesNotLeaveChoicesBlocked()
    {
        await using var b = await PanelBench.StartAsync();
        b.Monitor.Dead = true;
        await b.Panel.ChangeAsync(Preset, M.Cool);
        Assert.IsFalse(b.Panel.IsSwitching);
        Assert.IsNull(b.Panel.SwitchingRow);
    }

    [TestMethod] // R-16.1 to R-16.3, R-16.9
    public async Task ProfilesAreSavedUsedAndDeleted()
    {
        await using var b = await PanelBench.StartAsync();
        CollectionAssert.AreEqual(new[] { "Day", "Night reading", "Fast games" }, b.Panel.Profiles.Profiles.Select(p => p.Name).ToList());
        Assert.AreEqual("Game mode Off · Color warmth Normal · Brightness 60 · Contrast 50", Texts.Describe(b.Panel.Table, b.Panel.Profiles.Profiles[0]));
        await b.Panel.UseProfileAsync(b.Panel.Profiles.Profiles[0]);
        Assert.AreEqual("Day is on. Changed: Color warmth Normal, Brightness 60.", b.Panel.Note!.Text);
        await b.Panel.UseProfileAsync(b.Panel.Profiles.Profiles[0]);
        Assert.AreEqual("Day already matches your settings.", b.Panel.Note.Text);
        Assert.AreEqual("Type a profile name first.", b.Panel.SaveProfile("   "));
        Assert.AreEqual("You already have a profile called day.", b.Panel.SaveProfile("day"));
        await b.Panel.ChangeAsync(R, 45);
        await b.Panel.ChangeAsync(Game, M.Fps);
        Assert.IsNull(b.Panel.SaveProfile(" a<b> & c "));
        var saved = b.Panel.Profiles.Profiles[^1];
        Assert.AreEqual(("a<b> & c", M.Normal, 60, 45), (saved.Name, saved.Base!.Value, saved.Values[Brightness], saved.Values[R]));
        b.Panel.DeleteProfile(b.Panel.Profiles.Profiles[1]);
        Assert.HasCount(3, b.Panel.Profiles.Profiles);
        await b.Panel.UndoAsync();
        Assert.AreEqual("Night reading", b.Panel.Profiles.Profiles[1].Name);
    }

    [TestMethod] // R-16.1, R-21.2, R-05.12, and deleted samples stay deleted
    public async Task EverythingSurvivesARestart()
    {
        string folder = Directory.CreateTempSubdirectory("odp-test").FullName;
        try
        {
            var monitor = new M();
            await using (var b = new PanelBench(folder) { Monitor = monitor })
            {
                await b.Panel.StartAsync();
                await b.Settled(() => b.Panel.Profiles.Profiles.Count == 3);
                b.Panel.DeleteProfile(b.Panel.Profiles.Profiles[0]);
                b.Panel.SetKeepBrightness(false);
                b.Panel.SetConfirmSeconds(60);
                await b.Panel.ChangeAsync(Brightness, 12);
                await b.Panel.ChangeAsync(Game, M.Fps);
            }
            await using var again = new PanelBench(folder) { Monitor = monitor };
            await again.Panel.StartAsync();
            await again.Settled(() => again.Panel.Mode is not null);
            Assert.HasCount(2, again.Panel.Profiles.Profiles);
            Assert.AreEqual((false, 60), (again.Panel.Settings.KeepBrightness, again.Panel.Settings.ConfirmSeconds));
            Assert.AreEqual("Nothing to undo", again.Panel.UndoText);
            await again.Panel.ChangeAsync(Game, M.Off);
            Assert.AreEqual(12, monitor.Get(0x10));
        }
        finally { Directory.Delete(folder, true); }
    }

    [TestMethod] // R-16.11, R-21.8
    [DataRow("{ broken")]
    [DataRow("{\"format\":1,\"data\":{\"keepBrightness\":\"yes\"}}")]
    [DataRow("")]
    public async Task DamagedFilesAreKeptAndReported(string content)
    {
        string folder = Directory.CreateTempSubdirectory("odp-test").FullName;
        try
        {
            File.WriteAllText(Path.Combine(folder, "settings.json"), content);
            File.WriteAllText(Path.Combine(folder, "profiles.json"), content);
            await using (var b = new PanelBench(folder))
            {
                Assert.IsTrue(b.Panel.SettingsDamaged && b.Panel.ProfilesDamaged);
                Assert.IsTrue(b.Panel.Settings.KeepBrightness);
                b.Panel.SetConfirmSeconds(30);
            }
            var kept = Directory.GetFiles(folder, "settings.json.bad-*");
            Assert.AreEqual(content, File.ReadAllText(kept.Single()));
        }
        finally { Directory.Delete(folder, true); }
    }

    [TestMethod]
    public async Task NewerFilesAreNotOverwritten()
    {
        string folder = Directory.CreateTempSubdirectory("odp-test").FullName;
        try
        {
            string path = Path.Combine(folder, "settings.json"), content = "{\"format\":2,\"data\":{}}";
            File.WriteAllText(path, content);
            await using (var b = new PanelBench(folder)) b.Panel.SetConfirmSeconds(30);
            Assert.AreEqual(content, File.ReadAllText(path));
        }
        finally { Directory.Delete(folder, true); }
    }

    [TestMethod] // R-09.2 to R-09.5, R-09.9
    public async Task ModeIsKeptOrGoesBack()
    {
        await using var b = await PanelBench.StartAsync();
        var slower = FakeWindows.Best with { Hertz = 120 };
        await b.Panel.TryModeAsync(Refresh, slower);
        Assert.AreEqual((slower, FakeWindows.Best), (b.Windows.Now, b.Windows.Saved));
        b.Clock.Advance(TimeSpan.FromSeconds(14.9));
        Assert.AreEqual(slower, b.Windows.Now);
        b.Clock.Advance(TimeSpan.FromSeconds(0.2));
        await b.Settled(() => b.Panel.Modes.Running is null);
        Assert.AreEqual(FakeWindows.Best, b.Windows.Now);
        Assert.IsNull(b.Panel.Undo.Next);
        Assert.AreEqual("Refresh rate went back to 144 Hz.", b.Said[^1]);

        await b.Panel.TryModeAsync(Refresh, slower);
        await b.Panel.Modes.GoBackAsync();
        Assert.AreEqual(FakeWindows.Best, b.Windows.Now);

        await b.Panel.TryModeAsync(Refresh, slower);
        await b.Panel.Modes.KeepAsync();
        Assert.AreEqual(slower, b.Windows.Saved);
        Assert.AreEqual(3, b.GuardsEnded);
        await b.Panel.UndoAsync();
        Assert.AreEqual(FakeWindows.Best, b.Windows.Saved);
    }

    [TestMethod] // R-06.8, R-09.8, R-21.4
    public async Task ModeProblemsAndSideEffects()
    {
        await using var b = await PanelBench.StartAsync();
        b.Panel.SetConfirmSeconds(60);
        await b.Panel.TryModeAsync(Res, ModeChangeService.WithSize(b.Panel.AllModes, b.Panel.Mode!, 1600, 900)!);
        Assert.AreEqual(60, b.Panel.Modes.Left.TotalSeconds);
        await b.Panel.Modes.KeepAsync();
        Assert.AreEqual("Refresh rate also changed: 144 Hz to 60 Hz.", b.Panel.Note!.Text);
        await b.Panel.UndoAsync();
        b.Windows.Answer = ModeResult.NotSupported;
        await b.Panel.TryModeAsync(Refresh, FakeWindows.Best with { Hertz = 60 });
        Assert.AreEqual("Windows didn’t accept 60 Hz. Refresh rate is still 144 Hz.", b.Panel.Note.Text);
        b.Windows.Answer = ModeResult.Ok;
        b.GuardReady = false; // no guard, no change
        await b.Panel.TryModeAsync(Refresh, FakeWindows.Best with { Hertz = 60 });
        Assert.AreEqual((FakeWindows.Best, null), (b.Windows.Now, b.Panel.Modes.Running));
    }

    [TestMethod] // Found on the real display: after a trial nothing looked at the monitor again
    [DataRow(true)]
    [DataRow(false)]
    public async Task TheMonitorIsReadAgainAfterATrial(bool keep)
    {
        await using var b = await PanelBench.StartAsync();
        await b.Panel.TryModeAsync(Refresh, FakeWindows.Best with { Hertz = 120 });
        await b.Panel.DisplaysChangedAsync();
        Assert.AreEqual(ConnectionState.Ready, b.Panel.State.Connection); // left alone during the countdown
        b.Monitor.Buttons(0x10, 40);
        if (keep) await b.Panel.Modes.KeepAsync(); else await b.Panel.Modes.GoBackAsync();
        await b.Settled(() => b.Panel.Ready && b.Panel.State[Brightness].Value == 40);
    }

    [TestMethod] // Found on the real display: game mode failed three times right after the switch to 120 Hz
    public async Task AMissedReadingIsAskedForAgain()
    {
        await using var b = await PanelBench.StartAsync();
        b.Monitor.Buttons(0xDC, M.Gamer1);
        b.Monitor.Unreadable.Add(0xDC);
        int calls = 0;
        b.Monitor.OnCall = () => { if (++calls == 20) b.Monitor.Unreadable.Clear(); };
        await b.Panel.DisplaysChangedAsync();
        await b.Settled(() => b.Panel.State[Game] is { Value: M.Gamer1, State: ReadingState.Live });
        Assert.IsFalse(b.Panel.Monitor.HasGaps);
    }

    [TestMethod] // Exit during the countdown
    public async Task ClosingTheAppGoesBack()
    {
        var b = await PanelBench.StartAsync();
        await b.Panel.TryModeAsync(Refresh, FakeWindows.Best with { Hertz = 60 });
        await b.DisposeAsync();
        Assert.AreEqual(FakeWindows.Best, b.Windows.Now);
    }

    [TestMethod]
    public void ModePickingFollowsTheRules()
    {
        var w = new FakeWindows();
        CollectionAssert.AreEqual(new[] { 144, 120, 60 }, ModeChangeService.Rates(w.List, w.Now).ToList());
        Assert.AreEqual((1920, 1080), ModeChangeService.Sizes(w.List).First());
        Assert.AreEqual(144, ModeChangeService.WithSize(w.List, w.Now, 1280, 720)!.Hertz);
        Assert.AreEqual(60, ModeChangeService.WithSize(w.List, w.Now, 1600, 900)!.Hertz);
        Assert.AreEqual(new DisplayMode(1080, 1920, 144, 1), ModeChangeService.WithOrientation(w.Now, 1));
        Assert.AreEqual(new DisplayMode(1920, 1080, 144, 2), ModeChangeService.WithOrientation(w.Now, 2));
    }

    [TestMethod]
    [DataRow("done", 0, 0)]
    [DataRow("anything else", 1, 1)]
    [DataRow(null, 1, 1)] // the pipe closed because the app crashed
    public void GuardRestoresUnlessTheAppSaysDone(string? line, int code, int restores)
    {
        var w = new FakeWindows();
        var output = new StringWriter();
        Assert.AreEqual(code, ModeGuard.Run(["--guard", @"\\.\DISPLAY1", "15"], w, new StringReader(line ?? ""), output));
        Assert.AreEqual((restores, "ready"), (w.Restores, output.ToString().Trim()));
    }

    [TestMethod]
    [DataRow(@"C:\Windows", "15")]
    [DataRow(@"\\.\DISPLAY1", "9999")]
    [DataRow(@"\\.\DISPLAY1", "x")]
    public void GuardRefusesAnythingElse(string name, string seconds)
    {
        var w = new FakeWindows();
        Assert.AreEqual(2, ModeGuard.Run(["--guard", name, seconds], w, new StringReader(""), new StringWriter()));
        Assert.AreEqual(0, w.Restores);
    }

    [TestMethod] // R-10.3, R-10.6, and changes seen during the wait
    public async Task InputSwitchReportsWhatHappened()
    {
        await using var b = await PanelBench.StartAsync();
        await b.Panel.SwitchInputAsync(0x11, true);
        CollectionAssert.Contains(b.Said, "Back on DisplayPort.");
        Assert.AreEqual(0x0F, b.Monitor.Get(0x60));
        Assert.IsFalse(b.Panel.Display.Paused);
        b.Monitor.Refuse.Add(0x60);
        await b.Panel.SwitchInputAsync(0x11, true);
        Assert.AreEqual("The monitor didn’t accept HDMI 1. Input is still DisplayPort.", b.Panel.Note!.Text);
    }
}
