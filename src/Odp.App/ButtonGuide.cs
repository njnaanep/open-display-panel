using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Odp.Core;

namespace Odp.App;

/// <summary>Shows which buttons on the monitor to press, one step at a time.</summary>
sealed partial class ButtonGuide : UserControl
{
    /// <summary>Remembered until the app exits.</summary>
    static readonly Dictionary<ControlId, int> Steps = [];

    readonly ControlId _id;
    readonly ButtonSection _section;
    readonly IReadOnlyList<ButtonStep> _steps;
    readonly List<(string Id, Border Mark, TextBlock Label)> _buttons = [];
    readonly List<Border> _lines = [];
    readonly Button _previous, _next;
    readonly Border _drawing;

    public TextBlock Hint { get; } = Ui.Text("", "SecondaryText");

    public ButtonGuide(ControlId id, ButtonSection section)
    {
        (_id, _section, _steps) = (id, section, section.Guides[id].Resolve(section));
        var row = new Grid { ColumnSpacing = 4 };
        foreach (var b in section.Order)
        {
            var mark = new Border();
            var label = Ui.Text(b.Label, "SecondaryText");
            label.HorizontalAlignment = HorizontalAlignment.Center;
            var cell = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Bottom, Children = { mark, label } };
            Grid.SetColumn(cell, row.ColumnDefinitions.Count);
            row.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
            row.Children.Add(cell);
            _buttons.Add((b.Id, mark, label));
            foreach (var part in new FrameworkElement[] { label }) AutomationProperties.SetAccessibilityView(part, AccessibilityView.Raw);
        }
        _drawing = new Border { Style = Ui.Style("DrawnEdgeStyle"), MaxWidth = 420, HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 280, Child = row };
        _drawing.SetValue(AutomationProperties.AccessibilityViewProperty, AccessibilityView.Content);

        var list = new StackPanel { Spacing = 2 };
        for (int i = 0; i < _steps.Count; i++)
        {
            var text = Ui.Rich($"{i + 1}. {_steps[i].Text}");
            var line = new Border { Child = text };
            _lines.Add(line);
            list.Children.Add(line);
        }
        _previous = Ui.Button("Previous step", () => Go(-1));
        _next = Ui.Button("Next step", () => Go(1));
        Content = new StackPanel
        {
            Spacing = 12,
            Children =
            {
                _drawing, Ui.Text(section.Where, "SecondaryText"), list, Hint,
                new WrapPanel { Children = { _previous, _next } },
                Ui.Text("If the buttons do nothing, turn the monitor off, hold Menu and press Power to unlock them.", "SecondaryText"),
            },
        };
        IsTabStop = false;
        Mark();
    }

    int Step { get => Steps.GetValueOrDefault(_id); set => Steps[_id] = value; }

    void Go(int by)
    {
        Step = Math.Clamp(Step + by, 0, _steps.Count - 1);
        Mark();
        if (!_previous.IsEnabled && by < 0) _next.Focus(FocusState.Keyboard);
        if (!_next.IsEnabled && by > 0) _previous.Focus(FocusState.Keyboard);
        string text = _steps[Step].Text.Replace("**", "").Replace(">", "right arrow").Replace("<", "left arrow");
        Ui.Announce(this, $"Step {Step + 1}. {text}");
    }

    void Mark()
    {
        var press = _steps[Step].Press;
        foreach (var (id, mark, label) in _buttons)
        {
            bool now = press.Contains(id);
            mark.Style = Ui.Style(now ? "DrawnCurrentStyle" : "DrawnButtonStyle");
            label.Style = Ui.Style(now ? "BodyStrongTextBlockStyle" : "SecondaryText");
            label.FontSize = 12;
        }
        for (int i = 0; i < _lines.Count; i++) _lines[i].Style = Ui.Style(i == Step ? "GuideCurrentStepStyle" : "GuideStepStyle");
        _previous.IsEnabled = Step > 0;
        _next.IsEnabled = Step < _steps.Count - 1;
        AutomationProperties.SetName(_drawing, "Monitor buttons, left to right: " + string.Join(", ", _section.Order.Select(o => Spoken(o.Id)))
            + ". Now use: " + string.Join(" and ", press.Select(Spoken)));
    }

    static string Spoken(string id) => id switch
    {
        "source" => "Source", "left" => "Game Mode or left arrow", "right" => "Dial Point or right arrow", "menu" => "Menu", "power" => "Power", _ => id,
    };
}
