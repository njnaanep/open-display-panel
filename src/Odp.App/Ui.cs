using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace Odp.App;

/// <summary>Small helpers for building the interface in code.</summary>
static class Ui
{
    public static Style Style(string key) => (Style)Application.Current.Resources[key];

    public static TextBlock Text(string text, string style = "BodyText") => new() { Text = text, Style = Style(style) };

    public static FontIcon Icon(string glyph, string style = "IconStyle")
    {
        var icon = new FontIcon { Glyph = glyph, Style = Style(style) };
        AutomationProperties.SetAccessibilityView(icon, AccessibilityView.Raw);
        return icon;
    }

    /// <summary>Text with **bold** parts, as in the model files.</summary>
    public static TextBlock Rich(string text, string style = "BodyText")
    {
        var block = new TextBlock { Style = Style(style) };
        var parts = text.Split("**");
        for (int i = 0; i < parts.Length; i++)
            if (parts[i].Length > 0) block.Inlines.Add(new Run { Text = parts[i], FontWeight = i % 2 == 1 ? FontWeights.SemiBold : FontWeights.Normal });
        return block;
    }

    public static Button Button(string text, Action click, string? glyph = null, string? name = null, bool iconFirst = false)
    {
        var button = new Button { MinHeight = 32 };
        if (glyph is null) button.Content = text;
        else
        {
            var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { new TextBlock { Text = text } } };
            content.Children.Insert(iconFirst ? 0 : 1, Icon(glyph));
            button.Content = content;
        }
        AutomationProperties.SetName(button, name ?? text);
        button.Click += (_, _) => click();
        return button;
    }

    public static HyperlinkButton Link(string text, Action click)
    {
        var link = new HyperlinkButton { Content = text, Style = Style("LinkStyle") };
        link.Click += (_, _) => click();
        return link;
    }

    /// <summary>
    /// Takes no clicks for a moment. Not IsEnabled, because switching that off throws the keyboard focus somewhere else.
    /// </summary>
    public static void SetBusy(UIElement element, bool busy) => (element.IsHitTestVisible, element.Opacity) = (!busy, busy ? 0.5 : 1);

    public static ProgressRing Ring()
    {
        var ring = new ProgressRing { Width = 16, Height = 16, IsActive = false, Visibility = Visibility.Collapsed, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(ring, "Changing");
        return ring;
    }

    public static void Spin(ProgressRing ring, bool on) { ring.IsActive = on; Show(ring, on); }

    public static void Show(UIElement element, bool visible) => element.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;

    public static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var d in Descendants(child)) yield return d;
        }
    }

    public static bool IsInside(DependencyObject? element, DependencyObject container)
    {
        for (; element is not null; element = VisualTreeHelper.GetParent(element))
            if (element == container) return true;
        return false;
    }

    /// <summary>Focuses the first control that can take focus. Returns false if there is none.</summary>
    public static bool FocusFirst(DependencyObject root, FocusState how = FocusState.Programmatic) =>
        FocusManager.FindFirstFocusableElement(root) is Control c && c.Focus(how);

    /// <summary>Says a sentence through the screen reader without moving focus. A newer sentence replaces an older one.</summary>
    public static void Announce(FrameworkElement from, string text)
    {
        var peer = FrameworkElementAutomationPeer.FromElement(from) ?? FrameworkElementAutomationPeer.CreatePeerForElement(from);
        peer?.RaiseNotificationEvent(AutomationNotificationKind.ActionCompleted, AutomationNotificationProcessing.MostRecent, text, "OpenDisplayPanel");
    }
}
