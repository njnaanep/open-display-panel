namespace Odp.Core;

/// <summary>All waits and limits in one place.</summary>
public static class Timing
{
    static TimeSpan Ms(int ms) => TimeSpan.FromMilliseconds(ms);

    /// <summary>Measured on the AOC 24G2W1G4: one read takes 63 ms, and 50 of 50 reads worked 20 ms apart.</summary>
    public static readonly TimeSpan AfterRead = Ms(20);
    public static readonly TimeSpan AfterWrite = Ms(50);
    public static readonly TimeSpan BetweenPreviews = Ms(100);
    public const int Attempts = 3;
    public static readonly TimeSpan SettleFirst = Ms(200);
    public static readonly TimeSpan SettleStep = Ms(100);
    public static readonly TimeSpan SettleLimit = Ms(1000);
    public static readonly TimeSpan NativeCallLimit = Ms(3000);
    public static readonly TimeSpan CapabilityLimit = Ms(15000);
    public static readonly TimeSpan WriteLimit = Ms(6000);
    public static readonly TimeSpan SlowAfter = Ms(1000);
    /// <summary>How long a reading of game mode and color preset counts as fresh while a slider moves.</summary>
    public static readonly TimeSpan LockCheckFresh = Ms(2000);
    public static readonly TimeSpan DisplayChangeQuiet = Ms(500);
    public static readonly TimeSpan[] ResumeTries = [Ms(1000), Ms(2000), Ms(4000), Ms(8000), Ms(15000)];
    // Measured on the AOC: with nothing on HDMI 1 it was back by itself within 15 seconds. Five requests, 2 seconds apart, went with
    // 11 seconds of silence and black screens. So the app reads first, asks once, and then waits.
    public const int InputReturnWrites = 2;
    public const int InputReturnReads = 15;
    public static readonly TimeSpan InputReturnStep = Ms(1000);
    public static readonly TimeSpan AfterReset = Ms(3000);
    public const int ResetReads = 5;
    public static readonly TimeSpan ResetReadStep = Ms(1000);
    public static readonly TimeSpan UndoMerge = Ms(1000);
    public static readonly TimeSpan PresetKeyDelay = Ms(300);
    public static readonly TimeSpan GuardExtra = Ms(5000);
    public static readonly TimeSpan GuardReady = Ms(3000);
    public static readonly TimeSpan FlyoutReopen = Ms(200);
    public static readonly TimeSpan SaveDelay = Ms(1000);
}
