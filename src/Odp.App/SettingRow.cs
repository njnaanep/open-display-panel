using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Odp.Core;

namespace Odp.App;

/// <summary>One setting as a card: icon, title, owner, description and control, with its messages directly below.</summary>
sealed partial class SettingRow : UserControl
{
    readonly Border _card = new() { Style = Ui.Style("CardStyle") };
    readonly Grid _header = new() { Padding = new(16, 12, 16, 12), MinHeight = 66, ColumnSpacing = 16 };
    readonly Border _lock = new() { Style = Ui.Style("StripStyle"), Visibility = Visibility.Collapsed };
    readonly Border _note = new() { Visibility = Visibility.Collapsed };
    readonly TextBlock _waiting = new() { Text = Texts.Waiting, Style = Ui.Style("SecondaryText"), Margin = new(48, 0, 16, 12), Visibility = Visibility.Collapsed };
    readonly FrameworkElement? _side;
    readonly ProgressRing _ring = Ui.Ring();
    (string?, string?) _shownLock;
    Note? _shownNote;

    public string Key { get; }
    public string Title { get; }
    /// <summary>Runs when the panel changes.</summary>
    public Action? Refresh { get; set; }
    /// <summary>More content below the messages, such as the button steps.</summary>
    public Border Extra { get; } = new() { Visibility = Visibility.Collapsed };
    public TextBlock Description { get; }

    public SettingRow(string key, string? glyph, string title, string description, string? owner, FrameworkElement? side)
    {
        (Key, Title, _side) = (key, title, side);
        Description = Ui.Text(description, "SecondaryText");
        Ui.Show(Description, description.Length > 0);
        var heading = new WrapPanel { Gap = 8, LineGap = 2, Children = { Ui.Text(title) } };
        if (owner is not null)
        {
            var tag = Ui.Text(owner, "SecondaryText");
            AutomationProperties.SetName(tag, "Belongs to: " + owner);
            heading.Children.Add(new Border { Style = Ui.Style("TagStyle"), Child = tag });
        }
        heading.Children.Add(_ring);
        var text = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 420, HorizontalAlignment = HorizontalAlignment.Left, Children = { heading, Description } };
        _header.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        _header.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
        _header.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        _header.RowDefinitions.Add(new() { Height = new(1, GridUnitType.Star) });
        _header.RowDefinitions.Add(new() { Height = GridLength.Auto });
        if (glyph is not null) _header.Children.Add(Ui.Icon(glyph));
        Grid.SetColumn(text, 1);
        _header.Children.Add(text);
        if (side is not null)
        {
            side.VerticalAlignment = VerticalAlignment.Center;
            _header.Children.Add(side);
        }
        _card.Child = new StackPanel { Children = { _header, _waiting, _lock, _note, Extra } };
        Content = _card;
        IsTabStop = false;
        AutomationProperties.SetName(this, title);
        SetNarrow(false);
    }

    /// <summary>Narrow windows put the control below the text.</summary>
    public void SetNarrow(bool narrow)
    {
        if (_side is null) return;
        Grid.SetColumn(_side, narrow ? 1 : 2);
        Grid.SetRow(_side, narrow ? 1 : 0);
        _header.RowSpacing = narrow ? 10 : 0;
        _side.HorizontalAlignment = narrow ? HorizontalAlignment.Stretch : HorizontalAlignment.Right;
        // Leave room for the text beside wide controls such as the five color choices.
        _side.MaxWidth = narrow ? double.PositiveInfinity : 380;
    }

    public void MarkFound(bool found) => _card.Style = Ui.Style(found ? "FoundCardStyle" : "CardStyle");
    public void SetWaiting(bool waiting) => Ui.Show(_waiting, waiting);
    public void SetChanging(bool changing) => Ui.Spin(_ring, changing);
    public bool FocusControl() => Ui.FocusFirst(_header) || Ui.FocusFirst(_card);

    /// <summary>The reason why the control cannot be used, with a way out if there is one.</summary>
    public void SetLock(string? reason, string? link = null, Func<Task>? leave = null)
    {
        if (_shownLock == (reason, link)) return;
        _shownLock = (reason, link);
        Ui.Show(_lock, reason is not null);
        if (reason is null) return;
        var links = new List<(string, Action)>();
        if (link is not null && leave is not null)
            links.Add((link, async () =>
            {
                await leave();
                if (!FocusControl()) Focus(FocusState.Programmatic); // the link is gone now
            }));
        _lock.Child = Strip(link is null ? null : "\uE72E", "IconStyle", reason, links);
        if (_side is not null) AutomationProperties.SetHelpText(_side, $"{Description.Text} {reason}");
    }

    public void SetNote(Note? note, Func<NoteAction, string> label, Func<NoteAction, Task> run)
    {
        if (ReferenceEquals(note, _shownNote)) return;
        _shownNote = note;
        Ui.Show(_note, note is not null);
        if (note is null) return;
        _note.Style = Ui.Style(note.Warning ? "WarningStripStyle" : "InfoStripStyle");
        _note.Child = Strip(note.Warning ? "\uE7BA" : "\uE946", note.Warning ? "WarningIconStyle" : "IconStyle", note.Text,
            [.. note.Actions.Select(a => (label(a), (Action)(async () => { await run(a); FocusControl(); })))]);
    }

    /// <summary>For messages that belong to no setting: hides the header and shows only the strip.</summary>
    public void SetNoteOnly(Note? note, Func<NoteAction, string> label, Func<NoteAction, Task> run)
    {
        Ui.Show(_header, false);
        SetNote(note, label, run);
    }

    static Grid Strip(string? glyph, string iconStyle, string text, IReadOnlyList<(string Text, Action Click)> links)
    {
        var content = new WrapPanel { Gap = 8, LineGap = 2, VerticalAlignment = VerticalAlignment.Center };
        var block = Ui.Text(text);
        content.Children.Add(block);
        foreach (var l in links) content.Children.Add(Ui.Link(l.Text, l.Click));
        var grid = new Grid { MinHeight = 28 };
        if (glyph is not null)
        {
            var icon = Ui.Icon(glyph, iconStyle);
            icon.HorizontalAlignment = HorizontalAlignment.Left;
            icon.VerticalAlignment = VerticalAlignment.Center;
            icon.Margin = new(-32, 0, 0, 0);
            grid.Children.Add(icon);
        }
        grid.Children.Add(content);
        return grid;
    }
}
