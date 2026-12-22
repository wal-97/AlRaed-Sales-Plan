using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AlRaedSales.Controls;
using AlRaedSales.Utils;
using CommunityToolkit.Mvvm.ComponentModel;
using Domain.Models;
using Domain.Security;
using EntityDB.ServicesFolder.MasterFolder;
using EntityDB.ServicesFolder.Posting;
using Utility;
using Utility.Properties.Langs;

namespace AlRaedSales.UI.Pages.Stock;

public sealed class ProductRowNumberConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is int index ? index + 1 : "";

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public partial class UnitVm : ObservableObject
{
    public int Id { get; init; }
    [ObservableProperty] private string _name = "";
    [ObservableProperty] private string _packSize = "1";
    [ObservableProperty] private string _factor = "1";
    [ObservableProperty] private string _initialQuantity = "0";
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(PurchasePriceDisplay))] private string _purchasePrice = "0";
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(PurchasePriceDisplay))] private Currency _purchaseCurrency = Currency.IQD;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(SalePriceDisplay))] private string _salePrice = "0";
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(SalePriceDisplay))] private Currency _saleCurrency = Currency.IQD;
    [ObservableProperty] private string? _barcode;
    [ObservableProperty] private bool _isBase;
    [ObservableProperty] private bool _isActive = true;
    [ObservableProperty] private bool _isPurchaseManual;
    [ObservableProperty] private bool _isSaleManual;
    public ObservableCollection<PriceVm> Prices { get; } = [];
    public string PurchasePriceDisplay => Numbers.TryParse(PurchasePrice, out var value)
        ? AppCulture.FormatMoney(value, PurchaseCurrency) : PurchasePrice;
    public string SalePriceDisplay => Numbers.TryParse(SalePrice, out var value)
        ? AppCulture.FormatMoney(value, SaleCurrency) : SalePrice;
}

public partial class PriceVm : ObservableObject
{
    [ObservableProperty] private ProductPriceKind _priceKind = ProductPriceKind.Sale;
    [ObservableProperty] private PriceLevel _priceLevel = PriceLevel.Retail;
    [ObservableProperty] private Currency _currency = Currency.IQD;
    [ObservableProperty] private string _value = "0";
    [ObservableProperty] private bool _isManual;
}

public partial class PageProducts : UserControl, IDirtyAware
{
    private readonly ProductDataServices _svc = SD.Get<ProductDataServices>();
    private readonly DocumentService _docs = SD.Get<DocumentService>();
    private readonly ObservableCollection<UnitVm> _units = [];
    private readonly List<ProductExpiryBatch> _expiryBatches = [];
    /// <summary>The card's picture as it will be saved (scaled JPEG), or null for none.</summary>
    private byte[]? _imageData;
    private IReadOnlyList<string> _unitSuggestions = [];
    private UnitVm? _currentUnit;
    private int _id;
    private int? _storedGroupId;
    private int? _storedCompanyId;
    private ProductKind _storedKind = ProductKind.Standard;
    private Currency _activePurchaseCurrency = Currency.IQD;
    private Currency _activeSaleCurrency = Currency.IQD;
    private decimal? _rateUsdToIqd;
    private ProductStockState _stock = new(false, 0, 0, null);
    private bool _initialized;
    private bool _loadingForm;
    private bool _recalculatingFactors;
    private bool _recalculatingPrices;
    private bool _recalculatingQuantities;
    private bool _writingProfit;
    private bool _hasStockMovements;

    public bool IsDirty => Layout.IsDirty;

    public PageProducts()
    {
        InitializeComponent();
        CmbKind.ItemsSource = EnumText.Items<ProductKind>();
        CmbCurrency.ItemsSource = EnumText.Items<Currency>();
        CmbSaleCurrency.ItemsSource = EnumText.Items<Currency>();
        CmbCostMethod.ItemsSource = EnumText.Items<ProductCostMethod>();
        CmbExpiryMode.ItemsSource = EnumText.Items<ExpiryMode>();
        CmbExpiryBatchType.ItemsSource = EnumText.Items<ExpiryBatchType>();
        CmbExpiryDateFormat.ItemsSource = EnumText.Items<ExpiryDateFormat>();
        CmbExpiryWithdrawalMethod.ItemsSource = EnumText.Items<ExpiryWithdrawalMethod>();
        ExpiryBatchesGrid.ItemsSource = Array.Empty<ExpiryBatchView>();
        PageKeys.Attach(this, Clear, Save);
        Loaded += async (_, _) =>
        {
            if (_initialized) return;
            await LoadLookups();
            _initialized = true;
            Clear();
            await Reload();
        };
    }

    private async Task LoadLookups()
    {
        var wasLoading = _loadingForm;
        _loadingForm = true;
        var oldWarehouse = CmbOpeningWarehouse.SelectedValue;
        var groups = await SD.Get<GroupDataServices>().List(includeInactive: true);
        var companies = await SD.Get<CompanyDataServices>().List(includeInactive: true);
        var warehouses = await SD.Get<WarehouseDataServices>().List(includeInactive: false, kind: WarehouseKind.Sellable);
        var unitNames = await SD.Get<ProductUnitNameDataServices>().List();
        _rateUsdToIqd = await SD.Get<ExchangeRateDataServices>().RateOn(DateOnly.FromDateTime(DateTime.Today));

        var groupItems = new List<Choice<int?>> { new(null, Lang.None) };
        groupItems.AddRange(groups.Select(g => new Choice<int?>(g.Id, g.Name)));
        CmbGroup.ItemsSource = groupItems;
        var companyItems = new List<Choice<int?>> { new(null, Lang.None) };
        companyItems.AddRange(companies.Select(c => new Choice<int?>(c.Id, c.Name)));
        CmbCompany.ItemsSource = companyItems;
        CmbOpeningWarehouse.ItemsSource = warehouses;
        if (oldWarehouse is int warehouseId && warehouses.Any(w => w.Id == warehouseId))
            CmbOpeningWarehouse.SelectedValue = warehouseId;
        else
            CmbOpeningWarehouse.SelectedItem = warehouses.FirstOrDefault(w => w.IsDefault) ?? warehouses.FirstOrDefault();

        _unitSuggestions = Lang.SuggestedUnits.Split('|', StringSplitOptions.RemoveEmptyEntries)
            .Concat(unitNames.Select(x => x.Name)).Distinct(StringComparer.CurrentCultureIgnoreCase).ToList();

        BtnAddWarehouse.Visibility = SD.User.Has(Permissions.WarehousesManage) ? Visibility.Visible : Visibility.Collapsed;
        BtnLabels.Visibility = DividerImport.Visibility = SD.User.Has(Permissions.Print) ? Visibility.Visible : Visibility.Collapsed;
        BtnStatement.Visibility = SD.User.Has(Permissions.ReportsView) ? Visibility.Visible : Visibility.Collapsed;
        _loadingForm = wasLoading;
    }

    private async Task Reload(int? select = null)
    {
        if (!_initialized) return;
        var rows = await _svc.Search(TxtSearch.Text, includeInactive: ChkShowInactive.IsChecked == true,
            warehouseId: (int?)CmbOpeningWarehouse.SelectedValue);
        var wasLoading = _loadingForm;
        _loadingForm = true;
        ListGrid.ItemsSource = rows;
        TxtCount.Text = string.Format(Lang.Fmt_Count, rows.Count);
        if (select is not null) ListGrid.SelectedItem = rows.FirstOrDefault(r => r.Id == select);
        _loadingForm = wasLoading;
    }

    private async void Clear()
    {
        _loadingForm = true;
        Layout.FormTitle = Lang.Product_New; // at once: the card is not left without a title while the lookups load
        await LoadLookups();
        _id = 0;
        _storedGroupId = _storedCompanyId = null;
        _storedKind = ProductKind.Standard;
        _hasStockMovements = false;
        _stock = new ProductStockState(false, 0, 0, null);
        Layout.FormTitle = Lang.Product_New;
        TxtName.Text = TxtNotes.Text = "";
        CmbKind.SelectedValue = ProductKind.Standard;
        CmbCurrency.SelectedValue = Currency.IQD;
        CmbSaleCurrency.SelectedValue = Currency.IQD;
        CmbCostMethod.SelectedValue = ProductCostMethod.MovingAverage;
        _activePurchaseCurrency = Currency.IQD;
        _activeSaleCurrency = Currency.IQD;
        CmbGroup.SelectedIndex = 0;
        CmbCompany.SelectedIndex = 0;
        ChkBatches.IsChecked = false;
        ChkCashier.IsChecked = true;
        ChkActive.IsChecked = true;
        ChkExpiryEnabled.IsChecked = false;
        TxtExpiryAlertDays.Text = "0";
        CmbExpiryMode.SelectedValue = ExpiryMode.Single;
        CmbExpiryBatchType.SelectedValue = ExpiryBatchType.ExpiryAndBatchNumber;
        CmbExpiryDateFormat.SelectedValue = ExpiryDateFormat.YearMonthDay;
        CmbExpiryWithdrawalMethod.SelectedValue = ExpiryWithdrawalMethod.ManualSelection;
        DpSingleExpiry.SelectedDate = null;
        TxtExpiryBatchNo.Text = TxtExpiryBatchQuantity.Text = "";
        DpExpiryBatchDate.SelectedDate = null;
        TxtExpiryBatchYearMonth.Text = TxtExpiryBatchYear.Text = "";
        _expiryBatches.Clear();
        RefreshExpiryBatchGrid();
        ShowAlertSettings(new Product());
        ShowImage(null);
        _units.Clear();
        var baseUnit = NewUnit(new UnitVm
        {
            Name = Lang.Default_BaseUnit, Factor = "1", PackSize = "1", IsBase = true,
        });
        AddPrice(baseUnit, ProductPriceKind.Purchase, Currency.IQD, 0, false);
        AddPrice(baseUnit, ProductPriceKind.Sale, Currency.IQD, 0, false);
        baseUnit.PurchaseCurrency = _activePurchaseCurrency;
        baseUnit.SaleCurrency = _activeSaleCurrency;
        _units.Add(baseUnit);
        _currentUnit = baseUnit;
        StandardFields.DataContext = baseUnit;
        ServiceFields.DataContext = baseUnit;
        ListGrid.SelectedItem = null;
        ProductTabs.SelectedIndex = 0;
        _loadingForm = false;
        UpdateKindView();
        UpdateQuantityTotal();
        UpdateExpiryView();
        UpdateExpiryRemaining();
        UpdateProfitFromPrices();
        Layout.MarkClean();
        TxtName.Focus();
    }

    private async void List_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingForm || ListGrid.SelectedItem is not ProductRow row) return;
        var p = await _svc.Get(row.Id);
        if (p is null) return;
        await Show(p);
    }

    private async Task Show(Product p)
    {
        if (!Contains(CmbGroup, p.GroupId) || !Contains(CmbCompany, p.CompanyId)) await LoadLookups();
        _stock = await _svc.GetStockState(p.Id, (int?)CmbOpeningWarehouse.SelectedValue);
        _loadingForm = true;
        _id = p.Id;
        _storedGroupId = p.GroupId;
        _storedCompanyId = p.CompanyId;
        _storedKind = p.Kind;
        _hasStockMovements = _stock.HasMovements;
        _activePurchaseCurrency = p.CostCurrency;
        _activeSaleCurrency = p.SaleCurrency;
        Layout.FormTitle = p.Name;
        TxtName.Text = p.Name;
        CmbKind.SelectedValue = p.Kind;
        CmbCurrency.SelectedValue = p.CostCurrency;
        CmbSaleCurrency.SelectedValue = p.SaleCurrency;
        CmbCostMethod.SelectedValue = p.CostMethod;
        if (p.GroupId is null) CmbGroup.SelectedIndex = 0; else CmbGroup.SelectedValue = p.GroupId;
        if (p.CompanyId is null) CmbCompany.SelectedIndex = 0; else CmbCompany.SelectedValue = p.CompanyId;
        ChkBatches.IsChecked = p.TrackBatches;
        ChkCashier.IsChecked = p.ShowInCashier;
        ChkActive.IsChecked = p.IsActive;
        ChkExpiryEnabled.IsChecked = p.ExpiryEnabled;
        TxtExpiryAlertDays.Text = p.ExpiryAlertDays.ToString(CultureInfo.InvariantCulture);
        CmbExpiryMode.SelectedValue = Enum.IsDefined(p.ExpiryMode) ? p.ExpiryMode : ExpiryMode.Single;
        CmbExpiryBatchType.SelectedValue = Enum.IsDefined(p.ExpiryBatchType)
            ? p.ExpiryBatchType : ExpiryBatchType.ExpiryAndBatchNumber;
        CmbExpiryDateFormat.SelectedValue = Enum.IsDefined(p.ExpiryDateFormat)
            ? p.ExpiryDateFormat : ExpiryDateFormat.YearMonthDay;
        CmbExpiryWithdrawalMethod.SelectedValue = Enum.IsDefined(p.ExpiryWithdrawalMethod)
            ? p.ExpiryWithdrawalMethod : ExpiryWithdrawalMethod.ManualSelection;
        DpSingleExpiry.SelectedDate = p.SingleExpiryDate?.ToDateTime(TimeOnly.MinValue);
        _expiryBatches.Clear();
        _expiryBatches.AddRange(p.ExpiryBatches.OrderBy(b => b.Id).Select(b => new ProductExpiryBatch
        {
            Id = b.Id,
            ProductId = b.ProductId,
            BatchNo = b.BatchNo,
            ExpiryDate = b.ExpiryDate,
            AllocatedQuantity = b.AllocatedQuantity,
        }));
        RefreshExpiryBatchGrid();
        ShowAlertSettings(p);
        ShowImage(p.Image?.Data);
        TxtNotes.Text = p.Notes ?? "";
        _units.Clear();

        var ordered = p.Units.OrderByDescending(u => u.Factor).ToList();
        for (var index = 0; index < ordered.Count; index++)
        {
            var u = ordered[index];
            var packSize = index == ordered.Count - 1 ? 1 : u.Factor / ordered[index + 1].Factor;
            var vm = NewUnit(new UnitVm
            {
                Id = u.Id,
                Name = u.Name,
                PackSize = Numbers.Edit(packSize),
                Factor = Numbers.Edit(u.Factor),
                PurchaseCurrency = p.CostCurrency,
                SaleCurrency = p.SaleCurrency,
                Barcode = u.Barcode,
                IsBase = u.IsBase,
                IsActive = u.IsActive,
            });
            foreach (var price in u.Prices)
                AddPrice(vm, price.PriceKind, price.Currency, price.Value, price.IsManual, price.PriceLevel);
            _units.Add(vm);
        }

        foreach (var unit in _units)
        {
            var purchase = FindPrice(unit, ProductPriceKind.Purchase, p.CostCurrency);
            var sale = FindPrice(unit, ProductPriceKind.Sale, p.SaleCurrency);
            unit.PurchasePrice = purchase?.Value ?? "0";
            unit.SalePrice = sale?.Value ?? "0";
            unit.IsPurchaseManual = purchase?.IsManual == true;
            unit.IsSaleManual = sale?.IsManual == true;
        }
        _currentUnit = _units.FirstOrDefault(u => u.IsBase);
        StandardFields.DataContext = _currentUnit;
        ServiceFields.DataContext = _currentUnit;
        SetQuantityRowsFromBase(_stock.Quantity);
        ProductTabs.SelectedIndex = 0;
        _loadingForm = false;
        UpdateKindView();
        UpdateQuantityTotal();
        UpdateExpiryView();
        UpdateExpiryRemaining();
        UpdateProfitFromPrices();
        Layout.MarkClean();
    }

    private UnitVm NewUnit(UnitVm vm)
    {
        vm.PropertyChanged += (_, e) =>
        {
            if (_loadingForm) return;
            if (_recalculatingPrices && e.PropertyName is nameof(UnitVm.PurchasePrice) or nameof(UnitVm.SalePrice)) return;
            if (_recalculatingQuantities && e.PropertyName == nameof(UnitVm.InitialQuantity)) return;

            if (e.PropertyName == nameof(UnitVm.PackSize) && !_recalculatingFactors) RecalculateFactors();
            if (e.PropertyName == nameof(UnitVm.InitialQuantity)) UpdateQuantityTotal(vm);
            if (e.PropertyName == nameof(UnitVm.PurchasePrice))
            {
                vm.IsPurchaseManual = true;
                SyncCurrentPrice(vm, ProductPriceKind.Purchase);
                RecalculatePrices(ProductPriceKind.Purchase, vm);
                UpdateProfitFromPrices();
            }
            if (e.PropertyName == nameof(UnitVm.SalePrice))
            {
                vm.IsSaleManual = true;
                SyncCurrentPrice(vm, ProductPriceKind.Sale);
                RecalculatePrices(ProductPriceKind.Sale, vm);
                UpdateProfitFromPrices();
            }
            Layout.MarkDirty();
        };
        return vm;
    }

    private static void AddPrice(UnitVm unit, ProductPriceKind kind, Currency currency, decimal value,
        bool isManual, PriceLevel level = PriceLevel.Retail)
    {
        unit.Prices.Add(new PriceVm
        {
            PriceKind = kind,
            PriceLevel = level,
            Currency = currency,
            Value = Numbers.Edit(value),
            IsManual = isManual,
        });
    }

    private static PriceVm? FindPrice(UnitVm unit, ProductPriceKind kind, Currency currency) =>
        unit.Prices.FirstOrDefault(p => p.PriceKind == kind && p.PriceLevel == PriceLevel.Retail && p.Currency == currency);

    private PriceVm EnsureCurrentPrice(UnitVm unit, ProductPriceKind kind)
    {
        var currency = kind == ProductPriceKind.Purchase ? _activePurchaseCurrency : _activeSaleCurrency;
        var price = FindPrice(unit, kind, currency);
        if (price is not null) return price;
        price = new PriceVm { PriceKind = kind, PriceLevel = PriceLevel.Retail, Currency = currency };
        unit.Prices.Add(price);
        return price;
    }

    private void SyncCurrentPrice(UnitVm unit, ProductPriceKind kind)
    {
        var price = EnsureCurrentPrice(unit, kind);
        price.Value = kind == ProductPriceKind.Purchase ? unit.PurchasePrice : unit.SalePrice;
        price.IsManual = kind == ProductPriceKind.Purchase ? unit.IsPurchaseManual : unit.IsSaleManual;
    }

    private static bool Contains(ComboBox box, int? id) =>
        id is null || (box.ItemsSource as IEnumerable<Choice<int?>>)?.Any(c => c.Value == id) == true;

    private IEnumerable<UnitVm> VisibleUnits =>
        CmbKind.SelectedValue is ProductKind.Packaged ? _units : _units.Where(u => u.IsBase);

    private void FormUnit_GotKeyboardFocus(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: UnitVm unit }) _currentUnit = unit;
    }

    private void RenderPackagingEditors()
    {
        PackagingLevelsPanel.Children.Clear();
        PackagedUnitGrid.Children.Clear();
        PackagedUnitGrid.RowDefinitions.Clear();
        PackagedUnitGrid.ColumnDefinitions.Clear();
        if (CmbKind.SelectedValue is not ProductKind.Packaged || _units.Count == 0) return;

        for (var index = 0; index < _units.Count; index++)
        {
            var unit = _units[index];
            var row = new Grid { Margin = new Thickness(0, 0, 0, 6), FlowDirection = FlowDirection.RightToLeft };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(62) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(20) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(48) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(48) });

            var level = new TextBlock
            {
                Text = string.Format(Lang.Fmt_UnitLevel, index + 1),
                Style = (Style)FindResource("Text.Caption"),
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(level, 0);
            row.Children.Add(level);

            var name = new ComboBox
            {
                IsEditable = true,
                IsTextSearchEnabled = true,
                ItemsSource = _unitSuggestions,
                Margin = new Thickness(0, 0, 4, 0),
                DataContext = unit,
            };
            BindingOperations.SetBinding(name, ComboBox.TextProperty, new Binding(nameof(UnitVm.Name))
            {
                Source = unit,
                UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged,
            });
            name.GotKeyboardFocus += (_, _) => _currentUnit = unit;
            Grid.SetColumn(name, 1);
            row.Children.Add(name);

            if (!unit.IsBase)
            {
                var multiply = new TextBlock
                {
                    Text = "x",
                    Style = (Style)FindResource("Text.Caption"),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    ToolTip = Lang.Lbl_PackSize,
                };
                Grid.SetColumn(multiply, 2);
                row.Children.Add(multiply);
                var packSize = BoundInput(unit, nameof(UnitVm.PackSize), 18);
                packSize.ToolTip = Lang.Lbl_PackSize;
                Grid.SetColumn(packSize, 3);
                row.Children.Add(packSize);
            }
            else
            {
                var baseLabel = new TextBlock
                {
                    Text = Lang.Lbl_BaseUnit,
                    Style = (Style)FindResource("Text.Caption"),
                    VerticalAlignment = VerticalAlignment.Center,
                    ToolTip = Lang.Lbl_Factor,
                };
                Grid.SetColumn(baseLabel, 2);
                Grid.SetColumnSpan(baseLabel, 3);
                row.Children.Add(baseLabel);
            }

            var factor = new TextBlock
            {
                Text = unit.Factor,
                Style = (Style)FindResource("Grid.Text.Ltr"),
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                ToolTip = Lang.Lbl_Factor,
                DataContext = unit,
            };
            BindingOperations.SetBinding(factor, TextBlock.TextProperty, new Binding(nameof(UnitVm.Factor)) { Source = unit });
            Grid.SetColumn(factor, 4);
            if (!unit.IsBase) row.Children.Add(factor);
            PackagingLevelsPanel.Children.Add(row);
        }

        PackagedUnitGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        PackagedUnitGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        PackagedUnitGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        PackagedUnitGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        PackagedUnitGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(68) });
        foreach (var _ in _units)
            PackagedUnitGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        AddUnitGridLabel(Lang.Lbl_ProductQuantity, 1);
        AddUnitGridLabel(Lang.Lbl_PurchasePrice, 2);
        AddUnitGridLabel(Lang.Lbl_SalePrice, 3);
        for (var index = 0; index < _units.Count; index++)
        {
            var unit = _units[index];
            var column = index + 1;
            var heading = new TextBlock
            {
                Style = (Style)FindResource("Text.Label"),
                HorizontalAlignment = HorizontalAlignment.Center,
                TextAlignment = TextAlignment.Center,
                Margin = new Thickness(2, 0, 2, 6),
                DataContext = unit,
            };
            BindingOperations.SetBinding(heading, TextBlock.TextProperty, new Binding(nameof(UnitVm.Name)) { Source = unit });
            Grid.SetRow(heading, 0);
            Grid.SetColumn(heading, column);
            PackagedUnitGrid.Children.Add(heading);

            var quantity = BoundInput(unit, nameof(UnitVm.InitialQuantity), 18, _hasStockMovements);
            quantity.Margin = new Thickness(2, 0, 2, 4);
            Grid.SetRow(quantity, 1);
            Grid.SetColumn(quantity, column);
            PackagedUnitGrid.Children.Add(quantity);

            AddPriceCell(unit, ProductPriceKind.Purchase, column, 2);
            AddPriceCell(unit, ProductPriceKind.Sale, column, 3);
        }
    }

    private void AddUnitGridLabel(string text, int row)
    {
        var label = new TextBlock
        {
            Text = text,
            Style = (Style)FindResource("Text.Caption"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 2, 4),
        };
        Grid.SetRow(label, row);
        Grid.SetColumn(label, 0);
        PackagedUnitGrid.Children.Add(label);
    }

    private void AddPriceCell(UnitVm unit, ProductPriceKind kind, int column, int row)
    {
        var purchase = kind == ProductPriceKind.Purchase;
        var valuePath = purchase ? nameof(UnitVm.PurchasePrice) : nameof(UnitVm.SalePrice);
        var manualPath = purchase ? nameof(UnitVm.IsPurchaseManual) : nameof(UnitVm.IsSaleManual);
        var cell = new Grid { FlowDirection = FlowDirection.RightToLeft, Margin = new Thickness(2, 0, 2, 4) };
        cell.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        cell.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
        cell.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
        var input = BoundInput(unit, valuePath, 18);
        Grid.SetColumn(input, 0);
        cell.Children.Add(input);

        var fixedIndicator = new Icon
        {
            Kind = "check",
            Size = 12,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            ToolTip = Lang.Lbl_PriceFixed,
            DataContext = unit,
        };
        fixedIndicator.SetResourceReference(Icon.ForegroundProperty, "Success");
        BindingOperations.SetBinding(fixedIndicator, UIElement.VisibilityProperty, new Binding(manualPath)
        {
            Source = unit,
            Converter = new BooleanToVisibilityConverter(),
        });
        Grid.SetColumn(fixedIndicator, 1);
        cell.Children.Add(fixedIndicator);

        var reset = new Button
        {
            Style = (Style)FindResource("Btn.Icon"),
            ToolTip = Lang.Btn_ResetPrice,
            Tag = unit,
            DataContext = unit,
        };
        reset.SetValue(Ui.IconProperty, "refresh");
        BindingOperations.SetBinding(reset, UIElement.IsEnabledProperty, new Binding(manualPath) { Source = unit });
        reset.Click += (_, _) => ResetPrice(unit, kind);
        Grid.SetColumn(reset, 2);
        cell.Children.Add(reset);

        Grid.SetRow(cell, row);
        Grid.SetColumn(cell, column);
        PackagedUnitGrid.Children.Add(cell);
    }

    private TextBox BoundInput(UnitVm unit, string path, int maxLength, bool isReadOnly = false)
    {
        var input = new TextBox
        {
            Style = (Style)FindResource("Grid.EditBox.Ltr"),
            MaxLength = maxLength,
            IsReadOnly = isReadOnly,
            DataContext = unit,
        };
        BindingOperations.SetBinding(input, TextBox.TextProperty, new Binding(path)
        {
            Source = unit,
            UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged,
        });
        input.GotKeyboardFocus += (_, _) => _currentUnit = unit;
        return input;
    }

    private void UpdateKindView()
    {
        var kind = (ProductKind)(CmbKind.SelectedValue ?? ProductKind.Standard);
        var service = kind == ProductKind.Service;
        var packaged = kind == ProductKind.Packaged;
        WarehousePanel.Visibility = service ? Visibility.Collapsed : Visibility.Visible;
        CostMethodPanel.Visibility = PurchaseCurrencyPanel.Visibility = service ? Visibility.Collapsed : Visibility.Visible;
        ProfitPanel.Visibility = service ? Visibility.Collapsed : Visibility.Visible;
        FlagsPanel.Visibility = NotesPanel.Visibility = service ? Visibility.Collapsed : Visibility.Visible;
        BtnAddUnitName.Visibility = BtnAddUnit.Visibility = BtnRemoveUnit.Visibility =
            packaged ? Visibility.Visible : Visibility.Collapsed;
        UnitNameAddPanel.Visibility = packaged ? Visibility.Visible : Visibility.Collapsed;
        StandardFields.Visibility = kind == ProductKind.Standard ? Visibility.Visible : Visibility.Collapsed;
        ServiceFields.Visibility = service ? Visibility.Visible : Visibility.Collapsed;
        PackagedFields.Visibility = packaged ? Visibility.Visible : Visibility.Collapsed;
        TxtInitialQuantityHint.Visibility = service || _hasStockMovements ? Visibility.Collapsed : Visibility.Visible;
        StockTotalPanel.Visibility = kind == ProductKind.Standard ? Visibility.Visible : Visibility.Collapsed;
        PackagedStockTotalPanel.Visibility = packaged ? Visibility.Visible : Visibility.Collapsed;
        TxtStandardQuantityHint.Visibility = service || _hasStockMovements ? Visibility.Collapsed : Visibility.Visible;
        TxtStandardQuantity.IsReadOnly = _hasStockMovements;
        RenderPackagingEditors();
        UpdateQuantityTotal();
        UpdateProfitFromPrices();
    }

    private void RecalculateFactors()
    {
        if (_units.Count == 0 || CmbKind.SelectedValue is not ProductKind.Packaged) return;
        var baseQuantity = ReadBaseQuantity();
        _recalculatingFactors = true;
        _units[^1].IsBase = true;
        _units[^1].PackSize = "1";
        _units[^1].Factor = "1";
        for (var i = _units.Count - 2; i >= 0; i--)
        {
            _units[i].IsBase = false;
            if (!Numbers.TryParse(_units[i].PackSize, out var count) || count <= 1 || decimal.Truncate(count) != count
                || !Numbers.TryParse(_units[i + 1].Factor, out var smallerFactor))
            {
                _units[i].Factor = "";
                continue;
            }
            _units[i].Factor = Numbers.Edit(count * smallerFactor);
        }
        _recalculatingFactors = false;
        SetQuantityRowsFromBase(baseQuantity);
        RecalculateAllPrices();
    }

    private void RecalculatePrices(ProductPriceKind kind, UnitVm? edited = null)
    {
        var units = VisibleUnits.ToList();
        foreach (var unit in units) SyncCurrentPrice(unit, kind);
        if (units.Count == 0) return;

        var source = edited ?? units.FirstOrDefault(u => u.IsBase && !IsManual(u, kind))
            ?? units.FirstOrDefault(u => IsManual(u, kind))
            ?? units.First();
        if (!TryPrice(source, kind, out var sourceValue) || !Numbers.TryParse(source.Factor, out var sourceFactor)
            || sourceFactor <= 0) return;

        _recalculatingPrices = true;
        foreach (var unit in units.Where(u => u != source && !IsManual(u, kind)))
        {
            if (!Numbers.TryParse(unit.Factor, out var factor) || factor <= 0) continue;
            var value = ProductMath.ConvertUnitPrice(sourceValue, sourceFactor, factor);
            SetUnitPrice(unit, kind, Numbers.Edit(value), false);
            SyncCurrentPrice(unit, kind);
        }
        _recalculatingPrices = false;
    }

    private void RecalculateAllPrices()
    {
        foreach (var kind in new[] { ProductPriceKind.Purchase, ProductPriceKind.Sale })
        {
            var units = VisibleUnits.ToList();
            var source = units.FirstOrDefault(u => u.IsBase && !IsManual(u, kind))
                ?? units.FirstOrDefault(u => IsManual(u, kind))
                ?? units.FirstOrDefault();
            if (source is not null) RecalculatePrices(kind, source);
        }
        UpdateProfitFromPrices();
    }

    private static bool IsManual(UnitVm unit, ProductPriceKind kind) =>
        kind == ProductPriceKind.Purchase ? unit.IsPurchaseManual : unit.IsSaleManual;

    private static bool TryPrice(UnitVm unit, ProductPriceKind kind, out decimal value) =>
        Numbers.TryParse(kind == ProductPriceKind.Purchase ? unit.PurchasePrice : unit.SalePrice, out value);

    private static void SetUnitPrice(UnitVm unit, ProductPriceKind kind, string value, bool manual)
    {
        if (kind == ProductPriceKind.Purchase)
        {
            unit.IsPurchaseManual = manual;
            unit.PurchasePrice = value;
        }
        else
        {
            unit.IsSaleManual = manual;
            unit.SalePrice = value;
        }
    }

    private void UpdateQuantityTotal(UnitVm? edited = null)
    {
        if (_loadingForm || _recalculatingQuantities || _hasStockMovements
            || CmbKind.SelectedValue is ProductKind.Service)
        {
            UpdateExpiryRemaining();
            return;
        }
        if (edited is not null)
        {
            if (!Numbers.TryParse(edited.InitialQuantity, out var quantity)
                || !Numbers.TryParse(edited.Factor, out var factor) || factor <= 0 || quantity < 0)
            {
                UpdateExpiryRemaining();
                return;
            }
            SetQuantityRowsFromBase(ProductMath.ToBaseQuantity(quantity, factor));
        }
        TxtStockQuantity.Text = Numbers.Edit(ReadBaseQuantity());
        TxtPackagedStockQuantity.Text = Numbers.Edit(ReadBaseQuantity());
        UpdateExpiryRemaining();
    }

    private decimal ReadBaseQuantity()
    {
        var baseUnit = _units.FirstOrDefault(u => u.IsBase);
        return baseUnit is not null && Numbers.TryParse(baseUnit.InitialQuantity, out var quantity) ? quantity : 0;
    }

    private void SetQuantityRowsFromBase(decimal baseQuantity)
    {
        _recalculatingQuantities = true;
        foreach (var unit in _units)
        {
            if (Numbers.TryParse(unit.Factor, out var factor) && factor > 0)
                unit.InitialQuantity = Numbers.Edit(ProductMath.FromBaseQuantity(baseQuantity, factor));
        }
        _recalculatingQuantities = false;
        TxtStockQuantity.Text = Numbers.Edit(baseQuantity);
        TxtPackagedStockQuantity.Text = Numbers.Edit(baseQuantity);
        UpdateExpiryRemaining();
    }

    /// <summary>Longest side of a stored picture, in pixels.</summary>
    private const int ImageMaxSide = 1024;

    private void ChooseImage_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = Lang.Dlg_ImageFilter, CheckFileExists = true };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        byte[] data;
        try
        {
            data = ScaleToJpeg(dialog.FileName);
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or ArgumentException
            or InvalidOperationException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            SD.Notify(Lang.Err_ProductImageInvalid, NotifyKind.Error);
            return;
        }
        if (data.Length > ProductDataServices.MaxImageBytes)
        {
            SD.Notify(Lang.Err_ProductImageInvalid, NotifyKind.Error);
            return;
        }
        ShowImage(data);
        Layout.MarkDirty();
    }

    private void RemoveImage_Click(object sender, RoutedEventArgs e)
    {
        if (_imageData is null) return;
        ShowImage(null);
        Layout.MarkDirty();
    }

    private void ShowImage(byte[]? data)
    {
        BitmapImage? bitmap = null;
        if (data is { Length: > 0 })
        {
            try
            {
                bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.StreamSource = new MemoryStream(data);
                bitmap.EndInit();
                bitmap.Freeze();
            }
            catch (Exception ex) when (ex is IOException or NotSupportedException or ArgumentException)
            {
                bitmap = null;
            }
        }
        _imageData = bitmap is null ? null : data;
        ImgProduct.Source = bitmap;
        TxtNoProductImage.Visibility = bitmap is null ? Visibility.Visible : Visibility.Collapsed;
        BtnRemoveImage.IsEnabled = bitmap is not null;
    }

    /// <summary>
    /// Decodes any picture WPF can read, scales its longest side down to <see cref="ImageMaxSide"/>,
    /// composites transparency over white and encodes JPEG, so the stored picture stays small.
    /// </summary>
    private static byte[] ScaleToJpeg(string path)
    {
        var source = new BitmapImage();
        using (var file = File.OpenRead(path))
        {
            source.BeginInit();
            source.CacheOption = BitmapCacheOption.OnLoad;
            source.StreamSource = file;
            source.EndInit();
        }
        source.Freeze();

        var scale = Math.Min(1d, (double)ImageMaxSide / Math.Max(source.PixelWidth, source.PixelHeight));
        var width = Math.Max(1, (int)Math.Round(source.PixelWidth * scale));
        var height = Math.Max(1, (int)Math.Round(source.PixelHeight * scale));
        var visual = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
        using (var dc = visual.RenderOpen())
            dc.DrawImage(source, new Rect(0, 0, width, height));
        var target = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        target.Render(visual);

        // JPEG has no transparency: composite premultiplied pixels over white (c + (255 - a)).
        var stride = width * 4;
        var pixels = new byte[stride * height];
        target.CopyPixels(pixels, stride, 0);
        for (var i = 0; i < pixels.Length; i += 4)
        {
            var uncovered = 255 - pixels[i + 3];
            pixels[i] = (byte)(pixels[i] + uncovered);
            pixels[i + 1] = (byte)(pixels[i + 1] + uncovered);
            pixels[i + 2] = (byte)(pixels[i + 2] + uncovered);
            pixels[i + 3] = 255;
        }
        var opaque = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr32, null, pixels, stride);

        var encoder = new JpegBitmapEncoder { QualityLevel = 85 };
        encoder.Frames.Add(BitmapFrame.Create(opaque));
        using var output = new MemoryStream();
        encoder.Save(output);
        return output.ToArray();
    }

    private void AlertEnabled_Changed(object sender, RoutedEventArgs e)
    {
        UpdateAlertView();
        if (!_loadingForm) Layout.MarkDirty();
    }

    private void AlertValue_Changed(object sender, TextChangedEventArgs e)
    {
        if (!_loadingForm) Layout.MarkDirty();
    }

    /// <summary>Each alert's value box is editable only while its checkbox is ticked.</summary>
    private void UpdateAlertView()
    {
        TxtAlertMinimum.IsEnabled = ChkAlertMinimum.IsChecked == true;
        TxtAlertMaximum.IsEnabled = ChkAlertMaximum.IsChecked == true;
        TxtAlertSafety.IsEnabled = ChkAlertSafety.IsChecked == true;
        TxtAlertStagnation.IsEnabled = ChkAlertStagnation.IsChecked == true;
        TxtAlertSalesTarget.IsEnabled = ChkAlertSalesTarget.IsChecked == true;
    }

    private void ShowAlertSettings(Product p)
    {
        ChkAlertMinimum.IsChecked = p.MinimumQuantityAlertEnabled;
        TxtAlertMinimum.Text = Numbers.Edit(p.MinimumQuantityAlertValue);
        ChkAlertMaximum.IsChecked = p.MaximumQuantityAlertEnabled;
        TxtAlertMaximum.Text = Numbers.Edit(p.MaximumQuantityAlertValue);
        ChkAlertSafety.IsChecked = p.SafetyStockAlertEnabled;
        TxtAlertSafety.Text = Numbers.Edit(p.SafetyStockAlertValue);
        ChkAlertStagnation.IsChecked = p.StagnationAlertEnabled;
        TxtAlertStagnation.Text = p.StagnationAlertDays.ToString(CultureInfo.InvariantCulture);
        ChkAlertSalesTarget.IsChecked = p.MonthlySalesTargetEnabled;
        TxtAlertSalesTarget.Text = Numbers.Edit(p.MonthlySalesTargetValue);
        UpdateAlertView();
    }

    /// <summary>
    /// Reads the alerts tab. An enabled alert needs a valid value of zero or more; a disabled one keeps
    /// what was typed if it is valid, otherwise zero. The cross-field rules are checked here for an early
    /// message and again in the service.
    /// </summary>
    private bool ReadAlertSettings(Product product)
    {
        static bool Quantity(CheckBox check, TextBox box, out bool enabled, out decimal value)
        {
            enabled = check.IsChecked == true;
            var ok = Numbers.TryParse(box.Text, out value) && value >= 0;
            if (!ok) value = 0;
            return ok || !enabled;
        }

        if (!Quantity(ChkAlertMinimum, TxtAlertMinimum, out var minEnabled, out var min)
            || !Quantity(ChkAlertMaximum, TxtAlertMaximum, out var maxEnabled, out var max)
            || !Quantity(ChkAlertSafety, TxtAlertSafety, out var safetyEnabled, out var safety)
            || !Quantity(ChkAlertSalesTarget, TxtAlertSalesTarget, out var targetEnabled, out var target))
        {
            SD.Notify(Lang.Err_AlertValueInvalid, NotifyKind.Error);
            return false;
        }
        var stagnationEnabled = ChkAlertStagnation.IsChecked == true;
        if (!int.TryParse(TxtAlertStagnation.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var stagnationDays))
        {
            if (stagnationEnabled)
            {
                SD.Notify(Lang.Err_AlertValueInvalid, NotifyKind.Error);
                return false;
            }
            stagnationDays = 0;
        }
        if (minEnabled && maxEnabled && max <= min)
        {
            SD.Notify(Lang.Err_AlertMaximumGreaterThanMinimum, NotifyKind.Error);
            return false;
        }
        if (minEnabled && safetyEnabled && safety > min)
        {
            SD.Notify(Lang.Err_AlertSafetyAtMostMinimum, NotifyKind.Error);
            return false;
        }

        product.MinimumQuantityAlertEnabled = minEnabled;
        product.MinimumQuantityAlertValue = min;
        product.MaximumQuantityAlertEnabled = maxEnabled;
        product.MaximumQuantityAlertValue = max;
        product.SafetyStockAlertEnabled = safetyEnabled;
        product.SafetyStockAlertValue = safety;
        product.StagnationAlertEnabled = stagnationEnabled;
        product.StagnationAlertDays = stagnationDays;
        product.MonthlySalesTargetEnabled = targetEnabled;
        product.MonthlySalesTargetValue = target;
        return true;
    }

    private void ExpiryEnabled_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingForm) return;
        UpdateExpiryView();
        UpdateExpiryRemaining();
        Layout.MarkDirty();
    }

    private void ExpiryAlertDays_Changed(object sender, TextChangedEventArgs e)
    {
        if (!_loadingForm) Layout.MarkDirty();
    }

    private void ExpiryMode_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingForm) return;
        UpdateExpiryView();
        Layout.MarkDirty();
    }

    private void ExpiryBatchType_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingForm) return;
        UpdateExpiryView();
        Layout.MarkDirty();
    }

    private void ExpiryDateFormat_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingForm) return;
        UpdateExpiryView();
        RefreshExpiryBatchGrid();
        Layout.MarkDirty();
    }

    private void ExpiryWithdrawalMethod_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_loadingForm) Layout.MarkDirty();
    }

    private void ExpiryDate_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_loadingForm) Layout.MarkDirty();
    }

    private void ExpiryBatchDate_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_loadingForm) Layout.MarkDirty();
    }

    private void ExpiryBatchInput_Changed(object sender, TextChangedEventArgs e)
    {
        if (!_loadingForm) Layout.MarkDirty();
    }

    private void UpdateExpiryView()
    {
        var multi = CmbExpiryMode.SelectedValue is ExpiryMode.Multiple;
        var batchType = CmbExpiryBatchType.SelectedValue is ExpiryBatchType selected
            ? selected : ExpiryBatchType.ExpiryAndBatchNumber;
        var needsBatchNo = batchType is ExpiryBatchType.BatchNumberOnly or ExpiryBatchType.ExpiryAndBatchNumber;
        var needsExpiryDate = batchType is ExpiryBatchType.ExpiryDateOnly or ExpiryBatchType.ExpiryAndBatchNumber;
        var dateFormat = CmbExpiryDateFormat.SelectedValue is ExpiryDateFormat format
            ? format : ExpiryDateFormat.YearMonthDay;

        ExpirySettings.IsEnabled = ChkExpiryEnabled.IsChecked == true;
        SingleExpiryPanel.Visibility = multi ? Visibility.Collapsed : Visibility.Visible;
        MultipleExpiryPanel.Visibility = multi ? Visibility.Visible : Visibility.Collapsed;
        ExpiryBatchNoEntry.Visibility = needsBatchNo ? Visibility.Visible : Visibility.Collapsed;
        ExpiryBatchDateEntry.Visibility = needsExpiryDate ? Visibility.Visible : Visibility.Collapsed;
        ExpiryBatchNoColumn.Visibility = needsBatchNo ? Visibility.Visible : Visibility.Collapsed;
        ExpiryBatchDateColumn.Visibility = needsExpiryDate ? Visibility.Visible : Visibility.Collapsed;
        ExpiryDateFormatPanel.IsEnabled = batchType != ExpiryBatchType.BatchNumberOnly;
        ExpiryBatchEntryGrid.ColumnDefinitions[0].Width = new GridLength(needsBatchNo ? 1 : 0, GridUnitType.Star);
        ExpiryBatchEntryGrid.ColumnDefinitions[1].Width = new GridLength(needsExpiryDate ? 1 : 0, GridUnitType.Star);
        DpExpiryBatchDate.Visibility = dateFormat == ExpiryDateFormat.YearMonthDay ? Visibility.Visible : Visibility.Collapsed;
        TxtExpiryBatchYearMonth.Visibility = dateFormat == ExpiryDateFormat.YearMonth ? Visibility.Visible : Visibility.Collapsed;
        TxtExpiryBatchYear.Visibility = dateFormat == ExpiryDateFormat.Year ? Visibility.Visible : Visibility.Collapsed;
        UpdateExpiryRemaining();
    }

    private void UpdateExpiryRemaining()
    {
        if (TxtExpiryRemaining is null) return;
        var remaining = ReadBaseQuantity() - _expiryBatches.Sum(b => b.AllocatedQuantity);
        TxtExpiryRemaining.Text = Numbers.Edit(remaining);
        TxtExpiryRemaining.SetResourceReference(TextBlock.ForegroundProperty, remaining == 0 ? "Text.Primary" : "Danger");
    }

    private void RefreshExpiryBatchGrid()
    {
        var format = CmbExpiryDateFormat.SelectedValue is ExpiryDateFormat selected
            ? selected : ExpiryDateFormat.YearMonthDay;
        ExpiryBatchesGrid.ItemsSource = _expiryBatches.Select(batch => new ExpiryBatchView(
            batch, batch.BatchNo ?? "", batch.ExpiryDate is DateOnly date ? FormatExpiryDate(date, format) : "",
            Numbers.Edit(batch.AllocatedQuantity))).ToList();
        UpdateExpiryRemaining();
    }

    private static string FormatExpiryDate(DateOnly date, ExpiryDateFormat format) => format switch
    {
        ExpiryDateFormat.Year => date.ToString("yyyy", CultureInfo.InvariantCulture),
        ExpiryDateFormat.YearMonth => date.ToString("yyyy-MM", CultureInfo.InvariantCulture),
        _ => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
    };

    private bool TryReadExpiryBatchDate(out DateOnly? date)
    {
        date = null;
        var format = CmbExpiryDateFormat.SelectedValue is ExpiryDateFormat selected
            ? selected : ExpiryDateFormat.YearMonthDay;
        if (format == ExpiryDateFormat.YearMonthDay)
        {
            if (DpExpiryBatchDate.SelectedDate is not DateTime selectedDate) return false;
            date = DateOnly.FromDateTime(selectedDate);
            return true;
        }

        var text = format == ExpiryDateFormat.YearMonth ? TxtExpiryBatchYearMonth.Text : TxtExpiryBatchYear.Text;
        var pattern = format == ExpiryDateFormat.YearMonth ? "yyyy-MM" : "yyyy";
        if (!DateOnly.TryParseExact(text, pattern, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
            return false;
        date = new DateOnly(parsed.Year, format == ExpiryDateFormat.YearMonth ? parsed.Month : 1, 1);
        return true;
    }

    private void AddExpiryBatch_Click(object sender, RoutedEventArgs e)
    {
        if (CmbExpiryBatchType.SelectedValue is not ExpiryBatchType batchType) return;
        var needsBatchNo = batchType is ExpiryBatchType.BatchNumberOnly or ExpiryBatchType.ExpiryAndBatchNumber;
        var needsExpiryDate = batchType is ExpiryBatchType.ExpiryDateOnly or ExpiryBatchType.ExpiryAndBatchNumber;
        var batchNo = needsBatchNo ? TxtExpiryBatchNo.Text.Trim() : null;
        if (needsBatchNo && string.IsNullOrEmpty(batchNo))
        {
            SD.Notify(Lang.Err_ExpiryBatchNoRequired, NotifyKind.Error);
            return;
        }
        if (batchNo is not null && _expiryBatches.Any(b =>
                string.Equals(b.BatchNo, batchNo, StringComparison.OrdinalIgnoreCase)))
        {
            SD.Notify(Lang.Err_ExpiryBatchNoDuplicate, NotifyKind.Error);
            return;
        }
        if (!Numbers.TryParse(TxtExpiryBatchQuantity.Text, out var quantity) || quantity <= 0)
        {
            SD.Notify(Lang.Err_ExpiryQuantityPositive, NotifyKind.Error);
            return;
        }
        var remaining = ReadBaseQuantity() - _expiryBatches.Sum(b => b.AllocatedQuantity);
        if (quantity > remaining)
        {
            SD.Notify(Lang.Err_ExpiryQuantityTooLarge, NotifyKind.Error);
            return;
        }
        DateOnly? expiryDate = null;
        if (needsExpiryDate && !TryReadExpiryBatchDate(out expiryDate))
        {
            SD.Notify(Lang.Err_ExpiryDateFormat, NotifyKind.Error);
            return;
        }

        _expiryBatches.Add(new ProductExpiryBatch
        {
            BatchNo = batchNo,
            ExpiryDate = expiryDate,
            AllocatedQuantity = quantity,
        });
        TxtExpiryBatchNo.Text = TxtExpiryBatchQuantity.Text = "";
        DpExpiryBatchDate.SelectedDate = null;
        TxtExpiryBatchYearMonth.Text = TxtExpiryBatchYear.Text = "";
        RefreshExpiryBatchGrid();
        Layout.MarkDirty();
    }

    private void DeleteExpiryBatch_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: ExpiryBatchView row } || !DialogWindow.Confirm(Lang.Ask_DeleteExpiryBatch)) return;
        _expiryBatches.Remove(row.Batch);
        RefreshExpiryBatchGrid();
        Layout.MarkDirty();
    }

    private void PrintExpiryBatch_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: ExpiryBatchView row }) return;
        var dialog = new PrintDialog();
        if (dialog.ShowDialog() != true) return;

        var document = new FlowDocument
        {
            FlowDirection = FlowDirection.RightToLeft,
            PageWidth = dialog.PrintableAreaWidth,
            PageHeight = dialog.PrintableAreaHeight,
            PagePadding = new Thickness(24),
            ColumnWidth = double.PositiveInfinity,
        };
        document.Blocks.Add(new Paragraph(new Run(TxtName.Text.Trim()))
        {
            FontSize = 20,
            FontWeight = FontWeights.Bold,
        });
        if (!string.IsNullOrWhiteSpace(row.Batch.BatchNo))
            document.Blocks.Add(new Paragraph(new Run($"{Lang.Lbl_ExpiryBatchNo}: {row.Batch.BatchNo}")));
        if (row.Batch.ExpiryDate is DateOnly date)
            document.Blocks.Add(new Paragraph(new Run($"{Lang.Lbl_ExpiryDate}: {FormatExpiryDate(date, (ExpiryDateFormat)(CmbExpiryDateFormat.SelectedValue ?? ExpiryDateFormat.YearMonthDay))}")));

        dialog.PrintDocument(((IDocumentPaginatorSource)document).DocumentPaginator, Lang.Lbl_ExpiryLabel);
    }

    private Product? ReadForm()
    {
        var kind = (ProductKind)(CmbKind.SelectedValue ?? ProductKind.Standard);
        if (string.IsNullOrWhiteSpace(TxtName.Text))
        {
            SD.Notify(Lang.Err_NameRequired, NotifyKind.Error);
            return null;
        }
        if (kind == ProductKind.Packaged)
        {
            RecalculateFactors();
            if (_units.Count > 3 || _units.Count < 1
                || _units.Take(_units.Count - 1).Any(u => !Numbers.TryParse(u.PackSize, out var count)
                    || count <= 1 || decimal.Truncate(count) != count))
            {
                SD.Notify(Lang.Err_PackagingLevels, NotifyKind.Error);
                return null;
            }
        }
        if (_units.Count == 0 || _units.Count(u => u.IsBase) != 1)
        {
            SD.Notify(Lang.Err_OneBaseUnit, NotifyKind.Error);
            return null;
        }

        foreach (var unit in VisibleUnits)
        {
            if (string.IsNullOrWhiteSpace(unit.Name))
            {
                SD.Notify(Lang.Err_UnitNameRequired, NotifyKind.Error);
                return null;
            }
            if (!Numbers.TryParse(unit.Factor, out var factor) || factor <= 0)
            {
                SD.Notify(Lang.Err_FactorPositive, NotifyKind.Error);
                return null;
            }
            if (!_hasStockMovements && kind != ProductKind.Service
                && (!Numbers.TryParse(unit.InitialQuantity, out var quantity) || quantity < 0))
            {
                SD.Notify(Lang.Err_QuantityInvalid, NotifyKind.Error);
                return null;
            }
            if (kind != ProductKind.Service
                && (!Numbers.TryParse(unit.PurchasePrice, out var purchase) || purchase < 0))
            {
                SD.Notify(Lang.Err_PriceInvalid, NotifyKind.Error);
                return null;
            }
            if (!Numbers.TryParse(unit.SalePrice, out var sale) || sale < 0)
            {
                SD.Notify(Lang.Err_PriceInvalid, NotifyKind.Error);
                return null;
            }
            SyncCurrentPrice(unit, ProductPriceKind.Sale);
            if (kind != ProductKind.Service) SyncCurrentPrice(unit, ProductPriceKind.Purchase);
        }

        var product = new Product
        {
            Id = _id,
            Name = TxtName.Text.Trim(),
            Kind = kind,
            CostCurrency = (Currency)(CmbCurrency.SelectedValue ?? Currency.IQD),
            SaleCurrency = (Currency)(CmbSaleCurrency.SelectedValue ?? Currency.IQD),
            CostMethod = (ProductCostMethod)(CmbCostMethod.SelectedValue ?? ProductCostMethod.MovingAverage),
            GroupId = CmbGroup.SelectedValue is int groupId ? groupId : null,
            CompanyId = CmbCompany.SelectedValue is int companyId ? companyId : null,
            TrackBatches = ChkBatches.IsChecked == true,
            ShowInCashier = ChkCashier.IsChecked == true,
            IsActive = ChkActive.IsChecked == true,
            Notes = TxtNotes.Text,
        };
        if (!ReadExpirySettings(product)) return null;
        if (!ReadAlertSettings(product)) return null;
        product.Image = _imageData is null ? null : new ProductImage { Data = _imageData };

        foreach (var vm in _units)
        {
            if (!Numbers.TryParse(vm.Factor, out var factor) || factor <= 0)
            {
                SD.Notify(Lang.Err_FactorPositive, NotifyKind.Error);
                return null;
            }
            var unit = new ProductUnit
            {
                Id = vm.Id,
                Name = vm.Name.Trim(),
                Factor = factor,
                Barcode = vm.Barcode,
                IsBase = vm.IsBase,
                IsActive = vm.IsActive,
            };
            foreach (var price in vm.Prices.Where(p => kind != ProductKind.Service || p.PriceKind == ProductPriceKind.Sale))
            {
                if (!Numbers.TryParse(price.Value, out var value) || value < 0)
                {
                    SD.Notify(Lang.Err_PriceInvalid, NotifyKind.Error);
                    return null;
                }
                unit.Prices.Add(new ProductPrice
                {
                    PriceKind = price.PriceKind,
                    PriceLevel = price.PriceLevel,
                    Currency = price.Currency,
                    Value = value,
                    IsManual = price.IsManual,
                });
            }
            product.Units.Add(unit);
        }

        return product;
    }

    private bool ReadExpirySettings(Product product)
    {
        product.ExpiryEnabled = ChkExpiryEnabled.IsChecked == true;
        if (!product.ExpiryEnabled) return true;

        if (!int.TryParse(TxtExpiryAlertDays.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var alertDays))
        {
            SD.Notify(Lang.Err_ExpiryAlertDays, NotifyKind.Error);
            return false;
        }
        product.ExpiryAlertDays = alertDays;
        product.ExpiryMode = CmbExpiryMode.SelectedValue is ExpiryMode mode ? mode : ExpiryMode.Single;
        product.ExpiryBatchType = CmbExpiryBatchType.SelectedValue is ExpiryBatchType batchType
            ? batchType : ExpiryBatchType.ExpiryAndBatchNumber;
        product.ExpiryDateFormat = CmbExpiryDateFormat.SelectedValue is ExpiryDateFormat dateFormat
            ? dateFormat : ExpiryDateFormat.YearMonthDay;
        product.ExpiryWithdrawalMethod = CmbExpiryWithdrawalMethod.SelectedValue is ExpiryWithdrawalMethod method
            ? method : ExpiryWithdrawalMethod.ManualSelection;

        if (product.ExpiryMode == ExpiryMode.Single)
        {
            if (DpSingleExpiry.SelectedDate is not DateTime date)
            {
                SD.Notify(Lang.Err_ExpiryDateRequired, NotifyKind.Error);
                return false;
            }
            product.SingleExpiryDate = DateOnly.FromDateTime(date);
            return true;
        }

        var needsBatchNo = product.ExpiryBatchType is ExpiryBatchType.BatchNumberOnly or ExpiryBatchType.ExpiryAndBatchNumber;
        var needsExpiryDate = product.ExpiryBatchType is ExpiryBatchType.ExpiryDateOnly or ExpiryBatchType.ExpiryAndBatchNumber;
        foreach (var batch in _expiryBatches)
        {
            if (needsBatchNo && string.IsNullOrWhiteSpace(batch.BatchNo))
            {
                SD.Notify(Lang.Err_ExpiryBatchNoRequired, NotifyKind.Error);
                return false;
            }
            if (needsExpiryDate && batch.ExpiryDate is null)
            {
                SD.Notify(Lang.Err_ExpiryDateRequired, NotifyKind.Error);
                return false;
            }
            product.ExpiryBatches.Add(new ProductExpiryBatch
            {
                Id = batch.Id,
                BatchNo = needsBatchNo ? batch.BatchNo : null,
                ExpiryDate = needsExpiryDate ? batch.ExpiryDate : null,
                AllocatedQuantity = batch.AllocatedQuantity,
            });
        }
        return true;
    }

    private async Task Save()
    {
        var product = ReadForm();
        if (product is null) return;
        var expiryRemaining = ReadBaseQuantity() - _expiryBatches.Sum(b => b.AllocatedQuantity);
        var warnExpiryRemaining = product.ExpiryEnabled && product.ExpiryMode == ExpiryMode.Multiple && expiryRemaining != 0;

        var openingQuantity = product.Kind == ProductKind.Service || _hasStockMovements ? 0 : ReadBaseQuantity();
        if (openingQuantity > 0 && CmbOpeningWarehouse.SelectedValue is not int)
        {
            SD.Notify(Lang.Err_InitialWarehouseRequired, NotifyKind.Error);
            return;
        }

        var belowCost = IsSaleBelowPurchase(product);
        var result = await _svc.Save(product);
        if (!SD.Report(result)) return;
        _id = result.Value;

        if (openingQuantity > 0)
        {
            var savedProduct = await _svc.Get(result.Value);
            var baseUnit = savedProduct?.Units.SingleOrDefault(u => u.IsBase);
            if (savedProduct is null || baseUnit is null)
            {
                SD.Notify(Lang.Err_OneBaseUnit, NotifyKind.Error);
                return;
            }
            var purchasePrice = baseUnit.Prices.FirstOrDefault(x => x.PriceKind == ProductPriceKind.Purchase
                && x.Currency == savedProduct.CostCurrency)?.Value ?? 0;
            var opening = await _docs.SaveDraft(new Document
            {
                Type = DocumentType.OpeningStock,
                Date = DateOnly.FromDateTime(DateTime.Today),
                WarehouseId = (int)CmbOpeningWarehouse.SelectedValue,
                Currency = savedProduct.CostCurrency,
                Lines =
                [
                    new DocumentLine
                    {
                        ProductId = savedProduct.Id, UnitId = baseUnit.Id,
                        Quantity = openingQuantity, Price = purchasePrice,
                    },
                ],
            });
            if (!SD.Report(opening))
            {
                SD.Notify(Lang.Msg_InitialStockPending, NotifyKind.Info);
                await Reload(result.Value);
                return;
            }

            var posted = await _docs.Post(opening.Value, Guid.NewGuid().ToString("N"));
            if (!posted.IsOk)
            {
                var cleanup = await _docs.DeleteDraft(opening.Value);
                SD.Report(posted);
                if (!SD.Report(cleanup)) return;
                SD.Notify(Lang.Msg_InitialStockPending, NotifyKind.Info);
                await Reload(result.Value);
                return;
            }
        }

        var saved = await _svc.Get(result.Value);
        if (saved is not null) await Show(saved);
        await Reload(result.Value);
        if (belowCost) SD.Notify(Lang.Warn_SaleBelowCost);
        else SD.Notify(Lang.Msg_Saved, NotifyKind.Success);
        if (warnExpiryRemaining)
            SD.Notify(string.Format(Lang.Warn_ExpiryUnallocated, Numbers.Edit(expiryRemaining)), NotifyKind.Info);
        Layout.MarkClean();
    }

    private bool IsSaleBelowPurchase(Product product)
    {
        if (product.Kind == ProductKind.Service) return false;
        foreach (var unit in VisibleUnits)
        {
            var purchase = unit.Prices.FirstOrDefault(p => p.PriceKind == ProductPriceKind.Purchase
                && p.PriceLevel == PriceLevel.Retail && p.Currency == product.CostCurrency);
            var sale = unit.Prices.FirstOrDefault(p => p.PriceKind == ProductPriceKind.Sale
                && p.PriceLevel == PriceLevel.Retail && p.Currency == product.SaleCurrency);
            if (purchase is null || sale is null
                || !Numbers.TryParse(purchase.Value, out var purchaseValue)
                || !Numbers.TryParse(sale.Value, out var saleValue)
                || !TryConvertCurrency(saleValue, product.SaleCurrency, product.CostCurrency,
                    out var saleInPurchaseCurrency)) continue;
            if (saleInPurchaseCurrency < purchaseValue) return true;
        }
        return false;
    }

    /// <summary>Barcode labels for the product chosen in the list (or open in the form).</summary>
    /// <summary>The chosen product's statement since the start of the year, in the stock reports.</summary>
    private async void Statement_Click(object sender, RoutedEventArgs e)
    {
        if ((ListGrid.SelectedItem as ProductRow)?.Id is not { } id)
        {
            SD.Notify(Lang.Rep_ChooseProductFirst);
            return;
        }
        SD.Main!.OpenPage(SM.Find("rep-stock")!);
        if (SD.Main.CurrentPage is AlRaedSales.UI.Pages.Reports.PageReports page)
            await page.ShowReport(AlRaedSales.UI.Pages.Reports.ReportKind.ProductStatement, new DateTime(DateTime.Today.Year, 1, 1), DateTime.Today, id);
    }

    private async void Labels_Click(object sender, RoutedEventArgs e)
    {
        var id = (ListGrid.SelectedItem as ProductRow)?.Id;
        if (id is null)
        {
            SD.Notify(Lang.Labels_ChooseProduct);
            return;
        }
        var product = await _svc.Get(id.Value);
        if (product is null) return;
        var window = new BarcodeLabelsWindow(product) { Owner = Window.GetWindow(this) };
        if (!window.HasUnits)
        {
            SD.Notify(Lang.Labels_NoBarcode, NotifyKind.Error);
            return;
        }
        window.ShowDialog();
    }

    private void Template_Click(object sender, RoutedEventArgs e)
    {
        if (Exporter.AskPath(Lang.Imp_TemplateFile, "xlsx", "Excel|*.xlsx") is not { } path) return;
        try
        {
            ProductImport.WriteTemplate(path);
            SD.Notify(string.Format(Lang.Export_Saved, Exporter.ShownName(path)), NotifyKind.Success);
        }
        catch (IOException) { SD.Notify(Lang.Export_FileBusy, NotifyKind.Error); }
    }

    /// <summary>Imports products from an Excel sheet, then shows how many were added and which rows failed and why.</summary>
    private async void Import_Click(object sender, RoutedEventArgs e)
    {
        if (Exporter.AskOpenPath("Excel|*.xlsx") is not { } file) return;
        List<ProductImport.Row> rows;
        List<string> errors;
        try { (rows, errors) = ProductImport.Read(file); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException)
        {
            SD.Notify(Lang.Imp_CannotRead, NotifyKind.Error);
            return;
        }
        if (rows.Count == 0 && errors.Count == 0)
        {
            SD.Notify(Lang.Imp_Empty);
            return;
        }
        BtnImport.IsEnabled = false;
        try
        {
            var outcome = rows.Count > 0 ? await ProductImport.Import(rows, errors) : new ProductImport.Outcome(0, errors);
            var message = string.Format(Lang.Imp_Done, outcome.Imported, outcome.Errors.Count);
            if (outcome.Errors.Count > 0)
                message += "\n\n" + string.Join("\n", outcome.Errors.Take(15)) + (outcome.Errors.Count > 15 ? "\n…" : "");
            DialogWindow.Show(Lang.Imp_Import, message, outcome.Errors.Count == 0 ? DialogKind.Success : DialogKind.Warning, Lang.Btn_Ok);
            await LoadLookups();
            await Reload();
        }
        finally { BtnImport.IsEnabled = true; }
    }

    private async void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (_id == 0 || !SD.Confirm(Lang.Ask_DeleteProduct)) return;
        if (SD.Report(await _svc.Delete(_id), Lang.Msg_Deleted)) { Clear(); await Reload(); }
    }

    private void AddUnit_Click(object sender, RoutedEventArgs e)
    {
        if (_units.Count >= 3 || CmbKind.SelectedValue is not ProductKind.Packaged) return;
        var unit = NewUnit(new UnitVm { Name = "", PackSize = "2", Factor = "2" });
        AddPrice(unit, ProductPriceKind.Purchase, _activePurchaseCurrency, 0, false);
        AddPrice(unit, ProductPriceKind.Sale, _activeSaleCurrency, 0, false);
        unit.PurchaseCurrency = _activePurchaseCurrency;
        unit.SaleCurrency = _activeSaleCurrency;
        _units.Insert(Math.Max(0, _units.Count - 1), unit);
        _currentUnit = unit;
        RecalculateFactors();
        RenderPackagingEditors();
        Layout.MarkDirty();
    }

    private void RemoveUnit_Click(object sender, RoutedEventArgs e)
    {
        if (_currentUnit is not UnitVm unit || unit.IsBase || _units.Count <= 1) return;
        _units.Remove(unit);
        _currentUnit = _units.FirstOrDefault(u => u.IsBase);
        RecalculateFactors();
        RenderPackagingEditors();
        Layout.MarkDirty();
    }

    private void ResetStandardPurchase_Click(object sender, RoutedEventArgs e)
    {
        if (_units.FirstOrDefault(u => u.IsBase) is UnitVm unit) ResetPrice(unit, ProductPriceKind.Purchase);
    }

    private void ResetStandardSale_Click(object sender, RoutedEventArgs e)
    {
        if (_units.FirstOrDefault(u => u.IsBase) is UnitVm unit) ResetPrice(unit, ProductPriceKind.Sale);
    }

    private void ResetPrice(UnitVm selected, ProductPriceKind kind)
    {
        _recalculatingPrices = true;
        if (kind == ProductPriceKind.Purchase) selected.IsPurchaseManual = false;
        else selected.IsSaleManual = false;
        _recalculatingPrices = false;
        SyncCurrentPrice(selected, kind);
        RecalculatePrices(kind);
        UpdateProfitFromPrices();
        Layout.MarkDirty();
    }

    private async void AddGroup_Click(object sender, RoutedEventArgs e)
    {
        var name = DialogWindow.Prompt(Lang.Lbl_Group, Lang.Ask_NewGroupName);
        if (name is null) return;
        var result = await SD.Get<GroupDataServices>().Save(new ProductGroup { Name = name });
        if (!SD.Report(result)) return;
        _loadingForm = true;
        await LoadLookups();
        CmbGroup.SelectedValue = result.Value;
        _loadingForm = false;
        Layout.MarkDirty();
    }

    private async void AddCompany_Click(object sender, RoutedEventArgs e)
    {
        var name = DialogWindow.Prompt(Lang.Lbl_Company, Lang.Ask_NewCompanyName);
        if (name is null) return;
        var result = await SD.Get<CompanyDataServices>().Save(new Company { Name = name });
        if (!SD.Report(result)) return;
        _loadingForm = true;
        await LoadLookups();
        CmbCompany.SelectedValue = result.Value;
        _loadingForm = false;
        Layout.MarkDirty();
    }

    private async void AddWarehouse_Click(object sender, RoutedEventArgs e)
    {
        var name = DialogWindow.Prompt(Lang.Lbl_Warehouse, Lang.Ask_NewWarehouseName);
        if (name is null) return;
        var result = await SD.Get<WarehouseDataServices>().Save(new Warehouse
        {
            Name = name,
            Kind = WarehouseKind.Sellable,
            IsActive = true,
        });
        if (!SD.Report(result)) return;
        _loadingForm = true;
        await LoadLookups();
        CmbOpeningWarehouse.SelectedValue = result.Value;
        _loadingForm = false;
        await Warehouse_ChangedCore();
        Layout.MarkDirty();
    }

    private async void AddUnitName_Click(object sender, RoutedEventArgs e)
    {
        if (_currentUnit is not UnitVm unit) return;
        var name = DialogWindow.Prompt(Lang.Lbl_UnitName, Lang.Ask_NewUnitName);
        if (name is null) return;
        if (_unitSuggestions.Any(x => string.Equals(x, name, StringComparison.CurrentCultureIgnoreCase)))
        {
            unit.Name = name;
            Layout.MarkDirty();
            return;
        }
        var result = await SD.Get<ProductUnitNameDataServices>().Save(name);
        if (!SD.Report(result)) return;
        await LoadLookups();
        unit.Name = name;
        RenderPackagingEditors();
        Layout.MarkDirty();
    }

    private void Kind_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingForm || !_initialized) return;
        if (CmbKind.SelectedValue is ProductKind.Service && _hasStockMovements)
        {
            _loadingForm = true;
            CmbKind.SelectedValue = _storedKind;
            _loadingForm = false;
            SD.Notify(Lang.Err_ServiceHasStock, NotifyKind.Error);
            return;
        }
        UpdateKindView();
        Layout.MarkDirty();
    }

    private void Lookup_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_loadingForm && _initialized) Layout.MarkDirty();
    }

    private void CostMethod_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingForm || !_initialized) return;
        UpdateProfitFromPrices();
        Layout.MarkDirty();
    }

    private void Currency_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingForm || !_initialized) return;
        var purchase = sender == CmbCurrency;
        var kind = purchase ? ProductPriceKind.Purchase : ProductPriceKind.Sale;
        var oldCurrency = purchase ? _activePurchaseCurrency : _activeSaleCurrency;
        var newCurrency = (Currency)((purchase ? CmbCurrency.SelectedValue : CmbSaleCurrency.SelectedValue) ?? Currency.IQD);
        if (oldCurrency == newCurrency) return;

        foreach (var unit in VisibleUnits) SyncCurrentPrice(unit, kind);
        var visible = VisibleUnits.ToList();
        var needsRate = visible.Any(u => FindPrice(u, kind, newCurrency) is null);
        if (needsRate && _rateUsdToIqd is null)
        {
            _loadingForm = true;
            if (purchase) CmbCurrency.SelectedValue = oldCurrency;
            else CmbSaleCurrency.SelectedValue = oldCurrency;
            _loadingForm = false;
            SD.Notify(Lang.Err_RateMissing, NotifyKind.Error);
            return;
        }

        _loadingForm = true;
        foreach (var unit in visible)
        {
            var value = purchase ? unit.PurchasePrice : unit.SalePrice;
            var manual = purchase ? unit.IsPurchaseManual : unit.IsSaleManual;
            var target = FindPrice(unit, kind, newCurrency);
            if (target is null)
            {
                if (!Numbers.TryParse(value, out var oldValue)
                    || !TryConvertCurrency(oldValue, oldCurrency, newCurrency, out var converted))
                    converted = 0;
                target = new PriceVm
                {
                    PriceKind = kind,
                    PriceLevel = PriceLevel.Retail,
                    Currency = newCurrency,
                    Value = Numbers.Edit(converted),
                    IsManual = manual,
                };
                unit.Prices.Add(target);
            }
            if (purchase)
            {
                unit.PurchaseCurrency = newCurrency;
                unit.PurchasePrice = target.Value;
                unit.IsPurchaseManual = target.IsManual;
            }
            else
            {
                unit.SaleCurrency = newCurrency;
                unit.SalePrice = target.Value;
                unit.IsSaleManual = target.IsManual;
            }
        }
        if (purchase) _activePurchaseCurrency = newCurrency;
        else _activeSaleCurrency = newCurrency;
        _loadingForm = false;
        UpdateProfitFromPrices();
        Layout.MarkDirty();
    }

    private bool TryConvertCurrency(decimal value, Currency from, Currency to, out decimal converted)
    {
        if (from != to && _rateUsdToIqd is null)
        {
            converted = 0;
            return false;
        }
        converted = ProductMath.ConvertCurrency(value, from, to, _rateUsdToIqd ?? 0);
        return true;
    }

    private decimal? MarginCost()
    {
        var method = CmbCostMethod.SelectedValue is ProductCostMethod selected
            ? selected : ProductCostMethod.MovingAverage;
        var actualIqd = method == ProductCostMethod.MovingAverage
            ? (_stock.Quantity > 0 ? _stock.AverageCost : null)
            : _stock.LastPurchaseCost;
        if (actualIqd is > 0)
        {
            return TryConvertCurrency(actualIqd.Value, Currency.IQD, _activePurchaseCurrency, out var converted)
                ? converted : null;
        }
        var baseUnit = _units.FirstOrDefault(u => u.IsBase);
        return baseUnit is not null && Numbers.TryParse(baseUnit.PurchasePrice, out var price) && price > 0
            ? price : null;
    }

    private void UpdateProfitFromPrices()
    {
        if (TxtProfitMargin is null || _writingProfit || CmbKind.SelectedValue is ProductKind.Service) return;
        var cost = MarginCost();
        var baseUnit = _units.FirstOrDefault(u => u.IsBase);
        if (cost is null || baseUnit is null || !Numbers.TryParse(baseUnit.SalePrice, out var sale)
            || !TryConvertCurrency(sale, _activeSaleCurrency, _activePurchaseCurrency, out var saleInPurchaseCurrency))
        {
            _writingProfit = true;
            TxtProfitMargin.Text = "";
            TxtProfitMargin.IsEnabled = false;
            TxtProfitMargin.ToolTip = _rateUsdToIqd is null && _activePurchaseCurrency != _activeSaleCurrency
                ? Lang.Err_RateMissing : null;
            _writingProfit = false;
            return;
        }

        var margin = ProductMath.MarginPercent(cost.Value, saleInPurchaseCurrency);
        _writingProfit = true;
        TxtProfitMargin.IsEnabled = margin is not null;
        TxtProfitMargin.ToolTip = null;
        TxtProfitMargin.Text = margin is null ? "" : margin.Value.ToString("0.####", AppCulture.Culture);
        _writingProfit = false;
    }

    private void ProfitMargin_Changed(object sender, TextChangedEventArgs e)
    {
        if (_writingProfit || _loadingForm || CmbKind.SelectedValue is ProductKind.Service
            || !Numbers.TryParse(TxtProfitMargin.Text, out var margin) || margin < 0) return;
        var cost = MarginCost();
        var baseUnit = _units.FirstOrDefault(u => u.IsBase);
        if (cost is null || baseUnit is null
            || !TryConvertCurrency(ProductMath.SalePriceForMargin(cost.Value, margin), _activePurchaseCurrency,
                _activeSaleCurrency, out var salePrice)) return;

        _recalculatingPrices = true;
        baseUnit.IsSaleManual = false;
        baseUnit.SalePrice = Numbers.Edit(salePrice);
        _recalculatingPrices = false;
        SyncCurrentPrice(baseUnit, ProductPriceKind.Sale);
        RecalculatePrices(ProductPriceKind.Sale, baseUnit);
        UpdateProfitFromPrices();
        Layout.MarkDirty();
    }

    private async void Warehouse_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingForm || !_initialized) return;
        await Warehouse_ChangedCore();
    }

    private async Task Warehouse_ChangedCore()
    {
        if (_id > 0)
        {
            _stock = await _svc.GetStockState(_id, (int?)CmbOpeningWarehouse.SelectedValue);
            _hasStockMovements = _stock.HasMovements;
            if (_hasStockMovements) SetQuantityRowsFromBase(_stock.Quantity);
            UpdateKindView();
        }
        await Reload(_id > 0 ? _id : null);
        UpdateProfitFromPrices();
        Layout.MarkDirty();
    }

    private sealed record ExpiryBatchView(ProductExpiryBatch Batch, string BatchNo, string ExpiryText, string QuantityText);

    private void New_Click(object sender, RoutedEventArgs e) => Clear();
    private async void Save_Click(object sender, RoutedEventArgs e) => await Save();
    private async void Filter_Changed(object sender, RoutedEventArgs e) => await Reload(_id > 0 ? _id : null);
}
