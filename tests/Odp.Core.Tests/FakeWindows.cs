using Odp.Core;

namespace Odp.Core.Tests;

/// <summary>Windows display modes that exist only in memory.</summary>
sealed class FakeWindows : IWindowsDisplay
{
    public static readonly DisplayMode Best = new(1920, 1080, 144, 0);
    public DisplayMode Saved = Best, Now = Best;
    public ModeResult Answer = ModeResult.Ok, SaveAnswer = ModeResult.Ok;
    public List<DisplayMode> List = [.. new[] { 144, 120, 60 }.Select(h => Best with { Hertz = h }), new(1600, 900, 60, 0), new(1280, 720, 144, 0)];
    public int Restores;

    public DisplayMode? GetCurrent(string gdiName) => Now;
    public IReadOnlyList<DisplayMode> GetModes(string gdiName) => List;
    public ModeResult Test(string gdiName, DisplayMode mode) => Answer;
    public ModeResult ApplyTemporary(string gdiName, DisplayMode mode) { Now = mode; return ModeResult.Ok; }
    public ModeResult Save(string gdiName, DisplayMode mode) { if (SaveAnswer == ModeResult.Ok) Saved = Now = mode; return SaveAnswer; }
    public ModeResult RestoreSaved(string gdiName) { Restores++; Now = Saved; return ModeResult.Ok; }
}
