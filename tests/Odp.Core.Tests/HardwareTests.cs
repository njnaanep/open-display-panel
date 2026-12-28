using System.Diagnostics;
using Odp.Core.Windows;

namespace Odp.Core.Tests;

/// <summary>
/// Runs against the real monitor, only if ODP_HARDWARE=1 is set. These tests read and never write.
/// </summary>
[TestClass, TestCategory("Hardware"), DoNotParallelize]
public sealed class HardwareTests(TestContext context)
{
    [TestInitialize]
    public void OnlyOnRequest()
    {
        if (Environment.GetEnvironmentVariable("ODP_HARDWARE") != "1") Assert.Inconclusive("Set ODP_HARDWARE=1 to run.");
    }

    [TestMethod] // R-18.1, R-18.2
    public async Task FindsTheDisplayAndIgnoresVirtualOnes()
    {
        var all = await DisplayFinder.FindAllAsync();
        foreach (var d in all) context.WriteLine($"{d.Identity.EdidId} '{d.Identity.EdidName}' {d.Connection} on {d.GraphicsCard}, main {d.IsMain}, {d.Access}, model {d.Model?.DisplayName}");
        var chosen = DisplayMatcher.Choose(all)!;
        Assert.AreEqual(WriteAccess.Allowed, chosen.Access);
        Assert.IsNotNull(chosen.Model);
        context.WriteLine($"scale {DisplayFinder.Scale(chosen.GdiName)}%");
        var windows = new WindowsDisplay();
        context.WriteLine($"now {windows.GetCurrent(chosen.GdiName)}, saved {windows.GetSaved(chosen.GdiName)}");
        context.WriteLine("rates " + string.Join(", ", windows.GetModes(chosen.GdiName).Where(m => m is { Width: 1920, Height: 1080 }).Select(m => m.Hertz).Order()));
        context.WriteLine("sizes " + string.Join(", ", windows.GetModes(chosen.GdiName).Select(m => $"{m.Width}x{m.Height}").Distinct()));
    }

    [TestMethod]
    public async Task MeasuresReadTimes()
    {
        var chosen = DisplayMatcher.Choose(await DisplayFinder.FindAllAsync())!;
        using var t = new DdcTransport(chosen.GdiName);
        for (int i = 0; i < 4; i++)
        {
            long s = Stopwatch.GetTimestamp();
            var r = t.Read(0x10);
            context.WriteLine($"probe {i}: {r.Status} value {r.Current} error 0x{r.Win32Error:X} after {Stopwatch.GetElapsedTime(s).TotalMilliseconds:F1} ms");
            Thread.Sleep(60);
        }
        foreach (int pause in new[] { 50, 20 })
        {
            var times = new List<double>();
            int failed = 0;
            for (int i = 0; i < 50; i++)
            {
                Thread.Sleep(pause);
                long start = Stopwatch.GetTimestamp();
                if (t.Read(0x10).Status != VcpStatus.Ok) failed++;
                times.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            }
            times.Sort();
            context.WriteLine($"pause {pause} ms: median {times[25]:F0}, 95% {times[47]:F0}, max {times[^1]:F0} ms, failed {failed} of 50");
        }
        long all = Stopwatch.GetTimestamp();
        await using var service = new SettingsService(TimeProvider.System, () => true);
        Assert.IsTrue(await service.ConnectAsync(new DdcTransport(chosen.GdiName), chosen.Model, new(), () => { }));
        context.WriteLine($"connect and read all: {Stopwatch.GetElapsedTime(all).TotalMilliseconds:F0} ms");
        foreach (var (id, r) in service.State.Readings.OrderBy(r => r.Key)) context.WriteLine($"{id} = {r.Value} of {r.Maximum}, {r.State}");
    }
}
