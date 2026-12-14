using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using AlRaedSales.Controls;
using AlRaedSales.Utils;
using CommunityToolkit.Mvvm.ComponentModel;
using Domain.Models;
using Domain.Posting;
using Domain.Security;
using EntityDB.ServicesFolder.MasterFolder;
using EntityDB.ServicesFolder.Posting;
using Utility;
using Utility.Properties.Langs;
using AlRaedSales.UI.Pages.Accounts;

namespace AlRaedSales.UI.Pages.Documents;

/// <summary>Editable document line. Numbers stay as typed text (no rounding on save).</summary>
public partial class LineVm : ObservableObject
{
    public int ProductId { get; init; }
    public string ProductName { get; init; } = "";
    public string WarehouseName { get; set; } = "";
    public bool TrackBatches { get; init; }
    public List<ProductUnit> Units { get; init; } = [];
    public string? Notes { get; init; }
    public int? SourceLineId { get; init; }
    [ObservableProperty] private int _sequence;
    /// <summary>Purchase return: quantity still returnable on the original line.</summary>
    public decimal? MaxQuantity { get; init; }
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(NetText))] private int _unitId;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(NetText))] private string _quantity = "1";
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(NetText), nameof(SalePriceText))] private string _price = "0";
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(NetText), nameof(SalePriceText))] private string _discount = "0";
    [ObservableProperty] private string? _batchNo;
    [ObservableProperty] private DateTime? _expiry;
    [ObservableProperty] private bool _toDamaged;

    public decimal Gross => AppCulture.TryParseInput(Quantity, out var q) && AppCulture.TryParseInput(Price, out var p)
        && AppCulture.TryParseInput(Discount, out var d) ? Calc.LineGross(q, p, d) : 0;
    public string NetText => Gross.ToString("#,0.####", AppCulture.Culture);
    public string SalePriceText => AppCulture.TryParseInput(Price, out var p) && AppCulture.TryParseInput(Discount, out var d)
        ? AppCulture.FormatInput(p - d) : "";
}

public sealed record HelperRow(int Id, string Caption, string Sub, decimal Total);

/// <summary>
/// One screen for every stock-moving document and the quotation (pattern B). The type decides which header
/// fields show. Drafts are edited; posted documents are read-only and can be printed or reversed.
/// </summary>
public partial class PageDocument : UserControl, IDirtyAware
{
    private readonly DocumentType _type;
    private readonly bool _cashier;
    private readonly DocumentService _docs = SD.Get<DocumentService>();
    private readonly ProductDataServices _products = SD.Get<ProductDataServices>();
    private readonly ObservableCollection<LineVm> _lines = [];
    private List<DocumentLine> _saleReturnSourceLines = [];
    private Dictionary<Currency, decimal> _accountBalances = [];
    private int _productSearchVersion;
    private Document? _doc;
    private string? _postKey;
    private bool _initialized;
    private bool _loading;
    private bool _customerDetailsDirty;
    private bool _updatingCustomerDetails;
    private bool _updatingAccountFromSearch;
    private bool _hasCreatedDocument;
    private bool _documentDirty;
    private bool _ready;
    private Product? _saleEntryProduct;
    private ProductUnit? _saleEntryUnit;
    private bool _updatingSaleEntry;
    private bool _updatingPaid;

    public bool IsReady => _ready;
    public bool IsDirty => _ready && (_documentDirty || _customerDetailsDirty || _saleEntryProduct is not null);

    private bool IsReturn => _type is DocumentType.SaleReturn or DocumentType.PurchaseReturn;
    private bool IsSaleSide => _type is DocumentType.Sale or DocumentType.SaleReturn or DocumentType.Quotation;
    private bool HasMoney => _type is DocumentType.Sale or DocumentType.Purchase or DocumentType.SaleReturn or DocumentType.PurchaseReturn
        or DocumentType.Quotation;
    private bool Editable => _doc is null || _doc.Status == DocumentStatus.Draft;
    /// <summary>Sale, purchase and purchase-return share the compact layout: one header row, full-width lines, grouped footer.</summary>
    private bool UsesCompactLayout => _type is DocumentType.Sale or DocumentType.Purchase or DocumentType.PurchaseReturn;
    private bool IsCashCustomer => CmbAccount.SelectedItem is Account { SystemCode: SystemAccounts.CashCustomer };

    public PageDocument(DocumentType type, bool cashier = false)
    {
        InitializeComponent();
        _loading = true;
        _type = type;
        _cashier = cashier;
        CmbAccount.Visibility = IsSaleSide ? Visibility.Collapsed : Visibility.Visible;
        CustomerPicker.Visibility = IsSaleSide ? Visibility.Visible : Visibility.Collapsed;
        CustomerPicker.SearchTextChanged += CustomerPicker_SearchTextChanged;
        CustomerPicker.AccountChosen += CustomerPicker_AccountChosen;
        ProductPicker.SearchTextChanged += ProductPicker_SearchTextChanged;
        ProductPicker.ProductChosen += ProductPicker_ProductChosen;
        TxtTitle.Text = cashier ? Lang.Nav_Cashier : EnumText.For(type);
        TxtSubtitle.Text = Lang.ResourceManager.GetString("DocSub_" + type, Lang.Culture) ?? "";
        Strip.SetResourceReference(Border.BackgroundProperty, type switch
        {
            DocumentType.StockIn or DocumentType.OpeningStock => "Doc.In",
            DocumentType.StockOut or DocumentType.Damage => "Doc.Out",
            DocumentType.Transfer => "Doc.Transfer",
            DocumentType.SaleReturn or DocumentType.PurchaseReturn => "Doc.Return",
            DocumentType.Sale or DocumentType.Quotation => "Section.Sales",
            DocumentType.Purchase => "Section.Purchases",
            _ => "Section.Stock",
        });
        BtnPost.Content = type == DocumentType.Sale ? Lang.Doc_Pay : Lang.Doc_Post;
        BuildColumns();
        LinesGrid.ItemsSource = _lines;
        _lines.CollectionChanged += (_, _) => { RenumberLines(); Touch(); UpdateTotals(); };
        LinesGrid.CellEditEnding += (_, e) =>
        {
            var unitChanged = e.Column is DataGridComboBoxColumn;
            var line = e.Row.Item as LineVm;
            Dispatcher.BeginInvoke(() =>
            {
                if (unitChanged && line is not null && (_type is DocumentType.Sale or DocumentType.Purchase))
                    line.Price = AppCulture.FormatInput(ListedPrice(line.Units.FirstOrDefault(u => u.Id == line.UnitId)));
                if (_type == DocumentType.SaleReturn && line is not null && e.Column.Header?.ToString() == Lang.Doc_Quantity)
                    WarnSourceQuantityExceeded(line);
                Touch();
                UpdateTotals();
            });
        };

        FAccount.Visibility = type is DocumentType.OpeningStock or DocumentType.Transfer or DocumentType.Damage or DocumentType.StockAdjustment
            ? Visibility.Collapsed : Visibility.Visible;
        BtnAddCustomer.Visibility = type == DocumentType.Sale && SD.User.Has(Permissions.AccountsManage)
            ? Visibility.Visible : Visibility.Collapsed;
        if (UsesCompactLayout) ApplyCompactLayout();
        if (type == DocumentType.Sale)
        {
            BtnAddCustomer.Content = null;
            BtnAddCustomer.Width = BtnAddCustomer.MinWidth = 32;
            BtnAddCustomer.Padding = new Thickness(0);
            BtnAddCustomer.ToolTip = Lang.Btn_AddCustomer;
            BtnSaveCustomerDetails.Content = null;
            BtnSaveCustomerDetails.Width = BtnSaveCustomerDetails.MinWidth = 32;
            BtnSaveCustomerDetails.Padding = new Thickness(0);
            BtnSaveCustomerDetails.ToolTip = Lang.Btn_SaveCustomerData;
        }
        LblAccount.Text = IsSaleSide ? Lang.Lbl_Customer : type is DocumentType.Purchase or DocumentType.PurchaseReturn ? Lang.Lbl_Supplier : Lang.Lbl_CounterAccount;
        FTarget.Visibility = type == DocumentType.Transfer ? Visibility.Visible : Visibility.Collapsed;
        LblWarehouse.Text = type == DocumentType.Transfer ? Lang.Lbl_FromWarehouse : Lang.Lbl_Warehouse;
        FSource.Visibility = IsReturn ? Visibility.Visible : Visibility.Collapsed;
        FCurrency.Visibility = HasMoney && type != DocumentType.PurchaseReturn ? Visibility.Visible : Visibility.Collapsed;
        FLevel.Visibility = type is DocumentType.Sale or DocumentType.SaleReturn or DocumentType.Quotation
            ? Visibility.Visible : Visibility.Collapsed;
        FDiscount.Visibility = HasMoney && !IsReturn ? Visibility.Visible : Visibility.Collapsed;
        FPaid.Visibility = HasMoney && type != DocumentType.Quotation ? Visibility.Visible : Visibility.Collapsed;
        FRemaining.Visibility = FPaid.Visibility;
        LblPaid.Text = IsReturn ? Lang.Doc_Refund : Lang.Doc_Paid;
        if (type == DocumentType.PurchaseReturn)
        {
            // Lines come from the source purchase: the strip keeps only a hint and the history toggle.
            TxtBarcode.Visibility = ProductPicker.Visibility = Visibility.Collapsed;
            EntryBarcodeColumn.Width = new GridLength(0);
            TxtEntryHint.Text = Lang.Hint_PurchaseReturnLines;
            TxtEntryHint.Visibility = Visibility.Visible;
        }
        if (!UsesCompactLayout)
            ArrangeHeaderFields(GenericHeaderFields, GenericHeaderFields.Children.OfType<FrameworkElement>(), CustomerDetails);
        if (type == DocumentType.SaleReturn)
        {
            PageRoot.Margin = new Thickness(12);
            PageHeader.Margin = new Thickness(0, 0, 0, 6);
            EntryPanel.Padding = new Thickness(6, 2, 6, 2);
            EntryPanel.Margin = new Thickness(0, 0, 0, 4);
            AmountsFooterLayout.RowDefinitions.Clear();
            AmountsFooterLayout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRow(FooterFields, 0);
            Grid.SetColumn(FooterFields, 0);
            Grid.SetColumnSpan(FooterFields, 1);
            Grid.SetRow(FooterActions, 0);
            Grid.SetColumn(FooterActions, 1);
            Grid.SetColumnSpan(FooterActions, 1);
            FooterActions.Margin = new Thickness(8, 0, 0, 0);
            // One row shared by the amount fields and the actions: both wrap inside their share, so nothing is cut and posting stays reachable.
            AmountsFooterLayout.ColumnDefinitions[0].Width = new GridLength(1, GridUnitType.Star);
            AmountsFooterLayout.ColumnDefinitions[1].Width = new GridLength(1.4, GridUnitType.Star);
            FooterActions.ColumnDefinitions[1].Width = GridLength.Auto;
            FooterActions.ColumnDefinitions[2].Width = new GridLength(1, GridUnitType.Star);
            BtnPost.Margin = new Thickness(8, 0, 8, 0);
            BtnToggleHelper.Visibility = Visibility.Visible;
            HelperPanel.Visibility = Visibility.Collapsed;
            HelperGap.Width = HelperColumn.Width = new GridLength(0);
            BtnPost.SetValue(Ui.IconProperty, null);
            LblSource.Text = Lang.Lbl_SourceOptional;
            FEntryQuantity.Visibility = FEntryPrice.Visibility = FEntryDiscount.Visibility = FEntryTotal.Visibility = Visibility.Visible;
            CmbEntryDiscountKind.ItemsSource = new[] { new Choice<bool>(true, Lang.Lbl_DiscountPercent) };
            CmbEntryDiscountKind.SelectedValue = true;
            CmbEntryDiscountKind.Visibility = Visibility.Collapsed;
            LblEntryDiscount.Text = Lang.Lbl_DiscountPercent;
        }
        BtnConvert.Visibility = type == DocumentType.Quotation ? Visibility.Visible : Visibility.Collapsed;
        BtnPlan.Visibility = type == DocumentType.Sale && SD.User.Has(Permissions.InstallmentsManage) ? Visibility.Visible : Visibility.Collapsed;
        BtnReverse.Visibility = SD.User.Has(Permissions.PostingCancel) ? Visibility.Visible : Visibility.Collapsed;
        CmbCurrency.ItemsSource = EnumText.Items<Currency>();
        CmbLevel.ItemsSource = EnumText.Items<PriceLevel>();
        if (type == DocumentType.Sale)
        {
            FDiscount.Width = 240;
            LblHeaderDiscount.Text = Lang.Doc_DiscountType;
            CmbHeaderDiscountKind.ItemsSource = new[]
            {
                new Choice<bool>(false, Lang.Doc_DiscountAmount),
                new Choice<bool>(true, Lang.Doc_DiscountPercent),
            };
            CmbHeaderDiscountKind.SelectedValue = false;
            CmbHeaderDiscountKind.Visibility = Visibility.Visible;
            FSaleBarcode.Visibility = Visibility.Visible;
            FNotes.Visibility = Visibility.Collapsed;
            TxtBarcode.Visibility = Visibility.Collapsed;
            EntryBarcodeColumn.Width = new GridLength(0);
            FEntryQuantity.Visibility = FEntryPrice.Visibility = FEntryDiscount.Visibility = FEntryTotal.Visibility = Visibility.Visible;
            CmbEntryDiscountKind.ItemsSource = new[]
            {
                new Choice<bool>(false, Lang.Doc_DiscountAmount),
                new Choice<bool>(true, Lang.Doc_DiscountPercent),
            };
            CmbEntryDiscountKind.SelectedValue = false;
        }
        if (UsesCompactLayout) PlaceCompactHeader();

        PageKeys.Attach(this, NewDocument, Save);
        InputBindings.Add(new KeyBinding(new RelayCommand(async () => await Post()), Key.F9, ModifierKeys.None));
        Loaded += async (_, _) =>
        {
            if (_initialized) return;
            _initialized = true;
            await LoadLookups();
            NewDocument();
            await LoadHelper();
            if (_pending is { } id) { _pending = null; await Load(id); }
            _ready = true;
            UpdateDirtyMark();
        };
    }

    private int? _pending;

    // ── setup ────────────────────────────────────────────────────

    private void BuildColumns()
    {
        var ltr = (Style)FindResource("Grid.Text.Ltr");
        if (_type == DocumentType.Sale)
            LinesGrid.Columns.Add(new DataGridTextColumn { Header = Lang.Col_Number, HeaderStyle = SaleHeaderStyle("receipt"),
                Binding = new Binding(nameof(LineVm.Sequence)),
                IsReadOnly = true, Width = new DataGridLength(86), ElementStyle = ltr });
        LinesGrid.Columns.Add(new DataGridTextColumn { Header = Lang.Lbl_ProductName,
            HeaderStyle = UsesCompactLayout ? SaleHeaderStyle("box") : null,
            Binding = new Binding(nameof(LineVm.ProductName)),
            IsReadOnly = true, Width = new DataGridLength(2, DataGridLengthUnitType.Star) });
        var unitCol = new DataGridComboBoxColumn
        {
            Header = Lang.Lbl_UnitName, DisplayMemberPath = "Name", SelectedValuePath = "Id",
            SelectedValueBinding = new Binding(nameof(LineVm.UnitId)) { UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged },
            Width = new DataGridLength(_type == DocumentType.Sale ? 92 : 110), ElementStyle = (Style)FindResource("Grid.ComboBox.UnitDisplay"),
            EditingElementStyle = (Style)FindResource("Grid.ComboBox"), IsReadOnly = IsReturn,
        };
        if (UsesCompactLayout) unitCol.HeaderStyle = SaleHeaderStyle("box");
        var itemsSource = new Style(typeof(ComboBox), unitCol.ElementStyle);
        itemsSource.Setters.Add(new Setter(ItemsControl.ItemsSourceProperty, new Binding(nameof(LineVm.Units))));
        unitCol.ElementStyle = itemsSource;
        var editSource = new Style(typeof(ComboBox), unitCol.EditingElementStyle);
        editSource.Setters.Add(new Setter(ItemsControl.ItemsSourceProperty, new Binding(nameof(LineVm.Units))));
        unitCol.EditingElementStyle = editSource;
        LinesGrid.Columns.Add(unitCol);
        LinesGrid.Columns.Add(Num(_type == DocumentType.StockAdjustment ? Lang.Doc_Difference : Lang.Doc_Quantity,
            nameof(LineVm.Quantity), _type == DocumentType.Sale ? 80 : 100, icon: UsesCompactLayout ? "box" : null));
        if (_type == DocumentType.Sale)
        {
            LinesGrid.Columns.Add(new DataGridTextColumn { Header = Lang.Lbl_Warehouse, HeaderStyle = SaleHeaderStyle("warehouse"),
                Binding = new Binding(nameof(LineVm.WarehouseName)),
                IsReadOnly = true, Width = new DataGridLength(100) });
            LinesGrid.Columns.Add(Num(Lang.Doc_PriceBeforeDiscount, nameof(LineVm.Price), 90, icon: "tag"));
            LinesGrid.Columns.Add(Num(Lang.Doc_UnitDiscount, nameof(LineVm.Discount), 80, icon: "tag"));
            LinesGrid.Columns.Add(new DataGridTextColumn { Header = Lang.Doc_SalePrice, HeaderStyle = SaleHeaderStyle("currency"),
                Binding = new Binding(nameof(LineVm.SalePriceText)),
                IsReadOnly = true, Width = new DataGridLength(90), ElementStyle = ltr });
            LinesGrid.Columns.Add(new DataGridTextColumn { Header = Lang.Doc_LineTotal, HeaderStyle = SaleHeaderStyle("currency"),
                Binding = new Binding(nameof(LineVm.NetText)),
                IsReadOnly = true, Width = new DataGridLength(100), ElementStyle = ltr });
        }
        else if (_type == DocumentType.SaleReturn)
        {
            LinesGrid.Columns.Add(Num(Lang.Doc_SalePrice, nameof(LineVm.Price), 105));
            LinesGrid.Columns.Add(new DataGridTextColumn { Header = Lang.Doc_LineTotal, Binding = new Binding(nameof(LineVm.NetText)),
                IsReadOnly = true, Width = new DataGridLength(100), ElementStyle = ltr });
            var expiryDisplay = new FrameworkElementFactory(typeof(TextBlock));
            expiryDisplay.SetBinding(TextBlock.TextProperty, new Binding(nameof(LineVm.Expiry)) { StringFormat = "yyyy/MM/dd" });
            var expiryEdit = new FrameworkElementFactory(typeof(DatePicker));
            expiryEdit.SetBinding(DatePicker.SelectedDateProperty, new Binding(nameof(LineVm.Expiry))
                { UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged });
            LinesGrid.Columns.Add(new DataGridTemplateColumn
            {
                Header = Lang.Lbl_ExpiryDate,
                Width = new DataGridLength(120),
                CellTemplate = new DataTemplate { VisualTree = expiryDisplay },
                CellEditingTemplate = new DataTemplate { VisualTree = expiryEdit },
            });
            LinesGrid.Columns.Add(new DataGridTextColumn { Header = Lang.Doc_BatchNo,
                Binding = new Binding(nameof(LineVm.BatchNo)) { UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged },
                Width = new DataGridLength(110), EditingElementStyle = (Style)FindResource("Grid.EditBox.Ltr"), ElementStyle = ltr });
            LinesGrid.Columns.Add(new DataGridTextColumn { Header = Lang.Lbl_Notes, Binding = new Binding(nameof(LineVm.Notes)),
                IsReadOnly = true, Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        }
        else if (_type is not (DocumentType.Transfer or DocumentType.Damage or DocumentType.StockOut or DocumentType.StockAdjustment))
        {
            var icons = UsesCompactLayout;
            LinesGrid.Columns.Add(Num(Lang.Lbl_Price, nameof(LineVm.Price), 110, IsReturn, icons ? "tag" : null));
            if (HasMoney && !IsReturn)
                LinesGrid.Columns.Add(Num(Lang.Doc_UnitDiscount, nameof(LineVm.Discount), 100, icon: icons ? "tag" : null));
            LinesGrid.Columns.Add(new DataGridTextColumn { Header = Lang.Doc_LineTotal, Binding = new Binding(nameof(LineVm.NetText)),
                HeaderStyle = icons ? SaleHeaderStyle("currency") : null,
                IsReadOnly = true, Width = new DataGridLength(120), ElementStyle = ltr });
        }
        if (_type is DocumentType.OpeningStock or DocumentType.Purchase or DocumentType.StockIn or DocumentType.StockAdjustment)
            LinesGrid.Columns.Add(new DataGridTextColumn { Header = Lang.Doc_BatchNo, Binding = new Binding(nameof(LineVm.BatchNo)) { UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged },
                HeaderStyle = UsesCompactLayout ? SaleHeaderStyle("layers") : null,
                Width = new DataGridLength(110), EditingElementStyle = (Style)FindResource("Grid.EditBox.Ltr"), ElementStyle = ltr });
        if (_type == DocumentType.SaleReturn)
            LinesGrid.Columns.Add(new DataGridCheckBoxColumn { Header = Lang.Doc_ToDamaged, Binding = new Binding(nameof(LineVm.ToDamaged)) { UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged },
                Width = new DataGridLength(70), ElementStyle = (Style)FindResource("Grid.CheckBox"), EditingElementStyle = (Style)FindResource("Grid.CheckBox") });
        var remove = new DataGridTemplateColumn
        {
            Width = new DataGridLength(UsesCompactLayout ? 32 : 44),
            IsReadOnly = true,
        };
        var factory = new FrameworkElementFactory(typeof(Button));
        factory.SetResourceReference(StyleProperty, "Btn.Icon");
        factory.SetValue(Ui.IconProperty, "trash");
        if (UsesCompactLayout)
        {
            factory.SetValue(FrameworkElement.WidthProperty, 24d);
            factory.SetValue(FrameworkElement.HeightProperty, 24d);
            factory.SetValue(FrameworkElement.MinWidthProperty, 24d);
        }
        factory.SetValue(ToolTipProperty, Lang.Btn_RemoveRow);
        factory.AddHandler(Button.ClickEvent, new RoutedEventHandler((s, _) =>
        {
            if (Editable && s is FrameworkElement { DataContext: LineVm vm }) _lines.Remove(vm);
        }));
        remove.CellTemplate = new DataTemplate { VisualTree = factory };
        LinesGrid.Columns.Add(remove);
    }

    /// <summary>Header fields of the compact layout, top row then (sale only) the barcode row.</summary>
    private UIElement[] CompactTopFields => _type == DocumentType.Sale
        ? [FAccount, CustomerDetails, FDate, FWarehouse, FLevel, FCurrency]
        : [FAccount, FDate, FWarehouse, FCurrency, FSource, FNotes, FNumber];

    /// <summary>
    /// Layout shared by sale and purchase invoices, each in its section colour: no page header (the number
    /// and dirty mark sit in the header fields), history panel behind the toggle, and the grouped footer.
    /// </summary>
    private void ApplyCompactLayout()
    {
        var (accent, subtle) = _type switch
        {
            DocumentType.Sale => ("Section.Sales", "Success.Subtle"),
            DocumentType.PurchaseReturn => ("Doc.Return", "Warning.Subtle"),
            _ => ("Section.Purchases", "Info.Subtle"),
        };
        PageRoot.Margin = new Thickness(12);
        PageHeader.Visibility = Visibility.Collapsed;
        BtnToggleHelper.Visibility = Visibility.Visible;
        HelperPanel.Visibility = Visibility.Collapsed;
        HelperGap.Width = HelperColumn.Width = new GridLength(0);
        AmountsFooterLayout.Visibility = Visibility.Collapsed;
        SaleFooterLayout.Visibility = Visibility.Visible;
        foreach (var field in new UIElement[] { FDiscount, FPaid, FRemaining, AmountsSummaryPanel })
            MoveToPanel(field, SaleFooterStats);
        foreach (var button in new UIElement[] { BtnSave, BtnNew, BtnDelete, BtnPrint })
            MoveToPanel(button, SaleFooterToolbar);
        foreach (var button in new UIElement[] { BtnPost, BtnPlan, BtnReverse, BtnConvert })
            MoveToPanel(button, SaleFooterPrimaryActions);
        EntryPanel.Padding = new Thickness(8);
        EntryPanel.Margin = new Thickness(0, 0, 0, 6);
        foreach (var panel in new[] { EntryPanel, LinesPanel, AmountsSummaryPanel })
        {
            panel.SetResourceReference(Border.BackgroundProperty, subtle);
            panel.SetResourceReference(Border.BorderBrushProperty, accent);
        }
        AmountsSummaryPanel.BorderThickness = new Thickness(1);
        EmptyLinesPlaceholder.Margin = new Thickness(0, 40, 0, 0);
        if (_type != DocumentType.Sale)
        {
            // Column-header and total icons are drawn in Section.Sales by their templates; within this page they
            // take the document's section colour instead (section colours are fixed, so a copy stays correct).
            if (TryFindResource(accent) is System.Windows.Media.Brush brush)
            {
                LinesGrid.Resources["Section.Sales"] = brush;
                AmountsSummaryPanel.Resources["Section.Sales"] = brush;
            }
        }
    }

    private void PlaceCompactHeader()
    {
        FNumber.Visibility = Visibility.Visible;
        GenericHeaderFields.Visibility = Visibility.Collapsed;
        SaleHeaderFields.Visibility = Visibility.Visible;
        foreach (var field in CompactTopFields)
        {
            GenericHeaderFields.Children.Remove(field);
            SaleHeaderTop.Children.Add(field);
        }
        if (_type == DocumentType.Sale)
        {
            var bottomFields = new UIElement[] { FSaleBarcode, FNumber };
            foreach (var field in bottomFields)
            {
                GenericHeaderFields.Children.Remove(field);
                SaleHeaderBottom.Children.Add(field);
            }
            ArrangeHeaderFields(SaleHeaderBottom, bottomFields, singleRow: true, minimumColumns: 6);
            FTarget.Visibility = FSource.Visibility = Visibility.Collapsed;
        }
        else SaleHeaderBottom.Visibility = Visibility.Collapsed;
        ArrangeCurrentHeader();
    }

    private Style SaleHeaderStyle(string icon)
    {
        var style = new Style(typeof(DataGridColumnHeader), (Style)FindResource(typeof(DataGridColumnHeader)));
        style.Setters.Add(new Setter(Ui.IconProperty, icon));
        return style;
    }

    private static void MoveToPanel(UIElement element, Panel destination)
    {
        if (element is not FrameworkElement { Parent: Panel parent })
            throw new InvalidOperationException("The sale footer element has no panel parent.");
        parent.Children.Remove(element);
        destination.Children.Add(element);
    }

    private DataGridTextColumn Num(string header, string path, double width, bool readOnly = false, string? icon = null) => new()
    {
        Header = header, Width = new DataGridLength(width), IsReadOnly = readOnly,
        HeaderStyle = icon is null ? null : SaleHeaderStyle(icon),
        Binding = new Binding(path) { UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged },
        EditingElementStyle = (Style)FindResource("Grid.EditBox.Ltr"), ElementStyle = (Style)FindResource("Grid.Text.Ltr"),
    };

    private static void ArrangeHeaderFields(
        Grid grid,
        IEnumerable<UIElement> fields,
        UIElement? wideField = null,
        bool singleRow = false,
        int? minimumColumns = null)
    {
        var visibleFields = fields.Where(field => field.Visibility != Visibility.Collapsed).ToList();
        var totalColumns = visibleFields.Sum(field => ReferenceEquals(field, wideField) ? 2 : 1);
        var columnsPerRow = singleRow
            ? Math.Max(totalColumns, minimumColumns ?? totalColumns)
            : Math.Min(5, Math.Max(2, (totalColumns + 1) / 2));
        grid.ColumnDefinitions.Clear();
        for (var i = 0; i < columnsPerRow; i++)
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var column = 0;
        var row = 0;
        foreach (var field in visibleFields)
        {
            var span = ReferenceEquals(field, wideField) ? 2 : 1;
            if (!singleRow && column + span > columnsPerRow)
            {
                row++;
                column = 0;
            }
            while (row >= grid.RowDefinitions.Count)
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRow(field, row);
            Grid.SetColumn(field, column);
            Grid.SetColumnSpan(field, span);
            column += span;
        }
    }

    private async Task LoadLookups()
    {
        var accounts = SD.Get<AccountDataServices>();
        AccountKind[] kinds = IsSaleSide ? [AccountKind.Customer]
            : _type is DocumentType.Purchase or DocumentType.PurchaseReturn ? [AccountKind.Supplier]
            : [AccountKind.Customer, AccountKind.Supplier, AccountKind.Expense];
        var all = await accounts.List(includeInactive: false);
        CmbAccount.ItemsSource = all.Where(a => kinds.Contains(a.Kind)).ToList();
        if (IsSaleSide)
            CustomerPicker.SetAccounts(CmbAccount.ItemsSource as IEnumerable<Account> ?? []);
        CmbCashBox.ItemsSource = all.Where(a => a.Kind == AccountKind.CashBox && (SD.User.CashBoxId is null || a.Id == SD.User.CashBoxId)).ToList();
        var whs = await SD.Get<WarehouseDataServices>().List(includeInactive: false, kind: WarehouseKind.Sellable);
        CmbWarehouse.ItemsSource = whs;
        CmbTarget.ItemsSource = whs;
    }

    private async Task LoadHelper()
    {
        var rows = await _docs.List(_type, search: TxtFind.Text, take: 200);
        var drafts = TabDrafts.IsChecked == true;
        LstDocs.ItemsSource = rows.Where(r => drafts ? r.Status == DocumentStatus.Draft : r.Status != DocumentStatus.Draft)
            .Select(r => new HelperRow(r.Id, r.Number is null ? Lang.Doc_DraftLabel : $"#{r.Number}",
                $"{r.Date:yyyy/MM/dd}  {r.AccountName}{(r.Status == DocumentStatus.Reversed ? "  · " + Lang.Doc_StatusReversed : "")}", r.Total))
            .ToList();
    }

    // ── new / load ───────────────────────────────────────────────

    private void NewDocument()
    {
        if (IsDirty && !DialogWindow.Confirm(Lang.Ask_DiscardChanges)) return;
        var warehouseId = _hasCreatedDocument ? CmbWarehouse.SelectedValue : null;
        var targetWarehouseId = _hasCreatedDocument ? CmbTarget.SelectedValue : null;
        var currency = _hasCreatedDocument ? CmbCurrency.SelectedValue : null;
        var priceLevel = _hasCreatedDocument ? CmbLevel.SelectedValue : null;
        var cashBoxId = _hasCreatedDocument ? CmbCashBox.SelectedValue : null;
        _loading = true;
        _doc = null;
        _postKey = null;
        _productSearchVersion++;
        _lines.Clear();
        _saleReturnSourceLines = [];
        _accountBalances = [];
        _saleEntryProduct = null;
        _saleEntryUnit = null;
        ResetSaleEntryUnit();
        ProductPicker.ClearSearch();
        ProductPicker.ClosePopup();
        DpDate.SelectedDate = DateTime.Today;
        TxtNotes.Text = TxtDiscount.Text = TxtPaid.Text = "";
        CmbCurrency.SelectedValue = currency ?? Currency.IQD;
        CmbLevel.SelectedValue = priceLevel ?? PriceLevel.Retail;
        if (_type == DocumentType.Sale) CmbHeaderDiscountKind.SelectedValue = false;
        CmbWarehouse.SelectedValue = warehouseId ?? (CmbWarehouse.ItemsSource as List<Warehouse>)?.FirstOrDefault(w => w.IsDefault)?.Id
                                     ?? (CmbWarehouse.ItemsSource as List<Warehouse>)?.FirstOrDefault()?.Id;
        CmbTarget.SelectedValue = targetWarehouseId;
        CmbSource.ItemsSource = null;
        CmbCashBox.SelectedValue = cashBoxId ?? ((CmbCashBox.ItemsSource as List<Account>)?.Count == 1
            ? (CmbCashBox.ItemsSource as List<Account>)?.FirstOrDefault()?.Id
            : null);
        var cashCustomer = (CmbAccount.ItemsSource as List<Account>)?.FirstOrDefault(a => a.SystemCode == SystemAccounts.CashCustomer);
        if (cashCustomer is not null) CmbAccount.SelectedValue = cashCustomer.Id; else CmbAccount.SelectedIndex = -1;
        if (IsSaleSide) CustomerPicker.SetSearchText(cashCustomer?.Name ?? "");
        if (IsSaleSide
            && CmbAccount.SelectedItem is Account { DefaultPriceLevel: { } defaultLevel })
        {
            if (!_hasCreatedDocument) CmbLevel.SelectedValue = defaultLevel;
        }
        _customerDetailsDirty = false;
        UpdateCustomerDetails(reset: true);
        _loading = false;
        _hasCreatedDocument = true;
        ApplyState();
        _documentDirty = false;
        UpdateDirtyMark();
        UpdateTitle();
        UpdateTotals();
        if (_type == DocumentType.Sale) TxtSaleBarcode.Focus();
        else if (_cashier) TxtBarcode.Focus();
        else if (IsSaleSide) CustomerPicker.FocusInput();
        else CmbAccount.Focus();
    }

    /// <summary>Opens an existing document (from the helper list or another screen).</summary>
    public async Task Load(int id)
    {
        if (!_initialized) { _pending = id; return; } // opened from another screen before this one finished loading
        var d = await _docs.Get(id);
        if (d is null || d.Type != _type) return;
        _loading = true;
        _doc = d;
        _postKey = null;
        _saleEntryProduct = null;
        _saleEntryUnit = null;
        ResetSaleEntryUnit();
        DpDate.SelectedDate = d.Date.ToDateTime(TimeOnly.MinValue);
        CmbAccount.SelectedValue = d.AccountId;
        if (IsSaleSide) CustomerPicker.SetSearchText(d.CustomerName ?? d.Account?.Name ?? "");
        UpdateCustomerDetails(reset: true);
        if (IsSaleSide && d.CustomerPhone is not null)
            TxtCustomerPhone.Text = d.CustomerPhone;
        if (IsReturn) await FillSources();
        CmbSource.SelectedValue = d.SourceDocumentId;
        if (_type == DocumentType.SaleReturn && d.SourceDocumentId is int sourceId)
            await LoadSaleReturnSource(sourceId);
        if (_type == DocumentType.SaleReturn && d.AccountId is int accountId)
            _accountBalances = await _docs.AccountBalances(accountId);
        CmbWarehouse.SelectedValue = d.WarehouseId;
        CmbTarget.SelectedValue = d.TargetWarehouseId;
        CmbCurrency.SelectedValue = d.Currency;
        CmbLevel.SelectedValue = d.PriceLevel ?? PriceLevel.Retail;
        if (_type == DocumentType.Sale) CmbHeaderDiscountKind.SelectedValue = false;
        CmbCashBox.SelectedValue = d.CashBoxId;
        TxtNotes.Text = d.Notes ?? "";
        TxtDiscount.Text = d.HeaderDiscount == 0 ? "" : AppCulture.FormatInput(d.HeaderDiscount);
        TxtPaid.Text = d.Paid == 0 ? "" : AppCulture.FormatInput(d.Paid);
        _lines.Clear();
        foreach (var l in d.Lines)
        {
            var units = (await _products.Get(l.ProductId))?.Units ?? [];
            _lines.Add(new LineVm
            {
                ProductId = l.ProductId, ProductName = l.Product?.Name ?? "",
                WarehouseName = (CmbWarehouse.SelectedItem as Warehouse)?.Name ?? "",
                Units = units, UnitId = l.UnitId, TrackBatches = l.Product?.TrackBatches == true, Notes = l.Product?.Notes,
                SourceLineId = l.SourceLineId, Quantity = AppCulture.FormatInput(l.Quantity), Price = AppCulture.FormatInput(l.Price),
                Discount = AppCulture.FormatInput(l.LineDiscount), BatchNo = l.BatchNo,
                Expiry = l.ExpiryDate?.ToDateTime(TimeOnly.MinValue), ToDamaged = l.ToDamaged,
                MaxQuantity = _type == DocumentType.PurchaseReturn ? l.Quantity : null,
            });
        }
        _loading = false;
        ApplyState();
        _documentDirty = false;
        UpdateDirtyMark();
        UpdateTitle();
        UpdateTotals();
    }

    private void ApplyState()
    {
        var editable = Editable;
        foreach (var c in new Control[] { CmbAccount, CmbWarehouse, CmbTarget, CmbSource, CmbCurrency, CmbLevel,
                     CmbHeaderDiscountKind, DpDate, TxtNotes, TxtDiscount, TxtPaid, CmbCashBox, TxtSaleBarcode })
            c.IsEnabled = editable;
        CustomerPicker.IsEnabled = editable;
        ProductPicker.IsEnabled = editable;
        BtnAddCustomer.IsEnabled = editable;
        TxtPaid.IsReadOnly = IsCashCustomer;
        UpdateCustomerDetails();
        LinesGrid.IsReadOnly = !editable;
        EntryBar.IsEnabled = editable;
        BtnPost.IsEnabled = editable;
        BtnSave.IsEnabled = editable;
        BtnDelete.Visibility = editable && _doc is not null ? Visibility.Visible : Visibility.Collapsed;
        if (UsesCompactLayout)
            BtnReverse.Visibility = _doc?.Status == DocumentStatus.Posted && _doc.ReversalOfId is null
                ? Visibility.Visible : Visibility.Collapsed;
        BtnReverse.IsEnabled = _doc?.Status == DocumentStatus.Posted && _doc.ReversalOfId is null && _type != DocumentType.Quotation;
        BtnConvert.IsEnabled = _doc?.Status == DocumentStatus.Posted;
        UpdatePlanButton();
        BtnPrint.IsEnabled = _doc?.Status is DocumentStatus.Posted or DocumentStatus.Reversed;
        TxtNumber.Text = _doc?.Number is null ? "" : $"#{_doc.Number}";
        var (text, fg, bg) = _doc?.Status switch
        {
            DocumentStatus.Posted => (Lang.Doc_StatusPosted, "Success", "Success.Subtle"),
            DocumentStatus.Reversed => (Lang.Doc_StatusReversed, "Danger", "Danger.Subtle"),
            _ => (_doc is null ? Lang.Doc_StatusNew : Lang.Doc_StatusDraft, "Text.Secondary", "Surface.Hover"),
        };
        TxtStatus.Text = text;
        TxtNumberValue.Text = _doc?.Number?.ToString() ?? "";
        TxtStatus.SetResourceReference(TextBlock.ForegroundProperty, fg);
        StatusPill.SetResourceReference(Border.BackgroundProperty, bg);
    }

    private void Touch()
    {
        if (_loading) return;
        _documentDirty = true;
        UpdateDirtyMark();
    }

    private void UpdateDirtyMark()
    {
        var visibility = IsDirty ? Visibility.Visible : Visibility.Collapsed;
        TxtDirtyMark.Visibility = UsesCompactLayout ? Visibility.Collapsed : visibility;
        TxtSaleDirtyMark.Visibility = UsesCompactLayout ? visibility : Visibility.Collapsed;
    }

    private void UpdateTitle()
    {
        var title = _cashier ? Lang.Nav_Cashier : EnumText.For(_type);
        if (_type == DocumentType.Sale && CmbAccount.SelectedItem is Account customer)
            title = $"{title} / {customer.Name}";
        TxtTitle.Text = title;
        SD.Main?.SetTabTitle(this, title);
    }

    private void ToggleHelper_Click(object sender, RoutedEventArgs e)
    {
        var show = HelperPanel.Visibility != Visibility.Visible;
        HelperPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        HelperGap.Width = show ? new GridLength(16) : new GridLength(0);
        HelperColumn.Width = show ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        Ui.SetIcon(BtnToggleHelper, show ? "chevrons-right" : "chevrons-left");
    }

    // ── entry ────────────────────────────────────────────────────

    private async void Barcode_KeyDown(object sender, KeyEventArgs e)
    {
        var barcodeBox = sender as TextBox ?? TxtBarcode;
        if (e.Key != Key.Enter || string.IsNullOrWhiteSpace(barcodeBox.Text)) return;
        e.Handled = true;
        var hit = await _products.FindByBarcode(barcodeBox.Text);
        if (hit is null)
        {
            SD.Notify(string.Format(Lang.Err_BarcodeNotFound, barcodeBox.Text.Trim()), NotifyKind.Error);
            barcodeBox.SelectAll();
            return;
        }
        if (_type == DocumentType.SaleReturn)
            await AddSaleReturnProduct(hit.ProductId, hit.UnitId, 1);
        else
            await AddProduct(hit.ProductId, hit.UnitId);
        barcodeBox.Clear();
        barcodeBox.Focus();
    }

    private async void ProductPicker_SearchTextChanged(object? sender, EventArgs e)
    {
        if (_loading || _updatingSaleEntry) return;
        var text = ProductPicker.SearchText.Trim();
        if (_type is DocumentType.Sale or DocumentType.SaleReturn
            && _saleEntryProduct is not null && text != _saleEntryProduct.Name)
        {
            _saleEntryProduct = null;
            _saleEntryUnit = null;
            ResetSaleEntryUnit();
            UpdateDirtyMark();
            UpdateSaleEntryTotal();
        }
        var version = ++_productSearchVersion;
        if (text.Length == 0)
        {
            ProductPicker.ClosePopup();
            return;
        }
        var rows = await _products.SearchSaleReturnItems(text, CmbWarehouse.SelectedValue as int?,
            (Currency)(CmbCurrency.SelectedValue ?? Currency.IQD), (PriceLevel)(CmbLevel.SelectedValue ?? PriceLevel.Retail));
        if (version != _productSearchVersion || text != ProductPicker.SearchText.Trim()) return;
        ProductPicker.SetResults(rows);
    }

    private async void ProductPicker_ProductChosen(SaleReturnItemRow row)
    {
        if (_type is DocumentType.Sale or DocumentType.SaleReturn)
        {
            PrepareSaleProduct(row.Product);
            return;
        }
        ProductPicker.ClearSearch();
        await AddProduct(row.Product.Id, null);
        if (_lines.LastOrDefault(line => line.ProductId == row.Product.Id) is { } line)
            FocusQuantity(line);
    }

    private void PrepareSaleProduct(Product product)
    {
        var unit = product.Units.FirstOrDefault(u => u.IsActive && u.IsBase)
            ?? product.Units.First(u => u.IsBase);
        var currency = (Currency)(CmbCurrency.SelectedValue ?? Currency.IQD);
        var level = (PriceLevel)(CmbLevel.SelectedValue ?? PriceLevel.Retail);
        var listed = unit.Prices.FirstOrDefault(x => x.PriceKind == ProductPriceKind.Sale
            && x.PriceLevel == level && x.Currency == currency)?.Value ?? 0;
        _saleEntryProduct = product;
        _saleEntryUnit = unit;
        _updatingSaleEntry = true;
        ProductPicker.SetSearchText(product.Name);
        if (product.Kind == ProductKind.Packaged)
        {
            CmbEntryUnit.ItemsSource = product.Units.Where(u => u.IsActive).ToList();
            CmbEntryUnit.SelectedValue = unit.Id;
            FEntryUnit.Visibility = Visibility.Visible;
        }
        else
        {
            ResetSaleEntryUnit();
        }
        TxtEntryQuantity.Text = "1";
        TxtEntryPrice.Text = AppCulture.FormatInput(listed);
        TxtEntryDiscount.Text = "0";
        CmbEntryDiscountKind.SelectedValue = _type == DocumentType.SaleReturn;
        _updatingSaleEntry = false;
        UpdateSaleEntryTotal();
        UpdateDirtyMark();
        TxtEntryQuantity.Focus();
        TxtEntryQuantity.SelectAll();
    }

    private void SaleEntryUnit_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_updatingSaleEntry || _saleEntryProduct is null || CmbEntryUnit.SelectedValue is not int id) return;
        var unit = _saleEntryProduct.Units.FirstOrDefault(u => u.Id == id && u.IsActive);
        if (unit is null) return;
        _saleEntryUnit = unit;
        _updatingSaleEntry = true;
        TxtEntryPrice.Text = AppCulture.FormatInput(ListedPrice(unit));
        _updatingSaleEntry = false;
        UpdateSaleEntryTotal();
        UpdateDirtyMark();
    }

    private void ResetSaleEntryUnit()
    {
        CmbEntryUnit.ItemsSource = null;
        CmbEntryUnit.SelectedIndex = -1;
        FEntryUnit.Visibility = Visibility.Collapsed;
    }

    private void SaleEntry_Changed(object sender, RoutedEventArgs e)
    {
        if (_updatingSaleEntry || TxtEntryTotal is null) return;
        UpdateSaleEntryTotal();
        UpdateDirtyMark();
    }

    private void SaleEntry_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        CommitSaleEntry();
    }

    private void UpdateSaleEntryTotal()
    {
        if (_saleEntryProduct is null || !AppCulture.TryParseInput(TxtEntryQuantity.Text, out var quantity)
            || !AppCulture.TryParseInput(TxtEntryPrice.Text, out var price)
            || !AppCulture.TryParseInput(TxtEntryDiscount.Text, out var discount))
        {
            TxtEntryTotal.Text = "";
            return;
        }
        var amountDiscount = CmbEntryDiscountKind.SelectedValue is true ? price * discount / 100 : discount;
        TxtEntryTotal.Text = AppCulture.FormatMoney(Calc.LineGross(quantity, price, amountDiscount),
            (Currency)(CmbCurrency.SelectedValue ?? Currency.IQD));
    }

    private async void CommitSaleEntry()
    {
        if (_saleEntryProduct is null || _saleEntryUnit is null) return;
        if (!AppCulture.TryParseInput(TxtEntryQuantity.Text, out var quantity) || quantity <= 0
            || !AppCulture.TryParseInput(TxtEntryPrice.Text, out var price) || price < 0
            || !AppCulture.TryParseInput(TxtEntryDiscount.Text, out var discount) || discount < 0)
        {
            SD.Notify(Lang.Err_NumberFormat, NotifyKind.Error);
            return;
        }
        var percent = CmbEntryDiscountKind.SelectedValue is true;
        var unitDiscount = percent ? price * discount / 100 : discount;
        if (unitDiscount > price)
        {
            SD.Notify(Lang.Err_DiscountExceedsPrice, NotifyKind.Error);
            return;
        }
        if (_type == DocumentType.SaleReturn)
            await WarnIfNeverPurchased(_saleEntryProduct);
        var source = _type == DocumentType.SaleReturn
            ? _saleReturnSourceLines.FirstOrDefault(l => l.ProductId == _saleEntryProduct.Id && l.UnitId == _saleEntryUnit.Id)
            : null;
        _lines.Add(new LineVm
        {
            ProductId = _saleEntryProduct.Id,
            ProductName = _saleEntryProduct.Name,
            WarehouseName = (CmbWarehouse.SelectedItem as Warehouse)?.Name ?? "",
            Units = _saleEntryProduct.Units.Where(u => u.IsActive).ToList(),
            UnitId = _saleEntryUnit.Id,
            TrackBatches = _saleEntryProduct.TrackBatches,
            Notes = _saleEntryProduct.Notes,
            SourceLineId = source?.Id,
            BatchNo = source?.BatchNo,
            Expiry = source?.ExpiryDate?.ToDateTime(TimeOnly.MinValue),
            Quantity = AppCulture.FormatInput(quantity),
            Price = AppCulture.FormatInput(price),
            Discount = AppCulture.FormatInput(unitDiscount),
        });
        if (_type == DocumentType.SaleReturn) WarnSourceQuantityExceeded(_lines[^1]);
        LinesGrid.ScrollIntoView(_lines[^1]);
        _saleEntryProduct = null;
        _saleEntryUnit = null;
        _updatingSaleEntry = true;
        ResetSaleEntryUnit();
        ProductPicker.ClearSearch();
        TxtEntryQuantity.Text = "1";
        TxtEntryPrice.Clear();
        TxtEntryDiscount.Text = "0";
        _updatingSaleEntry = false;
        UpdateSaleEntryTotal();
        UpdateDirtyMark();
        ProductPicker.FocusSearch();
    }

    /// <summary>Adds a product (or one more of the same packaging) with its listed price for the level and currency.</summary>
    private async Task AddProduct(int productId, int? unitId)
    {
        var p = await _products.Get(productId);
        if (p is null) return;
        var unit = p.Units.FirstOrDefault(u => u.Id == unitId) ?? p.Units.First(u => u.IsBase);
        var existing = _lines.FirstOrDefault(l => l.ProductId == p.Id && l.UnitId == unit.Id && l.SourceLineId is null);
        if (existing is not null && AppCulture.TryParseInput(existing.Quantity, out var q))
        {
            existing.Quantity = AppCulture.FormatInput(q + 1);
            Touch();
            UpdateTotals();
            return;
        }
        var currency = (Currency)(CmbCurrency.SelectedValue ?? Currency.IQD);
        var level = (PriceLevel)(CmbLevel.SelectedValue ?? PriceLevel.Retail);
        var listed = IsSaleSide
            ? unit.Prices.FirstOrDefault(x => x.PriceKind == ProductPriceKind.Sale
                && x.PriceLevel == level && x.Currency == currency)?.Value ?? 0
            : _type == DocumentType.Purchase
                ? unit.Prices.FirstOrDefault(x => x.PriceKind == ProductPriceKind.Purchase && x.Currency == currency)?.Value ?? 0
                : 0;
        _lines.Add(new LineVm
        {
            ProductId = p.Id, ProductName = p.Name, WarehouseName = CmbWarehouse.Text,
            Units = p.Units.Where(u => u.IsActive).ToList(), UnitId = unit.Id,
            TrackBatches = p.TrackBatches, Price = AppCulture.FormatInput(listed),
        });
        LinesGrid.ScrollIntoView(_lines[^1]);
    }

    private void FocusQuantity(LineVm line)
    {
        var header = _type == DocumentType.StockAdjustment ? Lang.Doc_Difference : Lang.Doc_Quantity;
        var column = LinesGrid.Columns.FirstOrDefault(c => string.Equals(c.Header?.ToString(), header, StringComparison.Ordinal));
        if (column is null) return;
        Dispatcher.BeginInvoke(() =>
        {
            LinesGrid.SelectedItem = line;
            LinesGrid.CurrentCell = new DataGridCellInfo(line, column);
            LinesGrid.ScrollIntoView(line, column);
            LinesGrid.Focus();
            LinesGrid.BeginEdit();
        });
    }

    private async Task AddSaleReturnProduct(int productId, int unitId, decimal quantity)
    {
        var product = await _products.Get(productId);
        if (product is null) return;
        var unit = product.Units.FirstOrDefault(u => u.Id == unitId && u.IsActive)
            ?? product.Units.First(u => u.IsBase);
        await WarnIfNeverPurchased(product);
        var source = _saleReturnSourceLines.FirstOrDefault(l => l.ProductId == product.Id && l.UnitId == unit.Id);
        var existing = !product.TrackBatches
            ? _lines.FirstOrDefault(l => l.ProductId == product.Id && l.UnitId == unit.Id && l.SourceLineId == source?.Id)
            : null;
        if (existing is not null && AppCulture.TryParseInput(existing.Quantity, out var currentQuantity))
        {
            existing.Quantity = AppCulture.FormatInput(currentQuantity + quantity);
            WarnSourceQuantityExceeded(existing);
            Touch();
            UpdateTotals();
            return;
        }
        _lines.Add(new LineVm
        {
            ProductId = product.Id,
            ProductName = product.Name,
            WarehouseName = (CmbWarehouse.SelectedItem as Warehouse)?.Name ?? "",
            Units = product.Units.Where(u => u.IsActive).ToList(),
            UnitId = unit.Id,
            TrackBatches = product.TrackBatches,
            Notes = product.Notes,
            SourceLineId = source?.Id,
            BatchNo = source?.BatchNo,
            Expiry = source?.ExpiryDate?.ToDateTime(TimeOnly.MinValue),
            Quantity = AppCulture.FormatInput(quantity),
            Price = AppCulture.FormatInput(ListedPrice(unit)),
        });
        WarnSourceQuantityExceeded(_lines[^1]);
        LinesGrid.ScrollIntoView(_lines[^1]);
    }

    private async Task WarnIfNeverPurchased(Product product)
    {
        if (IsCashCustomer || CmbAccount.SelectedItem is not Account customer || customer.Kind != AccountKind.Customer
            || await _docs.CustomerBoughtProduct(customer.Id, product.Id))
            return;
        SD.Notify(string.Format(Lang.Warn_ReturnNeverPurchased, product.Name, customer.Name), NotifyKind.Info);
    }

    private void WarnSourceQuantityExceeded(LineVm line)
    {
        if (_type != DocumentType.SaleReturn || CmbSource.SelectedValue is not int || _saleReturnSourceLines.Count == 0)
            return;
        var sourceQuantity = _saleReturnSourceLines.Where(l => l.ProductId == line.ProductId).Sum(l => l.BaseQuantity);
        var returnedQuantity = _lines.Where(l => l.ProductId == line.ProductId)
            .Sum(l => AppCulture.TryParseInput(l.Quantity, out var quantity)
                ? quantity * (l.Units.FirstOrDefault(u => u.Id == l.UnitId)?.Factor ?? 1)
                : 0);
        if (sourceQuantity > 0 && returnedQuantity > sourceQuantity)
            SD.Notify(string.Format(Lang.Warn_ReturnExceedsInvoice, line.ProductName,
                AppCulture.FormatInput(returnedQuantity), AppCulture.FormatInput(sourceQuantity)), NotifyKind.Info);
    }

    private void CustomerPicker_SearchTextChanged(object? sender, EventArgs e)
    {
        if (_loading) return;
        Touch();
        if (CmbAccount.SelectedItem is not Account selected
            || string.Equals(CustomerPicker.SearchText.Trim(), selected.Name, StringComparison.Ordinal)
            || IsCashCustomer)
            return;

        var cashCustomer = (CmbAccount.ItemsSource as IEnumerable<Account>)?
            .FirstOrDefault(account => account.SystemCode == SystemAccounts.CashCustomer);
        if (cashCustomer is null) return;
        _updatingAccountFromSearch = true;
        CmbAccount.SelectedValue = cashCustomer.Id;
        _updatingAccountFromSearch = false;
    }

    private void CustomerPicker_AccountChosen(Account account)
    {
        if (account.Kind == AccountKind.Customer && account.IsActive)
            CmbAccount.SelectedValue = account.Id;
    }

    private async void Account_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (IsSaleSide && !_updatingAccountFromSearch && CmbAccount.SelectedItem is Account selected)
            CustomerPicker.SetSearchText(selected.Name);
        Touch();
        UpdateTitle();
        UpdateCustomerDetails(reset: true);
        TxtPaid.IsReadOnly = IsCashCustomer;
        var accountId = CmbAccount.SelectedValue as int?;
        if (_loading) return;
        if (IsReturn) await FillSources();
        if (_type == DocumentType.SaleReturn)
        {
            if (accountId is int id)
            {
                var balances = await _docs.AccountBalances(id);
                if ((CmbAccount.SelectedValue as int?) == id) _accountBalances = balances;
            }
            else _accountBalances = [];
        }
        // A customer's default price level applies to new sales.
        if (CmbAccount.SelectedItem is Account { DefaultPriceLevel: { } lvl }
            && _type is DocumentType.Sale or DocumentType.SaleReturn or DocumentType.Quotation)
            CmbLevel.SelectedValue = lvl;
        UpdateTotals();
    }

    private void Warehouse_Changed(object sender, SelectionChangedEventArgs e)
    {
        var warehouse = CmbWarehouse.SelectedItem as Warehouse;
        foreach (var line in _lines) line.WarehouseName = warehouse?.Name ?? "";
        Touch();
    }

    private void UpdateCustomerDetails(bool reset = false)
    {
        var customer = CmbAccount.SelectedItem as Account;
        var isCashCustomer = customer?.SystemCode == SystemAccounts.CashCustomer;
        if (!IsSaleSide || customer is null || customer.Kind != AccountKind.Customer
            || customer.IsSystem && !isCashCustomer)
        {
            CustomerDetails.Visibility = Visibility.Collapsed;
            if (reset)
            {
                _customerDetailsDirty = false;
                _updatingCustomerDetails = true;
                TxtCustomerPhone.Clear();
                TxtCustomerAddress.Clear();
                _updatingCustomerDetails = false;
                UpdateDirtyMark();
            }
            BtnSaveCustomerDetails.Visibility = Visibility.Collapsed;
            ArrangeCurrentHeader();
            return;
        }

        FAddress.Visibility = isCashCustomer || _type == DocumentType.Sale ? Visibility.Collapsed : Visibility.Visible;
        Grid.SetColumn(FPhone, isCashCustomer || _type == DocumentType.Sale ? 0 : 1);
        Grid.SetColumnSpan(FPhone, isCashCustomer || _type == DocumentType.Sale ? 2 : 1);
        if (reset || !_customerDetailsDirty)
        {
            _customerDetailsDirty = false;
            _updatingCustomerDetails = true;
            TxtCustomerPhone.Text = _doc?.AccountId == customer.Id
                ? _doc.CustomerPhone ?? (isCashCustomer ? "" : customer.Phone ?? "")
                : isCashCustomer ? "" : customer.Phone ?? "";
            TxtCustomerAddress.Text = isCashCustomer ? "" : customer.Address ?? "";
            _updatingCustomerDetails = false;
            UpdateDirtyMark();
        }

        var canManage = SD.User.Has(Permissions.AccountsManage);
        TxtCustomerPhone.IsReadOnly = !Editable || !isCashCustomer && !canManage;
        TxtCustomerAddress.IsReadOnly = !Editable || !canManage;
        BtnSaveCustomerDetails.Visibility = canManage && !isCashCustomer ? Visibility.Visible : Visibility.Collapsed;
        BtnSaveCustomerDetails.IsEnabled = canManage && !isCashCustomer && Editable && _customerDetailsDirty;
        CustomerDetails.Visibility = Visibility.Visible;
        ArrangeCurrentHeader();
    }

    private void ArrangeCurrentHeader()
    {
        if (UsesCompactLayout)
            ArrangeHeaderFields(SaleHeaderTop, CompactTopFields, wideField: FAccount, singleRow: true);
        else
            ArrangeHeaderFields(GenericHeaderFields, GenericHeaderFields.Children.OfType<UIElement>(), CustomerDetails);
    }

    private void CustomerDetails_Changed(object sender, TextChangedEventArgs e)
    {
        if (_updatingCustomerDetails || _loading) return;
        _customerDetailsDirty = true;
        UpdateDirtyMark();
        BtnSaveCustomerDetails.IsEnabled = SD.User.Has(Permissions.AccountsManage) && Editable;
    }

    private async void SaveCustomerDetails_Click(object sender, RoutedEventArgs e)
    {
        var customer = CmbAccount.SelectedItem as Account;
        if (!Editable || !SD.User.Has(Permissions.AccountsManage)
            || customer is null || customer.Kind != AccountKind.Customer || customer.IsSystem)
            return;

        var address = FAddress.Visibility == Visibility.Visible ? TxtCustomerAddress.Text : customer.Address;
        var result = await SD.Get<AccountDataServices>().Save(new Account
        {
            Id = customer.Id,
            Name = customer.Name,
            Kind = customer.Kind,
            Phone = TxtCustomerPhone.Text,
            Address = address,
            Notes = customer.Notes,
            DefaultPriceLevel = customer.DefaultPriceLevel,
            IsActive = customer.IsActive,
        });
        if (!SD.Report(result, Lang.Msg_Saved)) return;

        customer.Phone = string.IsNullOrWhiteSpace(TxtCustomerPhone.Text) ? null : TxtCustomerPhone.Text.Trim();
        if (FAddress.Visibility == Visibility.Visible)
            customer.Address = string.IsNullOrWhiteSpace(TxtCustomerAddress.Text) ? null : TxtCustomerAddress.Text.Trim();
        CustomerPicker.SetAccounts(CmbAccount.ItemsSource as IEnumerable<Account> ?? []);
        UpdateCustomerDetails(reset: true);
        UpdateDirtyMark();
    }

    private async void AddCustomer_Click(object sender, RoutedEventArgs e)
    {
        if (_type != DocumentType.Sale || !Editable || !SD.User.Has(Permissions.AccountsManage)) return;
        if (_customerDetailsDirty)
        {
            if (!DialogWindow.Confirm(Lang.Ask_DiscardCustomerDetails)) return;
            UpdateCustomerDetails(reset: true);
        }

        var dlg = new CustomerQuickAddWindow { Owner = Window.GetWindow(this) };
        if (dlg.ShowDialog() != true) return;

        var accounts = SD.Get<AccountDataServices>();
        var result = await accounts.Save(new Account
        {
            Name = dlg.CustomerName,
            Phone = dlg.CustomerPhone,
            Address = dlg.CustomerAddress,
            Kind = AccountKind.Customer,
        });
        if (!SD.Report(result)) return;

        var customers = await accounts.List(AccountKind.Customer, includeInactive: false);
        CmbAccount.ItemsSource = customers;
        CustomerPicker.SetAccounts(customers);
        CmbAccount.SelectedValue = result.Value;
    }

    private async Task FillSources()
    {
        if (CmbAccount.SelectedValue is not int acc) { CmbSource.ItemsSource = null; return; }
        var sourceType = _type == DocumentType.SaleReturn ? DocumentType.Sale : DocumentType.Purchase;
        var rows = await _docs.List(sourceType, accountId: acc, take: 300, includeDrafts: false);
        if (CmbAccount.SelectedValue is not int currentAccount || currentAccount != acc) return;
        CmbSource.ItemsSource = rows.Where(r => r.Status == DocumentStatus.Posted)
            .Select(r => new Choice<int?>(r.Id, $"#{r.Number}  {r.Date:yyyy/MM/dd}  {r.Total:#,0.##}")).ToList();
    }

    private async void Source_Changed(object sender, SelectionChangedEventArgs e)
    {
        Touch();
        if (_loading) return;
        _lines.Clear();
        _saleReturnSourceLines = [];
        ProductPicker.ClearSearch();
        ProductPicker.IsEnabled = Editable;
        if (CmbSource.SelectedValue is not int id) return;
        if (_type == DocumentType.SaleReturn)
        {
            ProductPicker.IsEnabled = false;
            await LoadSaleReturnSource(id);
            if (CmbSource.SelectedValue is int currentId && currentId == id)
                ProductPicker.IsEnabled = Editable;
            return;
        }
        var src = await _docs.Get(id);
        if (src is null || CmbSource.SelectedValue is not int selectedId || selectedId != id) return;
        foreach (var l in src.Lines)
        {
            var units = (await _products.Get(l.ProductId))?.Units ?? [];
            _lines.Add(new LineVm
            {
                ProductId = l.ProductId, ProductName = l.Product?.Name ?? "", Units = units, UnitId = l.UnitId, SourceLineId = l.Id,
                Quantity = "0", Price = l.Quantity == 0 ? "0" : AppCulture.FormatInput(Math.Round(l.NetAmount / l.Quantity, 4)), MaxQuantity = l.Quantity,
            });
        }
        CmbCurrency.SelectedValue = src.Currency;
    }

    private async Task LoadSaleReturnSource(int sourceId)
    {
        var source = await _docs.Get(sourceId);
        if (source is null || CmbSource.SelectedValue is not int selectedId || selectedId != sourceId) return;
        if (CmbSource.SelectedValue is int currentId && currentId == sourceId)
            _saleReturnSourceLines = source.Lines;
    }

    private void Pricing_Changed(object sender, SelectionChangedEventArgs e)
    {
        Touch();
        if (_type is DocumentType.Sale or DocumentType.SaleReturn)
        {
            if (_type == DocumentType.Sale)
            {
                var selectedCurrency = (Currency)(CmbCurrency.SelectedValue ?? Currency.IQD);
                var selectedLevel = (PriceLevel)(CmbLevel.SelectedValue ?? PriceLevel.Retail);
                foreach (var line in _lines)
                {
                    var unit = line.Units.FirstOrDefault(u => u.Id == line.UnitId);
                    var listed = unit?.Prices.FirstOrDefault(x => x.PriceKind == ProductPriceKind.Sale
                        && x.PriceLevel == selectedLevel && x.Currency == selectedCurrency)?.Value ?? 0;
                    line.Price = AppCulture.FormatInput(listed);
                }
            }
        }
        if (_type is not (DocumentType.Sale or DocumentType.SaleReturn))
        {
            UpdateTotals();
            return;
        }
        if (_saleEntryProduct is null || _saleEntryUnit is null)
        {
            UpdateTotals();
            return;
        }
        var currency = (Currency)(CmbCurrency.SelectedValue ?? Currency.IQD);
        var level = (PriceLevel)(CmbLevel.SelectedValue ?? PriceLevel.Retail);
        var price = _saleEntryUnit.Prices.FirstOrDefault(x => x.PriceKind == ProductPriceKind.Sale
            && x.PriceLevel == level && x.Currency == currency)?.Value ?? 0;
        _updatingSaleEntry = true;
        TxtEntryPrice.Text = AppCulture.FormatInput(price);
        _updatingSaleEntry = false;
        UpdateSaleEntryTotal();
        UpdateTotals();
    }

    private decimal ListedPrice(ProductUnit? unit)
    {
        if (unit is null) return 0;
        var currency = (Currency)(CmbCurrency.SelectedValue ?? Currency.IQD);
        if (_type == DocumentType.Purchase)
            return unit.Prices.FirstOrDefault(x => x.PriceKind == ProductPriceKind.Purchase && x.Currency == currency)?.Value ?? 0;
        var level = (PriceLevel)(CmbLevel.SelectedValue ?? PriceLevel.Retail);
        return unit.Prices.FirstOrDefault(x => x.PriceKind == ProductPriceKind.Sale
            && x.PriceLevel == level && x.Currency == currency)?.Value ?? 0;
    }

    private void HeaderDiscountKind_Changed(object sender, SelectionChangedEventArgs e)
    {
        Touch();
        UpdateTotals();
    }
    private void Amounts_Changed(object sender, TextChangedEventArgs e)
    {
        if (_updatingPaid) return;
        Touch();
        UpdateTotals();
    }

    private decimal HeaderDiscountAmount(decimal gross, decimal entered)
    {
        return _type == DocumentType.Sale && CmbHeaderDiscountKind.SelectedValue is true
            ? Math.Round(gross * entered / 100, 4)
            : entered;
    }

    private void UpdateTotals()
    {
        var total = _lines.Sum(l => l.Gross);
        AppCulture.TryParseInput(TxtDiscount.Text, out var discountInput);
        var discount = HeaderDiscountAmount(total, discountInput);
        var net = IsReturn ? _lines.Sum(l => l.Gross) : total - discount;
        if ((_type is DocumentType.Sale or DocumentType.SaleReturn) && IsCashCustomer && !_updatingPaid)
        {
            _updatingPaid = true;
            TxtPaid.Text = AppCulture.FormatInput(net);
            _updatingPaid = false;
        }
        AppCulture.TryParseInput(TxtPaid.Text, out var paid);
        var currency = (Currency)(CmbCurrency.SelectedValue ?? Currency.IQD);
        TxtTotal.Text = AppCulture.FormatMoney(total, currency);
        TxtNet.Text = AppCulture.FormatMoney(net, currency);
        TxtRemaining.Text = AppCulture.FormatMoney(net - paid, currency);
        var showAccountBalance = _type == DocumentType.SaleReturn && CmbAccount.SelectedValue is int;
        FAccountBalance.Visibility = showAccountBalance ? Visibility.Visible : Visibility.Collapsed;
        if (showAccountBalance)
        {
            var previousBalance = _accountBalances.GetValueOrDefault(currency);
            if (_doc is { Type: DocumentType.SaleReturn, Status: DocumentStatus.Posted }
                && _doc.AccountId == (CmbAccount.SelectedValue as int?))
                previousBalance += _doc.LinesNet - _doc.Paid;
            TxtPreviousBalance.Text = AppCulture.FormatMoney(previousBalance, currency);
            TxtCurrentBalance.Text = AppCulture.FormatMoney(previousBalance - (net - paid), currency);
        }
        UpdatePlanButton();
    }

    private void RenumberLines()
    {
        for (var i = 0; i < _lines.Count; i++) _lines[i].Sequence = i + 1;
    }

    private void UpdatePlanButton()
    {
        if (_type != DocumentType.Sale || !SD.User.Has(Permissions.InstallmentsManage)
            || (_doc is not null && _doc.Status is not (DocumentStatus.Draft or DocumentStatus.Posted))
            || (TxtDiscount.Text.Length > 0 && !AppCulture.TryParseInput(TxtDiscount.Text, out _))
            || (TxtPaid.Text.Length > 0 && !AppCulture.TryParseInput(TxtPaid.Text, out var paid)))
        {
            BtnPlan.IsEnabled = false;
            return;
        }

        AppCulture.TryParseInput(TxtDiscount.Text, out var discountInput);
        var discount = HeaderDiscountAmount(_lines.Sum(l => l.Gross), discountInput);
        AppCulture.TryParseInput(TxtPaid.Text, out paid);
        BtnPlan.IsEnabled = _lines.Sum(l => l.Gross) - discount - paid > 0;
    }

    // ── save / post ──────────────────────────────────────────────

    /// <summary>Builds the document from the form; null (after notifying) when a number cannot be read.</summary>
    private Document? ReadForm()
    {
        LinesGrid.CommitEdit(DataGridEditingUnit.Row, true);
        decimal discount = 0, paid = 0;
        if ((TxtDiscount.Text.Length > 0 && !AppCulture.TryParseInput(TxtDiscount.Text, out discount))
            || (TxtPaid.Text.Length > 0 && !AppCulture.TryParseInput(TxtPaid.Text, out paid)))
        {
            SD.Notify(Lang.Err_NumberFormat, NotifyKind.Error);
            return null;
        }
        var gross = _lines.Sum(l => l.Gross);
        discount = HeaderDiscountAmount(gross, discount);
        if (discount > gross)
        {
            SD.Notify(Lang.Err_DiscountExceedsPrice, NotifyKind.Error);
            return null;
        }
        var d = new Document
        {
            Id = _doc?.Id ?? 0, Type = _type, Date = DateOnly.FromDateTime(DpDate.SelectedDate ?? DateTime.Today),
            AccountId = CmbAccount.SelectedValue as int?, WarehouseId = CmbWarehouse.SelectedValue as int?,
            CustomerName = IsSaleSide ? CleanCustomerText(CustomerPicker.SearchText) : null,
            CustomerPhone = IsSaleSide ? CleanCustomerText(TxtCustomerPhone.Text) : null,
            TargetWarehouseId = CmbTarget.SelectedValue as int?, SourceDocumentId = CmbSource.SelectedValue as int?,
            Currency = (Currency)(CmbCurrency.SelectedValue ?? Currency.IQD), PriceLevel = CmbLevel.SelectedValue as PriceLevel?,
            HeaderDiscount = discount, Paid = paid, CashBoxId = paid > 0 ? CmbCashBox.SelectedValue as int? : null, Notes = TxtNotes.Text,
        };
        foreach (var l in _lines)
        {
            if (!AppCulture.TryParseInput(l.Quantity, out var q) || !AppCulture.TryParseInput(l.Price, out var price)
                || !AppCulture.TryParseInput(l.Discount, out var disc))
            {
                SD.Notify(string.Format(Lang.Err_LineNumbers, l.ProductName), NotifyKind.Error);
                return null;
            }
            if (_type == DocumentType.SaleReturn && q <= 0
                || _type == DocumentType.PurchaseReturn && q < 0)
            {
                SD.Notify(Lang.Err_QuantityPositive, NotifyKind.Error);
                return null;
            }
            if (_type == DocumentType.PurchaseReturn && l.MaxQuantity is decimal maxQuantity && q > maxQuantity)
            {
                SD.Notify(string.Format(Lang.Err_ReturnExceeds, l.ProductName), NotifyKind.Error);
                return null;
            }
            if (_type == DocumentType.PurchaseReturn && q == 0) continue;
            d.Lines.Add(new DocumentLine
            {
                ProductId = l.ProductId, UnitId = l.UnitId, Quantity = q, Price = price, LineDiscount = disc, SourceLineId = l.SourceLineId,
                BatchNo = l.BatchNo, ExpiryDate = l.Expiry is null ? null : DateOnly.FromDateTime(l.Expiry.Value), ToDamaged = l.ToDamaged,
            });
        }
        return d;
    }

    private static string? CleanCustomerText(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private async Task<int?> SaveDraft(bool notify)
    {
        var d = ReadForm();
        if (d is null) return null;
        var r = await _docs.SaveDraft(d);
        if (!SD.Report(r, notify ? Lang.Doc_DraftSaved : null)) return null;
        _doc = await _docs.Get(r.Value);
        _documentDirty = false;
        _customerDetailsDirty = false;
        UpdateDirtyMark();
        ApplyState();
        await LoadHelper();
        return r.Value;
    }

    private async Task Save()
    {
        if (!Editable) return;
        if (await SaveDraft(notify: true) is not null) NewDocument();
    }

    /// <summary>Saves, then posts with one key per attempt so a resend never posts twice.</summary>
    private async Task Post(bool openPlan = false)
    {
        if (!Editable) return;
        var id = await SaveDraft(notify: false);
        if (id is null) return;
        _postKey ??= Guid.NewGuid().ToString("N");
        BtnPost.IsEnabled = false;
        BtnPlan.IsEnabled = false;
        try
        {
            var r = await _docs.Post(id.Value, _postKey);
            if (!SD.Report(r)) return;
            SD.Notify(string.Format(Lang.Doc_PostedMsg, r.Value!.Number), NotifyKind.Success);
            await LoadHelper();
            if (openPlan) await OpenInstallmentPlan(id.Value);
            NewDocument();
        }
        finally
        {
            BtnPost.IsEnabled = Editable;
            UpdatePlanButton();
        }
    }

    private async void Post_Click(object sender, RoutedEventArgs e) => await Post();
    private async void Save_Click(object sender, RoutedEventArgs e) => await Save();
    private void New_Click(object sender, RoutedEventArgs e) => NewDocument();

    private async void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (_doc is null || !SD.Confirm(Lang.Ask_DeleteDraft)) return;
        if (IsDirty && !DialogWindow.Confirm(Lang.Ask_DiscardChanges)) return;
        if (SD.Report(await _docs.DeleteDraft(_doc.Id), Lang.Msg_Deleted))
        {
            _documentDirty = false;
            _customerDetailsDirty = false;
            NewDocument();
            await LoadHelper();
        }
    }

    private async void Reverse_Click(object sender, RoutedEventArgs e)
    {
        if (_doc is null) return;
        var reason = DialogWindow.Prompt(Lang.Doc_Reverse, Lang.Ask_ReverseReason);
        if (reason is null) return;
        var r = await _docs.Reverse(_doc.Id, reason, Guid.NewGuid().ToString("N"));
        if (!SD.Report(r)) return;
        SD.Notify(string.Format(Lang.Doc_ReversedMsg, r.Value!.Number), NotifyKind.Success);
        await Load(_doc.Id);
        await LoadHelper();
    }

    private async void Convert_Click(object sender, RoutedEventArgs e)
    {
        if (_doc is null) return;
        var r = await _docs.ConvertQuotation(_doc.Id);
        if (SD.Report(r)) await SD.Main!.OpenDocument(DocumentType.Sale, r.Value);
    }

    private async void Plan_Click(object sender, RoutedEventArgs e)
    {
        if (!BtnPlan.IsEnabled) return;
        if (_doc is { Status: DocumentStatus.Posted })
        {
            await OpenInstallmentPlan(_doc.Id);
            return;
        }

        if (CmbAccount.SelectedItem is not Account customer || customer.Kind != AccountKind.Customer || customer.IsSystem
            || customer.SystemCode == SystemAccounts.CashCustomer || string.IsNullOrWhiteSpace(customer.Name)
            || string.IsNullOrWhiteSpace(customer.Phone))
        {
            SD.Notify(Lang.Err_InstallmentCustomerRequired, NotifyKind.Error);
            return;
        }

        await Post(openPlan: true);
    }

    private async Task OpenInstallmentPlan(int saleId)
    {
        var item = SM.Find("plan");
        if (item is null || SD.Main is null) return;
        SD.Main.OpenPage(item);
        if (SD.Main.CurrentPage is Installments.PageInstallments page)
            await page.OpenSale(saleId);
    }

    private void Print_Click(object sender, RoutedEventArgs e)
    {
        if (_doc is not null) Printing.Open(Printing.DocumentHtml(_doc));
    }

    private async void Helper_Checked(object sender, RoutedEventArgs e)
    {
        if (_initialized) await LoadHelper();
    }

    private async void Find_Changed(object sender, TextChangedEventArgs e)
    {
        if (_initialized) await LoadHelper();
    }

    private async void Docs_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (LstDocs.SelectedItem is not HelperRow row) return;
        if (IsDirty && !DialogWindow.Confirm(Lang.Ask_DiscardChanges)) return;
        await Load(row.Id);
    }
}
