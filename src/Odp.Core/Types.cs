using System.Collections.Immutable;

namespace Odp.Core;

/// <summary>Every setting the app shows. JSON names are the camelCase form.</summary>
public enum ControlId
{
    Brightness, Contrast, Sharpness, Preset, R, G, B, Br, Bg, Bb, Game, Volume, Input, Reset,
    Refresh, Res, Rot, Night, Scale, Vrr, Freesync, Amdcolor,
    Overdrive, Mbr, Shadow, Frame, Cross, Blue, Gamma, Osdsync, Ddc,
}

// ---- The outside world: the parts tests replace ----

public enum VcpStatus { Ok, Failed }
public readonly record struct VcpReply(VcpStatus Status, int Current, int Maximum, int Win32Error);

/// <summary>One monitor. Blocking, no retries, no policy. Called only by the <see cref="MonitorQueue"/> worker.</summary>
public interface IMonitorTransport : IDisposable
{
    VcpReply Read(byte code);
    VcpStatus Write(byte code, int value);
    string? ReadCapabilities();
}

public sealed record DisplayMode(int Width, int Height, int Hertz, int Orientation);
public enum ModeResult { Ok, NotSupported, NotSaved, Failed }

public interface IWindowsDisplay
{
    DisplayMode? GetCurrent(string gdiName);
    IReadOnlyList<DisplayMode> GetModes(string gdiName);
    ModeResult Test(string gdiName, DisplayMode mode);
    ModeResult ApplyTemporary(string gdiName, DisplayMode mode);
    ModeResult Save(string gdiName, DisplayMode mode);
    ModeResult RestoreSaved(string gdiName);
}

// ---- Display matching ----

public sealed record DisplayIdentity(string DevicePath, string EdidId, string? EdidName);
public enum WriteAccess { Allowed, NoReply, Ambiguous, Virtual, Internal, RemoteSession }
public sealed record DisplayMatch(DisplayIdentity Identity, string GdiName, bool IsMain, WriteAccess Access,
    ModelProfile? Model, string Connection, string GraphicsCard, (int Width, int Height)? Native = null, int? Year = null);

// ---- State ----

public enum ReadingState { Unknown, Live, LastKnown, NotOffered }
public sealed record Reading(int? Value, int? Maximum, ReadingState State);
public enum ConnectionState { Searching, Ready, Waiting, NotResponding, Refused }

/// <summary>A snapshot. It never changes after it is created.</summary>
/// <param name="OwnBrightness">The user's brightness, remembered while a mode holds it.</param>
/// <param name="CustomBase">The preset that Custom was made from, if known.</param>
/// <param name="Slow">The control whose change is still waiting for an answer after one second.</param>
public sealed record MonitorState(ConnectionState Connection, ImmutableDictionary<ControlId, Reading> Readings,
    int? OwnBrightness, int? CustomBase, ControlId? Slow)
{
    public static readonly MonitorState Empty =
        new(ConnectionState.Searching, ImmutableDictionary<ControlId, Reading>.Empty, null, null, null);

    static readonly Reading None = new(null, null, ReadingState.Unknown);
    public Reading this[ControlId id] => Readings.GetValueOrDefault(id, None);
}

// ---- Changes ----

public enum ChangeOutcome { Applied, Unchanged, Adjusted, Rejected, NotResponding, Fixed }

/// <summary>Before: value the user had. Observed: what the monitor did by itself. Final: value after the app acted.</summary>
public sealed record SideEffect(ControlId Control, int Before, int Observed, int Final);

/// <summary>Everything undo needs. Restore lists the controls to put back.</summary>
public sealed record ChangeRecord(IReadOnlyDictionary<ControlId, int> Before, int? OwnBrightness,
    int? CustomBase, IReadOnlySet<ControlId> Restore);

public sealed record ChangeResult(ChangeOutcome Outcome, IReadOnlyDictionary<ControlId, int> Before,
    IReadOnlyDictionary<ControlId, int> After, IReadOnlyList<SideEffect> SideEffects, ChangeRecord? Record,
    ControlId? Failed = null)
{
    static readonly Dictionary<ControlId, int> Nothing = [];
    public static ChangeResult Of(ChangeOutcome outcome, IReadOnlyDictionary<ControlId, int>? before = null,
        IReadOnlyDictionary<ControlId, int>? after = null, ControlId? failed = null) =>
        new(outcome, before ?? Nothing, after ?? before ?? Nothing, [], null, failed);
}

public enum InputReturn { Stayed, Returned, NoAnswer, Rejected }
public sealed record LockInfo(ControlId Cause, int CauseValue, ControlId WayOut, int WayOutValue);

public sealed record Profile(string Name, string Model, int? Base, IReadOnlyDictionary<ControlId, int> Values);
