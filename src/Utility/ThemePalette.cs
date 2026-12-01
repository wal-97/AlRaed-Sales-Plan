using System.Globalization;

namespace Utility;

public enum ThemeMode { Light = 1, Dark = 2, System = 3 }

/// <summary>An sRGB colour with 8-bit channels.</summary>
public readonly record struct Rgb(byte R, byte G, byte B)
{
    public string Hex => $"#{R:X2}{G:X2}{B:X2}";

    public static bool TryParse(string? text, out Rgb rgb)
    {
        rgb = default;
        var s = (text ?? "").Trim().TrimStart('#');
        if (s.Length == 3) s = string.Concat(s.Select(c => new string(c, 2)));
        if (s.Length != 6 || !int.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var v)) return false;
        rgb = new Rgb((byte)(v >> 16), (byte)(v >> 8 & 0xFF), (byte)(v & 0xFF));
        return true;
    }

    /// <summary>WCAG relative luminance.</summary>
    public double Luminance
    {
        get
        {
            static double Lin(byte c) { var x = c / 255.0; return x <= 0.03928 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4); }
            return 0.2126 * Lin(R) + 0.7152 * Lin(G) + 0.0722 * Lin(B);
        }
    }

    public static double Contrast(Rgb a, Rgb b)
    {
        var (l1, l2) = (a.Luminance, b.Luminance);
        return (Math.Max(l1, l2) + 0.05) / (Math.Min(l1, l2) + 0.05);
    }

    public static readonly Rgb White = new(255, 255, 255);
    public static readonly Rgb Black = new(0, 0, 0);
}

/// <summary>Hue 0–360, saturation and lightness 0–1.</summary>
public readonly record struct Hsl(double H, double S, double L)
{
    public static Hsl From(Rgb c)
    {
        double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
        double l = (max + min) / 2, d = max - min;
        if (d < 1e-9) return new Hsl(0, 0, l);
        double s = l > 0.5 ? d / (2 - max - min) : d / (max + min);
        double h = max == r ? (g - b) / d + (g < b ? 6 : 0) : max == g ? (b - r) / d + 2 : (r - g) / d + 4;
        return new Hsl(h * 60, s, l);
    }

    public Rgb ToRgb()
    {
        double l = Math.Clamp(L, 0, 1), s = Math.Clamp(S, 0, 1), h = ((H % 360) + 360) % 360 / 360;
        if (s < 1e-9) { var v = (byte)Math.Round(l * 255); return new Rgb(v, v, v); }
        double q = l < 0.5 ? l * (1 + s) : l + s - l * s, p = 2 * l - q;
        static double Hue(double p, double q, double t)
        {
            if (t < 0) t += 1; if (t > 1) t -= 1;
            if (t < 1.0 / 6) return p + (q - p) * 6 * t;
            if (t < 0.5) return q;
            if (t < 2.0 / 3) return p + (q - p) * (2.0 / 3 - t) * 6;
            return p;
        }
        return new Rgb((byte)Math.Round(Hue(p, q, h + 1.0 / 3) * 255), (byte)Math.Round(Hue(p, q, h) * 255),
            (byte)Math.Round(Hue(p, q, h - 1.0 / 3) * 255));
    }

    public Hsl WithL(double l) => this with { L = Math.Clamp(l, 0, 1) };
    public Hsl WithS(double s) => this with { S = Math.Clamp(s, 0, 1) };
}

/// <summary>
/// Derives the primary-colour family from one user-chosen colour (design system §5.2).
/// Pure arithmetic so it can be unit tested; the UI turns the result into brushes.
/// </summary>
public sealed record PrimaryShades(Rgb Primary, Rgb Hover, Rgb Pressed, Rgb Subtle, Rgb Border, Rgb On, Rgb Focus, byte FocusAlpha)
{
    public const string DefaultHex = "#2F5BD3";
    public const double MinContrast = 4.5;

    public static PrimaryShades Derive(Rgb chosen, bool dark)
    {
        var hsl = Hsl.From(chosen);
        // A grey has no defined hue: keep it grey instead of raising saturation (which would turn it red).
        hsl = hsl.S < 0.05 ? hsl.WithS(0) : hsl.WithS(Math.Clamp(hsl.S, 0.35, 0.85));

        if (!dark)
        {
            // Light mode: white text on the primary, and the primary as text on its own tint (active menu item,
            // selected row) must both reach 4.5:1; darken until they do.
            var subtle = hsl.WithS(hsl.S * 0.6).WithL(0.95).ToRgb();
            var p = hsl;
            while ((Rgb.Contrast(p.ToRgb(), Rgb.White) < MinContrast || Rgb.Contrast(p.ToRgb(), subtle) < MinContrast) && p.L > 0.05)
                p = p.WithL(p.L - 0.01);
            return new PrimaryShades(
                p.ToRgb(), p.WithL(p.L - 0.07).ToRgb(), p.WithL(p.L - 0.12).ToRgb(),
                subtle, hsl.WithL(0.80).ToRgb(), Rgb.White, p.ToRgb(), 0x66);
        }

        // Dark mode: a lighter primary readable on the dark surface and on its own tint; the darker or lighter
        // text colour on it, whichever contrasts more.
        var tint = hsl.WithS(hsl.S * 0.5).WithL(0.18).ToRgb();
        var d = hsl.WithL(0.62);
        while ((Rgb.Contrast(d.ToRgb(), tint) < MinContrast || Rgb.Contrast(d.ToRgb(), DarkSurface) < MinContrast) && d.L < 0.95)
            d = d.WithL(d.L + 0.01);
        var on = Rgb.Contrast(d.ToRgb(), Rgb.White) >= Rgb.Contrast(d.ToRgb(), Rgb.Black) ? Rgb.White : Rgb.Black;
        return new PrimaryShades(
            d.ToRgb(), d.WithL(Math.Min(0.92, d.L + 0.06)).ToRgb(), d.WithL(Math.Min(0.95, d.L + 0.10)).ToRgb(),
            tint, hsl.WithL(0.35).ToRgb(), on, d.ToRgb(), 0x8C);
    }

    /// <summary>Card surface in dark mode (kept in step with ThemeManager's dark neutrals).</summary>
    public static readonly Rgb DarkSurface = new(0x16, 0x1C, 0x24);
    public static readonly Rgb LightSurface = Rgb.White;

    /// <summary>Preset choices offered in settings.</summary>
    public static readonly IReadOnlyList<string> Presets =
        ["#2F5BD3", "#1F5FA8", "#0F766E", "#15803D", "#7C3AED", "#BE185D", "#C2410C", "#B45309", "#334155"];
}
