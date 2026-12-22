using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using TarkovOverlay.App.Overlay;

namespace TarkovOverlay.App.Views;

/// <summary>Small factory helpers for the code-built dark UI.</summary>
internal static class Ui
{
    public static TextBlock Text(string s, double size = 12, Brush? fg = null, FontWeight? w = null, bool wrap = false) => new()
    {
        Text = s, FontSize = size, Foreground = fg ?? Theme.Text, FontWeight = w ?? FontWeights.Normal, FontFamily = Theme.Font,
        TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap, VerticalAlignment = VerticalAlignment.Center,
    };

    public static Button Button(string label, RoutedEventHandler onClick, string? tip = null)
    {
        // 1.8.3: flat tactical button from the shared theme (TarkovTheme.xaml).
        var b = new Button { Content = label, ToolTip = tip };
        b.Click += onClick;
        return b;
    }

    public static Border Panel(UIElement child, Thickness? margin = null) => new()
    {
        Background = Theme.PanelGradient, BorderBrush = Theme.Border, BorderThickness = new Thickness(1),
        Padding = new Thickness(8), Margin = margin ?? new Thickness(4), Child = child,
    };

    public static StackPanel Row(params UIElement[] children)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 2) };
        foreach (var c in children) p.Children.Add(c);
        return p;
    }

    public static Style DarkListStyle()
    {
        var s = new Style(typeof(ListBox));
        s.Setters.Add(new Setter(Control.BackgroundProperty, Theme.Window));
        s.Setters.Add(new Setter(Control.ForegroundProperty, Theme.Text));
        s.Setters.Add(new Setter(Control.BorderBrushProperty, Theme.Border));
        return s;
    }

    /// <summary>Uppercase khaki section label, like Tarkov's menu sections.</summary>
    public static TextBlock SectionLabel(string s) => Text(s.ToUpperInvariant(), 11.5, Theme.AccentLight, FontWeights.SemiBold);
}
