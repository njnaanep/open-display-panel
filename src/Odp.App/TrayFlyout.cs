using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Odp.Core;
using Windows.Graphics;
using Windows.System;
using Windows.Win32;
using Windows.Win32.Foundation;

namespace Odp.App;

/// <summary>Quick controls above the clock. Created hidden at startup and kept for the life of the app.</summary>
sealed partial class TrayFlyout : Window
{
    const double Wide = 360, Inset = 12, Edge = 24;

    readonly Core.Panel _panel;
    readonly StackPanel _content = new() { Spacing = 12, Padding = new(16) };
    readonly ScrollViewer _scroller;
    readonly TextBlock _name = Ui.Text("", "BodyStrongTextBlockStyle"), _mode = Ui.Text("", "SecondaryText"),
        _silent = Ui.Text("The monitor isn’t responding. Values are the last known. Open the panel for help."),
        _message = Ui.Text(""), _waiting = Ui.Text(Texts.Waiting, "SecondaryText");
    readonly Button _undo, _open;
    readonly StackPanel _rows = new() { Spacing = 12 };
    readonly List<Action> _refresh = [];
    string? _shownTable;
    bool _visible, _focusWhenReady;
    long _hidden;

    public nint Handle { get; }
    /// <summary>Asks for the full window, with an input to switch to if one was chosen here.</summary>
    public event Action<int?>? OpenPanel;
    /// <summary>Closed with Esc, so the focus belongs back on the tray icon.</summary>
    public event Action? Dismissed;

    public TrayFlyout(Core.Panel panel)
    {
        _panel = panel;
        Title = "Quick controls";
        Handle = WinRT.Interop.WindowNative.GetWindowHandle(this);
        SystemBackdrop = new DesktopAcrylicBackdrop();
        var presenter = OverlappedPresenter.Create();
        presenter.SetBorderAndTitleBar(true, false);
        presenter.IsResizable = presenter.IsMaximizable = presenter.IsMinimizable = false;
        presenter.IsAlwaysOnTop = true;
        AppWindow.SetPresenter(presenter);
        AppWindow.IsShownInSwitchers = false;

        _undo = Ui.Button("Undo", () => _ = UndoAsync(), "\uE7A7", iconFirst: true);
        _open = Ui.Button("Open full panel", () => { Close(false); OpenPanel?.Invoke(null); });
        foreach (var b in new[] { _undo, _open }) b.MinHeight = 40;
        AutomationProperties.SetAcceleratorKey(_undo, "Ctrl+Z");
        _open.HorizontalAlignment = HorizontalAlignment.Right;
        foreach (var part in new UIElement[] { new StackPanel { Children = { _name, _mode } }, _silent, _message, _waiting, _rows, new Grid { Children = { _undo, _open } } })
            _content.Children.Add(part);
        _content.SizeChanged += (_, _) => Place();
        _scroller = new ScrollViewer { Content = _content, HorizontalScrollMode = ScrollMode.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        AutomationProperties.SetName(_scroller, "Quick controls");
        var root = new Grid { Children = { _scroller } };
        root.PreviewKeyDown += OnKey;
        Content = root;

        Activated += (_, e) => { if (e.WindowActivationState == WindowActivationState.Deactivated && _visible) Close(false); };
        AppWindow.Closing += (_, e) => { e.Cancel = true; Close(false); };
        panel.Changed += () => { if (_visible) Refresh(); };
        panel.Announced += text => { if (_visible) Ui.Announce(_scroller, text); };
    }

    async Task UndoAsync()
    {
        await _panel.UndoAsync();
        if (!_undo.IsEnabled) Ui.FocusFirst(_rows);
    }

    void OnKey(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Escape && !_rows.Children.OfType<StackPanel>().SelectMany(r => r.Children).OfType<ComboBox>().Any(c => c.IsDropDownOpen))
        {
            e.Handled = true;
            Close(true);
        }
        else if (e.Key == VirtualKey.Z && Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(global::Windows.UI.Core.CoreVirtualKeyStates.Down))
        {
            e.Handled = true;
            _ = UndoAsync();
        }
    }

    public void Toggle()
    {
        // The click on the icon has already closed the flyout by taking the focus away.
        if (_visible) { Close(false); return; }
        if (Environment.TickCount64 - _hidden < Timing.FlyoutReopen.TotalMilliseconds) return;
        _visible = true;
        Refresh();
        Place();
        _scroller.ChangeView(null, 0, null, true);
        Activate();
        AppWindow.Show(true);
        PInvoke.SetForegroundWindow((HWND)Handle);
        _focusWhenReady = !Ui.FocusFirst(_rows, FocusState.Programmatic);
        _ = _panel.ActivatedAsync();
    }

    void Close(bool dismissed)
    {
        if (!_visible) return;
        _visible = false;
        _hidden = Environment.TickCount64;
        AppWindow.Hide();
        if (dismissed) Dismissed?.Invoke();
    }

    /// <summary>Bottom right corner of the work area of the display with the pointer. AppWindow counts in physical pixels.</summary>
    void Place()
    {
        if (!_visible) return;
        PInvoke.GetCursorPos(out var at);
        var area = DisplayArea.GetFromPoint(new(at.X, at.Y), DisplayAreaFallback.Nearest);
        var work = area.WorkArea;
        double scale = Content.XamlRoot?.RasterizationScale ?? PInvoke.GetDpiForWindow((HWND)Handle) / 96.0;
        double height = _content.ActualHeight > 0 ? _content.ActualHeight + 2 : 560;
        int w = (int)Math.Ceiling(Wide * scale), h = (int)Math.Ceiling(Math.Min(height, work.Height / scale - Edge) * scale), inset = (int)(Inset * scale);
        AppWindow.MoveAndResize(new RectInt32(work.X + work.Width - w - inset, work.Y + work.Height - h - inset, w, h));
    }

    // ---- Content ----

    void Build(ControlTable? table)
    {
        _rows.Children.Clear();
        _refresh.Clear();
        if (table is null) return;
        foreach (var id in new[] { ControlId.Brightness, ControlId.Contrast, ControlId.Volume })
            if (table.Offers(id))
            {
                var level = new LevelControl(_panel, id, "", null);
                var top = new Grid { Children = { Ui.Text(_panel.Name(id)), level.Number! } };
                level.Number!.HorizontalAlignment = HorizontalAlignment.Right;
                Add(id, level, top);
            }
        if (table.Offers(ControlId.Preset)) Add(ControlId.Preset, new PresetControl(_panel, "", true), Ui.Text(_panel.Name(ControlId.Preset)));
        foreach (var id in new[] { ControlId.Game, ControlId.Input })
            if (table.Offers(id))
            {
                var combo = new ComboControl(_panel.Name(id), "", () => PageParts.Choices(_panel, id), () => _panel.State[id].Value,
                    () => _panel.Ready && _panel.LockOf(id) is null, v => id == ControlId.Input ? AskForInput(v) : _panel.ChangeAsync(id, v), id == ControlId.Game ? () => _panel.IsSwitching : null);
                combo.Element.HorizontalAlignment = HorizontalAlignment.Stretch;
                combo.Element.MinHeight = 40;
                Add(id, combo, Ui.Text(_panel.Name(id)));
            }
    }

    Task AskForInput(int value)
    {
        Close(false); // this window closes when it loses the focus, so the question is asked in the full window
        OpenPanel?.Invoke(value);
        return Task.CompletedTask;
    }

    void Add(ControlId id, IValueControl control, FrameworkElement label)
    {
        AutomationProperties.SetAccessibilityView(label, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
        var reason = Ui.Text("", "SecondaryText");
        var ring = Ui.Ring();
        if (label is TextBlock) label = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { label, ring } };
        _rows.Children.Add(new StackPanel { Spacing = 2, Children = { label, control.Element, reason } });
        _refresh.Add(() =>
        {
            control.Refresh();
            Ui.Spin(ring, _panel.SwitchingRow == id);
            string? text = _panel.Ready && _panel.Table is { } t && _panel.LockOf(id) is { } info ? Texts.LockReason(t, id, info, _panel.State[id].Value) : null;
            reason.Text = text ?? "";
            Ui.Show(reason, text is not null);
            AutomationProperties.SetHelpText(control.Element, text ?? "");
        });
    }

    void Refresh()
    {
        string? table = PageParts.TableKey(_panel);
        if (table != _shownTable)
        {
            _shownTable = table;
            Build(_panel.Table);
        }
        foreach (var r in _refresh) r();
        var display = _panel.Display.Current;
        _name.Text = display?.Model?.DisplayName ?? display?.Identity.EdidName ?? "Display";
        var parts = new List<string>();
        if (_panel.Mode is { } m) { parts.Add(Texts.Size(m.Width, m.Height)); parts.Add($"{m.Hertz} Hz"); }
        if (_panel.State[ControlId.Input].Value is { } input && _panel.Table is not null) parts.Add(_panel.ValueText(ControlId.Input, input));
        _mode.Text = string.Join(", ", parts);
        var connection = _panel.State.Connection;
        _silent.Text = connection == ConnectionState.Refused ? "No display here can be controlled. Open the panel for help."
            : "The monitor isn’t responding. Values are the last known. Open the panel for help.";
        Ui.Show(_silent, connection is ConnectionState.NotResponding or ConnectionState.Refused);
        _message.Text = _panel.Note?.Text ?? "";
        Ui.Show(_message, _panel.Note is not null);
        Ui.Show(_waiting, PageParts.IsWaiting(_panel));
        _undo.IsEnabled = _panel.CanUndo;
        if (_focusWhenReady && _panel.Ready) { _focusWhenReady = false; Ui.FocusFirst(_rows); }
    }
}
