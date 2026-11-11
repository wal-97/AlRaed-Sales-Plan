using System.Text.RegularExpressions;

namespace AlRaedSales.Tests.Unit;

/// <summary>
/// Text checks on the UI project's sources (the tests do not reference the WPF project):
/// colours exist only in ThemeManager, tokens are referenced dynamically, every element type has a
/// custom style, and MessageBox is gone (design system §5.1, §14).
/// </summary>
public class UiSourceTests
{
    private static readonly string UiDir = FindUiDir();

    private static string FindUiDir()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
        {
            var candidate = Path.Combine(d.FullName, "src", "AlRaedSales");
            if (Directory.Exists(candidate)) return candidate;
            if (Directory.Exists(Path.Combine(d.FullName, "AlRaedSales", "Themes"))) return Path.Combine(d.FullName, "AlRaedSales");
        }
        throw new DirectoryNotFoundException("src/AlRaedSales");
    }

    private static IEnumerable<string> Sources(params string[] patterns) =>
        patterns.SelectMany(p => Directory.EnumerateFiles(UiDir, p, SearchOption.AllDirectories))
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                        && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"));

    private static readonly string[] ColorTokens =
    [
        "Primary", "Primary.Hover", "Primary.Pressed", "Primary.Subtle", "Primary.Border", "Primary.On", "Focus.Ring",
        "Bg.App", "Surface", "Surface.Alt", "Surface.Hover", "Border", "Border.Strong", "Text.Primary", "Text.Secondary",
        "Text.Muted", "Text.Disabled", "Success", "Success.Subtle", "Warning", "Warning.Subtle", "Danger", "Danger.Subtle",
        "Info", "Info.Subtle", "Overlay", "White",
    ];

    [Fact]
    public void No_colour_values_outside_ThemeManager()
    {
        var hex = new Regex(@"[""'>]#(?:[0-9A-Fa-f]{3}|[0-9A-Fa-f]{6}|[0-9A-Fa-f]{8})[""'<]");
        var code = new Regex(@"\bBrushes\.(?!Transparent\b)\w+|\bColors\.(?!Transparent\b)\w+|\bColor\.From\w+|new\s+SolidColorBrush");
        var named = new Regex(@"(?:Background|Foreground|BorderBrush|Fill|Stroke|Color)=""(?!\{)(?!Transparent"")[A-Za-z]+""");
        var offenders = new List<string>();
        foreach (var file in Sources("*.xaml", "*.cs"))
        {
            if (Path.GetFileName(file) == "ThemeManager.cs") continue;
            var text = File.ReadAllText(file);
            foreach (var r in new[] { hex, code, named })
                foreach (Match m in r.Matches(text))
                    offenders.Add($"{Path.GetFileName(file)}: {m.Value}");
        }
        Assert.Empty(offenders);
    }

    [Fact]
    public void Colour_tokens_are_referenced_dynamically()
    {
        var offenders = Sources("*.xaml")
            .SelectMany(f => ColorTokens.Where(t => File.ReadAllText(f).Contains($"{{StaticResource {t}}}"))
                .Select(t => $"{Path.GetFileName(f)}: StaticResource {t}"))
            .ToList();
        Assert.Empty(offenders);
    }

    [Fact]
    public void Colour_tokens_are_not_snapshotted_with_FindResource_in_code()
    {
        var offenders = Sources("*.cs")
            .SelectMany(f => ColorTokens.Where(t => File.ReadAllText(f).Contains($"FindResource(\"{t}\")"))
                .Select(t => $"{Path.GetFileName(f)}: FindResource {t}"))
            .ToList();
        Assert.Empty(offenders);
    }

    [Fact]
    public void Every_element_type_has_a_custom_style()
    {
        var themes = string.Concat(Directory.EnumerateFiles(Path.Combine(UiDir, "Themes"), "*.xaml").Select(File.ReadAllText));
        string[] types =
        [
            "Button", "RepeatButton", "TextBox", "PasswordBox", "ComboBox", "ComboBoxItem", "DatePicker", "DatePickerTextBox",
            "Calendar", "CalendarItem", "CalendarDayButton", "CalendarButton", "CheckBox", "RadioButton", "ProgressBar",
            "ListBox", "ListBoxItem", "DataGrid", "DataGridColumnHeader", "DataGridRow", "DataGridCell", "DataGridRowHeader",
            "TabControl", "TabItem", "ContextMenu", "Menu", "MenuItem", "Separator", "ToolTip", "ScrollBar", "ScrollViewer",
            "c:AppWindow", "c:Icon", "c:DefinitionLayout",
        ];
        // Implicit styles only: "<Style TargetType=..." with no x:Key (a keyed style does not restyle the default element).
        var missing = types.Where(t => !Regex.IsMatch(themes, $@"<Style\s+TargetType=""{Regex.Escape(t)}""(?![^>]*x:Key)[^>]*>")).ToList();
        Assert.Empty(missing);
    }

    [Fact]
    public void No_MessageBox_anywhere()
    {
        var use = new Regex(@"\bMessageBox\s*\.|<MessageBox|MessageBoxButton|MessageBoxImage");
        var offenders = Sources("*.cs", "*.xaml").Where(f => use.IsMatch(File.ReadAllText(f))).Select(Path.GetFileName).ToList();
        Assert.Empty(offenders);
    }

    [Fact]
    public void No_arabic_text_outside_Lang_resx()
    {
        var arabic = new Regex(@"[؀-ۿ]");
        var offenders = Sources("*.cs", "*.xaml").Where(f => arabic.IsMatch(File.ReadAllText(f))).Select(Path.GetFileName).ToList();
        Assert.Empty(offenders);
    }
}
