using System.Globalization;
using System.Text;

namespace Odp.Core;

/// <summary>The text behind "Copy report". Built from a fixed list of facts, never from whole objects, so nothing private slips in.</summary>
public static class DiagnosticsReport
{
    public static string Build(MonitorState state, ControlTable? table, string? capabilities, DisplayMatch? display,
        IReadOnlyList<DisplayMatch> ignored, DisplayMode? mode, string appVersion, string windowsVersion)
    {
        var s = new StringBuilder();
        void Line(string label, string? value) => s.Append(label).Append(": ").AppendLine(value ?? "unknown");
        Line("Open Display Panel", appVersion);
        Line("Windows", windowsVersion);
        if (display is null) Line("Display", "none that can be controlled");
        else
        {
            Line("Display", $"{display.Identity.EdidName ?? "no name"} ({display.Identity.EdidId})");
            Line("Tested model", display.Model?.DisplayName ?? "no");
            Line("Connected to", $"{display.GraphicsCard}, {display.Connection}");
            Line("Access", display.Access.ToString());
        }
        if (mode is not null) Line("Mode", $"{mode.Width} x {mode.Height}, {mode.Hertz} Hz, {Texts.Orientation(mode.Orientation)}");
        Line("Monitor control", state.Connection == ConnectionState.Ready ? "working" : $"no reply ({state.Connection})");
        Line("Capability text", capabilities ?? "not read");
        foreach (var d in ignored) Line("Ignored", $"{d.Identity.EdidName ?? "no name"} ({d.Access})");
        if (table is not null)
            foreach (var id in table.Readable.Order())
            {
                var r = state[id];
                Line($"  {table.Spec(id).Code.Value.ToString("X2", CultureInfo.InvariantCulture)} {id}", r.Value is { } v ? $"{v}{(r.State == ReadingState.LastKnown ? " (last known)" : "")}" : "no value");
            }
        return s.ToString();
    }
}
