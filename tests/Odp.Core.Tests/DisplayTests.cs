using Odp.Core.Windows;
using static Odp.Core.ControlId;

namespace Odp.Core.Tests;

[TestClass]
public sealed class DisplayTests
{
    static DisplayMatch? Pick(params RawDisplay[] d) => DisplayMatcher.Choose(DisplayMatcher.Classify(d, false));

    [TestMethod] // R-18.1, R-18.3, R-18.6
    public void PicksTheRealMainDisplay()
    {
        var other = PanelBench.Aoc with { DevicePath = "b", GdiName = @"\\.\DISPLAY2", Source = "2", EdidName = "24G2U", IsMain = false };
        Assert.AreEqual("24G2W1G4", Pick(PanelBench.Parsec with { IsMain = true }, PanelBench.Aoc with { IsMain = false }, other)!.Identity.EdidName);
        Assert.AreEqual("24G2U", Pick(PanelBench.Aoc with { IsMain = false }, other with { IsMain = true })!.Identity.EdidName);
        Assert.IsNull(Pick(other)!.Model); // same id, other model: some have speakers
        Assert.IsNull(Pick(PanelBench.Parsec));
        Assert.IsNull(Pick());
    }

    [TestMethod] // R-18.5
    public void RefusesWhenItCannotTell()
    {
        Assert.AreEqual(WriteAccess.Ambiguous, Pick(PanelBench.Aoc with { PhysicalMonitors = 2 })!.Access);
        Assert.AreEqual(WriteAccess.Ambiguous, Pick(PanelBench.Aoc with { Confirmed = false })!.Access);
        Assert.AreEqual(WriteAccess.Ambiguous, Pick(PanelBench.Aoc, PanelBench.Aoc with { DevicePath = "b", IsMain = false })!.Access);
        Assert.AreEqual(WriteAccess.RemoteSession, DisplayMatcher.Classify([PanelBench.Aoc], true)[0].Access);
    }

    [TestMethod]
    public async Task RefusedDisplayIsNeverTouched()
    {
        await using var b = new PanelBench();
        b.Displays[0] = PanelBench.Aoc with { PhysicalMonitors = 2 };
        int calls = 0;
        b.Monitor.OnCall = () => calls++;
        Assert.IsFalse(await b.Panel.StartAsync());
        await b.Panel.ChangeAsync(Brightness, 50);
        Assert.AreEqual((ConnectionState.Refused, 0), (b.Panel.State.Connection, calls));
        await b.Settled(() => b.Panel.Mode is not null); // Windows settings still work
    }

    [TestMethod] // R-18.7
    public async Task ReplacedDisplayIsMatchedAgainAndLosesHistory()
    {
        await using var b = await PanelBench.StartAsync();
        await b.Panel.ChangeAsync(Contrast, 60);
        await b.Panel.Display.DisplaysChangedAsync();
        Assert.IsTrue(b.Panel.CanUndo); // same display
        b.Displays[0] = PanelBench.Aoc with { DevicePath = "other", EdidId = "DEL1234", EdidName = "DELL" };
        b.Monitor = new FakeMonitor { CapabilityText = "(vcp(10 12 60(0F 11)))" };
        await b.Panel.Display.DisplaysChangedAsync();
        Assert.IsNull(b.Panel.Undo.Next);
        Assert.IsTrue(b.Panel.Ready);
        Assert.IsFalse(b.Panel.CanUse(b.Panel.Profiles.Profiles[0]));
    }

    [TestMethod] // R-17.10
    public async Task WakesUpPatiently()
    {
        await using var b = await PanelBench.StartAsync();
        int calls = 0;
        b.Monitor.Dead = true;
        long start = b.Clock.GetTimestamp();
        b.Monitor.OnCall = () => { calls++; if (b.Clock.GetElapsedTime(start) > TimeSpan.FromSeconds(8)) b.Monitor.Dead = false; };
        await b.Panel.Display.ResumeAsync();
        Assert.IsTrue(b.Panel.Ready);
        Assert.IsEmpty(b.Monitor.Writes);
        b.Monitor.OnCall = null;
        b.Monitor.Dead = true;
        start = b.Clock.GetTimestamp();
        await b.Panel.Display.ResumeAsync();
        Assert.AreEqual(ConnectionState.NotResponding, b.Panel.State.Connection);
        Assert.IsGreaterThan(28, b.Clock.GetElapsedTime(start).TotalSeconds);
    }

    [TestMethod] // R-07.4, R-11.6, R-18.4
    public async Task UnknownModelGetsOnlyWhatItReports()
    {
        await using var b = await Bench.StartAsync(aoc: false);
        var t = b.Service.Table!;
        Assert.IsTrue(t.Offers(Brightness) && t.Offers(Preset) && t.Offers(Input));
        Assert.IsFalse(t.Offers(Game) || t.Offers(Sharpness) || t.Offers(Reset));
        Assert.AreEqual("6500K", t.Name(Preset, 5));
        await b.Set(Brightness, 40);
        await b.Set(Preset, FakeMonitor.Normal);
        Assert.AreEqual(40, b.Monitor.Get(0x10)); // the rule needs no model file
        Assert.IsNull(b.Service.GetLock(Brightness));
    }

    [TestMethod]
    public async Task CapabilityTextIsNotReadAgainAfterACrash()
    {
        await using var b = await Bench.StartAsync(memory: new() { ReadingCapabilities = true }, aoc: false);
        Assert.AreEqual(ConnectionState.NotResponding, b.Service.State.Connection);
        Assert.IsTrue(await b.Service.ReadCapabilitiesAsync(repeat: true));
        Assert.IsFalse(b.Memory.ReadingCapabilities);
    }

    [TestMethod]
    public void CapabilityTextIsParsed()
    {
        var c = Capabilities.Parse(new FakeMonitor().CapabilityText);
        Assert.AreEqual("24G2", c.Model);
        CollectionAssert.AreEqual(new[] { 1, 5, 6, 8, 11 }, c.Codes[0x14].ToList());
        Assert.HasCount(10, c.Codes);
        foreach (var bad in new[] { null, "", "vcp(", "vcp(10 14(05", "model()vcp()", ")))(((" }) Capabilities.Parse(bad);
        Assert.IsTrue(Capabilities.Parse("vcp(10 14(05").Codes.ContainsKey(0x14));
    }

    [TestMethod]
    public void EdidIdIsDecoded() => Assert.AreEqual("AOC2402", DisplayFinder.EdidId(0xE305, 0x2402));

    [TestMethod] // 03, section 10
    public void ModelFilesFollowTheRules()
    {
        byte[] allowed = [0x10, 0x12, 0x14, 0x16, 0x18, 0x1A, 0x60, 0x62, 0x6C, 0x6E, 0x70, 0x87, 0xDC, 0x04];
        Assert.IsNotEmpty(ModelProfile.BuiltIn);
        foreach (var m in ModelProfile.BuiltIn)
        {
            var codes = m.Controls.Values.Select(c => (byte)c.Code.Value).ToList();
            CollectionAssert.AllItemsAreUnique(codes);
            CollectionAssert.IsSubsetOf(codes, allowed);
            foreach (var l in m.Locks)
            {
                Assert.IsTrue(l.Controls.All(m.Controls.ContainsKey));
                foreach (var c in new[] { l.When, l.WayOut })
                    Assert.IsTrue(c.Values.All(v => m.Controls[c.Control].Values!.Any(n => n.Value == v)));
            }
            foreach (var e in m.SideEffects) Assert.IsTrue(m.Controls.ContainsKey(e.Changes) && e.Writing.All(m.Controls.ContainsKey));
            foreach (var g in m.Buttons.Guides.Values)
            {
                var steps = g.Resolve(m.Buttons);
                Assert.IsNotEmpty(steps);
                Assert.IsTrue(steps.All(s => !s.Text.Contains('{') && s.Press.All(p => m.Buttons.Order.Any(o => o.Id == p))));
            }
            var table = new ControlTable(m, null);
            foreach (var s in m.SampleProfiles ?? []) Assert.IsTrue(s.Values.All(v => table.Accepts(v.Key, v.Value, 100)));
        }
    }

    [TestMethod] // R-14.1, R-14.5
    [DataRow("luminance", "Brightness")] [DataRow("6500k", "Preset")] [DataRow("rgb", "R")] [DataRow("black level", "Br")]
    [DataRow("gamma", "Gamma")] [DataRow("blue light", "Night Blue")] [DataRow("radeon", "Amdcolor")] [DataRow(" FPS ", "Game Frame")]
    [DataRow("hertz", "Refresh")] [DataRow("g-sync", "Freesync")] [DataRow("ghosting", "Overdrive")] [DataRow("mbr", "Mbr")]
    [DataRow("black equalizer", "Shadow")] [DataRow("aim", "Cross")] [DataRow("HDMI", "Input")] [DataRow("speaker", "Volume")]
    [DataRow("blurry", "Res")] [DataRow("portrait", "Rot")] [DataRow("dpi", "Scale")] [DataRow("ddc", "Ddc")]
    [DataRow("factory", "Reset")] [DataRow("vrr", "Freesync Vrr")] [DataRow("adaptive sync on the monitor", "Osdsync")]
    public void SearchFindsPlainAndTechnicalWords(string text, string targets)
    {
        var found = SearchIndex.Find(text).Select(e => e.Target).ToList();
        foreach (var t in targets.Split(' ')) CollectionAssert.Contains(found, t);
    }

    [TestMethod]
    public void SearchHasALimitAndAnEmptyAnswer()
    {
        Assert.HasCount(SearchIndex.MaxResults, SearchIndex.Find("r"));
        Assert.IsEmpty(SearchIndex.Find("zzz"));
        Assert.IsEmpty(SearchIndex.Find("  "));
    }

    [TestMethod] // R-19.2 to R-19.4
    public async Task ReportHoldsFactsAndNothingPrivate()
    {
        await using var b = await PanelBench.StartAsync();
        b.Panel.SaveProfile("Secret plan");
        b.Displays[0] = PanelBench.Aoc with { DevicePath = @"\\?\DISPLAY#AOC2402#SERIAL123" };
        await b.Panel.Display.DisplaysChangedAsync();
        await b.Settled(() => b.Panel.Display.Memory.Capabilities is not null);
        string report = b.Panel.Report();
        foreach (var fact in new[] { "0.1.0", "24G2W1G4 (AOC2402)", "RX 6700 XT, DisplayPort", "1920 x 1080, 144 Hz", "working", "model(24G2)", "ParsecVDA (Virtual)", "10 Brightness: 0" })
            StringAssert.Contains(report, fact);
        foreach (var secret in new[] { "SERIAL123", "Secret plan", Environment.UserName, Environment.MachineName, b.Folder, @"\\" })
            Assert.IsFalse(report.Contains(secret, StringComparison.OrdinalIgnoreCase), secret);
        b.Monitor.Dead = true;
        await b.Panel.ChangeAsync(Contrast, 60);
        StringAssert.Contains(b.Panel.Report(), "no reply");
    }

    [TestMethod] // R-21.5 to R-21.7, in a registry key of its own
    public void StartupSwitchShowsTheRealState()
    {
        string key = @"Software\OpenDisplayPanelTest-" + Guid.NewGuid().ToString("N");
        try
        {
            var entry = new StartupEntry(@"C:\Apps\Panel\OpenDisplayPanel.exe", key);
            Assert.IsFalse(entry.IsOn);
            Assert.IsTrue(entry.Set(true) && entry.IsOn);
            Assert.IsFalse(new StartupEntry(@"C:\Moved\OpenDisplayPanel.exe", key).IsOn);
            Assert.IsTrue(entry.Set(false) && !entry.IsOn);
            Assert.IsFalse(new StartupEntry(@"C:\" + new string('x', 300) + ".exe", key).Set(true));
        }
        finally { Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(key, false); }
    }
}
