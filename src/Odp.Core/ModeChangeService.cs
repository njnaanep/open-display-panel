using System.Diagnostics;
using System.Text.RegularExpressions;

namespace Odp.Core;

public enum ModeEnd { Kept, KeptNotSaved, WentBack, TimedOut }
public sealed record ModeTrial(string GdiName, ControlId Control, DisplayMode Old, DisplayMode New, long Started, TimeSpan Limit);

/// <summary>
/// Tries a display mode and returns to the old one unless the user keeps it. Owns the countdown,
/// so closing the window does not stop it. Used from one thread.
/// </summary>
/// <param name="startGuard">Starts the process that restores the mode if this app dies. Returns null if it is not ready.</param>
/// <param name="post">Runs an action on the caller's thread.</param>
public sealed class ModeChangeService(IWindowsDisplay windows, TimeProvider clock, Func<string, TimeSpan, IDisposable?> startGuard, Action<Action> post)
{
    IDisposable? _guard;
    ITimer? _timer;
    bool _busy;

    public ModeTrial? Running { get; private set; }
    public event Action? Started;
    public event Action<ModeTrial, ModeEnd>? Ended;

    public TimeSpan Left => Running is { } r && r.Limit - clock.GetElapsedTime(r.Started) is var left && left > TimeSpan.Zero ? left : TimeSpan.Zero;

    public async Task<ModeResult> TryAsync(string gdiName, ControlId control, DisplayMode mode, TimeSpan limit)
    {
        if (_busy || Running is not null) return ModeResult.Failed;
        _busy = true;
        try
        {
            var (result, old) = await Task.Run(() =>
            {
                if (windows.GetCurrent(gdiName) is not { } current) return (ModeResult.Failed, null);
                if (windows.Test(gdiName, mode) is var test and not ModeResult.Ok) return (test, null);
                _guard = startGuard(gdiName, limit);
                if (_guard is null) return (ModeResult.Failed, null);
                var applied = windows.ApplyTemporary(gdiName, mode);
                if (applied == ModeResult.Ok) return (ModeResult.Ok, (DisplayMode?)current);
                Restore(gdiName, current);
                return (applied, null);
            });
            if (old is null) { EndGuard(); return result == ModeResult.Ok ? ModeResult.Failed : result; }
            Running = new(gdiName, control, old, mode, clock.GetTimestamp(), limit);
            _timer = clock.CreateTimer(_ => post(() => _ = EndAsync(ModeEnd.TimedOut)), null, limit, Timeout.InfiniteTimeSpan);
        }
        finally { _busy = false; }
        Started?.Invoke();
        return ModeResult.Ok;
    }

    public Task KeepAsync() => EndAsync(ModeEnd.Kept);
    public Task GoBackAsync() => EndAsync(ModeEnd.WentBack);

    async Task EndAsync(ModeEnd end)
    {
        if (_busy || Running is not { } trial) return;
        _busy = true;
        _timer?.Dispose();
        try
        {
            end = await Task.Run(() =>
            {
                if (end == ModeEnd.Kept)
                {
                    var saved = windows.Save(trial.GdiName, trial.New);
                    if (saved == ModeResult.Ok) return ModeEnd.Kept;
                    if (saved == ModeResult.NotSaved) return ModeEnd.KeptNotSaved;
                    end = ModeEnd.WentBack;
                }
                Restore(trial.GdiName, trial.Old);
                return end;
            });
        }
        finally
        {
            EndGuard();
            Running = null;
            _busy = false;
        }
        Ended?.Invoke(trial, end);
    }

    /// <summary>Undo of a kept mode. Without a countdown, because the old mode worked before.</summary>
    public Task<bool> ReturnToAsync(string gdiName, DisplayMode mode) => Task.Run(() => windows.Save(gdiName, mode) is ModeResult.Ok or ModeResult.NotSaved);

    /// <summary>Goes back at once, on the calling thread. For the end of the app.</summary>
    public void GoBackNow()
    {
        if (Running is not { } trial) return;
        _timer?.Dispose();
        Restore(trial.GdiName, trial.Old);
        EndGuard();
        Running = null;
    }

    void Restore(string gdiName, DisplayMode old)
    {
        windows.RestoreSaved(gdiName);
        if (windows.GetCurrent(gdiName) != old) windows.ApplyTemporary(gdiName, old); // the old mode was not the saved one
    }

    void EndGuard() { _guard?.Dispose(); _guard = null; }

    // ---- Picking modes ----

    public static IEnumerable<int> Rates(IEnumerable<DisplayMode> modes, DisplayMode now) =>
        modes.Where(m => m.Width == now.Width && m.Height == now.Height).Select(m => m.Hertz).Distinct().OrderDescending();

    public static IEnumerable<(int Width, int Height)> Sizes(IEnumerable<DisplayMode> modes) =>
        modes.Select(m => (m.Width, m.Height)).Distinct().OrderByDescending(s => (long)s.Width * s.Height).ThenByDescending(s => s.Width);

    /// <summary>Keeps the refresh rate if the new size offers it, otherwise takes the highest one.</summary>
    public static DisplayMode? WithSize(IEnumerable<DisplayMode> modes, DisplayMode now, int width, int height)
    {
        var rates = modes.Where(m => m.Width == width && m.Height == height).Select(m => m.Hertz).ToList();
        return rates.Count == 0 ? null : now with { Width = width, Height = height, Hertz = rates.Contains(now.Hertz) ? now.Hertz : rates.Max() };
    }

    /// <summary>Width and height change places between landscape and portrait.</summary>
    public static DisplayMode WithOrientation(DisplayMode now, int orientation) => (now.Orientation ^ orientation) % 2 == 0
        ? now with { Orientation = orientation }
        : now with { Orientation = orientation, Width = now.Height, Height = now.Width };
}

/// <summary>
/// The second process, started with <c>--guard</c>. It restores the saved display mode if the app closes its pipe
/// without saying "done", which Windows also does when the app crashes, or if the time runs out.
/// It can do nothing else.
/// </summary>
public static partial class ModeGuard
{
    const string Ready = "ready", Done = "done";

    [GeneratedRegex(@"^\\\\\.\\DISPLAY\d{1,3}$")]
    private static partial Regex GdiName();

    public static int Run(string[] args, IWindowsDisplay windows, TextReader input, TextWriter output)
    {
        if (args is not [_, var gdiName, var text] || !GdiName().IsMatch(gdiName) || !int.TryParse(text, out int seconds) || seconds is < 1 or > 120) return 2;
        output.WriteLine(Ready);
        output.Flush();
        var line = Task.Run(input.ReadLine);
        bool ended = line.Wait(TimeSpan.FromSeconds(seconds) + Timing.GuardExtra);
        if (ended && line.Result == Done) return 0;
        windows.RestoreSaved(gdiName);
        return 1;
    }

    /// <summary>Starts the guard and waits until it is ready. Disposing it says "done".</summary>
    public static IDisposable? Start(string executable, string gdiName, TimeSpan limit)
    {
        try
        {
            var process = Process.Start(new ProcessStartInfo(executable, ["--guard", gdiName, ((int)limit.TotalSeconds).ToString()])
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true,
            });
            if (process is null) return null;
            var line = Task.Run(process.StandardOutput.ReadLine);
            if (line.Wait(Timing.GuardReady) && line.Result == Ready) return new Link(process);
            process.StandardInput.WriteLine(Done);
            process.Dispose();
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException or InvalidOperationException) { Log.Error("start guard", e); }
        return null;
    }

    sealed class Link(Process process) : IDisposable
    {
        public void Dispose()
        {
            try { process.StandardInput.WriteLine(Done); process.StandardInput.Close(); }
            catch (IOException) { } // the guard has already ended
            process.Dispose();
        }
    }
}
