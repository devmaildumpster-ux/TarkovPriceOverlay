using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using TarkovOverlay.Core.Presentation;
using TarkovOverlay.Core.Economics;

namespace TarkovOverlay.App.Overlay;

/// <summary>
/// Renders a <see cref="CardModel"/> as one narrow column: name, status, right-aligned bold prices, thin
/// separators, compact sections. Base design is 1×; the whole card (text included) scales with a LayoutTransform.
/// </summary>
public static class CardRenderer
{
    public const double BaseWidth = 176;
    /// <summary>Expanded cards with more section lines than this use two columns.</summary>
    public const int TwoColumnThreshold = 16;

    private static void AddLine(StackPanel p, int kind, string text, bool first = false)
    {
        switch (kind)
        {
            case 0:
                if (!first) p.Children.Add(Sep());
                p.Children.Add(Label(text.ToUpperInvariant(), 8.5, Theme.Muted, FontWeights.SemiBold, spacing: true));
                break;
            case 1:
                p.Children.Add(Label(text, 9.5, Theme.Text, FontWeights.Normal, wrap: true, margin: new Thickness(0, 1, 0, 1)));
                break;
            default:
                p.Children.Add(Label(text, 8.5, Theme.Muted, FontWeights.Normal));
                break;
        }
    }

    /// <summary>1.9.0-beta.1: Tag of the sparkline slot, so a history that arrives later can be drawn in place.</summary>
    public const string SparklineSlotTag = "sparkline-slot";
    public const double SparkWidth = 84, SparkHeight = 20;

    public static FrameworkElement Build(CardModel m, double scale, bool interactive = false, double? width = null, bool sparklineSlot = false)
    {
        var stack = new StackPanel { Margin = new Thickness(9, 7, 9, 8) };

        if (m.Heading != null)
            stack.Children.Add(Label(m.Heading.ToUpperInvariant(), 9.5, Theme.Gold, FontWeights.Bold, spacing: true));

        // Header: consistent spot for the name, then status + cues on one line.
        stack.Children.Add(new TextBlock
        {
            Text = m.Title, Foreground = Theme.Text, FontFamily = Theme.Font, FontSize = 12.5, FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 2),
        });
        var cues = new WrapPanel();
        if (m.Status != null) cues.Children.Add(Pill(m.Status, Theme.ForStatus(m.Status)));
        if (m.StaleCue != null) cues.Children.Add(Pill(m.StaleCue, Theme.Warn));
        foreach (var b in m.Badges) cues.Children.Add(Pill(b, b == "KAPPA" ? Theme.Kappa : Theme.Gold));
        if (m.ModeCue != null) cues.Children.Add(Label(m.ModeCue, 8.5, Theme.Muted, FontWeights.Normal, margin: new Thickness(0, 1, 6, 0)));
        if (cues.Children.Count > 0) stack.Children.Add(cues);
        if (m.Notice != null) stack.Children.Add(Label("⚠ " + m.Notice, 9, Theme.Warn, FontWeights.Normal, wrap: true));
        if (m.Flags.Count > 0)
        {
            var flags = new StackPanel { Margin = new Thickness(0, 4, 0, 1) };
            foreach (var f in m.Flags) flags.Children.Add(FlagStrip(f));
            stack.Children.Add(flags);
        }

        if (m.Rows.Count > 0)
        {
            stack.Children.Add(Sep());
            foreach (var r in m.Rows)
            {
                stack.Children.Add(Row(r));
                // 1.9.0-beta.1: the 7-day sparkline gets its own fixed-height line right under the Flea row,
                // reserved from the start so a later update never resizes (or moves) the visible card.
                if (sparklineSlot && r.Label.StartsWith("Flea", StringComparison.Ordinal) && r.Value != "Unavailable")
                {
                    stack.Children.Add(new Border
                    {
                        Tag = SparklineSlotTag, Height = SparkHeight + 2, Margin = new Thickness(0, 1, 0, 1),
                        HorizontalAlignment = HorizontalAlignment.Left, Child = null,
                    });
                    sparklineSlot = false;
                }
            }
        }
        if (m.Facts.Count > 0)
        {
            stack.Children.Add(Sep());
            foreach (var f in m.Facts) stack.Children.Add(Label(f, 9, Theme.Muted, FontWeights.Normal, wrap: true));
        }
        double baseWidth = width ?? BaseWidth;
        int sectionLines = m.Sections.Sum(x => 1 + x.Rows.Count);
        bool twoColumns = m.Expanded && sectionLines > TwoColumnThreshold;
        if (twoColumns && width is null) baseWidth = BaseWidth * 2 + 12;
        if (m.Sections.Count > 0)
        {
            // Flatten sections into (title | row | more) lines so a long section can continue in the second column.
            var lines = new List<(int Kind, string Text, string Section)>();
            foreach (var sec in m.Sections)
            {
                lines.Add((0, sec.Title, sec.Title));
                foreach (var row in sec.Rows) lines.Add((1, row, sec.Title));
                if (sec.MoreCount > 0)
                    lines.Add((2, interactive || m.Expanded ? $"+{sec.MoreCount} more" : $"+{sec.MoreCount} more · press the shortcut again", sec.Title));
            }
            if (!twoColumns)
            {
                foreach (var l in lines) AddLine(stack, l.Kind, l.Text);
            }
            else
            {
                stack.Children.Add(Sep());
                var grid = new Grid();
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var c1 = new StackPanel(); var c2 = new StackPanel();
                int half = (lines.Count + 1) / 2;
                // don't end column 1 on a bare section title
                if (half > 0 && half < lines.Count && lines[half - 1].Kind == 0) half--;
                for (int i = 0; i < lines.Count; i++)
                {
                    var l = lines[i];
                    var col = i < half ? c1 : c2;
                    if (i == half && l.Kind != 0) AddLine(col, 0, l.Section + " (cont.)", first: true);
                    AddLine(col, l.Kind, l.Text, first: i == 0 || i == half);
                }
                Grid.SetColumn(c1, 0); Grid.SetColumn(c2, 2);
                grid.Children.Add(c1); grid.Children.Add(c2);
                stack.Children.Add(grid);
            }
        }
        if (m.Messages.Count > 0)
        {
            if (m.Rows.Count > 0 || m.Sections.Count > 0) stack.Children.Add(Sep());
            foreach (var line in m.Messages) stack.Children.Add(Label(line, 9.5, Theme.Muted, FontWeights.Normal, wrap: true));
        }

        // 1.8.3: EFT inspect window: metallic header bar with the item name, gunmetal body, cool hairline frame, soft shadow.
        stack.Margin = new Thickness(9, 6, 9, 8);
        var titleIdx = -1;
        for (int i = 0; i < stack.Children.Count; i++)
            if (stack.Children[i] is TextBlock tb && tb.Text == m.Title) { titleIdx = i; break; }
        var headerContent = new StackPanel { Margin = new Thickness(9, 5, 9, 5) };
        if (titleIdx >= 0)
        {
            // heading (if any) stays above the name inside the header bar
            var moved = new List<UIElement>();
            for (int i = 0; i <= titleIdx; i++) moved.Add(stack.Children[i]);
            for (int i = titleIdx; i >= 0; i--) stack.Children.RemoveAt(i);
            foreach (var e in moved) headerContent.Children.Add(e);
            if (headerContent.Children[^1] is TextBlock title) { title.Margin = new Thickness(0); title.FontWeight = FontWeights.Bold; }
        }
        var header = new Grid();
        header.Children.Add(new Border { Background = Theme.HeaderGradient, BorderBrush = Theme.Inset, BorderThickness = new Thickness(0, 0, 0, 1) });
        header.Children.Add(new Border { Height = 1, VerticalAlignment = VerticalAlignment.Top, Background = Theme.Highlight, Margin = new Thickness(1, 0, 1, 0) });
        header.Children.Add(headerContent);
        var column = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(header, Dock.Top);
        column.Children.Add(header);
        column.Children.Add(stack);
        var border = new Border
        {
            Background = Theme.PanelGradient, BorderBrush = Theme.CardEdge, BorderThickness = new Thickness(1),
            Child = column, Width = baseWidth,
            SnapsToDevicePixels = true, ClipToBounds = false, IsHitTestVisible = interactive,
            Effect = new System.Windows.Media.Effects.DropShadowEffect { Color = Colors.Black, BlurRadius = 10, ShadowDepth = 2, Opacity = 0.65 },
        };
        TextOptions.SetTextFormattingMode(border, TextFormattingMode.Ideal);
        if (Math.Abs(scale - 1) > 0.001) border.LayoutTransform = new ScaleTransform(scale, scale);
        return border;
    }

    private static UIElement Row(CardRow r)
    {
        // 1.3.0 ammo rows: caliber, a wrapping pen/dmg/armor line, then the class bar and
        // frag/speed/tracer underneath, so nothing is clipped at the 176 px card width.
        if (r.ArmorClasses is { Count: > 0 }) return AmmoRow(r);

        var g = new Grid { Margin = new Thickness(0, 2, 0, 1) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.RowDefinitions.Add(new RowDefinition());
        g.RowDefinitions.Add(new RowDefinition());
        g.RowDefinitions.Add(new RowDefinition());
        var label = Label(r.Label, 9.5, Theme.Muted, FontWeights.Normal);
        label.TextTrimming = TextTrimming.CharacterEllipsis;
        label.VerticalAlignment = VerticalAlignment.Center;
        g.Children.Add(label);
        // Price keeps its room: the label is the part that gets shortened.
        var value = new TextBlock
        {
            Text = r.Value, FontFamily = Theme.Numbers, FontSize = 13.5, FontWeight = FontWeights.Bold,
            Foreground = r.Tier is { } t ? Theme.ForTier(t) : Theme.Text, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(6, 0, 0, 0),
        };
        Grid.SetColumn(value, 1);
        g.Children.Add(value);
        if (!string.IsNullOrEmpty(r.Trend))
        {
            // Flea trend vs ~48h ago: muted when small, amber when clearly higher than usual, steel-blue when clearly lower.
            var trend = new TextBlock
            {
                Text = r.Trend, FontFamily = Theme.Numbers, FontSize = Math.Abs(r.TrendLevel) >= 2 ? 9.5 : 8.5,
                FontWeight = Math.Abs(r.TrendLevel) >= 2 ? FontWeights.Bold : FontWeights.SemiBold,
                Foreground = Math.Abs(r.TrendLevel) < 2 ? Theme.Muted : r.TrendLevel > 0 ? Theme.Warn : Theme.Blue,
                HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(6, 1, 0, 0),
                ToolTip = "Flea 24h average now compared with about 48h ago (tarkov.dev). ▲ = higher than usual, ▼ = lower than usual.",
            };
            // 1.8.4: when the row also has a subtitle, the trend gets its own line under it, so the two never overlap.
            Grid.SetRow(trend, string.IsNullOrEmpty(r.Detail) ? 1 : 2); Grid.SetColumnSpan(trend, 2);
            g.Children.Add(trend);
        }
        if (!string.IsNullOrEmpty(r.Detail))
        {
            var d = Label(r.Detail!, 8.5, r.Tier is { } t2 ? Theme.ForTier(t2) : Theme.Muted, FontWeights.Normal);
            d.TextTrimming = TextTrimming.CharacterEllipsis;
            d.Opacity = r.Tier is null ? 0.85 : 0.9;
            d.Margin = new Thickness(0, 1, 0, 0);
            if (!string.IsNullOrEmpty(r.Trend))
            {
                // 1.8.4: the trend sits on its own line below; the subtitle keeps the full width
                d.HorizontalAlignment = HorizontalAlignment.Left;
                d.Margin = new Thickness(0, 2, 0, 0);
            }
            else d.HorizontalAlignment = HorizontalAlignment.Right;
            Grid.SetRow(d, 1); Grid.SetColumnSpan(d, 2);
            g.Children.Add(d);
        }
        return g;
    }

    private static UIElement AmmoRow(CardRow r)
    {
        // StackPanel would otherwise measure these at infinite width, so a long
        // "52% armor · frag · speed · tracer" line would not wrap and would clip.
        const double inner = BaseWidth - 18;
        var col = new StackPanel { Margin = new Thickness(0, 2, 0, 1), MaxWidth = inner };
        if (!string.IsNullOrEmpty(r.Label))
        {
            var lab = Label(r.Label, 9.5, Theme.Muted, FontWeights.Normal, wrap: true);
            lab.MaxWidth = inner;
            col.Children.Add(lab);
        }
        col.Children.Add(new TextBlock
        {
            Text = r.Value, FontFamily = Theme.Numbers, FontSize = 12, FontWeight = FontWeights.Bold,
            Foreground = Theme.Text, TextWrapping = TextWrapping.Wrap, Width = inner,
        });
        if (r.ArmorClasses is { Count: > 0 } ac)
            col.Children.Add(new Border { Child = ArmorBar(ac), Margin = new Thickness(0, 3, 0, 0), HorizontalAlignment = HorizontalAlignment.Left });
        if (!string.IsNullOrEmpty(r.Detail))
        {
            var d = Label(r.Detail!, 8.5, Theme.Muted, FontWeights.Normal, wrap: true, margin: new Thickness(0, 2, 0, 0));
            d.Opacity = 0.9;
            d.Width = inner;
            col.Children.Add(d);
        }
        return col;
    }

    /// <summary>Six tiny colored squares, class 1–6, for the ammo row on a card.</summary>
    internal static UIElement ArmorBar(IReadOnlyList<int> classes)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        for (int i = 0; i < classes.Count; i++)
        {
            int lv = classes[i];
            row.Children.Add(new Border
            {
                Width = 12, Height = 12, Background = Theme.ForArmor(lv), CornerRadius = new CornerRadius(2),
                Margin = new Thickness(i == 0 ? 0 : 2, 0, 0, 0),
                ToolTip = $"Class {i + 1}: {TarkovOverlay.Core.Ammo.ArmorEffect.Word(lv)}",
                Child = new TextBlock
                {
                    Text = (i + 1).ToString(), FontSize = 7.5, FontWeight = FontWeights.Bold, FontFamily = Theme.Font,
                    Foreground = lv == 0 ? Theme.Muted : Theme.Window, HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center, Padding = new Thickness(0),
                },
            });
        }
        return row;
    }

    private static TextBlock Label(string text, double size, Brush fg, FontWeight weight, bool wrap = false, bool spacing = false, Thickness? margin = null) => new()
    {
        Text = text, FontSize = size, Foreground = fg, FontWeight = weight, FontFamily = Theme.Font,
        TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap, Margin = margin ?? new Thickness(0),
    };

    private static Border FlagStrip(CardFlag f)
    {
        var (accent, bg) = f.Kind switch
        {
            NeedFlagKind.ActiveQuest => (Theme.Gold, Theme.FlagActiveBg),
            NeedFlagKind.Quest => (Theme.Warn, Theme.FlagQuestBg),
            _ => (Theme.Blue, Theme.FlagHideoutBg),
        };
        var tb = new TextBlock
        {
            FontFamily = Theme.Font, FontSize = 9, TextWrapping = TextWrapping.Wrap,
        };
        tb.Inlines.Add(new System.Windows.Documents.Run(f.Label) { Foreground = accent, FontWeight = FontWeights.SemiBold });
        if (!string.IsNullOrEmpty(f.Detail))
            tb.Inlines.Add(new System.Windows.Documents.Run(" · " + f.Detail) { Foreground = Theme.Text, FontWeight = FontWeights.Normal });
        return new Border
        {
            Background = bg, BorderBrush = accent, BorderThickness = new Thickness(2.5, 0, 0, 0),
            Padding = new Thickness(5, 2.5, 5, 2.5), Margin = new Thickness(0, 0, 0, 2),
            Child = tb,
        };
    }

    private static Border Pill(string text, Brush color) => new()
    {
        BorderBrush = color, BorderThickness = new Thickness(1), Background = PillBg(color),
        Padding = new Thickness(4, 0, 4, 0), Margin = new Thickness(0, 1, 5, 1),
        Child = new TextBlock { Text = text, FontSize = 8.5, FontWeight = FontWeights.Bold, Foreground = color, FontFamily = Theme.Font },
    };

    private static Brush PillBg(Brush color)
    {
        if (color is SolidColorBrush sc) { var b = new SolidColorBrush(Color.FromArgb(0x26, sc.Color.R, sc.Color.G, sc.Color.B)); b.Freeze(); return b; }
        return Brushes.Transparent;
    }

    private static Border Sep() => new() { Height = 1, Background = Theme.Separator, Margin = new Thickness(0, 5, 0, 4) };

    /// <summary>Draws the sparkline into the reserved slot of an already built card. Returns false if the card has no slot.</summary>
    public static bool SetSparkline(DependencyObject root, SparklineData? data)
    {
        var slot = FindSlot(root);
        if (slot == null) return false;
        if (data == null) { slot.Child = null; return true; }
        var line = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var caption = Label(data.Currency == "RUB" ? "7d" : data.Currency == "EUR" ? "7d €" : "7d " + data.Currency, 8.5, Theme.Muted, FontWeights.SemiBold, margin: new Thickness(0, 0, 5, 0));
        caption.VerticalAlignment = VerticalAlignment.Center;
        line.Children.Add(caption);
        line.Children.Add(Sparkline(data));
        var change = Label(data.ChangeText, 9, SparkBrush(data.Direction), FontWeights.SemiBold, margin: new Thickness(6, 0, 0, 0));
        change.VerticalAlignment = VerticalAlignment.Center;
        line.Children.Add(change);
        slot.Child = line;
        return true;
    }

    private static Border? FindSlot(DependencyObject d)
    {
        if (d is Border b && Equals(b.Tag, SparklineSlotTag)) return b;
        if (d is Panel p) foreach (var c in p.Children) if (c is DependencyObject cd && FindSlot(cd) is { } f2) return f2;
        if (d is Decorator dec && dec.Child is { } ch && FindSlot(ch) is { } f3) return f3;
        if (d is ContentControl cc && cc.Content is DependencyObject co && FindSlot(co) is { } f4) return f4;
        return null;
    }

    public static SolidColorBrush SparkBrush(SparkDirection d) => d switch
    {
        SparkDirection.Up => Theme.Green,
        SparkDirection.Down => Theme.Danger,
        _ => Theme.Muted,
    };

    /// <summary>Fixed-size chart inside a Canvas: it never measures its children, so redraws can't start a layout loop.</summary>
    public static Canvas Sparkline(SparklineData data)
    {
        const double w = SparkWidth, h = SparkHeight, pad = 2;
        var canvas = new Canvas { Width = w, Height = h, IsHitTestVisible = false, ClipToBounds = true };
        var brush = SparkBrush(data.Direction);
        var pts = data.Points.Select(p => new Point(pad + p.X * (w - 2 * pad), pad + p.Y * (h - 2 * pad))).ToList();
        if (pts.Count < 2) return canvas;
        var fill = new StreamGeometry();
        using (var g = fill.Open())
        {
            g.BeginFigure(new Point(pts[0].X, h - pad), true, true);
            foreach (var p in pts) g.LineTo(p, false, false);
            g.LineTo(new Point(pts[^1].X, h - pad), false, false);
        }
        fill.Freeze();
        var shade = new LinearGradientBrush(Color.FromArgb(0x66, brush.Color.R, brush.Color.G, brush.Color.B), Color.FromArgb(0x00, brush.Color.R, brush.Color.G, brush.Color.B), 90);
        shade.Freeze();
        canvas.Children.Add(new System.Windows.Shapes.Path { Data = fill, Fill = shade, IsHitTestVisible = false });
        var stroke = new StreamGeometry();
        using (var g = stroke.Open())
        {
            g.BeginFigure(pts[0], false, false);
            for (int i = 1; i < pts.Count; i++) g.LineTo(pts[i], true, true);
        }
        stroke.Freeze();
        canvas.Children.Add(new System.Windows.Shapes.Path { Data = stroke, Stroke = brush, StrokeThickness = 1.25, StrokeLineJoin = PenLineJoin.Round, IsHitTestVisible = false });
        var dot = new System.Windows.Shapes.Ellipse { Width = 3.5, Height = 3.5, Fill = brush, IsHitTestVisible = false };
        Canvas.SetLeft(dot, pts[^1].X - 1.75); Canvas.SetTop(dot, pts[^1].Y - 1.75);
        canvas.Children.Add(dot);
        return canvas;
    }
}
