using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Odp.Core;
using Odp.Core.Windows;
using Page = Odp.Core.Page;

namespace Odp.App;

/// <summary>What a page needs from the window.</summary>
interface IPageHost
{
    void AskInput(int value, FrameworkElement from);
    Task CheckConnectionAsync(FrameworkElement from);
    Task ResetAsync(FrameworkElement from);
    void FocusPage();
}

/// <summary>One page: title, lead, undo and rows. Rows are built once and refreshed when something changes.</summary>
sealed partial class PageView : UserControl
{
    readonly Core.Panel _panel;
    readonly Button _undo;
    readonly TextBlock _undoText = new();
    readonly StackPanel _rows = new() { Spacing = 4 };
    readonly StackPanel _root;
    readonly Grid _header;
    readonly HashSet<UIElement> _headings = [];

    public List<SettingRow> Rows { get; } = [];
    /// <summary>Extra work on each refresh.</summary>
    public List<Action> Refreshers { get; } = [];
    /// <summary>Opens a closed group that contains the row.</summary>
    public Dictionary<string, Action> Openers { get; } = [];
    /// <summary>Holds messages that belong to no single row.</summary>
    public StackPanel Notices { get; } = new() { Spacing = 4 };
    public StackPanel Body => _rows;

    public PageView(Core.Panel panel, IPageHost host, string title, string lead)
    {
        _panel = panel;
        var heading = Ui.Text(title, "TitleTextBlockStyle");
        AutomationProperties.SetHeadingLevel(heading, AutomationHeadingLevel.Level1);
        _undo = Ui.Button("", async () =>
        {
            await panel.UndoAsync();
            if (!_undo!.IsEnabled) host.FocusPage();
        });
        _undo.Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { Ui.Icon("\uE7A7"), _undoText } };
        ToolTipService.SetToolTip(_undo, "Ctrl+Z");
        AutomationProperties.SetAcceleratorKey(_undo, "Ctrl+Z");
        _undo.VerticalAlignment = VerticalAlignment.Bottom;
        _undo.HorizontalAlignment = HorizontalAlignment.Left;
        var text = new StackPanel { Spacing = 4, Children = { heading, Ui.Text(lead, "LeadText") } };
        _header = new Grid { Margin = new(0, 0, 0, 16), ColumnSpacing = 16, Children = { text, _undo } };
        _header.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
        _header.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        _header.RowDefinitions.Add(new() { Height = GridLength.Auto });
        _header.RowDefinitions.Add(new() { Height = GridLength.Auto });
        _root = new StackPanel { Children = { _header, Notices, _rows } };
        Content = _root;
        IsTabStop = false;
    }

    public SettingRow Add(SettingRow row)
    {
        Rows.Add(row);
        _rows.Children.Add(row);
        return row;
    }

    public void Heading(string text)
    {
        var heading = Ui.Text(text, "BodyStrongTextBlockStyle");
        heading.Margin = new(0, 20, 0, 4);
        AutomationProperties.SetHeadingLevel(heading, AutomationHeadingLevel.Level2);
        _rows.Children.Add(heading);
        _headings.Add(heading);
    }

    public void SetNarrow(bool narrow)
    {
        _root.Margin = narrow ? new(12, 16, 12, 16) : new(24);
        _header.RowSpacing = narrow ? 8 : 0;
        Grid.SetColumn(_undo, narrow ? 0 : 1);
        Grid.SetRow(_undo, narrow ? 1 : 0);
        foreach (var row in Rows) row.SetNarrow(narrow);
    }

    public void Refresh()
    {
        _undoText.Text = _panel.UndoText;
        AutomationProperties.SetName(_undo, _panel.UndoText);
        _undo.IsEnabled = _panel.CanUndo;
        foreach (var row in Rows) row.Refresh?.Invoke();
        foreach (var r in Refreshers) r();
        // A heading without settings under it says nothing, for example while the monitor has not answered yet.
        bool any = false;
        foreach (var child in _rows.Children.Reverse())
            if (!_headings.Contains(child)) any |= child.Visibility == Visibility.Visible;
            else { Ui.Show((FrameworkElement)child, any); any = false; }
    }
}

/// <summary>Builds rows. Texts are the approved wording.</summary>
sealed class PageParts(Core.Panel panel, IPageHost host)
{
    const string MonitorOwner = "Monitor", WindowsOwner = "Windows", GpuOwner = "GPU", ButtonsOwner = "Monitor buttons only";
    /// <summary>Opened guides and groups stay open until the app exits, also when the pages are built again.</summary>
    static readonly HashSet<string> Open = [];

    ControlTable? Table => panel.Table;

    // ---- Shared with the flyout ----

    public static IReadOnlyList<Choice> Choices(Core.Panel panel, ControlId id)
    {
        var list = (panel.Table?.Values(id) ?? []).Select(v => new Choice(v.Value, v.Name)).ToList();
        // A value the model file does not know is shown, but cannot be chosen.
        if (panel.Table is not null && panel.State[id].Value is { } now && list.All(c => c.Value != now)) list.Insert(0, new(now, panel.ValueText(id, now), false));
        return list;
    }

    /// <summary>Changes when other controls have to be shown, for example for another monitor.</summary>
    public static string? TableKey(Core.Panel panel) => panel.Table is not { } t ? null
        : $"{t.Model?.DisplayName}|{string.Join(",", t.Readable.Order())}|{panel.Display.Current?.Identity.DevicePath}";

    public static bool IsWaiting(Core.Panel panel) => panel.State.Slow is not null || panel.State.Connection is ConnectionState.Searching or ConnectionState.Waiting;

    // ---- Messages in rows ----

    string Label(NoteAction action) => action switch
    {
        NoteAction.Undo => "Undo",
        NoteAction.TryAgain => "Try again",
        _ => $"Return to {(panel.State.CustomBase is { } b ? panel.ValueText(ControlId.Preset, b) : "")}",
    };

    void ShowNote(SettingRow row, bool mine) => row.SetNote(mine ? panel.Note : null, Label, panel.RunAsync);

    void MonitorState(SettingRow row, ControlId id)
    {
        var state = panel.State;
        if (state.Connection == ConnectionState.NotResponding) row.SetLock(state[id].Value is null ? "Unavailable until the monitor responds." : Texts.RowSilent);
        else if (panel.Ready && Table is { } table && panel.LockOf(id) is { } info)
            row.SetLock(Texts.LockReason(table, id, info, state[id].Value), Texts.WayOut(table, info), () => panel.LeaveLockAsync(id));
        else row.SetLock(null);
        row.SetWaiting(state.Slow == id || state.Connection is ConnectionState.Searching or ConnectionState.Waiting);
        row.SetChanging(panel.SwitchingRow == id);
        ShowNote(row, panel.Note?.Row == id);
    }

    // ---- Kinds of rows ----

    SettingRow? Level(ControlId id, string glyph, string description, string low, string high)
    {
        if (Table?.Offers(id) != true) return null;
        var level = new LevelControl(panel, id, description, (low, high));
        var row = new SettingRow(id.ToString(), glyph, panel.Name(id), description, MonitorOwner, level.Element);
        row.Refresh = () => { level.Refresh(); MonitorState(row, id); };
        return row;
    }

    static void AddTo(PageView page, SettingRow? row) { if (row is not null) page.Add(row); }

    void Group(PageView page, string glyph, string title, string description, params SettingRow?[] rows)
    {
        var members = rows.OfType<SettingRow>().ToList();
        if (members.Count == 0) return;
        string key = members[0].Key;
        var toggle = new Button { MinHeight = 32 };
        void Show(bool open)
        {
            if (open) Open.Add(key); else Open.Remove(key);
            toggle.Content = open ? "Hide" : "Show";
            AutomationProperties.SetName(toggle, $"{toggle.Content}, {title}");
            foreach (var m in members) Ui.Show(m, open);
        }
        toggle.Click += (_, _) => Show(!Open.Contains(key));
        page.Add(new SettingRow("group " + key, glyph, title, description, null, toggle));
        foreach (var m in members)
        {
            page.Add(m);
            page.Openers[m.Key] = () => Show(true);
        }
        Show(Open.Contains(key));
    }

    void Buttons(PageView page, ControlId id, string glyph, string title, string description)
    {
        var section = Table?.Model?.Buttons;
        bool known = section?.Guides.ContainsKey(id) == true;
        if (!known && id != ControlId.Ddc) return;
        if (!known) { page.Add(new SettingRow(id.ToString(), glyph, title, description, ButtonsOwner, null)); return; }
        var guide = new ButtonGuide(id, section!);
        var toggle = new Button { MinHeight = 32 };
        var row = page.Add(new SettingRow(id.ToString(), glyph, title, description, ButtonsOwner, toggle));
        row.Extra.Style = Ui.Style("StripStyle");
        row.Extra.Padding = new(48, 16, 16, 16);
        row.Extra.Child = guide;
        void Show(bool open)
        {
            if (open) Open.Add(row.Key); else Open.Remove(row.Key);
            toggle.Content = open ? "Hide steps" : "Show steps";
            AutomationProperties.SetName(toggle, $"{toggle.Content}, {title}");
            Ui.Show(row.Extra, open);
        }
        toggle.Click += (_, _) => Show(!Open.Contains(row.Key));
        Show(Open.Contains(row.Key));
        bool inGameMenu = section!.Guides[id].Menu == "Game Setting";
        row.Refresh = () =>
        {
            // These modes hold contrast, which is how the model file marks modes that take over the picture.
            bool blocked = inGameMenu && panel.Ready && panel.LockOf(ControlId.Contrast) is { Cause: ControlId.Game };
            Ui.Show(guide.Hint, blocked);
            if (blocked) guide.Hint.Text = $"{panel.ValueText(ControlId.Game, panel.State[ControlId.Game].Value ?? 0)} mode may block this setting. Turn off game mode first.";
        };
    }

    static SettingRow LinkOut(string key, string glyph, string title, string description, string owner, string button, string app, Func<bool> open)
    {
        SettingRow? row = null;
        var link = Ui.Button(button, () =>
        {
            row!.SetNote(null, _ => "", _ => Task.CompletedTask);
            if (!open()) row.SetNote(new(null, true, $"{app} couldn’t be opened."), _ => "", _ => Task.CompletedTask);
        }, "\uE8A7");
        AutomationProperties.SetHelpText(link, "Opens outside this app");
        return row = new SettingRow(key, glyph, title, description, owner, link);
    }

    void Amd(PageView page, string key, string glyph, string title, string description)
    {
        string card = panel.Display.Current?.GraphicsCard ?? "";
        if (!card.Contains("AMD", StringComparison.OrdinalIgnoreCase) && !card.Contains("Radeon", StringComparison.OrdinalIgnoreCase)) return;
        if (Links.HasAmdSoftware) { page.Add(LinkOut(key, glyph, title, description, GpuOwner, "Open AMD Software", "AMD Software", Links.OpenAmdSoftware)); return; }
        var row = page.Add(new SettingRow(key, glyph, title, description, GpuOwner, null));
        row.SetLock("AMD Software wasn’t found. Look for it in the Start menu.");
    }

    void WindowsMode(PageView page, ControlId id, string glyph, string description, Func<DisplayMode, IReadOnlyList<Choice>> choices,
        Func<DisplayMode, int> current, Func<DisplayMode, int, DisplayMode?> target, Action<SettingRow>? more = null)
    {
        string title = panel.Name(id);
        var combo = new ComboControl(title, description, () => panel.Mode is { } m ? choices(m) : [], () => panel.Mode is { } m ? current(m) : null,
            () => panel.Mode is not null && panel.Modes.Running is null,
            v => panel.Mode is { } m && target(m, v) is { } mode ? panel.TryModeAsync(id, mode) : Task.CompletedTask);
        var row = page.Add(new SettingRow(id.ToString(), glyph, title, description, WindowsOwner, combo.Element));
        row.Refresh = () => { combo.Refresh(); more?.Invoke(row); ShowNote(row, panel.Note?.Row == id); };
    }

    static SettingRow Switch(string key, string glyph, string title, string description, Func<bool> get, Action<bool> set)
    {
        var toggle = new ToggleSwitch { OnContent = "On", OffContent = "Off", MinWidth = 0 };
        AutomationProperties.SetName(toggle, title);
        AutomationProperties.SetHelpText(toggle, description);
        bool updating = false;
        var row = new SettingRow(key, glyph, title, description, null, toggle);
        row.Refresh = () => { updating = true; toggle.IsOn = get(); updating = false; };
        toggle.Toggled += (_, _) => { if (!updating) { set(toggle.IsOn); row.Refresh(); } };
        return row;
    }

    static InfoBar Warning(string text) => new() { Severity = InfoBarSeverity.Warning, IsClosable = false, IsOpen = true, Message = text };

    // ---- Pages ----

    public PageView Build(Page page, StartupEntry startup)
    {
        var (lead, fill) = page switch
        {
            Page.Picture => ("Brightness and color. Changes happen right away, and Undo reverses them.", (Action<PageView>)Picture),
            Page.Gaming => ("Smoother and clearer motion, and the monitor’s game modes.", Gaming),
            Page.Input => ("Which cable the monitor shows, and headphone volume.", InputAndSound),
            Page.Layout => ("Sharpness and size of everything on screen. These belong to Windows.", Layout),
            Page.Profiles => ("Save a set of settings and return to it in one click.", ProfileList),
            Page.Help => ("Fix a monitor that does not respond, see technical details, or start over.", Help),
            _ => ("How this app behaves.", p => AppSettings(p, startup)),
        };
        var view = new PageView(panel, host, SearchIndex.PageNames[page], lead);
        fill(view);
        return view;
    }

    void Picture(PageView page)
    {
        AddTo(page, Level(ControlId.Brightness, "\uE706", "How bright the screen is.", "Dark", "Bright"));
        AddTo(page, Level(ControlId.Contrast, "\uE7A1", "The difference between light and dark areas.", "Soft", "Strong"));
        if (Table?.Offers(ControlId.Preset) == true)
        {
            string text = Table.Model is null ? "" : "Warm looks more yellow, cool looks more blue. sRGB aims for standard web colors.";
            var preset = new PresetControl(panel, text, false);
            var row = page.Add(new SettingRow(nameof(ControlId.Preset), "\uE790", panel.Name(ControlId.Preset), text, MonitorOwner, preset.Element));
            row.Refresh = () => { preset.Refresh(); MonitorState(row, ControlId.Preset); };
        }
        AddTo(page, Level(ControlId.Sharpness, "\uE7B3", "How crisp edges look. High values add outlines around text.", "Soft", "Crisp"));

        page.Heading("Comfort");
        page.Add(LinkOut("Night", "\uE708", "Night light", "Makes the whole screen warmer on a schedule.", WindowsOwner, "Open Night light", "Night light", () => Links.Settings(Links.NightLight)));
        Buttons(page, ControlId.Blue, "\uE708", "Low blue light", "Makes the picture warmer for evening use. Similar to Windows night light, so use one or the other.");

        page.Heading("Fine tuning");
        Group(page, "\uE790", "Red, green and blue levels", Table?.Model is null ? "For matching two screens or using measured values." : "For matching two screens or using measured values. Changes switch color warmth to Custom.",
            Level(ControlId.R, "\uE790", "Red strength.", "Less", "More"), Level(ControlId.G, "\uE790", "Green strength.", "Less", "More"), Level(ControlId.B, "\uE790", "Blue strength.", "Less", "More"));
        Group(page, "\uE793", "Dark-area levels (black level)", "Raises or lowers red, green and blue in the darkest parts of the picture.",
            Level(ControlId.Br, "\uE793", "Red strength in the darkest parts.", "Darker", "Lighter"), Level(ControlId.Bg, "\uE793", "Green strength in the darkest parts.", "Darker", "Lighter"),
            Level(ControlId.Bb, "\uE793", "Blue strength in the darkest parts.", "Darker", "Lighter"));
        Buttons(page, ControlId.Gamma, "\uE7A1", "Midtone brightness (gamma)", "Lightens or darkens grays. Black and white stay the same.");
        Amd(page, "Amdcolor", "\uE950", "Extra color adjustments", "AMD Software can change color a second time before the picture reaches the monitor. If colors look wrong here, check it is off there.");
    }

    void Gaming(PageView page)
    {
        if (Table?.Offers(ControlId.Game) == true)
        {
            const string text = "Ready-made settings. FPS, RTS and Racing also fix brightness and color. Gamer 1 to 3 fix color only.";
            var combo = new ComboControl("Game mode", text, () => Choices(panel, ControlId.Game), () => panel.State[ControlId.Game].Value,
                () => panel.Ready && panel.State[ControlId.Game].Value is not null, v => panel.ChangeAsync(ControlId.Game, v), () => panel.IsSwitching);
            var row = page.Add(new SettingRow(nameof(ControlId.Game), "\uE7FC", "Game mode", text, MonitorOwner, combo.Element));
            row.Refresh = () => { combo.Refresh(); MonitorState(row, ControlId.Game); };
        }
        WindowsMode(page, ControlId.Refresh, "\uE916", "How many times a second the picture updates. Higher looks smoother.",
            m => [.. ModeChangeService.Rates(panel.AllModes, m).Select((hz, i) => new Choice(hz, i == 0 ? $"{hz} Hz (highest)" : $"{hz} Hz"))],
            m => m.Hertz, (m, hz) => m with { Hertz = hz });

        page.Heading("Smooth motion");
        Amd(page, "Freesync", "\uE895", "Adaptive sync (FreeSync)", "Matches the screen to the game’s frame rate to stop tearing.");
        Buttons(page, ControlId.Osdsync, "\uE895", "Adaptive sync on the monitor", "Must be on at the monitor before the graphics card can use it. DP Capability, under OSD Setup, must be 1.2.");
        Buttons(page, ControlId.Overdrive, "\uEC4A", "Motion sharpness (overdrive)", "Reduces trails behind moving objects. Too high adds bright halos.");
        Buttons(page, ControlId.Mbr, "\uE7B3", "Motion blur reduction (MBR)", "Makes motion clearer but dims the picture. Needs more than 75 Hz, and adaptive sync must be off.");
        if (Table?.Model is null) return;
        page.Heading("Seeing more in games");
        Buttons(page, ControlId.Shadow, "\uE793", "Shadow detail (shadow control)", "Lightens or darkens the darkest areas so you can see into shadows.");
        Buttons(page, ControlId.Cross, "\uE7C1", "Crosshair (dial point)", "Shows an aiming mark in the center of the screen.");
        Buttons(page, ControlId.Frame, "\uE9D2", "Frame rate counter", "Shows how many frames a second the screen is drawing.");
    }

    void InputAndSound(PageView page)
    {
        if (Table?.Offers(ControlId.Input) == true)
        {
            string text = $"The cable the monitor is showing. This PC uses {panel.Display.Current?.Connection}.";
            FrameworkElement? element = null;
            var input = new InputControl(panel, text, v => host.AskInput(v, element!));
            element = input.Element;
            var row = page.Add(new SettingRow(nameof(ControlId.Input), "\uE8AB", "Input", text, MonitorOwner, element));
            row.Refresh = () => { input.Refresh(); MonitorState(row, ControlId.Input); };
        }
        AddTo(page, Level(ControlId.Volume, "\uE767", Table?.Model is null ? "Separate from the Windows volume."
            : "For headphones plugged into the monitor. It has no speakers. Separate from the Windows volume.", "Quiet", "Loud"));
    }

    void Layout(PageView page)
    {
        (int Width, int Height)? Native(DisplayMode m) => panel.Display.Current?.Native is not { } n ? null : m.Orientation % 2 == 0 ? n : (n.Height, n.Width);
        WindowsMode(page, ControlId.Res, "\uE740", "Anything but the screen’s own size looks softer.",
            m => [.. ModeChangeService.Sizes(panel.AllModes).Select(s => new Choice(s.Width << 16 | s.Height, Texts.Size(s.Width, s.Height) + (s == Native(m) ? " (best)" : "")))],
            m => m.Width << 16 | m.Height, (m, v) => ModeChangeService.WithSize(panel.AllModes, m, v >> 16, v & 0xFFFF),
            row => { if (panel.Mode is { } m && Native(m) is { } n) row.Description.Text = $"{Texts.Size(n.Width, n.Height)} matches this screen exactly. Anything else looks softer."; });
        WindowsMode(page, ControlId.Rot, "\uE7AD", "Turn the picture if the screen is on its side.",
            _ => [.. Enumerable.Range(0, 4).Select(o => new Choice(o, Texts.Orientation(o)))], m => m.Orientation, ModeChangeService.WithOrientation);
        var scale = page.Add(LinkOut("Scale", "\uE8E9", "Text and app size (scaling)", "Windows does not let other apps change this.", WindowsOwner, "Open Display settings", "Display settings", () => Links.Settings(Links.Display)));
        scale.Refresh = () =>
        {
            if (panel.Display.Current is { } d && DisplayFinder.Scale(d.GdiName) is { } percent) scale.Description.Text = $"Now {percent}%. Windows does not let other apps change this.";
        };
        page.Add(LinkOut("Vrr", "\uE895", "Variable refresh rate", "An extra Windows switch for some older games. Most people can leave it alone.", WindowsOwner, "Open Graphics settings", "Graphics settings", () => Links.Settings(Links.Graphics)));
    }

    void ProfileList(PageView page)
    {
        if (panel.ProfilesDamaged) page.Notices.Children.Add(Warning("Your profiles couldn’t be read. The damaged file was kept."));
        var list = new StackPanel { Spacing = 4 };
        var result = new SettingRow("result", null, "", "", null, null) { Visibility = Visibility.Collapsed };
        page.Body.Children.Add(list);
        page.Body.Children.Add(result);
        page.Heading("Save what you have now");
        var name = new TextBox { Width = 190, MaxLength = ProfileStore.MaxName, PlaceholderText = "For example, Evening", IsSpellCheckEnabled = false };
        AutomationProperties.SetName(name, "Profile name");
        SettingRow? form = null;
        form = page.Add(new SettingRow("save", "\uE74E", "Profile name", "Saves game mode, color warmth, brightness, contrast and custom color levels.", null,
            new WrapPanel { Children = { name, Ui.Button("Save profile", Save) } }));
        name.KeyDown += (_, e) => { if (e.Key == global::Windows.System.VirtualKey.Enter) { e.Handled = true; Save(); } };
        void Save()
        {
            string? problem = panel.SaveProfile(name.Text);
            form!.SetNote(problem is null ? null : new(null, true, problem), _ => "", _ => Task.CompletedTask);
            if (problem is null) name.Text = "";
            name.Focus(FocusState.Programmatic);
        }

        IReadOnlyList<Profile> shown = [];
        var use = new List<(Button Button, Profile Profile)>();
        string? table = null;
        page.Refreshers.Add(() =>
        {
            var profiles = panel.Profiles.Profiles;
            if (list.Children.Count == 0 || table != TableKey(panel) || !profiles.SequenceEqual(shown))
            {
                (shown, table) = ([.. profiles], TableKey(panel));
                foreach (var old in list.Children.OfType<SettingRow>()) page.Rows.Remove(old);
                list.Children.Clear();
                use.Clear();
                foreach (var p in shown)
                {
                    var useIt = Ui.Button("Use", () => _ = panel.UseProfileAsync(p), null, $"Use {p.Name}");
                    var delete = Ui.Button("Delete", () => { panel.DeleteProfile(p); host.FocusPage(); }, null, $"Delete {p.Name}");
                    var row = new SettingRow("profile", "\uE8FD", p.Name, Texts.Describe(Table, p), null, new WrapPanel { Children = { useIt, delete } });
                    page.Rows.Add(row);
                    list.Children.Add(row);
                    use.Add((useIt, p));
                }
                if (shown.Count == 0) list.Children.Add(Ui.Text("No profiles yet.", "LeadText"));
                page.SetNarrow(page.XamlRoot?.Size.Width <= MainWindow.NarrowWidth);
            }
            foreach (var (button, profile) in use)
            {
                button.IsEnabled = panel.CanUse(profile);
                Ui.SetBusy(button, panel.IsSwitching);
            }
            var note = panel.Note is { Row: null } n ? n : null;
            Ui.Show(result, note is not null);
            result.SetNoteOnly(note, Label, panel.RunAsync);
        });
    }

    void Help(PageView page)
    {
        page.Heading("If the monitor does not respond");
        Buttons(page, ControlId.Ddc, "\uE8CE", "Let apps control the monitor (DDC/CI)", "If this is off, no app can change the monitor.");
        Button? check = null;
        check = Ui.Button("Check now", () => _ = host.CheckConnectionAsync(check!));
        page.Add(new SettingRow("check", "\uE72C", "Check the connection again", "Also try this after a graphics driver update, which can stop monitor control.", null, check));

        page.Heading("Technical details");
        var table = new Grid { ColumnSpacing = 16, RowSpacing = 8, Padding = new(16, 12, 16, 12) };
        table.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        table.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
        page.Body.Children.Add(new Border { Style = Ui.Style("CardStyle"), Child = table });
        IReadOnlyList<(string, string)> shown = [];
        page.Refreshers.Add(() =>
        {
            var details = Details();
            if (details.SequenceEqual(shown)) return;
            shown = details;
            table.Children.Clear();
            table.RowDefinitions.Clear();
            foreach (var (label, value) in details)
            {
                var cells = new[] { Ui.Text(label, "LeadText"), Ui.Text(value) };
                cells[1].IsTextSelectionEnabled = true;
                for (int i = 0; i < 2; i++) { Grid.SetRow(cells[i], table.RowDefinitions.Count); Grid.SetColumn(cells[i], i); table.Children.Add(cells[i]); }
                table.RowDefinitions.Add(new() { Height = GridLength.Auto });
            }
        });
        var failed = Ui.Text("The report wasn’t copied. Try again.");
        failed.Visibility = Visibility.Collapsed;
        Button? copy = null;
        copy = Ui.Button("Copy report", async () =>
        {
            bool ok = CopyText(panel.Report());
            Ui.Show(failed, !ok);
            Ui.Announce(copy!, ok ? "Report copied" : failed.Text);
            if (!ok) return;
            copy!.Content = "Copied";
            await Task.Delay(3000);
            copy.Content = "Copy report";
        });
        copy.Margin = new(0, 4, 0, 0);
        page.Body.Children.Add(copy);
        page.Body.Children.Add(failed);

        // Shown only once the reset has been proven on this model.
        if (Table is not { } t || !t.Offers(ControlId.Reset) || t.Spec(ControlId.Reset).Evidence == "Untested") return;
        page.Heading("Start over");
        Button? reset = null;
        reset = Ui.Button("Reset monitor…", () => _ = host.ResetAsync(reset!));
        var row = page.Add(new SettingRow(nameof(ControlId.Reset), "\uE777", "Reset the monitor", "Returns every monitor setting to how it left the factory. This cannot be undone.", MonitorOwner, reset));
        row.Refresh = () =>
        {
            reset.IsEnabled = panel.Ready;
            row.SetLock(panel.State.Connection == ConnectionState.NotResponding ? "Unavailable until the monitor responds." : null);
            ShowNote(row, panel.Note?.Row == ControlId.Reset);
        };
    }

    List<(string, string)> Details()
    {
        var details = new List<(string, string)>();
        if (panel.Display.Current is { } d)
        {
            string edid = d.Identity.EdidName ?? d.Identity.EdidId;
            details.Add(("Display", (d.Model is { } m ? $"{m.DisplayName} series (reports as {edid})" : edid) + (d.Year is { } y ? $", made {y}" : "")));
            details.Add(("Connected to", $"{d.GraphicsCard}, {d.Connection}"));
            string? version = Capabilities.Parse(panel.Display.Memory.Capabilities).Version;
            string status = panel.State.Connection switch { ConnectionState.Ready => "Working", ConnectionState.NotResponding => "No reply", ConnectionState.Refused => "Off", _ => "Waiting" };
            details.Add(("Monitor control", $"{status} (DDC/CI{(version is null ? "" : $", MCCS {version}")})"));
        }
        var ignored = panel.Display.All.Where(o => o != panel.Display.Current).Select(o => (o.Identity.EdidName ?? "Unnamed display") + (o.Access == WriteAccess.Virtual ? " (virtual)" : "")).ToList();
        if (ignored.Count > 0) details.Add(("Ignored", string.Join(", ", ignored)));
        return details;
    }

    static bool CopyText(string text)
    {
        try
        {
            var data = new global::Windows.ApplicationModel.DataTransfer.DataPackage();
            data.SetText(text);
            global::Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(data);
            global::Windows.ApplicationModel.DataTransfer.Clipboard.Flush();
            return true;
        }
        catch (System.Runtime.InteropServices.COMException e) { Log.Error("copy", e); return false; } // another app holds the clipboard
    }

    void AppSettings(PageView page, StartupEntry startup)
    {
        if (panel.SettingsDamaged) page.Notices.Children.Add(Warning("Your settings couldn’t be read, so the standard ones are used. The damaged file was kept."));
        var cannotSave = Warning("Your settings can’t be saved on this PC. They last until you close the app.");
        page.Notices.Children.Add(cannotSave);
        page.Refreshers.Add(() => Ui.Show(cannotSave, panel.CannotSave));

        page.Add(Switch("keepB", "\uE706", "Keep my brightness", "When a color or game mode changes brightness, set it back to yours if the monitor allows it. Brightness held by sRGB or a game mode always comes back when you leave it.",
            () => panel.Settings.KeepBrightness, panel.SetKeepBrightness));
        const string text = "How long you have to keep a new display setting before it goes back.";
        var count = new ComboControl("Time to confirm", text, () => [.. Core.AppSettings.Counts.Select(c => new Choice(c, $"{c} seconds"))], () => panel.Settings.ConfirmSeconds,
            () => true, v => { panel.SetConfirmSeconds(v); return Task.CompletedTask; });
        page.Add(new SettingRow("count", "\uE916", "Time to confirm a risky change", text, null, count.Element) { Refresh = count.Refresh });
        SettingRow? start = null;
        start = page.Add(Switch("startup", "\uE7E8", "Start with Windows", "Keeps quick controls ready next to the clock.", () => startup.IsOn, on =>
            start!.SetNote(startup.Set(on) ? null : new(null, true, "Windows didn’t accept this. The folder path may be too long."), _ => "", _ => Task.CompletedTask)));
    }
}
