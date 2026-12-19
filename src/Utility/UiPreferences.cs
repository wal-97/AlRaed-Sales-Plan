using System.Text.Json;
using System.Text.Json.Serialization;

namespace Utility;

/// <summary>
/// Appearance preferences of this machine (design system §5.1), in %LOCALAPPDATA%\AlRaedSales\appearance.json.
/// Kept apart from the connection settings so saving one never rewrites the other.
/// A damaged file or value falls back to the defaults; a failed save is reported, never thrown.
/// </summary>
public sealed class UiPreferences
{
    public string PrimaryColor { get; set; } = PrimaryShades.DefaultHex;
    public ThemeMode ThemeMode { get; set; } = ThemeMode.Light;
    /// <summary>null = collapse automatically below 1280 px; true/false = pinned by the user.</summary>
    public bool? NavCollapsed { get; set; }
    /// <summary>Printing paper of this device (A4 or an 80 mm receipt printer).</summary>
    public PaperSize PaperSize { get; set; } = PaperSize.A4;
    /// <summary>Print straight to the printer, without the browser and its print dialog.</summary>
    public bool DirectPrint { get; set; }
    /// <summary>The printer for direct printing; null = this device's default printer.</summary>
    public string? PrinterName { get; set; }
    /// <summary>The log name the sign-in window fills in ("remember me"); null = remember nothing. Never the password.</summary>
    public string? RememberedLogName { get; set; }

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };

    public static string DefaultPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AlRaedSales", "appearance.json");

    public static UiPreferences Load(string? path = null)
    {
        path ??= DefaultPath;
        UiPreferences p;
        try
        {
            p = File.Exists(path) ? JsonSerializer.Deserialize<UiPreferences>(File.ReadAllText(path), Json) ?? new() : new();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException or NotSupportedException)
        {
            p = new();
        }
        if (!Rgb.TryParse(p.PrimaryColor, out _)) p.PrimaryColor = PrimaryShades.DefaultHex;
        if (!Enum.IsDefined(p.ThemeMode)) p.ThemeMode = ThemeMode.Light;
        if (!Enum.IsDefined(p.PaperSize)) p.PaperSize = PaperSize.A4;
        return p;
    }

    /// <returns>null on success, else the error to log.</returns>
    public Exception? Save(string? path = null)
    {
        path ??= DefaultPath;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, JsonSerializer.Serialize(this, Json));
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ex;
        }
    }
}
