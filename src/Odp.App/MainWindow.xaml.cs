using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Odp.Core;
using Odp.Core.Windows;
using Windows.Graphics;
using Windows.System;
using Page = Odp.Core.Page;

namespace Odp.App;

public sealed partial class MainWindow : Window, IPageHost
{
    public const double NarrowWidth = 640;
    static readonly (Page Page, string Glyph)[] PageList =
        [(Page.Picture, "\uE706"), (Page.Gaming, "\uE7FC"), (Page.Input, "\uE8AB"), (Page.Layout, "\uE7F4"), (Page.Profiles, "\uE8FD"), (Page.Help, "\uE9D9"), (Page.Settings, "\uE713")];

    sealed record Suggestion(SearchEntry? Entry)
    {
        public override string ToString() => Entry is null ? Texts.NothingLikeIt : $"{Entry.Title} in {SearchIndex.PageNames[Entry.Page]}";
    }

    readonly Core.Panel _panel;
    readonly StartupEntry _startup;
    readonly PageParts _parts;
    readonly Dictionary<Page, PageView> _pages = [];
    readonly InfoBar _silent, _refused, _untested;
    readonly Button _howToFix;
    Page _page = Page.Picture;
    SettingRow? _found;
    ContentDialog? _dialog;
    string? _table;
    bool _placed, _narrow, _open, _wasSilent;

    /// <summary>The close button was used.</summary>
    public event Action? CloseRequested;

    public MainWindow(Core.Panel panel, StartupEntry startup)
    {
        (_panel, _startup) = (panel, startup);
        _parts = new(panel, this);
        InitializeComponent();
        Title = "Open Display Panel";
        SystemBackdrop = new MicaBackdrop();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(Bar);
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "app.ico"));
        AppWindow.Closing += (_, e) => { e.Cancel = true; _open = false; CloseRequested?.Invoke(); };

        foreach (var (page, glyph) in PageList)
        {
            var item = new NavigationViewItem { Content = SearchIndex.PageNames[page], Icon = Ui.Icon(glyph), Tag = page };
            ToolTipService.SetToolTip(item, SearchIndex.PageNames[page]);
            (page == Page.Settings ? Nav.FooterMenuItems : Nav.MenuItems).Add(item);
        }
        Nav.SelectionChanged += (_, e) => { if (e.SelectedItem is NavigationViewItem { Tag: Page page }) Show(page); };
        Nav.DisplayModeChanged += (_, _) => Bar.IsPaneToggleButtonVisible = Nav.DisplayMode == NavigationViewDisplayMode.Minimal;
        Bar.PaneToggleRequested += (_, _) => Nav.IsPaneOpen = !Nav.IsPaneOpen;

        _howToFix = Ui.Button("How to fix it", () => GoTo(Page.Help));
        Button? again = null;
        again = Ui.Button("Check again", () => _ = CheckConnectionAsync(again!));
        _silent = new() { Severity = InfoBarSeverity.Error, IsClosable = false, Title = "The monitor isn’t responding.", Message = "Windows settings still work. Monitor settings show their last known values.",
            Content = new WrapPanel { Margin = new(0, 0, 0, 12), Children = { again, _howToFix } } };
        _refused = new() { Severity = InfoBarSeverity.Warning, IsClosable = false };
        _untested = new() { Severity = InfoBarSeverity.Informational, Title = "This display has not been tested with this app.", Message = "Only settings the display itself reports are shown." };
        bool dismissed = false;
        _untested.Closed += (_, e) => dismissed |= e.Reason == InfoBarCloseReason.CloseButton;
        foreach (var bar in new[] { _silent, _refused, _untested })
        {
            bar.Margin = new(16, 8, 16, 0);
            Bars.Children.Add(bar);
        }

        Search.TextChanged += (_, e) => { if (e.Reason == AutoSuggestionBoxTextChangeReason.UserInput) Suggest(); };
        Search.QuerySubmitted += (sender, e) =>
        {
            var entry = e.ChosenSuggestion is Suggestion s ? s.Entry : SearchIndex.Find(Search.Text, IsShown).FirstOrDefault();
            if (entry is not null) _ = OpenAsync(entry);
        };
        Root.SizeChanged += (_, e) => Resize(e.NewSize.Width);
        Root.PreviewKeyDown += OnKey;
        Scroller.LostFocus += (_, _) => Scroller.IsTabStop = false;
        Activated += (sender, e) =>
        {
            if (e.WindowActivationState == WindowActivationState.Deactivated || !_open) return;
            _ = _panel.ActivatedAsync();
            if (_panel.Modes.Running is not null && _dialog is null) _ = KeepDialogAsync();
        };
        Tip.ActionButtonClick += (_, _) => { Links.Settings(Links.Taskbar); Tip.IsOpen = false; };

        panel.Changed += () => { Refresh(dismissed); };
        panel.Announced += text => { if (_open) Ui.Announce(Scroller, text); };
        panel.Modes.Started += () => { if (_open) _ = KeepDialogAsync(); };
        Nav.SelectedItem = Nav.MenuItems[0];
    }

    // ---- Window ----

    /// <summary>Shows the window. With an input, it also asks whether to switch to it.</summary>
    internal async void Open(int? input = null)
    {
        if (!_placed) Place();
        _open = true;
        AppWindow.Show(true);
        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } p) p.Restore();
        Activate();
        Refresh(false);
        if (input is not { } value) return;
        GoTo(Page.Input);
        await Task.Yield();
        AskInput(value, Scroller);
    }

    void Place()
    {
        _placed = true;
        double scale = global::Windows.Win32.PInvoke.GetDpiForWindow((global::Windows.Win32.Foundation.HWND)WinRT.Interop.WindowNative.GetWindowHandle(this)) / 96.0;
        var work = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        int w = Math.Min((int)(1180 * scale), work.Width), h = Math.Min((int)(760 * scale), work.Height);
        if (AppWindow.Presenter is OverlappedPresenter p)
        {
            p.PreferredMinimumWidth = (int)(320 * scale);
            p.PreferredMinimumHeight = (int)(400 * scale);
        }
        AppWindow.MoveAndResize(new RectInt32(work.X + (work.Width - w) / 2, work.Y + (work.Height - h) / 2, w, h));
    }

    void Resize(double width)
    {
        bool narrow = width <= NarrowWidth;
        Bar.Title = narrow ? "" : "Open Display Panel";
        bool below = width < 520;
        if (below != (SearchRow.Child is not null))
        {
            if (below) { Bar.Content = null; SearchRow.Child = Search; }
            else { SearchRow.Child = null; Bar.Content = Search; }
            Search.HorizontalAlignment = below ? HorizontalAlignment.Stretch : HorizontalAlignment.Center;
            Ui.Show(SearchRow, below);
        }
        Search.Width = below ? double.NaN : Math.Clamp(width - (narrow ? 310 : 440), 120, 420); // leaves room for the title, the window buttons and dragging
        if (narrow == _narrow && Host.Children.Count > 0) return;
        _narrow = narrow;
        foreach (var page in _pages.Values) page.SetNarrow(narrow);
    }

    void OnKey(object sender, KeyRoutedEventArgs e)
    {
        var focused = FocusManager.GetFocusedElement(Root.XamlRoot) as DependencyObject;
        if (e.Key == VirtualKey.Z && IsDown(VirtualKey.Control) && !IsDown(VirtualKey.Shift) && !IsDown(VirtualKey.Menu))
        {
            // In the two free text boxes, Ctrl+Z undoes typing.
            if (focused is TextBox && (Ui.IsInside(focused, Search) || AutomationProperties.GetName(focused) == "Profile name")) return;
            e.Handled = true;
            _ = _panel.UndoAsync();
        }
        else if (e.Key == VirtualKey.F6)
        {
            e.Handled = true;
            // Search, page list, page content, and around
            int now = Ui.IsInside(focused, Search) ? 0 : Ui.IsInside(focused, Scroller) || Ui.IsInside(focused, Bars) ? 2 : 1;
            int next = (now + (IsDown(VirtualKey.Shift) ? 2 : 1)) % 3;
            if (next == 0) Search.Focus(FocusState.Keyboard);
            else if (next == 1) (Nav.SelectedItem as NavigationViewItem)?.Focus(FocusState.Keyboard);
            else if (!Ui.FocusFirst(Scroller, FocusState.Keyboard)) FocusPage();
        }
    }

    static bool IsDown(VirtualKey key) => Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(global::Windows.UI.Core.CoreVirtualKeyStates.Down);

    // ---- Pages ----

    void GoTo(Page page)
    {
        foreach (var item in Nav.MenuItems.Concat(Nav.FooterMenuItems).OfType<NavigationViewItem>())
            if (item.Tag is Page p && p == page) Nav.SelectedItem = item;
        FocusPage();
    }

    void Show(Page page)
    {
        _page = page;
        ClearFound();
        Put(); // first, because clearing the message redraws the current page
        _panel.ClearNote();
        Scroller.ChangeView(null, 0, null, true);
    }

    void Put()
    {
        if (!_pages.TryGetValue(_page, out var view))
        {
            _pages[_page] = view = _parts.Build(_page, _startup);
            view.SetNarrow(_narrow);
        }
        AutomationProperties.SetName(Scroller, SearchIndex.PageNames[_page]);
        Host.Children.Clear();
        Host.Children.Add(view);
        view.Refresh();
    }

    void Refresh(bool untestedDismissed)
    {
        // Nothing is redrawn while hidden. Opening the window refreshes it.
        if (!_open) return;
        string? table = PageParts.TableKey(_panel);
        if (table != _table) // another display, or the first one found
        {
            _table = table;
            _pages.Clear();
            Put();
        }
        else _pages[_page].Refresh();

        var connection = _panel.State.Connection;
        bool silent = connection == ConnectionState.NotResponding, refused = connection == ConnectionState.Refused;
        if (silent && !_wasSilent && _open)
        {
            Ui.Announce(Scroller, $"{_silent.Title} {_silent.Message}");
            if (FocusManager.GetFocusedElement(Root.XamlRoot) is null or Control { IsEnabled: false }) FocusPage();
        }
        _wasSilent = silent;
        _silent.IsOpen = silent;
        Ui.Show(_howToFix, _page != Page.Help);
        bool unclear = _panel.Display.Current is { Access: WriteAccess.Ambiguous };
        _refused.Title = unclear ? "The app can’t tell your displays apart." : "No display here can be controlled.";
        _refused.Message = unclear ? "Monitor settings are off so that the wrong display is not changed. Windows settings still work." : "Windows settings still work.";
        _refused.IsOpen = refused;
        _untested.IsOpen = !untestedDismissed && !silent && _panel.Table is { Model: null };
        foreach (var bar in new[] { _silent, _refused, _untested }) Ui.Show(bar, bar.IsOpen);
        if (_panel.Ready && !_panel.Settings.TipShown && !Tip.IsOpen)
        {
            _panel.SetTipShown();
            Tip.IsOpen = true;
        }
    }

    /// <summary>The page takes the focus from code, but is not a tab stop.</summary>
    public void FocusPage()
    {
        Scroller.IsTabStop = true;
        Scroller.Focus(FocusState.Programmatic);
    }

    // ---- Search ----

    bool IsShown(SearchEntry entry)
    {
        if (!Enum.TryParse<ControlId>(entry.Target, out var id)) return true;
        return id switch
        {
            ControlId.Amdcolor or ControlId.Freesync => _panel.Display.Current?.GraphicsCard is { } c && (c.Contains("AMD") || c.Contains("Radeon")),
            ControlId.Reset => _panel.Table is { } t && t.Offers(id) && t.Spec(id).Evidence != "Untested",
            ControlId.Overdrive or ControlId.Mbr or ControlId.Shadow or ControlId.Frame or ControlId.Cross or ControlId.Blue or ControlId.Gamma or ControlId.Osdsync => _panel.Table?.Model?.Buttons.Guides.ContainsKey(id) == true,
            ControlId.Refresh or ControlId.Res or ControlId.Rot or ControlId.Night or ControlId.Scale or ControlId.Vrr or ControlId.Ddc => true,
            _ => _panel.Table?.Offers(id) == true,
        };
    }

    void Suggest()
    {
        var found = SearchIndex.Find(Search.Text, IsShown).Select(e => new Suggestion(e)).ToList();
        if (found.Count == 0 && Search.Text.Trim().Length > 0) found.Add(new(Entry: null));
        Search.ItemsSource = found;
    }

    async Task OpenAsync(SearchEntry entry)
    {
        Search.Text = "";
        Search.ItemsSource = null;
        Search.IsSuggestionListOpen = false;
        GoTo(entry.Page);
        var view = _pages[_page];
        if (view.Openers.TryGetValue(entry.Target, out var open)) open();
        if (view.Rows.FirstOrDefault(r => r.Key == entry.Target) is not { } row) return;
        ClearFound();
        _found = row;
        row.MarkFound(true);
        view.UpdateLayout();
        bool animate = new global::Windows.UI.ViewManagement.UISettings().AnimationsEnabled;
        row.StartBringIntoView(new() { VerticalAlignmentRatio = 0.5, AnimationDesired = animate });
        await Task.Delay(50); // the suggestion list gives the focus back to the box first
        if (!row.FocusControl()) FocusPage();
    }

    void ClearFound()
    {
        _found?.MarkFound(false);
        _found = null;
    }

    // ---- Dialogs. Only one can be open. ----

    async Task<ContentDialogResult> ShowAsync(ContentDialog dialog, FrameworkElement? from)
    {
        if (_dialog is not null) return ContentDialogResult.None;
        _dialog = dialog;
        dialog.XamlRoot = Root.XamlRoot;
        dialog.Style = (Style)Application.Current.Resources["DefaultContentDialogStyle"];
        try { return await dialog.ShowAsync(); }
        finally
        {
            _dialog = null;
            if (from is null || !(from is Control c && c.Focus(FocusState.Programmatic) || Ui.FocusFirst(from))) FocusPage();
        }
    }

    /// <summary>Puts the starting focus on the safe button without making it the accent button.</summary>
    static void FocusSafeButton(ContentDialog dialog) => dialog.Opened += (_, _) => dialog.DispatcherQueue.TryEnqueue(() =>
    {
        foreach (var popup in VisualTreeHelper.GetOpenPopupsForXamlRoot(dialog.XamlRoot))
            if (popup.Child is not null && Ui.Descendants(popup.Child).Prepend(popup.Child).OfType<Button>().FirstOrDefault(b => b.Name == "CloseButton") is { } close) { close.Focus(FocusState.Programmatic); return; }
    });

    async Task KeepDialogAsync()
    {
        if (_panel.Modes.Running is not { } trial) return;
        _dialog?.Hide();
        for (int i = 0; i < 20 && _dialog is not null; i++) await Task.Delay(25);
        if (_dialog is not null || _panel.Modes.Running != trial) return;
        string old = Texts.Mode(trial.Control, trial.Old), now = Texts.Mode(trial.Control, trial.New);
        var text = Ui.Text("");
        var progress = new ProgressBar { Maximum = trial.Limit.TotalSeconds };
        AutomationProperties.SetAccessibilityView(progress, AccessibilityView.Raw);
        bool animate = new global::Windows.UI.ViewManagement.UISettings().AnimationsEnabled;
        void Tick()
        {
            double left = _panel.Modes.Left.TotalSeconds;
            int whole = (int)Math.Ceiling(left);
            string line = $"If the picture looks wrong, do nothing. It goes back to {old} in {whole} {(whole == 1 ? "second" : "seconds")}.";
            if (text.Text != line) text.Text = line;
            progress.Value = animate ? left : whole;
        }
        Tick();
        var dialog = new ContentDialog
        {
            Title = $"Keep {now}?", Content = new StackPanel { Spacing = 16, Children = { text, progress } },
            PrimaryButtonText = "Keep", CloseButtonText = "Go back now", PrimaryButtonStyle = Ui.Style("AccentButtonStyle"), DefaultButton = ContentDialogButton.None,
        };
        FocusSafeButton(dialog);
        var timer = DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(animate ? 50 : 250);
        timer.Tick += (_, _) => Tick();
        timer.Start();
        void Hide(ModeTrial t, ModeEnd end) => dialog.Hide();
        _panel.Modes.Ended += Hide;
        try
        {
            var from = _pages[_page].Rows.FirstOrDefault(r => r.Key == trial.Control.ToString());
            var result = await ShowAsync(dialog, from);
            if (_panel.Modes.Running != trial) return; // the time ran out
            if (result == ContentDialogResult.Primary) await _panel.Modes.KeepAsync();
            else if (_open) await _panel.Modes.GoBackAsync(); // a closed window lets the countdown run on
        }
        finally
        {
            timer.Stop();
            _panel.Modes.Ended -= Hide;
        }
    }

    public async void AskInput(int value, FrameworkElement from)
    {
        if (_panel.Table is not { } table || _panel.State[ControlId.Input].Value is not { } now || now == value) return;
        string target = table.Name(ControlId.Input, value) ?? "", current = _panel.ValueText(ControlId.Input, now);
        string inMenu = table.Values(ControlId.Input).FirstOrDefault(v => v.Value == now)?.MenuName ?? current;
        int seconds = _panel.Settings.ConfirmSeconds;
        string by = table.Model is null ? $"**To come back by hand:** use the input button on the monitor, then choose {inMenu}."
            : $"**To come back by hand:** press **Source**, the first button under the bottom right edge, then choose {inMenu}.";
        var back = new CheckBox { IsChecked = true, Content = Ui.Text($"Come back by itself after {seconds} seconds. Clear this if you want to stay on {target}.") };
        var dialog = new ContentDialog
        {
            Title = $"Switch to {target}?",
            Content = new StackPanel { Spacing = 12, Children = { Ui.Text($"This PC’s picture may disappear while the monitor shows {target}."), Ui.Rich(by), back } },
            PrimaryButtonText = $"Switch to {target}", CloseButtonText = "Cancel", PrimaryButtonStyle = Ui.Style("AccentButtonStyle"), DefaultButton = ContentDialogButton.None,
        };
        FocusSafeButton(dialog);
        if (await ShowAsync(dialog, from) != ContentDialogResult.Primary) return;
        await _panel.SwitchInputAsync(value, back.IsChecked == true);
        FocusPage();
    }

    public async Task CheckConnectionAsync(FrameworkElement from)
    {
        if (_dialog is not null) return;
        bool ok = await _panel.CheckAsync();
        await ShowAsync(new ContentDialog
        {
            Title = ok ? "The monitor is responding" : "Still no reply",
            Content = Ui.Text(ok ? "All monitor settings are available." : "Follow the DDC/CI steps under Help and diagnostics, then check again."),
            CloseButtonText = "Close", DefaultButton = ContentDialogButton.Close,
        }, from);
    }

    public async Task ResetAsync(FrameworkElement from)
    {
        var dialog = new ContentDialog
        {
            Title = "Reset the monitor?",
            Content = new StackPanel { Spacing = 8, Children = { Ui.Text("This cannot be undone. It resets:"), Ui.Text("•  Brightness, contrast, color and sharpness"),
                Ui.Text("•  Every other setting in the monitor’s own menu"), Ui.Text("Your saved profiles and Windows settings stay as they are.") } },
            PrimaryButtonText = "Reset monitor", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close,
        };
        if (await ShowAsync(dialog, from) == ContentDialogResult.Primary) await _panel.ResetAsync();
    }
}
