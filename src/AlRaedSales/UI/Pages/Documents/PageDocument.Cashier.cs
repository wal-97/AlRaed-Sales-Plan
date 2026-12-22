using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using AlRaedSales.Controls;
using AlRaedSales.Utils;
using EntityDB.ServicesFolder.MasterFolder;
using Utility;
using Utility.Properties.Langs;

namespace AlRaedSales.UI.Pages.Documents;

/// <summary>
/// The cashier's way of working on the sale screen: the products as tiles beside the lines (a click adds one, a second
/// click one more), filtered by group and by a search, in three sizes; "hold" keeps the invoice as a draft and starts the
/// next customer, and "held and previous" brings it back; the pay button shows the amount to take, and what the customer
/// hands over gives the change to return.
/// </summary>
public partial class PageDocument
{
    /// <summary>Tiles shown at once: more would slow the screen, and a search or a group finds the rest.</summary>
    private const int TileLimit = 120;

    private List<CatalogItem> _catalog = [];
    private int? _catalogGroup;
    private (double Width, double Height) _tileSize = (170, 112);

    private void SetUpCashier()
    {
        CatalogPanel.Visibility = Visibility.Visible;
        HelperGap.Width = new GridLength(12);
        HelperColumn.Width = new GridLength(0.85, GridUnitType.Star);
        BtnSave.Content = Lang.Cashier_Hold;
        Ui.SetHint(BtnSave, "F4");
        BtnToggleHelper.Content = Lang.Cashier_HeldAndPrevious;
        Ui.SetHint(BtnToggleHelper, "F6");
        BtnShiftClose.Visibility = Visibility.Visible;
        CashierKeys.ToolTip = Lang.Cashier_Keys;
        PreviewKeyDown += Cashier_PreviewKeyDown;
        foreach (var (field, column) in new[] { (FTendered, TenderedColumn), (FChange, ChangeColumn) })
        {
            field.Visibility = Visibility.Visible;
            column.Width = new GridLength(1.2, GridUnitType.Star);
            column.MinWidth = 120;
        }
    }

    /// <summary>
    /// The cashier works from the keyboard: F2 the product search, F3 the tiles' search, F4 hold, F6 the held and previous
    /// sales, F8 the cash handed over, F10 the shift's close (F1 new and F9 receive are every document's keys). Read before the
    /// focused control, so a key works from the table too (where F2 would otherwise edit a cell).
    /// </summary>
    private async void Cashier_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.None) return;
        switch (e.Key)
        {
            case Key.F2: e.Handled = true; ProductPicker.FocusSearch(); break;
            case Key.F3: e.Handled = true; TxtCatalogFind.Focus(); TxtCatalogFind.SelectAll(); break;
            case Key.F4: e.Handled = true; await Save(); break;
            case Key.F6: e.Handled = true; ToggleCashierHelper(); break;
            case Key.F8: e.Handled = true; TxtTendered.Focus(); TxtTendered.SelectAll(); break;
            case Key.F10:
            case Key.System when e.SystemKey == Key.F10:
                e.Handled = true; OpenShiftClose(); break;
        }
    }

    private void ShiftClose_Click(object sender, RoutedEventArgs e) => OpenShiftClose();

    /// <summary>The shift's close for the cash box on this sale (the cashier's own box when bound to one).</summary>
    private void OpenShiftClose() =>
        new ShiftCloseWindow(CmbCashBox.SelectedValue as int? ?? SD.User.CashBoxId) { Owner = Window.GetWindow(this) }.ShowDialog();

    /// <summary>The cashier's table shares the width with the tiles: its fixed columns take a little less room.</summary>
    private void CompactCashierColumns()
    {
        foreach (var column in LinesGrid.Columns)
        {
            if (column.Width.IsStar) column.MinWidth = 120;
            else if (column.Width.IsAbsolute && column.Width.Value > 100) column.Width = new DataGridLength(Math.Round(column.Width.Value * 0.8));
        }
    }

    /// <summary>The products with their price at this screen's level and currency, and their stock in its warehouse.</summary>
    private async Task LoadCatalog()
    {
        if (!_cashier) return;
        var currency = (Currency)(CmbCurrency.SelectedValue ?? Currency.IQD);
        var level = (PriceLevel)(CmbLevel.SelectedValue ?? PriceLevel.Retail);
        _catalog = await _products.SaleCatalog(CmbWarehouse.SelectedValue as int?, currency, level);
        ShowGroups();
        ShowTiles();
    }

    private void ShowGroups()
    {
        var groups = _catalog.Where(c => c.GroupId is not null).GroupBy(c => c.GroupId)
            .Select(g => (Id: g.Key, Name: g.First().GroupName ?? "")).OrderBy(g => g.Name).ToList();
        if (_catalogGroup is not null && groups.All(g => g.Id != _catalogGroup)) _catalogGroup = null;
        CatalogGroups.Children.Clear();
        foreach (var (id, name) in groups.Prepend((Id: (int?)null, Name: Lang.Cashier_AllGroups)))
        {
            var chip = new RadioButton
            {
                Style = (Style)FindResource("Segment"), GroupName = "catalog-group", Content = name, Tag = id,
                Padding = new Thickness(14, 0, 14, 0), IsChecked = id == _catalogGroup,
            };
            chip.Checked += (_, _) => { _catalogGroup = (int?)chip.Tag; ShowTiles(); };
            CatalogGroups.Children.Add(chip);
        }
    }

    private void ShowTiles()
    {
        var text = TxtCatalogFind.Text.Trim();
        var hits = _catalog.Where(c => (_catalogGroup is null || c.GroupId == _catalogGroup)
            && (text.Length == 0 || c.Name.Contains(text, StringComparison.CurrentCultureIgnoreCase) || c.Barcodes?.Contains(text) == true)).ToList();
        CatalogTiles.ItemsSource = hits.Take(TileLimit).Select(Tile).ToList();
        TxtCatalogNote.Text = hits.Count == 0 ? Lang.Cashier_NoProducts
            : hits.Count > TileLimit ? string.Format(Lang.Cashier_MoreProducts, TileLimit, hits.Count) : "";
        TxtCatalogNote.Visibility = TxtCatalogNote.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>A product's tile: its name, its packaging and stock, and its price; a product out of stock cannot be added.</summary>
    private Button Tile(CatalogItem item)
    {
        var currency = (Currency)(CmbCurrency.SelectedValue ?? Currency.IQD);
        var large = _tileSize.Width > 200;
        var name = new TextBlock
        {
            Text = item.Name, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = FontWeights.SemiBold,
            MaxHeight = large ? 52 : 42, Style = (Style)FindResource(large ? "Text.H3" : "Text.Body"),
            // The heading styles carry a top margin for page sections: none inside a tile, or the lines under it are squeezed.
            Margin = new Thickness(0),
        };
        var service = item.Kind == ProductKind.Service;
        var empty = !service && item.Quantity <= 0;
        var stock = new TextBlock
        {
            Text = service ? item.UnitName : $"{item.UnitName} · {string.Format(Lang.Cashier_Available, AppCulture.FormatQuantity(item.Quantity))}",
            Style = (Style)FindResource("Text.Caption"), TextWrapping = TextWrapping.Wrap,
        };
        if (empty) stock.SetResourceReference(TextBlock.ForegroundProperty, "Danger");
        var price = new TextBlock
        {
            Text = AppCulture.FormatMoney(item.Price, currency), Style = (Style)FindResource(large ? "Text.H2" : "Text.H3"),
            FlowDirection = FlowDirection.LeftToRight, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0),
        };
        price.SetResourceReference(TextBlock.ForegroundProperty, "Primary");
        var body = new DockPanel { LastChildFill = false };
        DockPanel.SetDock(price, Dock.Bottom);
        DockPanel.SetDock(name, Dock.Top);
        DockPanel.SetDock(stock, Dock.Top);
        body.Children.Add(price);
        body.Children.Add(name);
        body.Children.Add(stock);
        var tile = new Button
        {
            Style = (Style)FindResource("Btn.QuickAccess"), Width = _tileSize.Width, Height = _tileSize.Height,
            Padding = new Thickness(12, 10, 12, 10), Margin = new Thickness(0, 0, 8, 8), Content = body, Tag = item,
            IsEnabled = !empty, ToolTip = empty ? Lang.Cashier_OutOfStock : item.Name,
        };
        ToolTipService.SetShowOnDisabled(tile, true);
        tile.Click += async (_, _) => await AddFromTile(item);
        return tile;
    }

    private async Task AddFromTile(CatalogItem item)
    {
        if (!Editable) return;
        await AddProduct(item.Id, item.UnitId);
    }

    private void CatalogFind_Changed(object sender, TextChangedEventArgs e) => ShowTiles();

    private void TileSize_Checked(object sender, RoutedEventArgs e)
    {
        _tileSize = (sender as FrameworkElement)?.Tag switch
        {
            "small" => (132, 96),
            "large" => (220, 136),
            _ => (170, 112),
        };
        if (IsLoaded) ShowTiles();
    }

    /// <summary>The cashier swaps the tiles for the held and previous invoices and back; another screen opens them beside the lines.</summary>
    private bool ToggleCashierHelper()
    {
        if (!_cashier) return false;
        var helper = HelperPanel.Visibility != Visibility.Visible;
        HelperPanel.Visibility = helper ? Visibility.Visible : Visibility.Collapsed;
        CatalogPanel.Visibility = helper ? Visibility.Collapsed : Visibility.Visible;
        BtnToggleHelper.Content = helper ? Lang.Cashier_Products : Lang.Cashier_HeldAndPrevious;
        if (helper) TabDrafts.IsChecked = true;
        return true;
    }

    /// <summary>The amount to take on the pay button, and the change for what the customer handed over.</summary>
    private void UpdateCashierAmounts(decimal net)
    {
        if (!_cashier) return;
        BtnPost.Content = $"{Lang.Doc_Pay}   {TxtNet.Text}";
        UpdateChange();
    }

    private void UpdateChange()
    {
        if (!AppCulture.TryParseInput(TxtTendered.Text, out var given) || given <= 0)
        {
            TxtChange.Text = "";
            FChange.Label = Lang.Cashier_Change;
            return;
        }
        var change = given - _lastNet;
        TxtChange.Text = AppCulture.FormatMoney(Math.Abs(change), (Currency)(CmbCurrency.SelectedValue ?? Currency.IQD));
        FChange.Label = change >= 0 ? Lang.Cashier_Change : Lang.Cashier_Short;
        TxtChange.SetResourceReference(TextBlock.ForegroundProperty, change >= 0 ? "Success" : "Danger");
    }

    private void Tendered_Changed(object sender, TextChangedEventArgs e) => UpdateChange();

    /// <summary>Enter after the amount handed over takes the payment.</summary>
    private async void Tendered_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        await Post();
    }
}
