using Domain.Security;
using Microsoft.Data.SqlClient;
using Utility;

namespace AlRaedSales.Tests.Unit;

/// <summary>Primary-colour derivation (design system §5.2), swept over hues, saturations and lightness.</summary>
public class ThemePaletteTests
{
    public static IEnumerable<object[]> Sweep()
    {
        for (var h = 0; h < 360; h += 15)
            foreach (var s in new[] { 0.2, 0.5, 0.9 })
                foreach (var l in new[] { 0.2, 0.45, 0.7, 0.9 })
                    foreach (var dark in new[] { false, true })
                        yield return [h, s, l, dark];
    }

    [Theory]
    [MemberData(nameof(Sweep))]
    public void Derived_pairs_reach_4_5_contrast(int h, double s, double l, bool dark)
    {
        var shades = PrimaryShades.Derive(new Hsl(h, s, l).ToRgb(), dark);
        var surface = dark ? PrimaryShades.DarkSurface : PrimaryShades.LightSurface;
        Assert.True(Rgb.Contrast(shades.On, shades.Primary) >= 4.5, $"On/Primary {shades.Primary.Hex}");
        Assert.True(Rgb.Contrast(shades.Primary, shades.Subtle) >= 4.5, $"Primary/Subtle {shades.Primary.Hex} {shades.Subtle.Hex}");
        Assert.True(Rgb.Contrast(shades.Primary, surface) >= 4.5, $"Primary/Surface {shades.Primary.Hex}");
    }

    [Fact]
    public void Hover_is_darker_in_light_mode_and_lighter_in_dark_mode()
    {
        Rgb.TryParse(PrimaryShades.DefaultHex, out var c);
        var light = PrimaryShades.Derive(c, dark: false);
        var dark = PrimaryShades.Derive(c, dark: true);
        Assert.True(light.Hover.Luminance < light.Primary.Luminance);
        Assert.True(dark.Hover.Luminance > dark.Primary.Luminance);
        Assert.True(light.Subtle.Luminance > 0.8);   // near white
        Assert.True(dark.Subtle.Luminance < 0.05);   // near black
    }

    [Fact]
    public void A_grey_stays_grey()
    {
        Rgb.TryParse("#808080", out var grey);
        var p = PrimaryShades.Derive(grey, dark: false).Primary;
        Assert.Equal(p.R, p.G);
        Assert.Equal(p.G, p.B);
    }

    [Theory]
    [InlineData("#1F5FA8", true)]
    [InlineData("1f5fa8", true)]
    [InlineData("#abc", true)]
    [InlineData("#12345", false)]
    [InlineData("#GG0000", false)]
    [InlineData("", false)]
    public void Hex_parsing(string text, bool ok) => Assert.Equal(ok, Rgb.TryParse(text, out _));
}

public class UiPreferencesTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "alraed-prefs-" + Guid.NewGuid().ToString("N"));
    private string PrefsPath => Path.Combine(_dir, "appearance.json");

    public UiPreferencesTests() => Directory.CreateDirectory(_dir);
    public void Dispose() => Directory.Delete(_dir, true);

    [Fact]
    public void A_damaged_file_or_value_falls_back_to_defaults()
    {
        File.WriteAllText(PrefsPath, "{ not json");
        var p = UiPreferences.Load(PrefsPath);
        Assert.Equal(PrimaryShades.DefaultHex, p.PrimaryColor);
        Assert.Equal(ThemeMode.Light, p.ThemeMode);

        File.WriteAllText(PrefsPath, """{ "PrimaryColor": "#XYZXYZ", "ThemeMode": "Dark" }""");
        p = UiPreferences.Load(PrefsPath);
        Assert.Equal(PrimaryShades.DefaultHex, p.PrimaryColor);
        Assert.Equal(ThemeMode.Dark, p.ThemeMode);
    }

    [Fact]
    public void Saving_appearance_round_trips_and_writes_only_its_own_file()
    {
        var settings = Path.Combine(_dir, "settings.json");
        File.WriteAllText(settings, """{ "Server": ".", "Database": "X" }""");
        var before = File.ReadAllText(settings);

        var p = new UiPreferences { PrimaryColor = "#7C3AED", ThemeMode = ThemeMode.System, NavCollapsed = true };
        Assert.Null(p.Save(PrefsPath));
        var back = UiPreferences.Load(PrefsPath);
        Assert.Equal("#7C3AED", back.PrimaryColor);
        Assert.Equal(ThemeMode.System, back.ThemeMode);
        Assert.True(back.NavCollapsed);
        Assert.Equal(before, File.ReadAllText(settings));
    }
}

public class LocalSettingsTests
{
    [Fact]
    public void Remote_server_uses_windows_authentication_and_the_selected_database()
    {
        var settings = new SqlConnectionStringBuilder(LocalSettings.Build(@"SALES-SERVER\SQLEXPRESS", "AlRaedSales"));

        Assert.Equal(@"SALES-SERVER\SQLEXPRESS", settings.DataSource);
        Assert.Equal("AlRaedSales", settings.InitialCatalog);
        Assert.True(settings.IntegratedSecurity);
        Assert.Empty(settings.UserID);
        Assert.Empty(settings.Password);
    }

    [Fact]
    public void LocalDb_mode_connects_to_the_local_instance_and_keeps_the_saved_server()
    {
        var s = new LocalSettings { Mode = DbConnectionMode.LocalDb, Server = @"SALES-SERVER\SQLEXPRESS", Database = "AlRaedSales" };
        var cs = new SqlConnectionStringBuilder(s.ConnectionString);

        Assert.Equal(@"(localdb)\MSSQLLocalDB", cs.DataSource);
        Assert.Equal("AlRaedSales", cs.InitialCatalog);
        Assert.True(cs.IntegratedSecurity);
        Assert.True(cs.ConnectTimeout >= 30); // the instance starts on the first connection

        s.Mode = DbConnectionMode.SqlServer;
        Assert.Equal(@"SALES-SERVER\SQLEXPRESS", new SqlConnectionStringBuilder(s.ConnectionString).DataSource);
    }

    [Fact]
    public void Mode_is_saved_and_a_file_without_it_means_sql_server()
    {
        var json = System.Text.Json.JsonSerializer.Serialize(new LocalSettings { Mode = DbConnectionMode.LocalDb, Server = "PC1" });
        var back = System.Text.Json.JsonSerializer.Deserialize<LocalSettings>(json)!;
        Assert.Equal(DbConnectionMode.LocalDb, back.Mode);
        Assert.Equal("PC1", back.Server);
        Assert.DoesNotContain("EffectiveServer", json);

        var old = System.Text.Json.JsonSerializer.Deserialize<LocalSettings>("""{"Server":"PC1","Database":"X"}""")!;
        Assert.Equal(DbConnectionMode.SqlServer, old.Mode);
        Assert.Equal("PC1", old.EffectiveServer);
    }
}

public class UserContextTests
{
    [Fact]
    public void Changed_fires_on_sign_in_and_sign_out()
    {
        var ctx = new UserContext();
        var count = 0;
        ctx.Changed += () => count++;
        ctx.SignIn(1, "a", 1, RoleCodes.Cashier, [Permissions.SalesPost]);
        ctx.SignOut();
        Assert.Equal(2, count);
        Assert.False(ctx.Has(Permissions.SalesPost));
    }
}
