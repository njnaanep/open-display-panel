namespace Odp.Core;

public enum NoteAction { Undo, TryAgain, ReturnToBase }

/// <summary>A message beside the control that caused it.</summary>
public sealed record Note(ControlId? Row, bool Warning, string Text, params NoteAction[] Actions);

/// <summary>The words the app uses for settings and what happened to them. Numbers always come from the monitor.</summary>
public static class Texts
{
    public const string Waiting = "Waiting for the monitor…";
    public const string StillChanging = "The last change is still running.";
    public const string RowSilent = "Unavailable until the monitor responds. This is the last known value.";
    public const string NothingLikeIt = "No setting matches. Try a word like “blur” or “color”.";

    public static string Name(ControlId id, bool generic = false) => id switch
    {
        ControlId.Brightness => "Brightness", ControlId.Contrast => "Contrast", ControlId.Sharpness => "Sharpness",
        ControlId.Preset => generic ? "Color preset" : "Color warmth",
        ControlId.R => "Red", ControlId.G => "Green", ControlId.B => "Blue",
        ControlId.Br => "Red dark areas", ControlId.Bg => "Green dark areas", ControlId.Bb => "Blue dark areas",
        ControlId.Game => "Game mode", ControlId.Volume => "Headphone volume", ControlId.Input => "Input",
        ControlId.Refresh => "Refresh rate", ControlId.Res => "Resolution", ControlId.Rot => "Orientation",
        ControlId.Freesync => "Adaptive sync", ControlId.Reset => "The monitor",
        _ => id.ToString(),
    };

    public static string Name(ControlTable? table, ControlId id) => Name(id, table is { Model: null });

    public static string Value(ControlTable? table, ControlId id, int value) =>
        table is not null && table.Offers(id) && table.IsList(id)
            ? table.Name(id, value) ?? (id == ControlId.Game ? "Unknown mode" : $"Unknown ({value})")
            : value.ToString();

    static readonly string[] Orientations = ["Landscape", "Portrait", "Landscape (flipped)", "Portrait (flipped)"];
    public static string Orientation(int value) => Orientations[value & 3];
    public static string Size(int width, int height) => $"{width} x {height}";

    public static string Mode(ControlId control, DisplayMode mode) => control switch
    {
        ControlId.Refresh => $"{mode.Hertz} Hz",
        ControlId.Rot => Orientation(mode.Orientation),
        _ => Size(mode.Width, mode.Height),
    };

    /// <summary>"Custom (based on Warm)" while Custom is on and its origin is known.</summary>
    public static string Custom(ControlTable table, int? customBase) =>
        customBase is { } b && table.Name(ControlId.Preset, b) is { } name ? $"Custom (based on {name})" : "Custom";

    public static bool IsGain(ControlId id) => id is ControlId.R or ControlId.G or ControlId.B;

    // ---- Fixed controls ----

    public static string LockReason(ControlTable table, ControlId id, LockInfo info, int? shown)
    {
        string cause = Value(table, info.Cause, info.CauseValue);
        if (info.Cause == ControlId.Game)
        {
            string what = id == ControlId.Preset || IsGain(id) ? "Color" : Name(id);
            return $"{what} is fixed while {cause} mode is on.";
        }
        return IsGain(id) ? $"{cause} uses fixed color levels." : shown is { } held ? $"{cause} holds {Name(id).ToLowerInvariant()} at {held}." : $"{cause} holds {Name(id).ToLowerInvariant()}.";
    }

    public static string WayOut(ControlTable table, LockInfo info) =>
        info.WayOut == ControlId.Game ? "Turn off game mode" : $"Switch to {Value(table, info.WayOut, info.WayOutValue)}";

    // ---- What a change did ----

    /// <param name="own">The user's brightness before the change.</param>
    public static Note? ForChange(ControlTable table, ControlId row, ControlId id, int wanted, ChangeResult result, int? own, int? customBase)
    {
        string name = Name(table, id);
        switch (result.Outcome)
        {
            case ChangeOutcome.Rejected:
                string still = result.After.TryGetValue(id, out var now) ? $" {name} is still {Value(table, id, now)}." : "";
                return new(row, true, $"The monitor didn’t accept {Value(table, id, wanted)}.{still}", NoteAction.TryAgain);
            case ChangeOutcome.Adjusted:
                return new(row, true, $"The monitor chose {Value(table, id, result.After[id])} instead of {Value(table, id, wanted)}.", NoteAction.Undo);
            case ChangeOutcome.NotResponding:
                return result.Record is null ? null : Interrupted(row);
            case not ChangeOutcome.Applied:
                return null;
        }

        var moved = result.SideEffects.FirstOrDefault(e => e.Control == ControlId.Brightness);
        if (result.Failed == ControlId.Brightness && moved is not null)
            return new(row, true, $"The monitor changed brightness to {moved.Final}. It could not be set back to {own}.", NoteAction.TryAgain, NoteAction.Undo);

        if (IsGain(id))
        {
            if (result.Before.GetValueOrDefault(ControlId.Preset) == result.After.GetValueOrDefault(ControlId.Preset)) return null;
            return customBase is { } b && table.Name(ControlId.Preset, b) is { } baseName
                ? new(row, false, $"{Name(table, ControlId.Preset)} is now Custom, based on {baseName}.", NoteAction.ReturnToBase, NoteAction.Undo) : null;
        }
        if (moved is null) return null;

        var before = table.LockOf(result.Before, ControlId.Brightness);
        var after = table.LockOf(result.After, ControlId.Brightness);
        if (after is not null)
        {
            if (after.Cause != id) return null; // for example a game mode turned off while sRGB still holds brightness
            string mode = Value(table, id, after.CauseValue);
            return moved.Final == own || own is null ? null : id == ControlId.Game
                ? new(row, false, $"{mode} mode set brightness to {moved.Final} and holds it there. Yours ({own}) comes back when you turn it off.", NoteAction.Undo)
                : new(row, false, $"{mode} set brightness to {moved.Final} and holds it there. Yours ({own}) comes back when you leave {mode}.", NoteAction.Undo);
        }
        if (before is not null)
            return moved.Final == own ? new(row, false, $"Brightness is back to {own}.", NoteAction.Undo) : null;
        return moved.Final == moved.Before
            ? new(row, false, $"The monitor changed brightness to {moved.Observed}. It was set back to {moved.Final}.", NoteAction.Undo)
            : new(row, false, $"Brightness also changed: {moved.Before} to {moved.Final}.", NoteAction.Undo);
    }

    public static Note Interrupted(ControlId? row) =>
        new(row, true, "The monitor stopped responding during this change. Some settings may have changed.", NoteAction.Undo);

    // ---- Profiles ----

    static readonly ControlId[] ProfileOrder = [ControlId.Game, ControlId.Preset, ControlId.Brightness, ControlId.Contrast, ControlId.R, ControlId.G, ControlId.B];

    public static string Describe(ControlTable? table, Profile profile) => string.Join(" · ", Pairs(table, profile.Values));

    static IEnumerable<string> Pairs(ControlTable? table, IReadOnlyDictionary<ControlId, int> values) =>
        ProfileOrder.Where(values.ContainsKey).Select(id => $"{Name(table, id)} {Value(table, id, values[id])}");

    static Dictionary<ControlId, int> Different(ChangeResult r) => r.After
        .Where(v => r.Before.TryGetValue(v.Key, out var old) && old != v.Value && (!IsGain(v.Key) || r.After.GetValueOrDefault(ControlId.Preset) == ChangePlanner.Custom))
        .ToDictionary();

    public static Note? ForProfile(ControlTable table, Profile profile, ChangeResult result)
    {
        var different = Pairs(table, Different(result)).ToList();
        return result.Outcome switch
        {
            ChangeOutcome.Unchanged => new(null, false, $"{profile.Name} already matches your settings."),
            ChangeOutcome.Applied => new(null, false, $"{profile.Name} is on." + (different.Count > 0 ? $" Changed: {string.Join(", ", different)}." : ""), NoteAction.Undo),
            ChangeOutcome.NotResponding => result.Record is null ? null : Interrupted(null),
            _ when different.Count > 0 => new(null, true, $"The monitor didn’t accept all of “{profile.Name}”. Different from before: {string.Join(", ", different)}.", NoteAction.Undo),
            _ => new(null, true, $"The monitor didn’t accept all of “{profile.Name}”. Your earlier settings were put back."),
        };
    }

    public static Note ForUndo(ControlTable table, ControlId? row, ChangeResult result)
    {
        var id = result.Failed ?? ControlId.Brightness;
        return new(row, true, $"The monitor didn’t accept the undo. {Name(table, id)} is still {Value(table, id, result.After.GetValueOrDefault(id))}.");
    }
}
