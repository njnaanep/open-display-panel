using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Odp.Core;
using Windows.Globalization.NumberFormatting;

namespace Odp.App;

/// <summary>A control that shows one value and is refreshed whenever the panel changes.</summary>
interface IValueControl
{
    FrameworkElement Element { get; }
    void Refresh();
}

/// <summary>A slider with a number. Used in the window (with a number box) and in the flyout (with plain text).</summary>
sealed class LevelControl : IValueControl
{
    static readonly TimeSpan KeyQuiet = TimeSpan.FromMilliseconds(250);

    readonly Core.Panel _panel;
    readonly ControlId _id;
    readonly Slider _slider;
    readonly NumberBox? _box;
    readonly TextBlock? _number;
    readonly DispatcherQueueTimer _settle;
    bool _updating, _dragging, _moved;
    int _pending;

    public FrameworkElement Element { get; }
    public TextBlock? Number => _number;

    public LevelControl(Core.Panel panel, ControlId id, string help, (string Low, string High)? ends)
    {
        (_panel, _id) = (panel, id);
        string name = panel.Name(id);
        _slider = new Slider { Minimum = 0, Maximum = 100, StepFrequency = 1, SmallChange = 1, LargeChange = 10, MinHeight = ends is null ? 40 : 32 };
        AutomationProperties.SetName(_slider, name);
        AutomationProperties.SetHelpText(_slider, help);
        _slider.ValueChanged += (_, _) => OnMoved();
        // The slider handles pointer events itself, so listen to handled ones too.
        _slider.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, _) => _dragging = _slider.IsEnabled), true);
        _slider.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, _) => EndDrag()), true);
        _slider.AddHandler(UIElement.PointerCaptureLostEvent, new PointerEventHandler((_, _) => EndDrag()), true);

        _settle = DispatcherQueue.GetForCurrentThread().CreateTimer();
        _settle.Interval = KeyQuiet;
        _settle.IsRepeating = false;
        _settle.Tick += (_, _) => Commit((int)_slider.Value);

        if (ends is not { } e)
        {
            _number = Ui.Text("");
            AutomationProperties.SetAccessibilityView(_number, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
            Element = _slider;
            return;
        }
        _box = new NumberBox
        {
            Minimum = 0, Maximum = 100, SmallChange = 1, LargeChange = 10, Width = 72,
            ValidationMode = NumberBoxValidationMode.InvalidInputOverwritten,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Hidden,
            NumberFormatter = new DecimalFormatter
            {
                IntegerDigits = 1, FractionDigits = 0,
                NumberRounder = new IncrementNumberRounder { Increment = 1, RoundingAlgorithm = RoundingAlgorithm.RoundHalfUp },
            },
        };
        _box.ValueChanged += (_, args) => OnTyped(args.NewValue);
        var low = Ui.Text(e.Low, "SecondaryText");
        var high = Ui.Text(e.High, "SecondaryText");
        high.HorizontalAlignment = HorizontalAlignment.Right;
        foreach (var t in new[] { low, high }) AutomationProperties.SetAccessibilityView(t, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
        var column = new StackPanel { Width = 200, Children = { _slider, new Grid { Children = { low, high }, Margin = new(0, -4, 0, 0) } } };
        Element = new WrapPanel { Gap = 12, Children = { column, _box } };
        Element.SizeChanged += (_, size) => column.Width = Math.Clamp(size.NewSize.Width, 100, 200); // very narrow windows
    }

    void OnMoved()
    {
        if (_updating) return;
        int value = (int)_slider.Value;
        ShowNumber(value);
        _moved = true;
        _panel.Preview(_id, value);
        if (!_dragging) { _settle.Stop(); _settle.Start(); } // keys and assistive tools: commit once it is quiet
    }

    void EndDrag()
    {
        if (!_dragging) return;
        _dragging = false;
        if (_moved) Commit((int)_slider.Value);
    }

    void OnTyped(double value)
    {
        if (_updating) return;
        if (double.IsNaN(value)) { Refresh(); return; }
        Commit((int)Math.Round(value, MidpointRounding.AwayFromZero));
    }

    async void Commit(int value)
    {
        _moved = false;
        _settle.Stop();
        _pending++;
        try { await _panel.ChangeAsync(_id, value); }
        finally { _pending--; }
        Refresh();
    }

    void ShowNumber(int? value)
    {
        _updating = true;
        if (_box is not null) _box.Value = value ?? double.NaN;
        if (_number is not null) _number.Text = value?.ToString() ?? "";
        _updating = false;
    }

    public void Refresh()
    {
        if (_dragging || _settle.IsRunning || _pending > 0) return; // never pull a value out of the user's hand
        var reading = _panel.State[_id];
        bool enabled = _panel.Ready && reading.Value is not null && _panel.LockOf(_id) is null;
        _updating = true;
        _slider.Maximum = reading.Maximum is > 0 and { } max ? max : 100;
        _slider.Value = reading.Value ?? 0;
        _slider.IsEnabled = enabled;
        // Without a value there is nothing honest to show: an empty slider would look like 0.
        _slider.Opacity = reading.Value is null ? 0 : 1;
        if (_box is not null)
        {
            _box.Maximum = _slider.Maximum;
            _box.IsEnabled = enabled;
            AutomationProperties.SetName(_box, $"{_panel.Name(_id)} value, 0 to {_box.Maximum}");
        }
        _updating = false;
        ShowNumber(reading.Value);
    }
}

public sealed record Choice(int Value, string Text, bool Enabled = true);

/// <summary>A drop-down list. Moving through the open list changes nothing until Enter or a click.</summary>
sealed class ComboControl : IValueControl
{
    readonly Func<IReadOnlyList<Choice>> _choices;
    readonly Func<int?> _current;
    readonly Func<bool> _enabled;
    readonly Func<bool>? _busy;
    readonly ComboBox _combo = new() { MinWidth = 190, MinHeight = 32 };
    IReadOnlyList<Choice> _shown = [];
    bool _updating;
    int? _picked;

    public FrameworkElement Element => _combo;

    public ComboControl(string name, string help, Func<IReadOnlyList<Choice>> choices, Func<int?> current, Func<bool> enabled, Func<int, Task> pick, Func<bool>? busy = null)
    {
        (_choices, _current, _enabled, _busy) = (choices, current, enabled, busy);
        AutomationProperties.SetName(_combo, name);
        AutomationProperties.SetHelpText(_combo, help);
        _combo.SelectionChanged += async (_, _) =>
        {
            if (_updating || _combo.SelectedIndex < 0 || _combo.SelectedIndex >= _shown.Count) return;
            int value = _shown[_combo.SelectedIndex].Value;
            if (_busy?.Invoke() == true) { await pick(value); Refresh(); return; } // refused: show the running choice again
            if (value == _current()) return;
            _picked = value;
            try { await pick(value); }
            finally { _picked = null; }
            Refresh();
        };
    }

    public void Refresh()
    {
        Ui.SetBusy(_combo, _busy?.Invoke() == true);
        if (_combo.IsDropDownOpen) return;
        var choices = _choices();
        _updating = true;
        if (!choices.SequenceEqual(_shown))
        {
            _shown = choices;
            _combo.Items.Clear();
            foreach (var c in choices) _combo.Items.Add(new ComboBoxItem { Content = c.Text, IsEnabled = c.Enabled });
        }
        int? current = _picked ?? _current();
        int index = -1;
        for (int i = 0; i < choices.Count; i++) if (choices[i].Value == current) index = i;
        _combo.SelectedIndex = index;
        _combo.IsEnabled = _enabled() && choices.Count > 0;
        _updating = false;
    }
}

/// <summary>Color warmth: one click selects. Arrow keys select too, but the change waits until they rest.</summary>
sealed class PresetControl : IValueControl
{
    readonly Core.Panel _panel;
    readonly bool _flyout;
    readonly RadioButtons _group;
    readonly DispatcherQueueTimer _delay;
    IReadOnlyList<ValueName> _values = [];
    bool _updating;
    int? _picked;

    public FrameworkElement Element => _group;

    public PresetControl(Core.Panel panel, string help, bool flyout)
    {
        (_panel, _flyout) = (panel, flyout);
        _group = new RadioButtons { MaxColumns = flyout ? 2 : 3 };
        AutomationProperties.SetName(_group, panel.Name(ControlId.Preset));
        AutomationProperties.SetHelpText(_group, help);
        _delay = DispatcherQueue.GetForCurrentThread().CreateTimer();
        _delay.Interval = Timing.PresetKeyDelay;
        _delay.IsRepeating = false;
        _delay.Tick += (_, _) => Commit();
        _group.SelectionChanged += (_, _) =>
        {
            if (_updating || _group.SelectedIndex < 0) return;
            _delay.Stop();
            if (_panel.IsSwitching) { Refuse(); return; }
            if (_group.SelectedItem is RadioButton { FocusState: FocusState.Keyboard }) _delay.Start(); else Commit();
        };
    }

    /// <summary>Only the keyboard gets here. The group ignores a new selection until its own event is over.</summary>
    void Refuse()
    {
        _ = _panel.ChangeAsync(ControlId.Preset, _values[_group.SelectedIndex].Value); // refused there, and said so
        _group.DispatcherQueue.TryEnqueue(Refresh);
    }

    async void Commit()
    {
        _delay.Stop();
        if (_group.SelectedIndex < 0 || _group.SelectedIndex >= _values.Count) return;
        int value = _values[_group.SelectedIndex].Value;
        if (_panel.IsSwitching) { Refuse(); return; }
        if (value == _panel.State[ControlId.Preset].Value) return;
        _picked = value;
        try { await _panel.ChangeAsync(ControlId.Preset, value); }
        finally { _picked = null; }
        Refresh();
    }

    public void Refresh()
    {
        Ui.SetBusy(_group, _panel.IsSwitching);
        if (_delay.IsRunning) return;
        var table = _panel.Table;
        int? current = _picked ?? _panel.State[ControlId.Preset].Value;
        var all = table?.Values(ControlId.Preset) ?? [];
        // The flyout shows Custom only while it is on.
        IReadOnlyList<ValueName> values = _flyout && table?.Model is not null
            ? [.. all.Where(v => v.Value != ChangePlanner.Custom || current == ChangePlanner.Custom)] : all;
        _updating = true;
        if (!values.SequenceEqual(_values))
        {
            _values = values;
            _group.Items.Clear();
            foreach (var v in values) _group.Items.Add(new RadioButton { Content = v.Name, MinHeight = _flyout ? 40 : 32 });
            if (table is { Model: null }) _group.MaxColumns = 3;
        }
        _group.SelectedIndex = -1;
        for (int i = 0; i < values.Count; i++)
        {
            bool on = values[i].Value == current;
            if (on) _group.SelectedIndex = i;
            if (table?.Model is not null && values[i].Value == ChangePlanner.Custom)
                ((RadioButton)_group.Items[i]).Content = on ? Texts.Custom(table, _panel.State.CustomBase) : "Custom";
        }
        _group.IsEnabled = _panel.Ready && current is not null && _panel.LockOf(ControlId.Preset) is null;
        _updating = false;
    }
}

/// <summary>Input: arrow keys only move the focus. Click, Space or Enter asks first, so nothing is selected here.</summary>
sealed class InputControl : IValueControl
{
    readonly Core.Panel _panel;
    readonly Action<int> _ask;
    readonly WrapPanel _group = new() { Gap = 12, XYFocusKeyboardNavigation = XYFocusKeyboardNavigationMode.Enabled, TabFocusNavigation = KeyboardNavigationMode.Once };
    IReadOnlyList<ValueName> _values = [];

    public FrameworkElement Element => _group;

    public InputControl(Core.Panel panel, string help, Action<int> ask)
    {
        (_panel, _ask) = (panel, ask);
        AutomationProperties.SetName(_group, panel.Name(ControlId.Input));
        AutomationProperties.SetHelpText(_group, help);
    }

    public void Refresh()
    {
        var values = _panel.Table?.Values(ControlId.Input) ?? [];
        if (!values.SequenceEqual(_values))
        {
            _values = values;
            _group.Children.Clear();
            foreach (var v in values)
            {
                // Each button is a group of its own, so Windows never selects one because the focus moved.
                var button = new RadioButton { Content = v.Name, GroupName = "input " + v.Name, MinWidth = 0, MinHeight = 32 };
                button.Click += (_, _) =>
                {
                    Refresh();
                    if (v.Value != _panel.State[ControlId.Input].Value) _ask(v.Value);
                };
                _group.Children.Add(button);
            }
        }
        for (int i = 0; i < values.Count; i++)
        {
            var button = (RadioButton)_group.Children[i];
            button.IsChecked = values[i].Value == _panel.State[ControlId.Input].Value;
            button.IsEnabled = _panel.Ready;
        }
    }
}
