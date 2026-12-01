using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using AlRaedSales.Controls;
using AlRaedSales.Utils;
using EntityDB.ServicesFolder.UserFolder;
using Utility.Properties.Langs;

namespace AlRaedSales.UI.Pages.General;

public partial class PageHome : UserControl
{
    private readonly QuickAccessDataServices _service = SD.Get<QuickAccessDataServices>();
    private bool _refreshing;
    private bool _compact;

    public PageHome()
    {
        InitializeComponent();
        Loaded += async (_, _) => await Refresh();
        UpdateModeButtons();
    }

    public async Task Refresh()
    {
        if (!IsLoaded || _refreshing) return;
        _refreshing = true;
        try
        {
            var version = Assembly.GetExecutingAssembly().GetName().Version?.ToString(4) ?? "0.0.0.0";
            TxtVersion.Text = string.Format(Lang.Home_Version, version);
            TxtWelcome.Text = string.Format(Lang.Home_User, SD.User.UserName);

            var choices = await _service.Choices();
            var sections = SM.Sections().Select((section, index) => (section.Key, index))
                .ToDictionary(x => x.Key, x => x.index);
            QuickCards.Children.Clear();
            foreach (var choice in choices.Where(x => x.IsSelected)
                         .OrderBy(x => x.UserSortOrder).ThenBy(x => sections.GetValueOrDefault(x.CategoryKey, int.MaxValue))
                         .ThenBy(x => x.SortOrder))
            {
                var item = SM.Find(choice.FormKey)
                    ?? throw new InvalidOperationException($"Quick-access form '{choice.FormKey}' is not registered.");
                var section = SM.Sections().FirstOrDefault(x => x.Key == choice.CategoryKey)
                    ?? throw new InvalidOperationException($"Quick-access category '{choice.CategoryKey}' is not registered.");
                QuickCards.Children.Add(CreateCard(item, section.Title, choice.IconKey));
            }

            if (QuickCards.Children.Count == 0)
            {
                var empty = new TextBlock
                {
                    Text = Lang.QuickAccess_Empty,
                    FontSize = 15,
                    Margin = new Thickness(0, 0, 20, 20),
                };
                empty.SetResourceReference(TextBlock.ForegroundProperty, "Text.Muted");
                QuickCards.Children.Add(empty);
            }
        }
        finally
        {
            _refreshing = false;
        }
    }

    private Button CreateCard(NavItem item, string category, string iconKey)
    {
        var card = new Button
        {
            Tag = item,
            Width = _compact ? 260 : 150,
            Height = _compact ? 58 : 146,
            Margin = new Thickness(0, 0, 12, 12),
            Padding = _compact ? new Thickness(10, 6, 10, 6) : new Thickness(14, 12, 14, 12),
            Content = CardContent(item.Title, category, iconKey),
        };
        card.SetResourceReference(StyleProperty, "Btn.QuickAccess");
        card.Click += (_, _) =>
        {
            if (card.Tag is NavItem target) SD.Main?.OpenPage(target);
        };
        return card;
    }

    /// <summary>The tile's icon in a light square of the primary colour.</summary>
    private static Border IconBox(string iconKey, double box, double size)
    {
        var icon = new Icon { Kind = iconKey, Size = size };
        icon.SetResourceReference(ForegroundProperty, "Primary");
        var bg = new Border { Width = box, Height = box, CornerRadius = new CornerRadius(8), Child = icon };
        bg.SetResourceReference(Border.BackgroundProperty, "Primary.Subtle");
        return bg;
    }

    private static TextBlock Caption(string text)
    {
        var t = new TextBlock { Text = text, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis };
        t.SetResourceReference(TextBlock.ForegroundProperty, "Text.Muted");
        return t;
    }

    private static TextBlock Title(string text, double size)
    {
        var t = new TextBlock { Text = text, FontSize = size, FontWeight = FontWeights.SemiBold };
        t.SetResourceReference(TextBlock.ForegroundProperty, "Text.Primary");
        return t;
    }

    private UIElement CardContent(string title, string category, string iconKey)
    {
        var grid = new Grid();
        if (_compact)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var box = IconBox(iconKey, 36, 18);
            box.VerticalAlignment = VerticalAlignment.Center;
            grid.Children.Add(box);
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
            Grid.SetColumn(text, 1);
            var compactTitle = Title(title, 14);
            compactTitle.TextTrimming = TextTrimming.CharacterEllipsis;
            text.Children.Add(compactTitle);
            text.Children.Add(Caption(category));
            grid.Children.Add(text);
            return grid;
        }

        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.Children.Add(Caption(category));
        var titleBlock = Title(title, 15);
        titleBlock.TextWrapping = TextWrapping.Wrap;
        titleBlock.MaxHeight = 44;
        titleBlock.Margin = new Thickness(0, 2, 0, 0);
        Grid.SetRow(titleBlock, 1);
        grid.Children.Add(titleBlock);
        var iconBox = IconBox(iconKey, 44, 20);
        iconBox.HorizontalAlignment = HorizontalAlignment.Left;
        iconBox.VerticalAlignment = VerticalAlignment.Bottom;
        Grid.SetRow(iconBox, 2);
        grid.Children.Add(iconBox);
        return grid;
    }

    private void Settings_Click(object sender, RoutedEventArgs e) => SD.Main?.OpenPage(SM.QuickAccess);

    private async void ListView_Click(object sender, RoutedEventArgs e)
    {
        _compact = true;
        UpdateModeButtons();
        await Refresh();
    }

    private async void GridView_Click(object sender, RoutedEventArgs e)
    {
        _compact = false;
        UpdateModeButtons();
        await Refresh();
    }

    /// <summary>The selected view mode shows in the primary colour, the other one in the secondary text colour.</summary>
    private void UpdateModeButtons()
    {
        BtnList.SetResourceReference(Control.ForegroundProperty, _compact ? "Primary" : "Text.Secondary");
        BtnGrid.SetResourceReference(Control.ForegroundProperty, _compact ? "Text.Secondary" : "Primary");
    }
}
