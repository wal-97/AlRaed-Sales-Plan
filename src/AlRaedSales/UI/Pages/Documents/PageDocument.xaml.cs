using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Automation;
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
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(NetText), nameof(UnitName))] private int _unitId;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(NetText))] private string _quantity = "1";
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(NetText))] private string _price = "0";
    /// <summary>As typed: an amount off each unit, or a percent of the price when <see cref="DiscountPercent"/>.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(NetText))] private string _discount = "0";
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(NetText))] private bool _discountPercent;
    [ObservableProperty] private string? _batchNo;
    [ObservableProperty] private DateTime? _expiry;
    [ObservableProperty] private bool _toDamaged;

    public decimal Gross => AppCulture.TryParseInput(Quantity, out var q) && AppCulture.TryParseInput(Price, out var p)
        && AppCulture.TryParseInput(Discount, out var d) ? Calc.LineGross(q, p, UnitDiscount(p, d, DiscountPercent)) : 0;

    /// <summary>The amount off each unit: a percent is taken of the price, to the stored four decimals.</summary>
    public static decimal UnitDiscount(decimal price, decimal entered, bool percent) =>
        percent ? Math.Round(price * entered / 100, 4) : entered;
    public string NetText => Gross.ToString("#,0.####", AppCulture.Culture);
    /// <summary>The packaging's name, read by the export of the lines.</summary>
    public string UnitName => Units.FirstOrDefault(u => u.Id == UnitId)?.Name ?? "";
}

public sealed record HelperRow(int Id, string Caption, string Sub, decimal Total);

/// <summary>
/// One screen for every stock-moving document and the quotation (pattern B), built from five shared parts: header
/// fields, the product entry row, the lines table, the amounts card and the action bar. The type decides which
/// fields show. Drafts are edited; posted documents are read-only and can be printed, exported or reversed.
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
    private bool _updatingContact;
    private bool _updatingAccountFromSearch;
    private bool _hasCreatedDocument;
    private bool _documentDirty;
    private bool _ready;
    private Product? _entryProduct;
    private ProductUnit? _entryUnit;
    private decimal? _entryAvailable;
    private bool _updatingEntry;
    private bool _updatingPaid;

    /// <summary>
    /// The paid amount was typed by hand: a cash customer's paid then stops following the net. Less than the net is refused
    /// on receiving (that customer has no account to owe on); more is what was handed over, and the change is said.
    /// </summary>
    private bool _paidTyped;

    /// <summary>The net as last worked out, for the cash customer's checks and the cashier's change.</summary>
    private decimal _lastNet;

    /// <summary>A sale or sale return to the cash customer: the whole amount changes hands at once.</summary>
    private bool PaysAll => _type is DocumentType.Sale or DocumentType.SaleReturn && IsCashCustomer;

    /// <summary>Documents that keep a phone and an address of their own: the sale side, and the purchase and its return.</summary>
    private bool StoresContact => IsSaleSide || _type is DocumentType.Purchase or DocumentType.PurchaseReturn;
    private int? _pending;

    public bool IsReady => _ready;
    public bool IsDirty => _ready && (_documentDirty || _entryProduct is not null);

    private bool IsReturn => _type is DocumentType.SaleReturn or DocumentType.PurchaseReturn;
    private bool IsSaleSide => _type is DocumentType.Sale or DocumentType.SaleReturn or DocumentType.Quotation;
    private bool HasMoney => _type is DocumentType.Sale or DocumentType.Purchase or DocumentType.SaleReturn or DocumentType.PurchaseReturn
        or DocumentType.Quotation;
    private bool Editable => _doc is null || _doc.Status == DocumentStatus.Draft;

    private DataGridColumn? _removeColumn, _unitColumn;
    private bool IsStockDocument => _type is DocumentType.StockIn or DocumentType.StockOut or DocumentType.Transfer
        or DocumentType.Damage or DocumentType.StockAdjustment or DocumentType.OpeningStock;
    /// <summary>Documents whose lines carry a price (the quantity-only stock documents do not).</summary>
    private bool ShowsPrice => _type is not (DocumentType.Transfer or DocumentType.Damage or DocumentType.StockOut
        or DocumentType.StockAdjustment);
    /// <summary>Documents with a per-line discount (the purchase return keeps the source purchase's prices).</summary>
    private bool ShowsDiscount => HasMoney && _type != DocumentType.PurchaseReturn;
    /// <summary>Documents that bring stock in: a batch-tracked product takes its batch number and expiry here.</summary>
    private bool HasBatches => _type is DocumentType.OpeningStock or DocumentType.Purchase or DocumentType.StockIn
        or DocumentType.StockAdjustment or DocumentType.SaleReturn;
    /// <summary>Documents that take stock out of the warehouse: the entry warns when the quantity is not there.</summary>
    private bool TakesStock => _type is DocumentType.Sale or DocumentType.StockOut or DocumentType.Damage or DocumentType.Transfer;
    /// <summary>Documents whose invoice discount can be typed as a percent of the total (it is stored as the amount).</summary>
    private bool HasDiscountKind => _type is DocumentType.Sale or DocumentType.Purchase or DocumentType.Quotation;
    /// <summary>Documents with an account field (transfer, damage, adjustment and opening stock have none).</summary>
    private bool UsesAccount => _type is not (DocumentType.Transfer or DocumentType.Damage or DocumentType.StockAdjustment
        or DocumentType.OpeningStock);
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
        ApplySectionColour();
        ArrangeHeader();
        ArrangeEntry();
        ArrangeAmounts();
        BuildColumns();
        LinesGrid.ItemsSource = _lines;
        _lines.CollectionChanged += (_, _) => { RenumberLines(); Touch(); UpdateTotals(); UpdateBatchColumns(); };
        LinesGrid.CellEditEnding += (_, e) =>
        {
            var unitChanged = e.Column == _unitColumn;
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

        BtnPost.Content = type == DocumentType.Sale ? Lang.Doc_Pay : Lang.Doc_Post;
        CmbCurrency.ItemsSource = EnumText.Items<Currency>();
        CmbLevel.ItemsSource = EnumText.Items<PriceLevel>();
        CmbHeaderDiscountKind.ItemsSource = new[]
        {
            new Choice<bool>(false, Lang.Doc_DiscountAmountShort),
            new Choice<bool>(true, Lang.Doc_DiscountPercentShort),
        };
        CmbHeaderDiscountKind.SelectedValue = false;
        CmbEntryDiscountKind.ItemsSource = DiscountKinds();
        CmbEntryDiscountKind.SelectedValue = false;

        if (_cashier) SetUpCashier();
        PageKeys.Attach(this, NewDocument, Save);
        InputBindings.Add(new KeyBinding(new RelayCommand(async () => await Post()), Key.F9, ModifierKeys.None));
        Loaded += async (_, _) =>
        {
            if (_initialized) return;
            _initialized = true;
            await LoadLookups();
            NewDocument();
            await LoadHelper();
            await LoadCatalog();
            if (_pending is { } id) { _pending = null; await Load(id); }
            _ready = true;
            UpdateDirtyMark();
            await RestorePending();
        };
        // Accounts added while this screen was open (a new customer from the customers tab) are offered once the user
        // comes back to it, or starts typing a customer.
        IsVisibleChanged += async (_, e) => { if (e.NewValue is true) await RefreshAccounts(); };
        CustomerPicker.GotKeyboardFocus += async (_, _) => await RefreshAccounts();
    }

    private bool _refreshingAccounts, _fetchingAccounts;

    /// <summary>
    /// Reloads the account choices when they changed, keeping the chosen account and everything typed: no field is
    /// refilled and the document is not marked changed.
    /// </summary>
    private async Task RefreshAccounts()
    {
        if (!_ready || _fetchingAccounts || _loading) return;
        List<Account> fresh;
        _fetchingAccounts = true;
        try
        {
            var kinds = AccountKinds();
            var stockOnly = _type is DocumentType.StockIn or DocumentType.StockOut;
            fresh = (await SD.Get<AccountDataServices>().List(includeInactive: false))
                .Where(a => kinds.Contains(a.Kind) && !(stockOnly && a.SystemCode == SystemAccounts.CashCustomer)).ToList();
        }
        finally { _fetchingAccounts = false; }
        // Compared and swapped only now: the user may have chosen an account while the list was being read.
        var shown = (CmbAccount.ItemsSource as IEnumerable<Account>)?.Select(a => (a.Id, a.Name)).ToList() ?? [];
        if (_loading || fresh.Select(a => (a.Id, a.Name)).SequenceEqual(shown)) return;
        _refreshingAccounts = true;
        try
        {
            var keep = CmbAccount.SelectedValue;
            CmbAccount.ItemsSource = fresh;
            CmbAccount.SelectedValue = keep;
            if (IsSaleSide) CustomerPicker.SetAccounts(fresh);
        }
        finally { _refreshingAccounts = false; }
    }

    private AccountKind[] AccountKinds() => IsSaleSide ? [AccountKind.Customer]
        : _type is DocumentType.Purchase or DocumentType.PurchaseReturn ? [AccountKind.Supplier]
        : [AccountKind.Customer, AccountKind.Supplier, AccountKind.Expense];

    // ── layout: the five shared parts ────────────────────────────

    /// <summary>The type strip and the tint of the entry row and the borders, in the document's section colour.</summary>
    private void ApplySectionColour()
    {
        var (accent, subtle) = _type switch
        {
            DocumentType.Sale or DocumentType.Quotation => ("Section.Sales", "Success.Subtle"),
            DocumentType.SaleReturn or DocumentType.PurchaseReturn => ("Doc.Return", "Warning.Subtle"),
            DocumentType.Purchase => ("Section.Purchases", "Info.Subtle"),
            DocumentType.StockIn or DocumentType.OpeningStock => ("Doc.In", "Warning.Subtle"),
            DocumentType.StockOut or DocumentType.Damage => ("Doc.Out", "Warning.Subtle"),
            DocumentType.Transfer => ("Doc.Transfer", "Warning.Subtle"),
            _ => ("Section.Stock", "Warning.Subtle"),
        };
        Strip.SetResourceReference(Border.BackgroundProperty, accent);
        EntryPanel.SetResourceReference(Border.BackgroundProperty, subtle);
        foreach (var panel in new[] { EntryPanel, LinesPanel, AmountsPanel })
            panel.SetResourceReference(Border.BorderBrushProperty, accent);
        // Column-header icons are drawn in Section.Sales by their template; here they take the document's colour.
        if (TryFindResource(accent) is System.Windows.Media.Brush brush) LinesGrid.Resources["Section.Sales"] = brush;
    }

    /// <summary>The header fields of each type, in one row or two (right to left, as they are read).</summary>
    /// <summary>
    /// The fields of the header. The cashier's quick sale keeps one row (the customer, the warehouse and the number):
    /// the rest keep their defaults (dinar, the customer's price level, today), as the full sale invoice sets them.
    /// </summary>
    private (Field[] Top, Field[] Bottom) HeaderFields => _cashier ? ([FAccount, FWarehouse, FNumber], []) : _type switch
    {
        DocumentType.Sale or DocumentType.Quotation =>
            ([FAccount, FAddress, FPhone, FWarehouse], [FCurrency, FLevel, FDate, FNumber, FNotes]),
        DocumentType.SaleReturn =>
            ([FAccount, FAddress, FPhone, FSource, FWarehouse], [FCurrency, FLevel, FDate, FNumber, FNotes]),
        DocumentType.Purchase =>
            ([FAccount, FAddress, FPhone, FWarehouse], [FCurrency, FDate, FNumber, FNotes]),
        DocumentType.PurchaseReturn =>
            ([FAccount, FAddress, FPhone, FSource], [FWarehouse, FDate, FNumber, FNotes]),
        DocumentType.StockIn or DocumentType.StockOut =>
            ([FAccount, FWarehouse, FDate, FNumber, FNotes], []),
        DocumentType.Transfer =>
            ([FWarehouse, FTarget, FDate, FNumber, FNotes], []),
        _ => ([FWarehouse, FDate, FNumber, FNotes], []),
    };

    /// <summary>Share of the row and the least width of each header field, so no label or value is cut.</summary>
    private (double Share, double Min) FieldWidth(Field field) =>
        field == FAccount ? (2.4, 200) : field == FAddress ? (2, 160) : field == FSource ? (2, 190)
        : field == FNotes ? (3, 160) : field == FCurrency || field == FLevel ? (1, 100)
        : field == FDate || field == FNumber ? (1.3, 140) : (1.4, 130);

    private void ArrangeHeader()
    {
        FAccount.Label = IsSaleSide ? Lang.Lbl_Customer
            : _type is DocumentType.Purchase or DocumentType.PurchaseReturn ? Lang.Lbl_Supplier : Lang.Lbl_CounterAccount;
        FWarehouse.Label = _type == DocumentType.Transfer ? Lang.Lbl_FromWarehouse : Lang.Lbl_Warehouse;
        FSource.Label = _type == DocumentType.SaleReturn ? Lang.Lbl_SourceOptional : Lang.Lbl_SourceDocument;
        var (top, bottom) = HeaderFields;
        Place(HeaderRow1, top);
        Place(HeaderRow2, bottom);
        HeaderRow2.Visibility = bottom.Length == 0 ? Visibility.Collapsed : Visibility.Visible;

        void Place(Grid row, Field[] fields)
        {
            row.ColumnDefinitions.Clear();
            foreach (var field in fields)
            {
                var (share, min) = FieldWidth(field);
                ((Panel)field.Parent).Children.Remove(field);
                Grid.SetColumn(field, row.ColumnDefinitions.Count);
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(share, GridUnitType.Star), MinWidth = min });
                row.Children.Add(field);
            }
        }
    }

    /// <summary>The entry row keeps the fields the type uses; a purchase return takes its lines from the source.</summary>
    private void ArrangeEntry()
    {
        if (_type == DocumentType.PurchaseReturn)
        {
            EntryBar.Visibility = Visibility.Collapsed;
            TxtEntryHint.Text = Lang.Hint_PurchaseReturnLines;
            TxtEntryHint.Visibility = Visibility.Visible;
            return;
        }
        FEntryQuantity.Label = _type == DocumentType.StockAdjustment ? Lang.Doc_Difference : Lang.Doc_Quantity;
        Hide(FEntryPrice, EntryPriceColumn, !ShowsPrice);
        Hide(FEntryTotal, EntryTotalColumn, !ShowsPrice);
        Hide(FEntryDiscount, EntryDiscountColumn, !ShowsDiscount);
    }

    /// <summary>The amounts card shows what the type has: the stock documents with a price show their total only.</summary>
    private void ArrangeAmounts()
    {
        AmountsPanel.Visibility = ShowsPrice ? Visibility.Visible : Visibility.Collapsed;
        var paid = HasMoney && _type != DocumentType.Quotation;
        Hide(FDiscount, DiscountColumn, !(HasMoney && !IsReturn));
        Hide(FNet, NetColumn, !HasMoney);
        Hide(FPaid, PaidColumn, !paid);
        Hide(FCashBox, CashBoxColumn, !paid);
        Hide(FRemaining, RemainingColumn, !paid);
        ShowBalances(false);
        FPaid.Label = IsReturn ? Lang.Doc_Refund : Lang.Doc_Paid;
        if (_cashier)
        {
            // The amount to take, read from a step away.
            TxtNet.SetResourceReference(TextBlock.FontSizeProperty, "Size.Display");
            TxtNet.Height = double.NaN;
            TxtNet.Padding = new Thickness(0);
        }
    }

    private void ShowBalances(bool show)
    {
        Hide(FPrevious, PreviousColumn, !show);
        Hide(FCurrent, CurrentColumn, !show);
    }

    /// <summary>Hides a field and gives its column's width to the others (shows it again with its width).</summary>
    private static void Hide(FrameworkElement field, ColumnDefinition column, bool hide)
    {
        if (column.Tag is null) column.Tag = (column.Width, column.MinWidth);
        var (width, min) = ((GridLength, double))column.Tag;
        field.Visibility = hide ? Visibility.Collapsed : Visibility.Visible;
        column.Width = hide ? new GridLength(0) : width;
        column.MinWidth = hide ? 0 : min;
    }

    private void BuildColumns()
    {
        var trimmed = TextStyle(null);
        var trimmedLtr = TextStyle((Style)FindResource("Grid.Text.Ltr"));
        LinesGrid.Columns.Add(new DataGridTextColumn { Header = Lang.Lbl_ProductName, HeaderStyle = HeaderStyle("box"),
            Binding = new Binding(nameof(LineVm.ProductName)), ElementStyle = trimmed,
            IsReadOnly = true, Width = new DataGridLength(2.2, DataGridLengthUnitType.Star), MinWidth = 160 });
        var unitCol = new DataGridComboBoxColumn
        {
            Header = Lang.Lbl_UnitName, HeaderStyle = HeaderStyle("box"), DisplayMemberPath = "Name", SelectedValuePath = "Id",
            SelectedValueBinding = new Binding(nameof(LineVm.UnitId)) { UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged },
            Width = new DataGridLength(110), ElementStyle = (Style)FindResource("Grid.ComboBox.UnitDisplay"),
            EditingElementStyle = (Style)FindResource("Grid.ComboBox"), IsReadOnly = IsReturn, SortMemberPath = nameof(LineVm.UnitName),
        };
        var itemsSource = new Style(typeof(ComboBox), unitCol.ElementStyle);
        itemsSource.Setters.Add(new Setter(ItemsControl.ItemsSourceProperty, new Binding(nameof(LineVm.Units))));
        unitCol.ElementStyle = itemsSource;
        var editSource = new Style(typeof(ComboBox), unitCol.EditingElementStyle);
        editSource.Setters.Add(new Setter(ItemsControl.ItemsSourceProperty, new Binding(nameof(LineVm.Units))));
        unitCol.EditingElementStyle = editSource;
        LinesGrid.Columns.Add(unitCol);
        _unitColumn = unitCol;
        LinesGrid.Columns.Add(Num(_type == DocumentType.StockAdjustment ? Lang.Doc_Difference : Lang.Doc_Quantity,
            nameof(LineVm.Quantity), _type == DocumentType.StockAdjustment ? 130 : 100, icon: "box")); // the adjustment's difference title is longer
        if (ShowsPrice)
            LinesGrid.Columns.Add(Num(Lang.Lbl_Price, nameof(LineVm.Price), 120, _type == DocumentType.PurchaseReturn, "tag"));
        // The cashier's table sits beside the product tiles: no discount columns (the entry row still takes one) and no notes.
        if (ShowsDiscount && !_cashier)
        {
            // A line's discount stays editable after it is added: its value, and whether it is an amount or a percent.
            LinesGrid.Columns.Add(Num(Lang.Doc_UnitDiscount, nameof(LineVm.Discount), 130, icon: "percent"));
            LinesGrid.Columns.Add(new DataGridComboBoxColumn
            {
                Header = Lang.Doc_DiscountKind, HeaderStyle = HeaderStyle("percent"), Width = new DataGridLength(110),
                ItemsSource = DiscountKinds(), DisplayMemberPath = "Text", SelectedValuePath = "Value",
                SelectedValueBinding = new Binding(nameof(LineVm.DiscountPercent)) { UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged },
                ElementStyle = (Style)FindResource("Grid.ComboBox.Display"), EditingElementStyle = (Style)FindResource("Grid.ComboBox"),
            });
        }
        if (ShowsPrice)
            LinesGrid.Columns.Add(new DataGridTextColumn { Header = Lang.Doc_LineTotal, HeaderStyle = HeaderStyle("currency"),
                Binding = new Binding(nameof(LineVm.NetText)), IsReadOnly = true, Width = new DataGridLength(120), ElementStyle = trimmedLtr });
        if (HasBatches)
        {
            _batchColumns.Add(new DataGridTextColumn { Header = Lang.Doc_BatchNo, HeaderStyle = HeaderStyle("layers"),
                Binding = new Binding(nameof(LineVm.BatchNo)) { UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged },
                Width = new DataGridLength(130), EditingElementStyle = (Style)FindResource("Grid.EditBox.Ltr"), ElementStyle = trimmedLtr });
            LinesGrid.Columns.Add(_batchColumns[^1]);
            var expiryDisplay = new FrameworkElementFactory(typeof(TextBlock));
            expiryDisplay.SetBinding(TextBlock.TextProperty, new Binding(nameof(LineVm.Expiry)) { StringFormat = "yyyy/MM/dd" });
            expiryDisplay.SetValue(TextBlock.VerticalAlignmentProperty, VerticalAlignment.Center);
            expiryDisplay.SetValue(FlowDirectionProperty, FlowDirection.LeftToRight);
            expiryDisplay.SetValue(TextBlock.TextAlignmentProperty, TextAlignment.Right);
            var expiryEdit = new FrameworkElementFactory(typeof(DatePicker));
            expiryEdit.SetBinding(DatePicker.SelectedDateProperty, new Binding(nameof(LineVm.Expiry))
                { UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged });
            _batchColumns.Add(new DataGridTemplateColumn
            {
                Header = Lang.Lbl_ExpiryDate, HeaderStyle = HeaderStyle("calendar"), Width = new DataGridLength(140),
                SortMemberPath = nameof(LineVm.Expiry),
                CellTemplate = new DataTemplate { VisualTree = expiryDisplay },
                CellEditingTemplate = new DataTemplate { VisualTree = expiryEdit },
            });
            LinesGrid.Columns.Add(_batchColumns[^1]);
            UpdateBatchColumns();
        }
        if (_type == DocumentType.SaleReturn)
            LinesGrid.Columns.Add(new DataGridCheckBoxColumn { Header = Lang.Doc_ToDamaged,
                Binding = new Binding(nameof(LineVm.ToDamaged)) { UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged },
                Width = new DataGridLength(90), ElementStyle = (Style)FindResource("Grid.CheckBox"),
                EditingElementStyle = (Style)FindResource("Grid.CheckBox") });
        if (!_cashier)
            LinesGrid.Columns.Add(new DataGridTextColumn { Header = Lang.Lbl_Notes, HeaderStyle = HeaderStyle("edit"),
                Binding = new Binding(nameof(LineVm.Notes)), ElementStyle = trimmed,
                IsReadOnly = true, Width = new DataGridLength(1, DataGridLengthUnitType.Star), MinWidth = 100 });

        // The red bin of each line: removes it (after asking) and the totals follow at once.
        var remove = new DataGridTemplateColumn { Width = new DataGridLength(52), IsReadOnly = true, CanUserResize = false };
        var factory = new FrameworkElementFactory(typeof(Button));
        factory.SetResourceReference(StyleProperty, "Btn.Icon");
        factory.SetValue(Ui.IconProperty, "trash");
        factory.SetResourceReference(Ui.IconBrushProperty, "Danger");
        factory.SetValue(ToolTipProperty, Lang.Btn_RemoveRow);
        factory.SetValue(AutomationProperties.NameProperty, Lang.Btn_RemoveRow);
        factory.AddHandler(Button.ClickEvent, new RoutedEventHandler((s, _) =>
        {
            if (s is FrameworkElement { DataContext: LineVm vm }) RemoveLine(vm);
        }));
        remove.CellTemplate = new DataTemplate { VisualTree = factory };
        LinesGrid.Columns.Add(remove);
        _removeColumn = remove;
        if (_cashier) CompactCashierColumns();
        // A fixed column never shrinks under its width, so no header is cut: a list with many columns scrolls
        // sideways inside its table instead.
        foreach (var column in LinesGrid.Columns.Where(c => !c.Width.IsStar)) column.MinWidth = column.Width.Value;
    }

    /// <summary>One line of text per cell: a long value ends in an ellipsis and shows whole as a tip.</summary>
    private static Style TextStyle(Style? basedOn)
    {
        var style = basedOn is null ? new Style(typeof(TextBlock)) : new Style(typeof(TextBlock), basedOn);
        style.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
        style.Setters.Add(new Setter(TextBlock.TextWrappingProperty, TextWrapping.NoWrap));
        style.Setters.Add(new Setter(TextBlock.VerticalAlignmentProperty, VerticalAlignment.Center));
        style.Setters.Add(new Setter(ToolTipProperty, new Binding(nameof(TextBlock.Text)) { RelativeSource = RelativeSource.Self }));
        return style;
    }

    /// <summary>The batch number and expiry columns: shown only while a line's item tracks batches, so a list of plain
    /// items keeps every other column in view at 1366 px instead of scrolling sideways.</summary>
    private readonly List<DataGridColumn> _batchColumns = [];

    private void UpdateBatchColumns()
    {
        var show = _lines.Any(l => l.TrackBatches || !string.IsNullOrEmpty(l.BatchNo) || l.Expiry is not null);
        foreach (var column in _batchColumns) column.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
    }

    private Style HeaderStyle(string icon)
    {
        var style = new Style(typeof(DataGridColumnHeader), (Style)FindResource(typeof(DataGridColumnHeader)));
        style.Setters.Add(new Setter(Ui.IconProperty, icon));
        return style;
    }

    private static Choice<bool>[] DiscountKinds() =>
        [new(false, Lang.Doc_DiscountAmountShort), new(true, Lang.Doc_DiscountPercentShort)];

    private DataGridTextColumn Num(string header, string path, double width, bool readOnly = false, string? icon = null) => new()
    {
        Header = header, Width = new DataGridLength(width), IsReadOnly = readOnly,
        HeaderStyle = icon is null ? null : HeaderStyle(icon),
        Binding = new Binding(path) { UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged },
        EditingElementStyle = (Style)FindResource("Grid.EditBox.Ltr"), ElementStyle = TextStyle((Style)FindResource("Grid.Text.Ltr")),
    };

    private async Task LoadLookups()
    {
        var accounts = SD.Get<AccountDataServices>();
        var kinds = AccountKinds();
        var all = await accounts.List(includeInactive: false);
        // Stock in and out need a real counterparty (a supplier, a customer or an expense): the cash customer would be left
        // owed or owing the value of the goods, so it is not offered there and the field starts empty.
        var stockOnly = _type is DocumentType.StockIn or DocumentType.StockOut;
        CmbAccount.ItemsSource = all.Where(a => kinds.Contains(a.Kind) && !(stockOnly && a.SystemCode == SystemAccounts.CashCustomer)).ToList();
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

    /// <summary>
    /// A fresh document: cash customer, empty phone, lines and amounts. The warehouse, currency, price level and
    /// cash box of the previous document stay, as the next one usually uses them too.
    /// </summary>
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
        ResetEntry();
        ProductPicker.ClosePopup();
        TxtBarcode.Clear();
        DpDate.SelectedDate = DateTime.Today;
        TxtNotes.Text = TxtDiscount.Text = TxtPaid.Text = TxtTendered.Text = "";
        CmbCurrency.SelectedValue = currency ?? Currency.IQD;
        CmbLevel.SelectedValue = priceLevel ?? PriceLevel.Retail;
        CmbHeaderDiscountKind.SelectedValue = false;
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
        if (IsSaleSide && !_hasCreatedDocument
            && CmbAccount.SelectedItem is Account { DefaultPriceLevel: { } defaultLevel })
            CmbLevel.SelectedValue = defaultLevel;
        UpdateContact();
        _paidTyped = false;
        _loading = false;
        _hasCreatedDocument = true;
        ApplyState();
        _documentDirty = false;
        UpdateDirtyMark();
        UpdateTitle();
        UpdateTotals();
        if (_type == DocumentType.Sale || !FAccount.IsVisible && EntryBar.IsVisible) TxtBarcode.Focus();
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
        ResetEntry();
        DpDate.SelectedDate = d.Date.ToDateTime(TimeOnly.MinValue);
        CmbAccount.SelectedValue = d.AccountId;
        if (IsSaleSide) CustomerPicker.SetSearchText(d.CustomerName ?? d.Account?.Name ?? "");
        UpdateContact();
        if (IsReturn) await FillSources();
        CmbSource.SelectedValue = d.SourceDocumentId;
        if (_type == DocumentType.SaleReturn && d.SourceDocumentId is int sourceId)
            await LoadSaleReturnSource(sourceId);
        _accountBalances = d.AccountId is int accountId ? await _docs.AccountBalances(accountId) : [];
        CmbWarehouse.SelectedValue = d.WarehouseId;
        CmbTarget.SelectedValue = d.TargetWarehouseId;
        CmbCurrency.SelectedValue = d.Currency;
        CmbLevel.SelectedValue = d.PriceLevel ?? PriceLevel.Retail;
        CmbHeaderDiscountKind.SelectedValue = false; // stored as an amount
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
        _paidTyped = false;
        _loading = false;
        ApplyState();
        _documentDirty = false;
        UpdateDirtyMark();
        UpdateTitle();
        UpdateTotals();
    }

    /// <summary>Enables what a draft may change and shows only the actions that work for the document as it is.</summary>
    private void ApplyState()
    {
        var editable = Editable;
        foreach (var c in new Control[] { CmbAccount, CmbWarehouse, CmbTarget, CmbSource, CmbCurrency, CmbLevel,
                     CmbHeaderDiscountKind, DpDate, TxtNotes, TxtDiscount, TxtPaid, CmbCashBox })
            c.IsEnabled = editable;
        CustomerPicker.IsEnabled = editable;
        // A posted document takes no more lines: its entry row gives the table the room.
        EntryPanel.Visibility = editable ? Visibility.Visible : Visibility.Collapsed;
        UpdateContact();
        LinesGrid.IsReadOnly = !editable;
        // A posted document's lines cannot be removed: no bin that would only refuse.
        if (_removeColumn is not null) _removeColumn.Visibility = editable ? Visibility.Visible : Visibility.Collapsed;
        var posted = _doc?.Status is DocumentStatus.Posted or DocumentStatus.Reversed;
        Show(BtnPost, editable);
        Show(BtnSave, editable);
        Show(BtnDelete, editable && _doc is not null);
        var printable = Printable;
        Show(BtnPrint, printable is not null && SD.User.Has(Permissions.Print));
        Show(BtnPdf, printable is not null && SD.User.Has(Permissions.Export));
        BtnPrint.ToolTip = BtnPdf.ToolTip = printable is not null && printable != _doc
            ? string.Format(Lang.Doc_PrintLastHint, EnumText.For(printable.Type), printable.Number) : null;
        Show(BtnExcel, posted && SD.User.Has(Permissions.Export));
        Show(BtnConvert, _type == DocumentType.Quotation && _doc?.Status == DocumentStatus.Posted);
        Show(BtnReverse, _type != DocumentType.Quotation && SD.User.Has(Permissions.PostingCancel)
            && _doc?.Status == DocumentStatus.Posted && _doc.ReversalOfId is null);
        UpdatePlanButton();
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

        static void Show(UIElement e, bool show) => e.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Touch()
    {
        if (_loading) return;
        _documentDirty = true;
        UpdateDirtyMark();
    }

    private void UpdateDirtyMark()
    {
        TxtDirtyMark.Visibility = IsDirty ? Visibility.Visible : Visibility.Collapsed;
        KeepRecovery();
    }

    private void UpdateTitle()
    {
        var title = _cashier ? Lang.Nav_Cashier : EnumText.For(_type);
        if (IsSaleSide && CustomerPicker.SearchText.Trim() is { Length: > 0 } customer) title = $"{title} / {customer}";
        else if (UsesAccount && CmbAccount.SelectedItem is Account account) title = $"{title} / {account.Name}";
        SD.Main?.SetTabTitle(this, title);
    }

    private void ToggleHelper_Click(object sender, RoutedEventArgs e)
    {
        if (ToggleCashierHelper()) return;
        var show = HelperPanel.Visibility != Visibility.Visible;
        HelperPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        HelperGap.Width = new GridLength(show ? 12 : 0);
        HelperColumn.Width = new GridLength(show ? 300 : 0);
    }

    /// <summary>Enter in a header field moves to the next one (the last moves on to the entry row).</summary>
    private void Header_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || e.Handled || e.OriginalSource is not UIElement source) return;
        if (source is TextBox { AcceptsReturn: true }) return;
        e.Handled = true;
        source.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
    }

    // ── entry row ────────────────────────────────────────────────

    private async void Barcode_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        if (string.IsNullOrWhiteSpace(TxtBarcode.Text))
        {
            ProductPicker.FocusSearch();
            return;
        }
        var hit = await _products.FindByBarcode(TxtBarcode.Text);
        if (hit is null)
        {
            SD.Notify(string.Format(Lang.Err_BarcodeNotFound, TxtBarcode.Text.Trim()), NotifyKind.Error);
            TxtBarcode.SelectAll();
            return;
        }
        if (_type == DocumentType.SaleReturn)
            await AddSaleReturnProduct(hit.ProductId, hit.UnitId, 1);
        else
            await AddProduct(hit.ProductId, hit.UnitId);
        TxtBarcode.Clear();
        TxtBarcode.Focus();
    }

    private async void ProductPicker_SearchTextChanged(object? sender, EventArgs e)
    {
        if (_loading || _updatingEntry) return;
        var text = ProductPicker.SearchText.Trim();
        if (_entryProduct is not null && text != _entryProduct.Name)
        {
            // The name was edited after choosing: the entry waits for a new choice.
            _entryProduct = null;
            _entryUnit = null;
            _entryAvailable = null;
            ClearEntryUnit();
            UpdateDirtyMark();
            UpdateEntryTotal();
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

    private void ProductPicker_ProductChosen(SaleReturnItemRow row) => PrepareEntry(row.Product, row.Quantity);

    /// <summary>Fills the entry row for the chosen product (base unit, listed price) and moves to the quantity.</summary>
    private void PrepareEntry(Product product, decimal available)
    {
        var units = product.Units.Where(u => u.IsActive).ToList();
        var unit = units.FirstOrDefault(u => u.IsBase) ?? product.Units.First(u => u.IsBase);
        _entryProduct = product;
        _entryUnit = unit;
        _entryAvailable = product.Kind == ProductKind.Service ? null : available;
        _updatingEntry = true;
        ProductPicker.SetSearchText(product.Name);
        CmbEntryUnit.ItemsSource = units;
        CmbEntryUnit.SelectedValue = unit.Id;
        CmbEntryUnit.IsEnabled = units.Count > 1;
        TxtEntryQuantity.Text = "1";
        TxtEntryPrice.Text = AppCulture.FormatInput(ListedPrice(unit));
        TxtEntryDiscount.Text = "0";
        _updatingEntry = false;
        UpdateEntryTotal();
        UpdateDirtyMark();
        TxtEntryQuantity.Focus();
        TxtEntryQuantity.SelectAll();
        _ = ShowLastPrice();
    }

    private LastPrice? _lastPrice;
    private int _lastPriceAsk;

    /// <summary>
    /// The chosen product's price on this customer's (or supplier's) latest invoice, under the entry row. A sale offers
    /// to use it only to whom may change prices, as posting would refuse it otherwise; another currency is told, not offered.
    /// </summary>
    private async Task ShowLastPrice()
    {
        var ask = ++_lastPriceAsk;
        _lastPrice = null;
        LastPriceBar.Visibility = Visibility.Collapsed;
        if (_type is not (DocumentType.Sale or DocumentType.Purchase) || _entryProduct is null || _entryUnit is null
            || CmbAccount.SelectedValue is not int account) return;
        var last = await _docs.LastPrice(account, _entryProduct.Id, _entryUnit.Id, _type);
        if (ask != _lastPriceAsk || last is null) return; // the product, packaging or account changed meanwhile
        _lastPrice = last;
        var currency = (Currency)(CmbCurrency.SelectedValue ?? Currency.IQD);
        var price = AppCulture.FormatMoney(last.Price, last.Currency) + (last.Currency == currency ? "" : " " + EnumText.For(last.Currency));
        var text = string.Format(_type == DocumentType.Sale ? Lang.Doc_LastPriceSale : Lang.Doc_LastPricePurchase, price);
        if (last.UnitDiscount > 0) text += string.Format(Lang.Doc_LastPriceDiscount, AppCulture.FormatMoney(last.UnitDiscount, last.Currency));
        TxtLastPrice.Text = text + string.Format(Lang.Doc_LastPriceInvoice, last.Number, last.Date.ToString("yyyy/MM/dd", AppCulture.Culture));
        BtnUseLastPrice.Visibility = last.Currency == currency && (_type == DocumentType.Purchase || SD.User.Has(Permissions.PriceEdit))
            ? Visibility.Visible : Visibility.Collapsed;
        LastPriceBar.Visibility = Visibility.Visible;
    }

    private void UseLastPrice_Click(object sender, RoutedEventArgs e)
    {
        if (_lastPrice is null) return;
        TxtEntryPrice.Text = AppCulture.FormatInput(_lastPrice.Price);
        CmbEntryDiscountKind.SelectedValue = false;
        TxtEntryDiscount.Text = AppCulture.FormatInput(_lastPrice.UnitDiscount);
        UpdateEntryTotal();
        TxtEntryQuantity.Focus();
        TxtEntryQuantity.SelectAll();
    }

    private void EntryUnit_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_updatingEntry || _entryProduct is null || CmbEntryUnit.SelectedValue is not int id) return;
        var unit = _entryProduct.Units.FirstOrDefault(u => u.Id == id && u.IsActive);
        if (unit is null) return;
        _entryUnit = unit;
        _updatingEntry = true;
        TxtEntryPrice.Text = AppCulture.FormatInput(ListedPrice(unit));
        _updatingEntry = false;
        UpdateEntryTotal();
        _ = ShowLastPrice();
    }

    private void ClearEntryUnit()
    {
        CmbEntryUnit.ItemsSource = null;
        CmbEntryUnit.SelectedIndex = -1;
        CmbEntryUnit.IsEnabled = false;
    }

    /// <summary>Empties the entry row (after adding a line, on a new document and when opening one).</summary>
    private void ResetEntry()
    {
        _entryProduct = null;
        _entryUnit = null;
        _entryAvailable = null;
        _updatingEntry = true;
        ClearEntryUnit();
        ProductPicker.ClearSearch();
        TxtEntryQuantity.Text = "1";
        TxtEntryPrice.Clear();
        TxtEntryDiscount.Text = "0";
        CmbEntryDiscountKind.SelectedValue = false;
        _updatingEntry = false;
        UpdateEntryTotal();
        _ = ShowLastPrice();
    }

    private void Entry_Changed(object sender, RoutedEventArgs e)
    {
        if (_updatingEntry || TxtEntryTotal is null) return;
        UpdateEntryTotal();
    }

    /// <summary>Enter moves on to the next entry field; on the last one it adds the line.</summary>
    private void Entry_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        if (sender == TxtEntryQuantity && FEntryPrice.IsVisible) { TxtEntryPrice.Focus(); TxtEntryPrice.SelectAll(); return; }
        if (sender == TxtEntryPrice && FEntryDiscount.IsVisible) { TxtEntryDiscount.Focus(); TxtEntryDiscount.SelectAll(); return; }
        CommitEntry();
    }

    private void AddLine_Click(object sender, RoutedEventArgs e) => CommitEntry();

    private void UpdateEntryTotal()
    {
        if (_entryProduct is null || !AppCulture.TryParseInput(TxtEntryQuantity.Text, out var quantity)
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

    /// <summary>Adds the entry row as a line after checking its numbers (the discount never exceeds the price).</summary>
    private async void CommitEntry()
    {
        if (_entryProduct is null || _entryUnit is null)
        {
            SD.Notify(Lang.Err_ChooseProduct, NotifyKind.Error);
            ProductPicker.FocusSearch();
            return;
        }
        decimal price = 0, discount = 0;
        if (!AppCulture.TryParseInput(TxtEntryQuantity.Text, out var quantity)
            || ShowsPrice && (!AppCulture.TryParseInput(TxtEntryPrice.Text, out price) || price < 0)
            || ShowsDiscount && (!AppCulture.TryParseInput(TxtEntryDiscount.Text, out discount) || discount < 0))
        {
            SD.Notify(Lang.Err_NumberFormat, NotifyKind.Error);
            return;
        }
        if (_type == DocumentType.StockAdjustment ? quantity == 0 : quantity <= 0)
        {
            SD.Notify(Lang.Err_QuantityPositive, NotifyKind.Error);
            TxtEntryQuantity.Focus();
            TxtEntryQuantity.SelectAll();
            return;
        }
        var percent = CmbEntryDiscountKind.SelectedValue is true;
        var unitDiscount = LineVm.UnitDiscount(price, discount, percent);
        if (unitDiscount > price)
        {
            SD.Notify(Lang.Err_DiscountExceedsPrice, NotifyKind.Error);
            TxtEntryDiscount.Focus();
            TxtEntryDiscount.SelectAll();
            return;
        }
        var product = _entryProduct;
        var unit = _entryUnit;
        if (TakesStock && _entryAvailable is decimal available)
        {
            var wanted = quantity * unit.Factor + _lines.Where(l => l.ProductId == product.Id).Sum(BaseQuantity);
            if (wanted > available)
                SD.Notify(string.Format(Lang.Warn_QuantityShort, product.Name, AppCulture.FormatInput(available),
                    AppCulture.FormatInput(wanted)), NotifyKind.Info);
        }
        if (_type == DocumentType.SaleReturn)
            await WarnIfNeverPurchased(product);
        var source = _type == DocumentType.SaleReturn
            ? _saleReturnSourceLines.FirstOrDefault(l => l.ProductId == product.Id && l.UnitId == unit.Id)
            : null;
        // Returned against the invoice: refunded at most at what the customer paid a unit (after its discounts), as posting does.
        if (source is { Quantity: > 0 } && price - unitDiscount > Math.Round(source.NetAmount / source.Quantity, 4))
        {
            price = Math.Round(source.NetAmount / source.Quantity, 4);
            discount = 0;
            percent = false;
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
            Price = AppCulture.FormatInput(price),
            Discount = AppCulture.FormatInput(discount),
            DiscountPercent = percent,
        });
        if (_type == DocumentType.SaleReturn) WarnSourceQuantityExceeded(_lines[^1]);
        LinesGrid.ScrollIntoView(_lines[^1]);
        ResetEntry();
        UpdateDirtyMark();
        ProductPicker.FocusSearch();
    }

    private static decimal BaseQuantity(LineVm line) =>
        AppCulture.TryParseInput(line.Quantity, out var q) ? q * (line.Units.FirstOrDefault(u => u.Id == line.UnitId)?.Factor ?? 1) : 0;

    /// <summary>Adds a scanned product (or one more of the same packaging) with its listed price.</summary>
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
        _lines.Add(new LineVm
        {
            ProductId = p.Id, ProductName = p.Name, WarehouseName = (CmbWarehouse.SelectedItem as Warehouse)?.Name ?? "",
            Units = p.Units.Where(u => u.IsActive).ToList(), UnitId = unit.Id, Notes = p.Notes,
            TrackBatches = p.TrackBatches, Price = AppCulture.FormatInput(ShowsPrice ? ListedPrice(unit) : 0),
        });
        LinesGrid.ScrollIntoView(_lines[^1]);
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

    /// <summary>The bin of a line: asks, removes it, and the totals follow at once.</summary>
    private void RemoveLine(LineVm line)
    {
        if (!Editable || !DialogWindow.Confirm(string.Format(Lang.Ask_RemoveLine, line.ProductName))) return;
        _lines.Remove(line);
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
        var returnedQuantity = _lines.Where(l => l.ProductId == line.ProductId).Sum(BaseQuantity);
        if (sourceQuantity > 0 && returnedQuantity > sourceQuantity)
            SD.Notify(string.Format(Lang.Warn_ReturnExceedsInvoice, line.ProductName,
                AppCulture.FormatInput(returnedQuantity), AppCulture.FormatInput(sourceQuantity)), NotifyKind.Info);
    }

    // ── header ───────────────────────────────────────────────────

    /// <summary>A name typed by hand that is not a registered customer's sells to the cash customer under that name.</summary>
    private void CustomerPicker_SearchTextChanged(object? sender, EventArgs e)
    {
        if (_loading) return;
        Touch();
        UpdateTitle();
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
        if (_refreshingAccounts) return; // the same account, offered again in a reloaded list
        if (IsSaleSide && !_updatingAccountFromSearch && CmbAccount.SelectedItem is Account selected)
            CustomerPicker.SetSearchText(selected.Name);
        Touch();
        UpdateTitle();
        UpdateContact();
        // Another account: the paid amount follows the net again until it is typed.
        _paidTyped = false;
        var accountId = CmbAccount.SelectedValue as int?;
        if (_loading) return;
        _ = ShowLastPrice();
        if (IsReturn) await FillSources();
        _accountBalances = [];
        if (accountId is int id && HasMoney)
        {
            var balances = await _docs.AccountBalances(id);
            if ((CmbAccount.SelectedValue as int?) == id) _accountBalances = balances;
        }
        // A customer's default price level applies to new sales.
        if (CmbAccount.SelectedItem is Account { DefaultPriceLevel: { } lvl } && IsSaleSide)
            CmbLevel.SelectedValue = lvl;
        UpdateTotals();
    }

    /// <summary>
    /// Address and phone of the chosen account, from its card. On the sale side both may be typed, and they are kept
    /// in the document itself, so a walk-in customer needs no card (and a card's own values stay as they are).
    /// </summary>
    private void UpdateContact()
    {
        var account = CmbAccount.SelectedItem as Account;
        var cash = account?.SystemCode == SystemAccounts.CashCustomer;
        _updatingContact = true;
        var sameDoc = StoresContact && _doc is not null && _doc.AccountId == account?.Id;
        TxtCustomerAddress.Text = sameDoc && _doc!.CustomerAddress is { } keptAddress ? keptAddress : cash ? "" : account?.Address ?? "";
        TxtCustomerPhone.Text = sameDoc && _doc!.CustomerPhone is { } kept ? kept : cash ? "" : account?.Phone ?? "";
        _updatingContact = false;
        foreach (var box in new[] { TxtCustomerPhone, TxtCustomerAddress })
        {
            box.IsReadOnly = !StoresContact || !Editable;
            box.IsTabStop = StoresContact && Editable;
        }
    }

    private void Phone_Changed(object sender, TextChangedEventArgs e)
    {
        if (!_updatingContact) Touch();
    }

    private void Notes_Changed(object sender, TextChangedEventArgs e) => Touch();

    private void Date_Changed(object? sender, SelectionChangedEventArgs e) => Touch();

    private void Field_Changed(object sender, SelectionChangedEventArgs e) => Touch();

    private async void Warehouse_Changed(object sender, SelectionChangedEventArgs e)
    {
        var warehouse = CmbWarehouse.SelectedItem as Warehouse;
        foreach (var line in _lines) line.WarehouseName = warehouse?.Name ?? "";
        Touch();
        // The tiles show the stock of the warehouse sold from.
        if (_ready) await LoadCatalog();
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
        ResetEntry();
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
            var product = await _products.Get(l.ProductId);
            _lines.Add(new LineVm
            {
                ProductId = l.ProductId, ProductName = l.Product?.Name ?? "", Units = product?.Units ?? [], UnitId = l.UnitId,
                Notes = product?.Notes, SourceLineId = l.Id, Quantity = "0",
                Price = l.Quantity == 0 ? "0" : AppCulture.FormatInput(Math.Round(l.NetAmount / l.Quantity, 4)), MaxQuantity = l.Quantity,
            });
        }
        CmbCurrency.SelectedValue = src.Currency;
    }

    private async Task LoadSaleReturnSource(int sourceId)
    {
        var source = await _docs.Get(sourceId);
        if (source is null || CmbSource.SelectedValue is not int selectedId || selectedId != sourceId) return;
        _saleReturnSourceLines = source.Lines;
    }

    private void Pricing_Changed(object sender, SelectionChangedEventArgs e)
    {
        Touch();
        if (_type == DocumentType.Sale)
            foreach (var line in _lines)
                line.Price = AppCulture.FormatInput(ListedPrice(line.Units.FirstOrDefault(u => u.Id == line.UnitId)));
        if (_entryUnit is not null && (IsSaleSide || _type == DocumentType.Purchase))
        {
            _updatingEntry = true;
            TxtEntryPrice.Text = AppCulture.FormatInput(ListedPrice(_entryUnit));
            _updatingEntry = false;
            UpdateEntryTotal();
        }
        UpdateTotals();
    }

    /// <summary>The listed price of a packaging: sale price of the level on the sale side, purchase price on a purchase.</summary>
    private decimal ListedPrice(ProductUnit? unit)
    {
        if (unit is null) return 0;
        var currency = (Currency)(CmbCurrency.SelectedValue ?? Currency.IQD);
        if (_type == DocumentType.Purchase)
            return unit.Prices.FirstOrDefault(x => x.PriceKind == ProductPriceKind.Purchase && x.Currency == currency)?.Value ?? 0;
        if (!IsSaleSide) return 0;
        var level = (PriceLevel)(CmbLevel.SelectedValue ?? PriceLevel.Retail);
        return unit.Prices.FirstOrDefault(x => x.PriceKind == ProductPriceKind.Sale
            && x.PriceLevel == level && x.Currency == currency)?.Value ?? 0;
    }

    // ── amounts ──────────────────────────────────────────────────

    private void HeaderDiscountKind_Changed(object sender, SelectionChangedEventArgs e)
    {
        Touch();
        UpdateTotals();
    }

    private void Amounts_Changed(object sender, TextChangedEventArgs e)
    {
        if (_updatingPaid) return;
        if (sender == TxtPaid && !_loading) _paidTyped = TxtPaid.Text.Length > 0;
        Touch();
        UpdateTotals();
    }

    private decimal HeaderDiscountAmount(decimal gross, decimal entered) =>
        HasDiscountKind && CmbHeaderDiscountKind.SelectedValue is true ? Math.Round(gross * entered / 100, 4) : entered;

    private void UpdateTotals()
    {
        var total = _lines.Sum(l => l.Gross);
        AppCulture.TryParseInput(TxtDiscount.Text, out var discountInput);
        var discount = IsReturn ? 0 : HeaderDiscountAmount(total, discountInput);
        var net = total - discount;
        _lastNet = net;
        if (PaysAll && !_paidTyped && !_updatingPaid)
        {
            _updatingPaid = true;
            TxtPaid.Text = AppCulture.FormatInput(net);
            _updatingPaid = false;
        }
        AppCulture.TryParseInput(TxtPaid.Text, out var paid);
        var currency = (Currency)(CmbCurrency.SelectedValue ?? Currency.IQD);
        TxtTotal.Text = AppCulture.FormatMoney(total, currency);
        TxtNet.Text = AppCulture.FormatMoney(net, currency);
        TxtNet.ToolTip = discount > 0 ? $"{Lang.Doc_HeaderDiscount}: {AppCulture.FormatMoney(discount, currency)}" : null;
        TxtRemaining.Text = AppCulture.FormatMoney(net - paid, currency);
        UpdateCashierAmounts(net);

        // The account's balance before this document and after it, in the account's own direction (what a customer
        // owes, what a supplier is owed). A posted document is already in the balance, so "before" takes it out.
        var showBalance = HasMoney && _type != DocumentType.Quotation && CmbAccount.SelectedItem is Account account
            && account.SystemCode != SystemAccounts.CashCustomer && _doc?.Status != DocumentStatus.Reversed;
        ShowBalances(showBalance);
        if (showBalance && CmbAccount.SelectedItem is Account acc)
        {
            var natural = _accountBalances.GetValueOrDefault(currency) * (acc.Kind == AccountKind.Supplier ? -1 : 1);
            var effect = (IsReturn ? -1 : 1) * (net - paid);
            var previous = _doc?.Status == DocumentStatus.Posted && _doc.AccountId == acc.Id ? natural - effect : natural;
            TxtPreviousBalance.Text = AppCulture.FormatMoney(previous, currency);
            TxtCurrentBalance.Text = AppCulture.FormatMoney(previous + effect, currency);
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
            || (TxtPaid.Text.Length > 0 && !AppCulture.TryParseInput(TxtPaid.Text, out _)))
        {
            BtnPlan.IsEnabled = false;
            BtnPlan.Visibility = Visibility.Collapsed;
            return;
        }

        AppCulture.TryParseInput(TxtDiscount.Text, out var discountInput);
        var discount = HeaderDiscountAmount(_lines.Sum(l => l.Gross), discountInput);
        AppCulture.TryParseInput(TxtPaid.Text, out var paid);
        // Shown only while something is left to pay: a fully paid sale has nothing to spread over instalments.
        BtnPlan.IsEnabled = _lines.Sum(l => l.Gross) - discount - paid > 0;
        BtnPlan.Visibility = BtnPlan.IsEnabled ? Visibility.Visible : Visibility.Collapsed;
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
        discount = IsReturn ? 0 : HeaderDiscountAmount(gross, discount);
        if (discount < 0 || discount > gross)
        {
            SD.Notify(Lang.Err_DiscountTooLarge, NotifyKind.Error); // the invoice discount: above the invoice, not a price
            return null;
        }
        // A cash customer handing over more than the net: the document keeps the net, the rest is their change.
        if (PaysAll && paid > gross - discount) paid = gross - discount;
        var d = new Document
        {
            Id = _doc?.Id ?? 0, Type = _type, Date = DateOnly.FromDateTime(DpDate.SelectedDate ?? DateTime.Today),
            AccountId = UsesAccount ? CmbAccount.SelectedValue as int? : null, WarehouseId = CmbWarehouse.SelectedValue as int?,
            CustomerName = IsSaleSide ? CleanCustomerText(CustomerPicker.SearchText) : null,
            CustomerPhone = StoresContact ? CleanCustomerText(TxtCustomerPhone.Text) : null,
            CustomerAddress = StoresContact ? CleanCustomerText(TxtCustomerAddress.Text) : null,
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
            disc = LineVm.UnitDiscount(price, disc, l.DiscountPercent);
            if (disc < 0 || disc > price)
            {
                SD.Notify(Lang.Err_DiscountExceedsPrice, NotifyKind.Error);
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
        UpdateDirtyMark();
        ApplyState();
        await LoadHelper();
        return r.Value;
    }

    /// <summary>True while a save or a post runs: a second click or F9 meanwhile is ignored, so it cannot save a second draft.</summary>
    private bool _busy;

    /// <summary>The last document posted on this page: printing and PDF stay at hand for it once the form is cleared for the next one.</summary>
    private Document? _lastPosted;

    /// <summary>What print and PDF act on: the posted document shown, or on a new form the last one posted here.</summary>
    private Document? Printable => _doc?.Status is DocumentStatus.Posted or DocumentStatus.Reversed ? _doc : _doc is null ? _lastPosted : null;

    private async Task Save()
    {
        if (!Editable || _busy) return;
        _busy = true;
        try { if (await SaveDraft(notify: true) is not null) NewDocument(); }
        finally { _busy = false; }
    }

    /// <summary>Saves, then posts with one key per attempt so a resend never posts twice.</summary>
    private async Task Post(bool openPlan = false)
    {
        if (!Editable || _busy) return;
        _busy = true;
        try { await PostOnce(openPlan); }
        finally { _busy = false; }
    }

    private async Task PostOnce(bool openPlan)
    {
        // A cash customer has no account to owe on: less than the net is refused here, with the way to sell on credit.
        AppCulture.TryParseInput(TxtPaid.Text, out var handed);
        if (PaysAll && _paidTyped && handed < _lastNet)
        {
            SD.Notify(IsReturn ? Lang.Err_CashCustomerRefundsAll : Lang.Err_CashCustomerPaysLess, NotifyKind.Error);
            TxtPaid.Focus();
            return;
        }
        var change = PaysAll && _paidTyped ? handed - _lastNet : 0;
        var id = await SaveDraft(notify: false);
        if (id is null) return;
        // A sale on credit past the customer's limit: refused when the shop says so (the service refuses it too), else asked first.
        if (_type == DocumentType.Sale && await _docs.CreditCheck(id.Value) is { } over)
        {
            var amounts = new object[] { AppCulture.FormatMoney(over.Limit, Currency.IQD),
                AppCulture.FormatMoney(over.Owed, Currency.IQD), AppCulture.FormatMoney(over.After, Currency.IQD) };
            if (over.Refuses)
            {
                DialogWindow.Alert(string.Format(Lang.Err_OverCreditLimitDetail, amounts), DialogKind.Danger);
                return;
            }
            if (!DialogWindow.Confirm(string.Format(Lang.Ask_CreditLimit, amounts))) return;
        }
        _postKey ??= Guid.NewGuid().ToString("N");
        BtnPost.IsEnabled = false;
        BtnPlan.IsEnabled = false;
        try
        {
            var r = await _docs.Post(id.Value, _postKey);
            if (!SD.Report(r)) return;
            SD.Notify(string.Format(Lang.Doc_PostedMsg, r.Value!.Number)
                + (change > 0 ? " " + string.Format(Lang.Msg_ChangeDue, AppCulture.FormatMoney(change, (Currency)(CmbCurrency.SelectedValue ?? Currency.IQD))) : ""),
                NotifyKind.Success);
            // Posting does not print: the print and PDF buttons stay for this document, read back as stored, until the next one.
            _lastPosted = await _docs.Get(id.Value);
            await LoadHelper();
            if (openPlan) await OpenInstallmentPlan(id.Value);
            NewDocument();
            // The stock on the tiles follows what was just sold.
            await LoadCatalog();
        }
        finally
        {
            BtnPost.IsEnabled = true;
            UpdatePlanButton();
        }
    }

    private async void Post_Click(object sender, RoutedEventArgs e) => await Post();
    private async void Save_Click(object sender, RoutedEventArgs e) => await Save();
    private void New_Click(object sender, RoutedEventArgs e) => NewDocument();

    private async void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (_doc is null || !SD.Confirm(Lang.Ask_DeleteDraft)) return;
        if (SD.Report(await _docs.DeleteDraft(_doc.Id), Lang.Msg_Deleted))
        {
            _documentDirty = false;
            ResetEntry();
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

    // ── print and export of the saved document ───────────────────

    private string ExportTitle => _doc?.Number is long number ? $"{EnumText.For(_type)} #{number}" : EnumText.For(_type);

    private void Print_Click(object sender, RoutedEventArgs e)
    {
        if (Printable is { } d) Printing.Open(Printing.DocumentHtml(d));
    }

    private async void Pdf_Click(object sender, RoutedEventArgs e)
    {
        if (Printable is not { } d) return;
        BtnPdf.IsEnabled = false;
        // A file is read on a screen or sent on: always the A4 invoice, whatever paper this device prints on.
        try { await Exporter.SavePdf(Printing.DocumentPdfHtml(d), d.Number is long n ? $"{EnumText.For(d.Type)} #{n}" : EnumText.For(d.Type)); }
        finally { BtnPdf.IsEnabled = true; }
    }

    /// <summary>The lines as the table shows them, with the amounts under them.</summary>
    private void Excel_Click(object sender, RoutedEventArgs e)
    {
        if (_doc is null) return;
        var summary = new List<(string, string)> { (Lang.Doc_Total, TxtTotal.Text) };
        if (FNet.IsVisible) summary.Add((Lang.Doc_Net, TxtNet.Text));
        if (FPaid.IsVisible) summary.Add((FPaid.Label ?? "", TxtPaid.Text));
        if (FRemaining.IsVisible) summary.Add((Lang.Doc_Remaining, TxtRemaining.Text));
        var subtitle = $"{DpDate.SelectedDate:yyyy/MM/dd}  {(IsSaleSide ? CustomerPicker.SearchText : (CmbAccount.SelectedItem as Account)?.Name)}";
        var table = Exporter.FromGrid(LinesGrid, ExportTitle, subtitle.Trim(), summary);
        if (table.Rows.Count == 0) { SD.Notify(Lang.Export_Nothing); return; }
        Exporter.SaveExcel(table);
    }

    // ── previous documents ───────────────────────────────────────

    private async void Helper_Checked(object sender, RoutedEventArgs e)
    {
        if (_initialized) await LoadHelper();
    }

    private async void Find_Changed(object sender, TextChangedEventArgs e)
    {
        if (_initialized) await LoadHelper();
    }

    private async void Docs_DoubleClick(object sender, MouseButtonEventArgs e) => await OpenHelperRow();

    private async void Docs_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        await OpenHelperRow();
    }

    private async Task OpenHelperRow()
    {
        if (LstDocs.SelectedItem is not HelperRow row) return;
        if (IsDirty && !DialogWindow.Confirm(Lang.Ask_DiscardChanges)) return;
        await Load(row.Id);
    }
}
