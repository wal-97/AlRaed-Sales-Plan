using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Text.RegularExpressions;
using System.Windows.Automation;
using System.Windows.Media;
using AlRaedSales.Controls;

namespace AlRaedSales.UiSmoke;

/// <summary>
/// Design check of every captured screen: a shown text that does not fit its place (cut off or ended with "…").
/// Each finding is a row of design.csv: the screen, where the text is (column header, label, cell…), the text,
/// and the width it needs against the width it has. A text that scrolls into view is not cut, and is skipped.
/// </summary>
internal sealed partial class Child
{
    private readonly List<(string Screen, string Kind, string Text, double Needed, double Shown)> _design = [];
    private readonly HashSet<string> _designSeen = [];

    private readonly List<(string Screen, string Area, string Problem, string Detail)> _audit = [];
    private readonly HashSet<string> _auditSeen = [];

    /// <summary>English texts WPF puts in its own controls when nothing replaces them.</summary>
    private static readonly string[] WpfDefaults = ["Select a date", "Show Calendar", "Previous button", "Next button", "True", "False", "NaN"];

    private void Note(string screen, string area, string problem, string detail)
    {
        // The same finding in both themes is one row; a weak contrast is told per theme (the colours differ).
        // A weak contrast is one pair of colours, told once per theme with the first text met; anything else once per screen.
        var key = problem == "تباين ضعيف"
            ? $"{screen[..Math.Max(0, screen.IndexOf('/'))]}|{detail[(detail.LastIndexOf('(') + 1)..]}"
            : $"{screen[(screen.IndexOf('/') + 1)..]}|{area}|{problem}|{detail}";
        if (_auditSeen.Add(key))
            _audit.Add((screen, area, problem, detail));
    }

    /// <summary>
    /// Icons, texts and colours of a captured screen: an icon whose drawing does not exist (a failure), a button with
    /// neither text nor a tip, a text left in English or showing a resource name or an unfilled {0}, and a text whose
    /// colour stands out too little from what is behind it.
    /// </summary>
    private void AuditLook(FrameworkElement root, string screen)
    {
        foreach (var icon in Descendants<Icon>(root))
            if (icon.IsVisible && !string.IsNullOrEmpty(icon.Kind) && icon.Data is null)
            {
                Note(screen, "أيقونة", "أيقونة غير موجودة", icon.Kind);
                Fail("icon", $"icon '{icon.Kind}' has no drawing in Themes/Icons.xaml");
            }

        foreach (var button in Descendants<ButtonBase>(root))
        {
            // Parts of a control's own template (a combo's arrow, a scroll bar) are not the screen's buttons.
            if (!button.IsVisible || button.TemplatedParent is not null || button.ActualWidth < 4 || button is DataGridColumnHeader) continue;
            var text = Descendants<TextBlock>(button).Any(t => t.IsVisible && !string.IsNullOrWhiteSpace(t.Text))
                || button.Content is string { Length: > 0 };
            if (text) continue;
            var tip = button.ToolTip is not null || !string.IsNullOrWhiteSpace(AutomationProperties.GetName(button));
            var hasIcon = Descendants<Icon>(button).Any(i => i.IsVisible && i.Data is not null)
                || Descendants<System.Windows.Shapes.Shape>(button).Any(s => s.IsVisible) || Descendants<Image>(button).Any(i => i.IsVisible);
            if (!hasIcon && button is not ToggleButton)
                Note(screen, "زر", "زر فارغ بلا نص ولا أيقونة", button.Name.Length > 0 ? button.Name : button.GetType().Name);
            else if (hasIcon && !tip && !(button is ToggleButton && Ancestor<DataGridCell>(button)))
                Note(screen, "زر", "زر أيقونة بلا تلميح", button.Name.Length > 0 ? button.Name
                    : Descendants<Icon>(button).FirstOrDefault()?.Kind ?? button.GetType().Name);
        }

        var picture = Picture(root);
        foreach (var tb in Descendants<TextBlock>(root))
        {
            if (!tb.IsVisible || string.IsNullOrWhiteSpace(tb.Text)) continue;
            var text = tb.Text.Trim();
            if (WpfDefaults.Contains(text))
                Note(screen, KindOf(tb), "نص إنكليزي من النظام", text);
            else if (Regex.IsMatch(text, @"^[A-Z][A-Za-z]+_[A-Za-z_]+$"))
                Note(screen, KindOf(tb), "اسم مفتاح نص بدل النص", text);
            else if (Regex.IsMatch(text, @"\{\d+(:[^}]*)?\}"))
                Note(screen, KindOf(tb), "نص فيه {0} غير معبأ", text);
            if (!tb.IsEnabled || tb.Foreground is not SolidColorBrush fg || tb.Opacity < 1) continue;
            if (BehindOnScreen(tb, root, picture) is not { } bg) continue;
            var ratio = Contrast(Blend(fg.Color, bg), bg);
            // 3:1 is the floor for large or bold text; body text should reach 4.5:1 (WCAG 2.1).
            var floor = tb.FontSize >= 18 || tb.FontSize >= 14 && tb.FontWeight.ToOpenTypeWeight() >= 700 ? 3.0 : 4.5;
            if (ratio < floor)
                Note(screen, KindOf(tb), "تباين ضعيف", $"{text[..Math.Min(text.Length, 40)]} ({ratio:0.0}:1, {Hex(fg.Color)} on {Hex(bg)})");
        }
    }

    /// <summary>The screen as drawn, one Bgra pixel an int, to read the colour really painted behind a text.</summary>
    private static (int[] Pixels, int Width, int Height) Picture(FrameworkElement root)
    {
        var w = (int)Math.Ceiling(root.ActualWidth);
        var h = (int)Math.Ceiling(root.ActualHeight);
        if (w <= 0 || h <= 0) return ([], 0, 0);
        var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(root);
        var pixels = new int[w * h];
        bmp.CopyPixels(pixels, w * 4, 0);
        return (pixels, w, h);
    }

    /// <summary>
    /// The colour painted around a text: the most common pixel along the top and bottom edges of its line box, which
    /// the letters do not reach. Null when the text is off the picture or the edges are not one colour (a gradient).
    /// </summary>
    private static Color? BehindOnScreen(TextBlock tb, FrameworkElement root, (int[] Pixels, int Width, int Height) picture)
    {
        Rect r;
        try { r = tb.TransformToAncestor(root).TransformBounds(new Rect(tb.RenderSize)); }
        catch (InvalidOperationException) { return null; }
        r.Intersect(new Rect(0, 0, picture.Width, picture.Height));
        if (r.IsEmpty || r.Width < 4 || r.Height < 6) return null;
        var counts = new Dictionary<int, int>();
        foreach (var y in new[] { (int)r.Top + 1, (int)r.Bottom - 2 })
            for (var x = (int)r.Left + 1; x < (int)r.Right - 1; x += 2)
            {
                var v = picture.Pixels[y * picture.Width + x];
                counts[v] = counts.GetValueOrDefault(v) + 1;
            }
        if (counts.Count == 0) return null;
        var (top, n) = counts.MaxBy(kv => kv.Value) is var kv2 ? (kv2.Key, kv2.Value) : default;
        if (n < counts.Values.Sum() * 0.6) return null;
        return Color.FromRgb((byte)(top >> 16), (byte)(top >> 8), (byte)top);
    }

    private static Color Blend(Color top, Color under)
    {
        var a = top.A / 255.0;
        byte Mix(byte t, byte u) => (byte)Math.Round(t * a + u * (1 - a));
        return Color.FromRgb(Mix(top.R, under.R), Mix(top.G, under.G), Mix(top.B, under.B));
    }

    private static double Contrast(Color a, Color b)
    {
        static double L(Color c)
        {
            static double Ch(byte v) { var s = v / 255.0; return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4); }
            return 0.2126 * Ch(c.R) + 0.7152 * Ch(c.G) + 0.0722 * Ch(c.B);
        }
        var (x, y) = (L(a), L(b));
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }

    /// <summary>Whether the element sits inside a T (a check box in a table cell is named by its column's title).</summary>
    private static bool Ancestor<T>(DependencyObject element) where T : DependencyObject
    {
        for (var p = VisualTreeHelper.GetParent(element); p is not null; p = VisualTreeHelper.GetParent(p))
            if (p is T) return true;
        return false;
    }

    private static string Hex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    private void WriteLookTable()
    {
        var lines = new List<string> { "screen,area,problem,detail" };
        lines.AddRange(_audit.Select(a => $"\"{a.Screen}\",\"{a.Area}\",\"{a.Problem}\",\"{a.Detail.Replace("\"", "'")}\""));
        File.WriteAllLines(Path.Combine(outDir, "look.csv"), lines, new System.Text.UTF8Encoding(true));
    }

    private void AuditDesign(FrameworkElement root, string screen)
    {
        AuditLook(root, screen);
        foreach (var tb in Descendants<TextBlock>(root))
        {
            if (!tb.IsVisible || tb.ActualWidth < 1 || tb.TextWrapping != TextWrapping.NoWrap) continue;
            var text = tb.Text;
            if (string.IsNullOrWhiteSpace(text)) continue;
            var needed = TextWidth(tb, text) + tb.Padding.Left + tb.Padding.Right;
            var shown = Math.Min(tb.ActualWidth, VisibleWidth(tb, root));
            if (needed <= shown + 1.5) continue;
            var kind = KindOf(tb);
            // The same text cut the same way in both themes is one finding.
            var key = $"{screen[(screen.IndexOf('/') + 1)..]}|{kind}|{text}";
            if (!_designSeen.Add(key)) continue;
            _design.Add((screen, kind, text, Math.Ceiling(needed), Math.Floor(shown)));
        }
    }

    private static double TextWidth(TextBlock tb, string text) =>
        new FormattedText(text, CultureInfo.CurrentUICulture, tb.FlowDirection,
            new Typeface(tb.FontFamily, tb.FontStyle, tb.FontWeight, tb.FontStretch), tb.FontSize, Brushes.Black,
            VisualTreeHelper.GetDpi(tb).PixelsPerDip).WidthIncludingTrailingWhitespace;

    /// <summary>How much of the text block its parents let show, up to the first scrolling area (which shows the rest on demand).</summary>
    private static double VisibleWidth(FrameworkElement tb, FrameworkElement root)
    {
        var visible = new Rect(0, 0, tb.ActualWidth, tb.ActualHeight);
        // Wider than its slot, a text block keeps its full width and is clipped to the slot on itself.
        if (LayoutInformation.GetLayoutClip(tb)?.Bounds is { IsEmpty: false } own) visible.Intersect(own);
        for (DependencyObject? p = VisualTreeHelper.GetParent(tb); p is not null && p != root; p = VisualTreeHelper.GetParent(p))
        {
            if (p is ScrollContentPresenter) break;
            if (p is not FrameworkElement fe) continue;
            var clip = LayoutInformation.GetLayoutClip(fe)?.Bounds ?? (fe.ClipToBounds ? new Rect(fe.RenderSize) : Rect.Empty);
            if (clip.IsEmpty) continue;
            try
            {
                var inTb = fe.TransformToDescendant(tb)?.TransformBounds(clip);
                if (inTb is { } r) visible.Intersect(r);
            }
            catch (InvalidOperationException) { }
            if (visible.IsEmpty) return 0;
        }
        return visible.Width;
    }

    private static string KindOf(DependencyObject tb)
    {
        for (var p = VisualTreeHelper.GetParent(tb); p is not null; p = VisualTreeHelper.GetParent(p))
            switch (p)
            {
                case DataGridColumnHeader: return "عنوان عمود";
                case DataGridCell: return "خلية جدول";
                case ComboBox: return "قائمة منسدلة";
                case TabItem: return "تبويب";
                case TextBox: return "نص إرشادي في حقل";
                case ButtonBase: return "زر";
                case ListBoxItem: return "عنصر قائمة";
                case Window: return "نص";
            }
        return "نص";
    }

    private void WriteDesignTable()
    {
        var lines = new List<string> { "screen,kind,text,needed,shown" };
        lines.AddRange(_design.Select(d => $"\"{d.Screen}\",\"{d.Kind}\",\"{d.Text.Replace("\"", "'")}\",{d.Needed:0},{d.Shown:0}"));
        File.WriteAllLines(Path.Combine(outDir, "design.csv"), lines, new System.Text.UTF8Encoding(true));
    }
}
