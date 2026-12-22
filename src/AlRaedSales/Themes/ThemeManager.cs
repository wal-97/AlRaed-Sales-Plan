using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;
using Utility;
using ThemeMode = Utility.ThemeMode;

namespace AlRaedSales.Themes;

/// <summary>
/// The only place colours are defined (design system §5). It writes one brush per token into the
/// application resources; every view references tokens with DynamicResource, so applying a new
/// primary colour or mode repaints the whole UI immediately.
/// </summary>
public static class ThemeManager
{
    public static event Action? Changed;

    public static Rgb CurrentPrimary { get; private set; }
    public static ThemeMode CurrentMode { get; private set; } = ThemeMode.Light;
    public static bool IsDark { get; private set; }

    private sealed record Neutrals(string AppBg, string Surface, string SurfaceAlt, string SurfaceHover, string Border,
        string BorderStrong, string Text, string TextSecondary, string TextMuted, string TextDisabled,
        string SuccessSubtle, string WarningSubtle, string DangerSubtle, string InfoSubtle, string Shadow, byte OverlayAlpha);

    private static readonly Neutrals Light = new("#F3F4F7", "#FFFFFF", "#F8F9FB", "#EEF0F3", "#E3E6EB", "#C8CDD5",
        "#1E2330", "#596072", "#646B78", "#B2B7C1", "#E6F5EE", "#FDF3DC", "#FCEBEB", "#E8F1FC", "#101828", 0x73);

    private static readonly Neutrals Dark = new("#0E1319", "#161C24", "#1B232D", "#222C38", "#2A3542", "#3A4757",
        "#E7ECF2", "#AEB8C5", "#7F8B9A", "#566273", "#13301F", "#33280C", "#3A1A1A", "#162A42", "#000000", 0x99);

    // Fixed hues: state colours and section identity colours (analysis p.2) do not follow the primary.
    private static readonly (string Key, string Hex)[] Fixed =
    [
        ("Success", "#1E8E5A"), ("Warning", "#C98A12"), ("Danger", "#D63B3B"), ("Info", "#2B7BD6"),
        ("Section.Stock", "#FFA800"), ("Section.Sales", "#12A06C"), ("Section.Purchases", "#3B46F2"),
        ("Section.Accounts", "#12A8A0"), ("Section.Vouchers", "#27245F"), ("Section.Installments", "#12A8A0"),
        ("Section.Reports", "#F2455A"), ("Section.Admin", "#2D2D3A"),
        ("QuickAccess.Navy", "#27245F"), ("QuickAccess.Gold", "#F5C02B"), ("QuickAccess.White", "#FFFFFF"),
        ("QuickAccess.Gray", "#DCDCDC"), ("QuickAccess.Danger", "#F44D5E"), ("QuickAccess.Green", "#12A06C"),
        ("QuickAccess.Purple", "#6B67C9"),
        ("Doc.In", "#27AE60"), ("Doc.Out", "#D03B3B"), ("Doc.Transfer", "#1A8F8A"), ("Doc.Return", "#C9A227"),
    ];

    // Sign-in window only (FrmLogin): its navy brand panel, drawn dashboard and blue sign-in button.
    // Fixed hues like the section colours; the brand panel deepens in the dark theme.
    private static readonly (string Key, string Hex, byte Alpha)[] LoginFixed =
    [
        ("Login.OnBrand", "#FFFFFF", 0xFF), ("Login.OnBrandMuted", "#C9D7FF", 0xFF), ("Login.Accent", "#8EB4FF", 0xFF),
        ("Login.Haze", "#FFFFFF", 0x12), ("Login.Glass", "#FFFFFF", 0x26), ("Login.GlassLine", "#FFFFFF", 0x38),
        ("Login.Shade", "#000000", 0xFF), ("Login.DeepShadow", "#06143F", 0xFF),
        ("Login.Blue", "#1D4ED8", 0xFF), ("Login.BlueLight", "#2563EB", 0xFF),
        ("Login.CardLine", "#E2E8F5", 0xFF), ("Login.CardTile", "#EEF3FF", 0xFF), ("Login.CardTileGreen", "#E9FBF3", 0xFF),
        ("Login.GreenMuted", "#8FD9B8", 0xFF), ("Login.Bar1", "#C7D7FB", 0xFF), ("Login.Bar2", "#9DB8F7", 0xFF), ("Login.Bar3", "#6F97F2", 0xFF),
    ];

    private static void ApplyLogin(ResourceDictionary res, bool dark, Action<string, string, byte> setHex)
    {
        foreach (var (key, hex, alpha) in LoginFixed) setHex(key, hex, alpha);

        static Color C(string hex, byte alpha = 0xFF)
        {
            Rgb.TryParse(hex, out var c);
            return Color.FromArgb(alpha, c.R, c.G, c.B);
        }
        static Brush Linear(Point start, Point end, params (Color Color, double Offset)[] stops)
        {
            var brush = new LinearGradientBrush { StartPoint = start, EndPoint = end };
            foreach (var (color, offset) in stops) brush.GradientStops.Add(new GradientStop(color, offset));
            brush.Freeze();
            return brush;
        }

        res["Login.Brand"] = dark
            ? Linear(new Point(0, 0), new Point(1, 1), (C("#16337F"), 0), (C("#0E2461"), 0.55), (C("#081640"), 1))
            : Linear(new Point(0, 0), new Point(1, 1), (C("#1D4ED8"), 0), (C("#1239A6"), 0.55), (C("#0B2470"), 1));
        res["Login.SubmitFill"] = Linear(new Point(1, 0), new Point(0, 1), (C("#2563EB"), 0), (C("#1D4ED8"), 1));
        res["Login.Area"] = Linear(new Point(0, 0), new Point(0, 1), (C("#2563EB", 0x55), 0), (C("#2563EB", 0x00), 1));
        var glow = new RadialGradientBrush();
        glow.GradientStops.Add(new GradientStop(C("#3B82F6", 0x55), 0));
        glow.GradientStops.Add(new GradientStop(C("#3B82F6", 0x00), 1));
        glow.Freeze();
        res["Login.Glow"] = glow;
    }

    public static void Apply(string? primaryHex, ThemeMode mode)
    {
        if (!Rgb.TryParse(primaryHex, out var primary)) Rgb.TryParse(PrimaryShades.DefaultHex, out primary);
        var dark = mode == ThemeMode.Dark || (mode == ThemeMode.System && SystemPrefersDark());
        var n = dark ? Dark : Light;
        var p = PrimaryShades.Derive(primary, dark);
        var res = Application.Current.Resources;

        void Set(string key, Rgb c, byte alpha = 0xFF)
        {
            var color = Color.FromArgb(alpha, c.R, c.G, c.B);
            res[key + ".Color"] = color;
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            res[key] = brush;
        }
        void SetHex(string key, string hex, byte alpha = 0xFF) { Rgb.TryParse(hex, out var c); Set(key, c, alpha); }

        Set("Primary", p.Primary);
        Set("Primary.Hover", p.Hover);
        Set("Primary.Pressed", p.Pressed);
        Set("Primary.Subtle", p.Subtle);
        Set("Primary.Border", p.Border);
        Set("Primary.On", p.On);
        Set("Focus.Ring", p.Focus, p.FocusAlpha);

        SetHex("Bg.App", n.AppBg);
        SetHex("Surface", n.Surface);
        SetHex("Surface.Alt", n.SurfaceAlt);
        SetHex("Surface.Hover", n.SurfaceHover);
        SetHex("Border", n.Border);
        SetHex("Border.Strong", n.BorderStrong);
        SetHex("Text.Primary", n.Text);
        SetHex("Text.Secondary", n.TextSecondary);
        SetHex("Text.Muted", n.TextMuted);
        SetHex("Text.Disabled", n.TextDisabled);
        SetHex("Success.Subtle", n.SuccessSubtle);
        SetHex("Warning.Subtle", n.WarningSubtle);
        SetHex("Danger.Subtle", n.DangerSubtle);
        SetHex("Info.Subtle", n.InfoSubtle);
        SetHex("Overlay", "#000000", n.OverlayAlpha);
        SetHex("Shadow", n.Shadow);
        SetHex("White", "#FFFFFF");
        foreach (var (key, hex) in Fixed) SetHex(key, hex);
        // Light mode: the same green and red a shade deeper, so their text reads on white and on their light tints and
        // white reads on them (contrast 4.5:1). The dark mode keeps the brighter shades, whose white text reads there.
        if (!dark)
        {
            SetHex("Success", "#187A4C");
            SetHex("Danger", "#C53030");
        }
        ApplyLogin(res, dark, SetHex);

        // Side menu: coloured with the primary in light mode (translucent overlays work with any primary);
        // a dark surface in dark mode, where the primary is light and its text may turn black.
        if (!dark)
        {
            Set("Nav.Bg", p.Primary);
            Set("Nav.Fg", p.On);
            SetHex("Nav.FgMuted", "#FFFFFF", 0x99);
            SetHex("Nav.Hover", "#FFFFFF", 0x1A);
            SetHex("Nav.Open", "#FFFFFF", 0x29);
            SetHex("Nav.Tray", "#000000", 0x26);
            SetHex("Nav.Divider", "#FFFFFF", 0x2E);
            SetHex("Nav.Edge", n.AppBg);
            SetHex("Nav.ActiveBg", n.Surface);
            Set("Nav.ActiveFg", p.Primary);
        }
        else
        {
            SetHex("Nav.Bg", n.Surface);
            SetHex("Nav.Fg", n.Text);
            SetHex("Nav.FgMuted", n.TextMuted);
            // Translucent like the light mode: the hover layer lies above the open/active background and must not hide it.
            SetHex("Nav.Hover", "#FFFFFF", 0x0F);
            SetHex("Nav.Open", "#FFFFFF", 0x17);
            SetHex("Nav.Tray", "#000000", 0x33);
            SetHex("Nav.Divider", n.Border);
            SetHex("Nav.Edge", n.Border);
            Set("Nav.ActiveBg", p.Subtle);
            Set("Nav.ActiveFg", p.Primary);
        }

        CurrentPrimary = primary;
        CurrentMode = mode;
        IsDark = dark;
        Changed?.Invoke();
    }

    public static void ApplySaved(UiPreferences p) => Apply(p.PrimaryColor, p.ThemeMode);

    /// <summary>A brush showing a candidate colour (settings swatches); the only other place a colour is built.</summary>
    public static Brush SwatchBrush(string hex)
    {
        Rgb.TryParse(hex, out var c);
        var b = new SolidColorBrush(Color.FromRgb(c.R, c.G, c.B));
        b.Freeze();
        return b;
    }

    private static bool SystemPrefersDark()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int v && v == 0;
        }
        // Any failure to read the preference means "light"; it must never stop the application from starting.
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or System.IO.IOException) { return false; }
    }
}
