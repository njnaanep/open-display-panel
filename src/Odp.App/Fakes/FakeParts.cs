#if DEBUG
using Odp.Core;
using Odp.Core.Tests;
using Odp.Core.Windows;

namespace Odp.App.Fakes;

/// <summary>For trying the interface without touching a display. Debug builds only.</summary>
static class FakeParts
{
    public static (PanelParts, StartupEntry) Make(PanelParts real, string kind)
    {
        string folder = Path.Combine(Path.GetTempPath(), "OpenDisplayPanel-fake-" + kind);
        kind = kind.Replace("-light", "");
        var monitor = new FakeMonitor { Dead = kind == "dead" };
        monitor.OnCall = () => Thread.Sleep(kind == "slow" ? 700 : 40);
        if (kind == "fail") foreach (byte code in (byte[])[0x10, 0x12, 0x14, 0xDC, 0x60]) monitor.Refuse.Add(code);
        bool other = kind == "other";
        var display = new RawDisplay("fake", other ? "XYZ1234" : "AOC2402", other ? "Other screen" : "24G2W1G4", @"\\.\FAKE", "1", OutputKind.External,
            "DisplayPort", "AMD Radeon RX 6700 XT", true, kind == "two" ? 2 : 1, true, (1920, 1080), 2021);
        var virtualDisplay = new RawDisplay("virtual", "PSC0001", "ParsecVDA", @"\\.\FAKE2", "2", OutputKind.Virtual, "virtual or wireless", "Parsec", false, 1, true);
        return (real with
        {
            Folder = folder,
            Windows = new FakeWindows(),
            Find = () => Task.FromResult(DisplayMatcher.Classify(kind == "none" ? [virtualDisplay] : [display, virtualDisplay], false)),
            Open = _ => monitor,
            StartGuard = (_, _) => new NoGuard(),
        }, new StartupEntry(Environment.ProcessPath!, @"Software\OpenDisplayPanel-fake"));
    }

    sealed class NoGuard : IDisposable { public void Dispose() { } }
}
#endif
