using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using OpenUsage.Core.Dashboard;

namespace OpenUsage.App.UI;

/// The panel's colors for one theme.
public sealed record Palette(Color Background, Color Card, Color Text, Color Secondary, Color Separator, Color Track, Color Accent, Color Hover)
{
    public static readonly Palette Dark = new(
        Color.FromRgb(0x1E, 0x1E, 0x20), Color.FromRgb(0x2A, 0x2A, 0x2D), Color.FromRgb(0xF2, 0xF2, 0xF2), Color.FromRgb(0x9A, 0x9A, 0xA0),
        Color.FromRgb(0x3A, 0x3A, 0x3E), Color.FromRgb(0x3C, 0x3C, 0x41), Color.FromRgb(0x4C, 0x8D, 0xFF), Color.FromRgb(0x34, 0x34, 0x38));

    public static readonly Palette Light = new(
        Color.FromRgb(0xF6, 0xF6, 0xF7), Color.FromRgb(0xFF, 0xFF, 0xFF), Color.FromRgb(0x1C, 0x1C, 0x1E), Color.FromRgb(0x6E, 0x6E, 0x73),
        Color.FromRgb(0xE2, 0xE2, 0xE5), Color.FromRgb(0xE6, 0xE6, 0xEA), Color.FromRgb(0x0A, 0x64, 0xE0), Color.FromRgb(0xEE, 0xEE, 0xF0));

    public static readonly Color Green = Color.FromRgb(0x2F, 0xA8, 0x4F);
    public static readonly Color Amber = Color.FromRgb(0xE8, 0xA3, 0x17);
    public static readonly Color Red = Color.FromRgb(0xE5, 0x48, 0x4D);

    public static Color Of(Severity s) => s switch { Severity.Critical => Red, Severity.Warning => Amber, _ => Green };
}

/// Small factory for the code-built views.
public static class Ui
{
    public static Palette P { get; set; } = Palette.Dark;

    public static SolidColorBrush B(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

    public static TextBlock Text(string text, double size = 13, Color? color = null, FontWeight? weight = null, TextWrapping wrap = TextWrapping.NoWrap) => new()
    {
        Text = text, FontSize = size, Foreground = B(color ?? P.Text), FontWeight = weight ?? FontWeights.Normal,
        TextWrapping = wrap, TextTrimming = wrap == TextWrapping.NoWrap ? TextTrimming.CharacterEllipsis : TextTrimming.None,
        VerticalAlignment = VerticalAlignment.Center,
    };

    public static TextBlock Secondary(string text, double size = 11.5) => Text(text, size, P.Secondary);

    public static TextBlock Header(string text) => new()
    {
        Text = text.ToUpperInvariant(), FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = B(P.Secondary),
        Margin = new Thickness(4, 12, 4, 6),
    };

    public static Border Card(UIElement child, Thickness? padding = null) => new()
    {
        Background = B(P.Card), CornerRadius = new CornerRadius(10), Padding = padding ?? new Thickness(12, 10, 12, 10),
        Margin = new Thickness(0, 0, 0, 8), Child = child,
    };

    public static Border Separator() => new() { Height = 1, Background = B(P.Separator), Margin = new Thickness(0, 6, 0, 6) };

    public static StackPanel Stack(params UIElement[] children) => Stack(Orientation.Vertical, children);

    public static StackPanel Stack(Orientation o, params UIElement[] children)
    {
        var s = new StackPanel { Orientation = o };
        foreach (var c in children) s.Children.Add(c);
        return s;
    }

    /// left …… right, on one line.
    public static Grid Row(UIElement left, UIElement? right = null, Thickness? margin = null)
    {
        var g = new Grid { Margin = margin ?? new Thickness(0) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.Children.Add(left);
        if (right != null) { Grid.SetColumn(right, 1); g.Children.Add(right); }
        return g;
    }

    public static Button Button(string text, Action onClick, bool primary = false, bool danger = false, string? tip = null)
    {
        var fg = primary ? Colors.White : danger ? Palette.Red : P.Text;
        var bg = primary ? P.Accent : P.Hover;
        var content = new TextBlock { Text = text, FontSize = 12.5, Foreground = B(fg), FontWeight = primary ? FontWeights.SemiBold : FontWeights.Normal };
        var b = new Button { Content = content, Cursor = Cursors.Hand, ToolTip = tip, Template = FlatTemplate(bg, primary ? Lighten(P.Accent) : Lighten(P.Hover)) };
        b.Padding = new Thickness(10, 5, 10, 5);
        b.Click += (_, _) => onClick();
        return b;
    }

    /// A borderless glyph button for the header (Segoe MDL2 Assets / Fluent icons).
    public static Button Icon(string glyph, Action onClick, string tip)
    {
        var content = new TextBlock { Text = glyph, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 14, Foreground = B(P.Text) };
        var b = new Button { Content = content, ToolTip = tip, Cursor = Cursors.Hand, Template = FlatTemplate(Colors.Transparent, P.Hover), Padding = new Thickness(7) };
        AutomationName(b, tip);
        b.Click += (_, _) => onClick();
        return b;
    }

    public static void AutomationName(DependencyObject d, string name) => System.Windows.Automation.AutomationProperties.SetName(d, name);

    private static Color Lighten(Color c) => Color.FromRgb((byte)Math.Min(255, c.R + 18), (byte)Math.Min(255, c.G + 18), (byte)Math.Min(255, c.B + 18));

    private static ControlTemplate FlatTemplate(Color bg, Color hover)
    {
        var t = new ControlTemplate(typeof(Button));
        var border = new FrameworkElementFactory(typeof(Border), "bd");
        border.SetValue(Border.BackgroundProperty, B(bg));
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
        border.SetBinding(Border.PaddingProperty, new System.Windows.Data.Binding("Padding") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        var cp = new FrameworkElementFactory(typeof(ContentPresenter));
        cp.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        cp.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        border.AppendChild(cp);
        t.VisualTree = border;
        var trig = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        trig.Setters.Add(new Setter(Border.BackgroundProperty, B(hover), "bd"));
        t.Triggers.Add(trig);
        var dis = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
        dis.Setters.Add(new Setter(UIElement.OpacityProperty, 0.45, "bd"));
        t.Triggers.Add(dis);
        return t;
    }

    /// A segmented control: one option selected.
    public static Border Segmented<T>(IReadOnlyList<(T Value, string Label)> options, T selected, Action<T> onSelect)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var (value, label) in options)
        {
            var on = EqualityComparer<T>.Default.Equals(value, selected);
            var tb = new TextBlock { Text = label, FontSize = 12, Foreground = B(on ? P.Text : P.Secondary), FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal };
            var b = new Button { Content = tb, Cursor = Cursors.Hand, Padding = new Thickness(10, 4, 10, 4), Template = FlatTemplate(on ? P.Card : Colors.Transparent, on ? P.Card : P.Hover) };
            AutomationName(b, label);
            var v = value;
            b.Click += (_, _) => onSelect(v);
            panel.Children.Add(b);
        }
        return new Border { Background = B(P.Hover), CornerRadius = new CornerRadius(8), Padding = new Thickness(2), Child = panel, HorizontalAlignment = HorizontalAlignment.Left };
    }

    public static CheckBox Toggle(string label, bool value, Action<bool> onChange)
    {
        var c = new CheckBox { IsChecked = value, Content = Text(label, 12.5), Margin = new Thickness(0, 4, 0, 4), VerticalContentAlignment = VerticalAlignment.Center };
        c.Checked += (_, _) => onChange(true);
        c.Unchecked += (_, _) => onChange(false);
        return c;
    }

    public static ComboBox Choice<T>(IReadOnlyList<(T Value, string Label)> options, T selected, Action<T> onChange)
    {
        var c = new ComboBox { MinWidth = 140, FontSize = 12.5 };
        foreach (var (_, label) in options) c.Items.Add(label);
        c.SelectedIndex = Math.Max(0, options.ToList().FindIndex(o => EqualityComparer<T>.Default.Equals(o.Value, selected)));
        c.SelectionChanged += (_, _) => { if (c.SelectedIndex >= 0) onChange(options[c.SelectedIndex].Value); };
        return c;
    }

    public static TextBox Input(string value, string? hint = null)
    {
        var t = new TextBox { Text = value, FontSize = 12.5, Padding = new Thickness(6, 4, 6, 4), Background = B(P.Hover), Foreground = B(P.Text), BorderBrush = B(P.Separator), CaretBrush = B(P.Text) };
        if (hint != null) { t.ToolTip = hint; AutomationName(t, hint); }
        return t;
    }

    /// A meter: track, fill colored by severity, and an optional pace tick.
    public static Grid Meter(double fraction, Color fill, double? paceMark, double height = 6)
    {
        var g = new Grid { Height = height, Margin = new Thickness(0, 5, 0, 3), ClipToBounds = false };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.0001, fraction), GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.0001, 1 - fraction), GridUnitType.Star) });
        var track = new Border { Background = B(P.Track), CornerRadius = new CornerRadius(height / 2) };
        Grid.SetColumnSpan(track, 2);
        g.Children.Add(track);
        if (fraction > 0)
            g.Children.Add(new Border { Background = B(fill), CornerRadius = new CornerRadius(height / 2) });
        if (paceMark is { } m)
        {
            var canvas = new Canvas();
            Grid.SetColumnSpan(canvas, 2);
            var tick = new Rectangle { Width = 2, Height = height + 6, Fill = B(P.Text), Opacity = 0.75, RadiusX = 1, RadiusY = 1 };
            canvas.Children.Add(tick);
            canvas.SizeChanged += (_, e) => { Canvas.SetLeft(tick, Math.Clamp(m, 0, 1) * e.NewSize.Width - 1); Canvas.SetTop(tick, -3); };
            g.Children.Add(canvas);
        }
        return g;
    }

    public static Popup? CurrentPopup;
}
