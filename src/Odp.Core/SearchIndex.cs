namespace Odp.Core;

public enum Page { Picture, Gaming, Input, Layout, Profiles, Help, Settings }

/// <param name="Target">The row to open: a control's name, or a name of its own such as "keepB".</param>
public sealed record SearchEntry(string Title, string Words, Page Page, string Target);

public static class SearchIndex
{
    public const int MaxResults = 6;

    public static readonly IReadOnlyDictionary<Page, string> PageNames = new Dictionary<Page, string>
    {
        [Page.Picture] = "Picture", [Page.Gaming] = "Gaming", [Page.Input] = "Input and sound", [Page.Layout] = "Size and layout",
        [Page.Profiles] = "Profiles", [Page.Help] = "Help and diagnostics", [Page.Settings] = "Settings",
    };

    public static readonly IReadOnlyList<SearchEntry> All =
    [
        new("Brightness", "luminance dim glare", Page.Picture, "Brightness"),
        new("Contrast", "", Page.Picture, "Contrast"),
        new("Color warmth", "color temperature preset srgb warm cool 6500k", Page.Picture, "Preset"),
        new("Sharpness", "", Page.Picture, "Sharpness"),
        new("Night light", "blue light evening", Page.Picture, "Night"),
        new("Low blue light", "lowblue eye comfort reading", Page.Picture, "Blue"),
        new("Red, green and blue levels", "rgb gain calibration", Page.Picture, "R"),
        new("Dark-area levels", "black level", Page.Picture, "Br"),
        new("Midtone brightness", "gamma", Page.Picture, "Gamma"),
        new("Extra color adjustments", "amd radeon saturation custom color", Page.Picture, "Amdcolor"),
        new("Game mode", "fps rts racing gamer", Page.Gaming, "Game"),
        new("Refresh rate", "hz 144 hertz", Page.Gaming, "Refresh"),
        new("Adaptive sync", "freesync gsync g-sync vrr tearing", Page.Gaming, "Freesync"),
        new("Adaptive sync on the monitor", "freesync osd dp capability", Page.Gaming, "Osdsync"),
        new("Motion sharpness", "overdrive response time ghosting", Page.Gaming, "Overdrive"),
        new("Motion blur reduction", "mbr strobe", Page.Gaming, "Mbr"),
        new("Shadow detail", "shadow control black equalizer", Page.Gaming, "Shadow"),
        new("Crosshair", "dial point aim", Page.Gaming, "Cross"),
        new("Frame rate counter", "fps counter", Page.Gaming, "Frame"),
        new("Input", "source hdmi displayport vga cable", Page.Input, "Input"),
        new("Headphone volume", "sound audio speaker", Page.Input, "Volume"),
        new("Resolution", "1080p blurry", Page.Layout, "Res"),
        new("Orientation", "rotate portrait", Page.Layout, "Rot"),
        new("Text and app size", "scaling dpi zoom", Page.Layout, "Scale"),
        new("Variable refresh rate", "vrr windows", Page.Layout, "Vrr"),
        new("Let apps control the monitor", "ddc ci not responding", Page.Help, "Ddc"),
        new("Reset the monitor", "factory default", Page.Help, "Reset"),
        new("Profiles", "save preset scene", Page.Profiles, "save"),
        new("Keep my brightness", "auto restore", Page.Settings, "keepB"),
        new("Time to confirm a risky change", "countdown revert seconds", Page.Settings, "count"),
        new("Start with Windows", "startup autostart boot", Page.Settings, "startup"),
    ];

    /// <param name="shown">False for rows this display does not have.</param>
    public static IReadOnlyList<SearchEntry> Find(string text, Func<SearchEntry, bool>? shown = null)
    {
        text = text.Trim();
        return text.Length == 0 ? [] : [.. All
            .Where(e => $"{e.Title} {e.Words}".Contains(text, StringComparison.CurrentCultureIgnoreCase) && (shown?.Invoke(e) ?? true))
            .Take(MaxResults)];
    }
}
