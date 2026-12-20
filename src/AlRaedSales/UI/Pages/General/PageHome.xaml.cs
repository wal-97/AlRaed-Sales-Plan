using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using AlRaedSales.Controls;
using AlRaedSales.UI.Pages.Reports;
using AlRaedSales.Utils;
using Domain.Security;
using Utility;
using EntityDB.ServicesFolder.Posting;
using EntityDB.ServicesFolder.UserFolder;
using Utility.Properties.Langs;

namespace AlRaedSales.UI.Pages.General;

public partial class PageHome : UserControl
{
    private readonly QuickAccessDataServices _service = SD.Get<QuickAccessDataServices>();
    private bool _refreshing;
    private bool _refreshAgain;
    private bool _compact;

    public PageHome()
    {
        InitializeComponent();
        Loaded += async (_, _) => await Refresh();
        UpdateModeButtons();
    }

    /// <summary>Counts the stock alerts by kind, for users who may see reports.</summary>
    private async Task ShowAlerts()
    {
        AlertsStrip.Visibility = Visibility.Collapsed;
        if (!SD.User.Has(Permissions.ReportsView)) return;
        var alerts = await SD.Get<ReportService>().StockAlerts();
        // The user may have signed out while the alerts were read.
        if (alerts.Count == 0 || !SD.User.Has(Permissions.ReportsView)) return;
        TxtAlerts.Text = Lang.Home_StockAlerts + "  " + string.Join("  ·  ", alerts.GroupBy(a => a.Alert).OrderBy(g => g.Key)
            .Select(g => $"{EnumText.For(g.Key)}: {g.Select(a => a.ProductId).Distinct().Count()}"));
        AlertsStrip.Visibility = Visibility.Visible;
    }

    /// <summary>The home figures: sales today and this month, the month's profit (with CostProfit.View), cash and debts.</summary>
    private async Task ShowKpis()
    {
        Kpis.Visibility = Visibility.Collapsed;
        if (!SD.User.Has(Permissions.ReportsView)) return;
        var d = await SD.Get<ReportService>().Dashboard();
        if (!SD.User.Has(Permissions.ReportsView)) return;
        Kpis.Children.Clear();
        string Iqd(decimal v) => AppCulture.FormatMoney(v, Currency.IQD);
        // Amounts are in dinars like the tables; a dollar part shows under it with its sign.
        string? Usd(decimal v) => v == 0 ? null : "$ " + AppCulture.FormatMoney(v, Currency.USD);
        var today = DateTime.Today;
        var monthStart = new DateTime(today.Year, today.Month, 1);
        // Each figure opens what it adds up: the invoices of the day or month, the profit, the boxes, who owes and is owed.
        Kpis.Children.Add(Kpi(Lang.Home_SalesToday, Iqd(d.SalesToday), string.Format(Lang.Fmt_Invoices, d.InvoicesToday), "cart", "Primary",
            open: () => OpenReport("rep-lists", ReportKind.Sales, today, today)));
        Kpis.Children.Add(Kpi(Lang.Home_SalesMonth, Iqd(d.SalesMonth), string.Format(Lang.Fmt_Invoices, d.InvoicesMonth), "chart", "Info",
            open: () => OpenReport("rep-lists", ReportKind.Sales, monthStart, today)));
        if (d.ProfitMonth is { } profit)
            Kpis.Children.Add(Kpi(Lang.Home_ProfitMonth, Iqd(profit), null, "percent", profit >= 0 ? "Success" : "Danger",
                open: () => OpenReport("rep-profit", ReportKind.Profit, monthStart, today)));
        Kpis.Children.Add(Kpi(Lang.Home_Cash, Iqd(d.CashIqd), Usd(d.CashUsd), "wallet", "Success", noteLtr: true,
            open: () => { SD.Main?.OpenPage(SM.Find("cashbox-balances")!); return Task.CompletedTask; }));
        Kpis.Children.Add(Kpi(Lang.Home_CustomersOwe, Iqd(d.CustomersIqd), Usd(d.CustomersUsd), "users", "Warning", noteLtr: true,
            open: () => OpenReport("rep-accounts", ReportKind.DebtAging)));
        Kpis.Children.Add(Kpi(Lang.Home_SuppliersOwed, Iqd(d.SuppliersIqd), Usd(d.SuppliersUsd), "truck", "Danger", noteLtr: true,
            open: () => OpenReport("rep-accounts", ReportKind.DebtAging)));
        Kpis.Visibility = Visibility.Visible;
    }

    /// <summary>A figure card: the icon in a tinted square of its colour, the caption, the amount (left to right) and a note
    /// under it (left to right too when it is a dollar amount).</summary>
    private static async Task OpenReport(string menu, ReportKind kind, DateTime? from = null, DateTime? to = null)
    {
        if (SM.Find(menu) is not { } item) return;
        SD.Main?.OpenPage(item);
        if (SD.Main?.CurrentPage is PageReports page) await page.ShowReport(kind, from, to);
    }

    private static Button Kpi(string caption, string value, string? note, string icon, string accent, Func<Task> open, bool noteLtr = false)
    {
        var glyph = new Icon { Kind = icon, Size = 20 };
        glyph.SetResourceReference(ForegroundProperty, accent);
        var tile = new Border { Width = 40, Height = 40, CornerRadius = new CornerRadius(8), Child = glyph, VerticalAlignment = VerticalAlignment.Top };
        tile.SetResourceReference(Border.BackgroundProperty, accent + ".Subtle");
        var text = new StackPanel { Margin = new Thickness(12, 0, 0, 0) };
        text.Children.Add(Caption(caption));
        var amount = new TextBlock
        {
            Text = value, FontSize = 19, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 2, 0, 0),
            FlowDirection = FlowDirection.LeftToRight, HorizontalAlignment = HorizontalAlignment.Left,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        amount.SetResourceReference(TextBlock.ForegroundProperty, "Text.Primary");
        text.Children.Add(amount);
        if (note is not null)
        {
            var sub = Caption(note);
            if (noteLtr)
            {
                sub.FlowDirection = FlowDirection.LeftToRight;
                sub.HorizontalAlignment = HorizontalAlignment.Left;
            }
            text.Children.Add(sub);
        }
        var dock = new DockPanel();
        DockPanel.SetDock(tile, Dock.Left);
        dock.Children.Add(tile);
        dock.Children.Add(text);
        var card = new Button
        {
            MinHeight = 84, Margin = new Thickness(0, 0, 12, 12), Padding = new Thickness(14, 12, 14, 12), Content = dock,
            ToolTip = Lang.Home_OpenDetails,
        };
        card.SetResourceReference(StyleProperty, "Btn.QuickAccess");
        // As tall as its lines: the button style's fixed height would cut the note under the amount.
        card.Height = double.NaN;
        card.Click += async (_, _) => await open();
        return card;
    }

    private async void ShowAlerts_Click(object sender, RoutedEventArgs e)
    {
        SD.Main!.OpenPage(SM.Find("rep-stock")!);
        if (SD.Main.CurrentPage is AlRaedSales.UI.Pages.Reports.PageReports page)
            await page.ShowReport(AlRaedSales.UI.Pages.Reports.ReportKind.StockAlerts);
    }

    public async Task Refresh()
    {
        if (!IsLoaded) return;
        // Asked again while a refresh runs (the page shown again after a sale): run once more when it ends.
        if (_refreshing) { _refreshAgain = true; return; }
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

            await ShowKpis();
            await ShowAlerts();
        }
        finally
        {
            _refreshing = false;
        }
        if (_refreshAgain)
        {
            _refreshAgain = false;
            await Refresh();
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
