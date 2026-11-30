using System.Globalization;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using AlRaedSales.Controls;
using AlRaedSales.Themes;
using AlRaedSales.Utils;
using EntityDB.ServicesFolder.UserFolder;
using Utility.Properties.Langs;

namespace AlRaedSales.UI.Pages.General;

public partial class PageHome : UserControl
{
    private readonly QuickAccessDataServices _service = SD.Get<QuickAccessDataServices>();
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromMinutes(1) };
    private bool _refreshing;
    private bool _compact;

    public PageHome()
    {
        InitializeComponent();
        _clock.Tick += (_, _) => UpdateClock();
        Loaded += async (_, _) =>
        {
            await Refresh();
            UpdateClock();
            _clock.Start();
        };
        Unloaded += (_, _) => _clock.Stop();
        UpdateModeButtons();
    }

    public async Task Refresh()
    {
        if (!IsLoaded || _refreshing) return;
        _refreshing = true;
        try
        {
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
                QuickCards.Children.Add(CreateCard(item, section.Title, choice.IconKey, choice.ColorHex));
            }

            if (QuickCards.Children.Count == 0)
            {
                var empty = new TextBlock
                {
                    Text = Lang.QuickAccess_Empty,
                    FontSize = 16,
                    Margin = new Thickness(0, 0, 20, 20),
                };
                empty.SetResourceReference(TextBlock.ForegroundProperty, "QuickAccess.White");
                QuickCards.Children.Add(empty);
            }
        }
        finally
        {
            _refreshing = false;
        }
    }

    private Button CreateCard(NavItem item, string category, string iconKey, string colorHex)
    {
        if (ColorConverter.ConvertFromString(colorHex) is not Color)
            throw new InvalidOperationException($"Invalid quick-access color '{colorHex}'.");
        var accent = ThemeManager.SwatchBrush(colorHex);
        var card = new Button
        {
            Tag = item,
            Width = _compact ? 260 : 146,
            Height = _compact ? 58 : 140,
            Margin = new Thickness(0, 0, 20, 20),
            Padding = new Thickness(12),
            Content = CardContent(item.Title, category, iconKey, accent),
        };
        card.SetResourceReference(StyleProperty, "Btn.QuickAccess");
        card.Click += (_, _) =>
        {
            if (card.Tag is NavItem target) SD.Main?.OpenPage(target);
        };
        return card;
    }

    private UIElement CardContent(string title, string category, string iconKey, Brush accent)
    {
        var grid = new Grid();
        if (_compact)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(42) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.Children.Add(new Icon { Kind = iconKey, Size = 30, Foreground = accent, VerticalAlignment = VerticalAlignment.Center });
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(text, 1);
            var titleText = new TextBlock
            {
                Text = title,
                FontSize = 15,
                FontWeight = FontWeights.Bold,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            titleText.SetResourceReference(TextBlock.ForegroundProperty, "QuickAccess.Navy");
            text.Children.Add(titleText);
            var compactCategoryText = new TextBlock
            {
                Text = category,
                FontSize = 12,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            compactCategoryText.SetResourceReference(TextBlock.ForegroundProperty, "Text.Muted");
            text.Children.Add(compactCategoryText);
            grid.Children.Add(text);
            return grid;
        }

        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var categoryCaption = new TextBlock
        {
            Text = category,
            FontSize = 13,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        categoryCaption.SetResourceReference(TextBlock.ForegroundProperty, "Text.Muted");
        grid.Children.Add(categoryCaption);
        var titleBlock = new TextBlock
        {
            Text = title,
            FontSize = 16,
            FontWeight = FontWeights.Bold,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
            MaxHeight = 48,
        };
        titleBlock.SetResourceReference(TextBlock.ForegroundProperty, "QuickAccess.Navy");
        Grid.SetRow(titleBlock, 1);
        grid.Children.Add(titleBlock);
        var icon = new Icon { Kind = iconKey, Size = 36, Foreground = accent, HorizontalAlignment = HorizontalAlignment.Left };
        Grid.SetRow(icon, 2);
        grid.Children.Add(icon);
        return grid;
    }

    private void UpdateClock()
    {
        var now = DateTime.Now;
        TxtGreeting.Text = now.Hour < 12 ? Lang.Home_GoodMorning : Lang.Home_GoodEvening;
        TxtDate.Text = now.ToString("dddd, MMMM d, yyyy", CultureInfo.InvariantCulture);
        TxtClock.Text = now.ToString("tt hh:mm", CultureInfo.InvariantCulture);
        var version = Assembly.GetExecutingAssembly().GetName().Version?.ToString(4) ?? "0.0.0.0";
        TxtVersion.Text = string.Format(Lang.Home_Version, version);
        TxtWelcome.Text = string.Format(Lang.Home_User, SD.User.UserName);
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

    private void UpdateModeButtons()
    {
        BtnList.SetResourceReference(Control.ForegroundProperty, _compact ? "QuickAccess.Gold" : "QuickAccess.White");
        BtnGrid.SetResourceReference(Control.ForegroundProperty, _compact ? "QuickAccess.White" : "QuickAccess.Purple");
    }
}
