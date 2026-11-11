using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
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
    public bool TrackBatches { get; init; }
    public List<ProductUnit> Units { get; init; } = [];
    public int? SourceLineId { get; init; }
    /// <summary>Returns: quantity still returnable on the original line.</summary>
    public decimal? MaxQuantity { get; init; }
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(NetText))] private int _unitId;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(NetText))] private string _quantity = "1";
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(NetText))] private string _price = "0";
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(NetText))] private string _discount = "0";
    [ObservableProperty] private string? _batchNo;
    [ObservableProperty] private DateTime? _expiry;
    [ObservableProperty] private bool _toDamaged;

    public decimal Gross => AppCulture.TryParseInput(Quantity, out var q) && AppCulture.TryParseInput(Price, out var p)
        && AppCulture.TryParseInput(Discount, out var d) ? Calc.LineGross(q, p, d) : 0;
    public string NetText => Gross.ToString("#,0.####", AppCulture.Culture);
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
    private Document? _doc;
    private string? _postKey;
    private bool _initialized;
    private bool _loading;

    public bool IsDirty { get; private set; }

    private bool IsReturn => _type is DocumentType.SaleReturn or DocumentType.PurchaseReturn;
    private bool IsSaleSide => _type is DocumentType.Sale or DocumentType.SaleReturn or DocumentType.Quotation;
    private bool HasMoney => _type is DocumentType.Sale or DocumentType.Purchase or DocumentType.SaleReturn or DocumentType.PurchaseReturn
        or DocumentType.Quotation;
    private bool Editable => _doc is null || _doc.Status == DocumentStatus.Draft;

    public PageDocument(DocumentType type, bool cashier = false)
    {
        InitializeComponent();
        _type = type;
        _cashier = cashier;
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
        _lines.CollectionChanged += (_, _) => { Touch(); UpdateTotals(); };
        LinesGrid.CellEditEnding += (_, _) => Dispatcher.BeginInvoke(() => { Touch(); UpdateTotals(); });

        FAccount.Visibility = type is DocumentType.OpeningStock or DocumentType.Transfer or DocumentType.Damage or DocumentType.StockAdjustment
            ? Visibility.Collapsed : Visibility.Visible;
        LblAccount.Text = IsSaleSide ? Lang.Lbl_Customer : type is DocumentType.Purchase or DocumentType.PurchaseReturn ? Lang.Lbl_Supplier : Lang.Lbl_CounterAccount;
        FTarget.Visibility = type == DocumentType.Transfer ? Visibility.Visible : Visibility.Collapsed;
        LblWarehouse.Text = type == DocumentType.Transfer ? Lang.Lbl_FromWarehouse : Lang.Lbl_Warehouse;
        FSource.Visibility = IsReturn ? Visibility.Visible : Visibility.Collapsed;
        FCurrency.Visibility = HasMoney && !IsReturn ? Visibility.Visible : Visibility.Collapsed;
        FLevel.Visibility = type is DocumentType.Sale or DocumentType.Quotation ? Visibility.Visible : Visibility.Collapsed;
        FDiscount.Visibility = HasMoney && !IsReturn ? Visibility.Visible : Visibility.Collapsed;
        FPaid.Visibility = HasMoney && type != DocumentType.Quotation ? Visibility.Visible : Visibility.Collapsed;
        FRemaining.Visibility = FPaid.Visibility;
        LblPaid.Text = IsReturn ? Lang.Doc_Refund : Lang.Doc_Paid;
        EntryBar.Visibility = IsReturn ? Visibility.Collapsed : Visibility.Visible;
        BtnConvert.Visibility = type == DocumentType.Quotation ? Visibility.Visible : Visibility.Collapsed;
        BtnPlan.Visibility = type == DocumentType.Sale && SD.User.Has(Permissions.InstallmentsManage) ? Visibility.Visible : Visibility.Collapsed;
        BtnReverse.Visibility = SD.User.Has(Permissions.PostingCancel) ? Visibility.Visible : Visibility.Collapsed;
        CmbCurrency.ItemsSource = EnumText.Items<Currency>();
        CmbLevel.ItemsSource = EnumText.Items<PriceLevel>();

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
        };
    }

    private int? _pending;

    // ── setup ────────────────────────────────────────────────────

    private void BuildColumns()
    {
        var ltr = (Style)FindResource("Grid.Text.Ltr");
        LinesGrid.Columns.Add(new DataGridTextColumn { Header = Lang.Lbl_ProductName, Binding = new Binding(nameof(LineVm.ProductName)),
            IsReadOnly = true, Width = new DataGridLength(2, DataGridLengthUnitType.Star) });
        var unitCol = new DataGridComboBoxColumn
        {
            Header = Lang.Lbl_UnitName, DisplayMemberPath = "Name", SelectedValuePath = "Id",
            SelectedValueBinding = new Binding(nameof(LineVm.UnitId)) { UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged },
            Width = new DataGridLength(110), ElementStyle = (Style)FindResource("Grid.ComboBox.Display"),
            EditingElementStyle = (Style)FindResource("Grid.ComboBox"), IsReadOnly = IsReturn,
        };
        var itemsSource = new Style(typeof(ComboBox), unitCol.ElementStyle);
        itemsSource.Setters.Add(new Setter(ItemsControl.ItemsSourceProperty, new Binding(nameof(LineVm.Units))));
        unitCol.ElementStyle = itemsSource;
        var editSource = new Style(typeof(ComboBox), unitCol.EditingElementStyle);
        editSource.Setters.Add(new Setter(ItemsControl.ItemsSourceProperty, new Binding(nameof(LineVm.Units))));
        unitCol.EditingElementStyle = editSource;
        LinesGrid.Columns.Add(unitCol);
        LinesGrid.Columns.Add(Num(_type == DocumentType.StockAdjustment ? Lang.Doc_Difference : Lang.Doc_Quantity, nameof(LineVm.Quantity), 100));
        if (_type is not (DocumentType.Transfer or DocumentType.Damage or DocumentType.StockOut or DocumentType.StockAdjustment))
        {
            LinesGrid.Columns.Add(Num(Lang.Lbl_Price, nameof(LineVm.Price), 110, IsReturn));
            if (HasMoney && !IsReturn) LinesGrid.Columns.Add(Num(Lang.Doc_UnitDiscount, nameof(LineVm.Discount), 100));
            LinesGrid.Columns.Add(new DataGridTextColumn { Header = Lang.Doc_LineTotal, Binding = new Binding(nameof(LineVm.NetText)),
                IsReadOnly = true, Width = new DataGridLength(120), ElementStyle = ltr });
        }
        if (_type is DocumentType.OpeningStock or DocumentType.Purchase or DocumentType.StockIn or DocumentType.StockAdjustment)
            LinesGrid.Columns.Add(new DataGridTextColumn { Header = Lang.Doc_BatchNo, Binding = new Binding(nameof(LineVm.BatchNo)) { UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged },
                Width = new DataGridLength(110), EditingElementStyle = (Style)FindResource("Grid.EditBox.Ltr"), ElementStyle = ltr });
        if (_type == DocumentType.SaleReturn)
            LinesGrid.Columns.Add(new DataGridCheckBoxColumn { Header = Lang.Doc_ToDamaged, Binding = new Binding(nameof(LineVm.ToDamaged)) { UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged },
                Width = new DataGridLength(70), ElementStyle = (Style)FindResource("Grid.CheckBox"), EditingElementStyle = (Style)FindResource("Grid.CheckBox") });
        var remove = new DataGridTemplateColumn { Width = new DataGridLength(44), IsReadOnly = true };
        var factory = new FrameworkElementFactory(typeof(Button));
        factory.SetResourceReference(StyleProperty, "Btn.Icon");
        factory.SetValue(Ui.IconProperty, "trash");
        factory.SetValue(ToolTipProperty, Lang.Btn_RemoveRow);
        factory.AddHandler(Button.ClickEvent, new RoutedEventHandler((s, _) =>
        {
            if (Editable && s is FrameworkElement { DataContext: LineVm vm }) _lines.Remove(vm);
        }));
        remove.CellTemplate = new DataTemplate { VisualTree = factory };
        LinesGrid.Columns.Add(remove);
    }

    private DataGridTextColumn Num(string header, string path, double width, bool readOnly = false) => new()
    {
        Header = header, Width = new DataGridLength(width), IsReadOnly = readOnly,
        Binding = new Binding(path) { UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged },
        EditingElementStyle = (Style)FindResource("Grid.EditBox.Ltr"), ElementStyle = (Style)FindResource("Grid.Text.Ltr"),
    };

    private async Task LoadLookups()
    {
        var accounts = SD.Get<AccountDataServices>();
        AccountKind[] kinds = IsSaleSide ? [AccountKind.Customer]
            : _type is DocumentType.Purchase or DocumentType.PurchaseReturn ? [AccountKind.Supplier]
            : [AccountKind.Customer, AccountKind.Supplier, AccountKind.Expense];
        var all = await accounts.List(includeInactive: false);
        CmbAccount.ItemsSource = all.Where(a => kinds.Contains(a.Kind)).ToList();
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
        _loading = true;
        _doc = null;
        _postKey = null;
        _lines.Clear();
        DpDate.SelectedDate = DateTime.Today;
        TxtNotes.Text = TxtDiscount.Text = TxtPaid.Text = "";
        CmbCurrency.SelectedValue = Currency.IQD;
        CmbLevel.SelectedValue = PriceLevel.Retail;
        CmbWarehouse.SelectedValue = (CmbWarehouse.ItemsSource as List<Warehouse>)?.FirstOrDefault(w => w.IsDefault)?.Id
                                     ?? (CmbWarehouse.ItemsSource as List<Warehouse>)?.FirstOrDefault()?.Id;
        CmbTarget.SelectedIndex = -1;
        CmbSource.ItemsSource = null;
        CmbCashBox.SelectedIndex = (CmbCashBox.ItemsSource as List<Account>)?.Count == 1 ? 0 : -1;
        var cashCustomer = (CmbAccount.ItemsSource as List<Account>)?.FirstOrDefault(a => a.SystemCode == SystemAccounts.CashCustomer);
        if (_cashier && cashCustomer is not null) CmbAccount.SelectedValue = cashCustomer.Id; else CmbAccount.SelectedIndex = -1;
        _loading = false;
        ApplyState();
        IsDirty = false;
        UpdateTotals();
        (_cashier ? TxtBarcode : (Control)CmbAccount).Focus();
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
        DpDate.SelectedDate = d.Date.ToDateTime(TimeOnly.MinValue);
        CmbAccount.SelectedValue = d.AccountId;
        if (IsReturn) await FillSources();
        CmbSource.SelectedValue = d.SourceDocumentId;
        CmbWarehouse.SelectedValue = d.WarehouseId;
        CmbTarget.SelectedValue = d.TargetWarehouseId;
        CmbCurrency.SelectedValue = d.Currency;
        CmbLevel.SelectedValue = d.PriceLevel ?? PriceLevel.Retail;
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
                ProductId = l.ProductId, ProductName = l.Product?.Name ?? "", Units = units, UnitId = l.UnitId, TrackBatches = l.Product?.TrackBatches == true,
                SourceLineId = l.SourceLineId, Quantity = AppCulture.FormatInput(l.Quantity), Price = AppCulture.FormatInput(l.Price),
                Discount = AppCulture.FormatInput(l.LineDiscount), BatchNo = l.BatchNo, ToDamaged = l.ToDamaged,
            });
        }
        _loading = false;
        ApplyState();
        IsDirty = false;
        UpdateTotals();
    }

    private void ApplyState()
    {
        var editable = Editable;
        foreach (var c in new Control[] { CmbAccount, CmbWarehouse, CmbTarget, CmbSource, CmbCurrency, CmbLevel, DpDate, TxtNotes, TxtDiscount, TxtPaid, CmbCashBox })
            c.IsEnabled = editable;
        LinesGrid.IsReadOnly = !editable;
        EntryBar.IsEnabled = editable;
        BtnPost.IsEnabled = editable;
        BtnSave.IsEnabled = editable;
        BtnDelete.Visibility = editable && _doc is not null ? Visibility.Visible : Visibility.Collapsed;
        BtnReverse.IsEnabled = _doc?.Status == DocumentStatus.Posted && _doc.ReversalOfId is null && _type != DocumentType.Quotation;
        BtnConvert.IsEnabled = _doc?.Status == DocumentStatus.Posted;
        BtnPlan.IsEnabled = _doc?.Status == DocumentStatus.Posted;
        BtnPrint.IsEnabled = _doc?.Status is DocumentStatus.Posted or DocumentStatus.Reversed;
        TxtNumber.Text = _doc?.Number is null ? "" : $"#{_doc.Number}";
        var (text, fg, bg) = _doc?.Status switch
        {
            DocumentStatus.Posted => (Lang.Doc_StatusPosted, "Success", "Success.Subtle"),
            DocumentStatus.Reversed => (Lang.Doc_StatusReversed, "Danger", "Danger.Subtle"),
            _ => (_doc is null ? Lang.Doc_StatusNew : Lang.Doc_StatusDraft, "Text.Secondary", "Surface.Hover"),
        };
        TxtStatus.Text = text;
        TxtStatus.SetResourceReference(TextBlock.ForegroundProperty, fg);
        StatusPill.SetResourceReference(Border.BackgroundProperty, bg);
    }

    private void Touch()
    {
        if (!_loading) IsDirty = true;
    }

    // ── entry ────────────────────────────────────────────────────

    private async void Barcode_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || string.IsNullOrWhiteSpace(TxtBarcode.Text)) return;
        e.Handled = true;
        var hit = await _products.FindByBarcode(TxtBarcode.Text);
        if (hit is null)
        {
            SD.Notify(string.Format(Lang.Err_BarcodeNotFound, TxtBarcode.Text.Trim()), NotifyKind.Error);
            TxtBarcode.SelectAll();
            return;
        }
        await AddProduct(hit.ProductId, hit.UnitId);
        TxtBarcode.Clear();
        TxtBarcode.Focus(); // after a scan the cursor goes back to the barcode field (analysis p.5)
    }

    private async void Product_TextChanged(object sender, TextChangedEventArgs e)
    {
        var text = TxtProduct.Text.Trim();
        if (text.Length < 2) { ProductPopup.IsOpen = false; return; }
        var rows = await _products.Search(text, includeInactive: false, take: 30);
        LstProducts.ItemsSource = rows;
        LstProducts.SelectedIndex = rows.Count > 0 ? 0 : -1;
        ProductPopup.IsOpen = rows.Count > 0;
    }

    private async void Product_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Down && ProductPopup.IsOpen) { LstProducts.Focus(); e.Handled = true; }
        else if (e.Key == Key.Enter && LstProducts.SelectedItem is ProductRow r) { e.Handled = true; await PickProduct(r); }
    }

    private async void Products_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && LstProducts.SelectedItem is ProductRow r) { e.Handled = true; await PickProduct(r); }
    }

    private async void Products_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (LstProducts.SelectedItem is ProductRow r) await PickProduct(r);
    }

    private async Task PickProduct(ProductRow r)
    {
        ProductPopup.IsOpen = false;
        TxtProduct.Clear();
        await AddProduct(r.Id, null);
        TxtProduct.Focus();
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
            UpdateTotals();
            return;
        }
        var currency = (Currency)(CmbCurrency.SelectedValue ?? Currency.IQD);
        var level = (PriceLevel)(CmbLevel.SelectedValue ?? PriceLevel.Retail);
        var listed = IsSaleSide ? unit.Prices.FirstOrDefault(x => x.PriceLevel == level && x.Currency == currency)?.Value ?? 0 : 0;
        _lines.Add(new LineVm
        {
            ProductId = p.Id, ProductName = p.Name, Units = p.Units.Where(u => u.IsActive).ToList(), UnitId = unit.Id,
            TrackBatches = p.TrackBatches, Price = AppCulture.FormatInput(listed),
        });
        LinesGrid.ScrollIntoView(_lines[^1]);
    }

    private async void Account_Changed(object sender, SelectionChangedEventArgs e)
    {
        Touch();
        if (_loading) return;
        if (IsReturn) await FillSources();
        // A customer's default price level applies to new sales.
        if (CmbAccount.SelectedItem is Account { DefaultPriceLevel: { } lvl } && _type is DocumentType.Sale or DocumentType.Quotation)
            CmbLevel.SelectedValue = lvl;
    }

    private async Task FillSources()
    {
        if (CmbAccount.SelectedValue is not int acc) { CmbSource.ItemsSource = null; return; }
        var sourceType = _type == DocumentType.SaleReturn ? DocumentType.Sale : DocumentType.Purchase;
        var rows = await _docs.List(sourceType, accountId: acc, take: 300, includeDrafts: false);
        CmbSource.ItemsSource = rows.Where(r => r.Status == DocumentStatus.Posted)
            .Select(r => new Choice<int?>(r.Id, $"#{r.Number}  {r.Date:yyyy/MM/dd}  {r.Total:#,0.##}")).ToList();
    }

    /// <summary>Returns: the original invoice's lines, with the quantity to return entered per line.</summary>
    private async void Source_Changed(object sender, SelectionChangedEventArgs e)
    {
        Touch();
        if (_loading || CmbSource.SelectedValue is not int id) return;
        var src = await _docs.Get(id);
        if (src is null) return;
        _lines.Clear();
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

    private void Pricing_Changed(object sender, SelectionChangedEventArgs e) => Touch();
    private void Amounts_Changed(object sender, TextChangedEventArgs e) { Touch(); UpdateTotals(); }

    private void UpdateTotals()
    {
        var total = _lines.Sum(l => l.Gross);
        AppCulture.TryParseInput(TxtDiscount.Text, out var discount);
        AppCulture.TryParseInput(TxtPaid.Text, out var paid);
        var net = IsReturn ? _lines.Sum(l => l.Gross) : total - discount;
        var currency = (Currency)(CmbCurrency.SelectedValue ?? Currency.IQD);
        TxtTotal.Text = AppCulture.FormatMoney(total, currency);
        TxtNet.Text = AppCulture.FormatMoney(net, currency);
        TxtRemaining.Text = AppCulture.FormatMoney(net - paid, currency);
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
        var d = new Document
        {
            Id = _doc?.Id ?? 0, Type = _type, Date = DateOnly.FromDateTime(DpDate.SelectedDate ?? DateTime.Today),
            AccountId = CmbAccount.SelectedValue as int?, WarehouseId = CmbWarehouse.SelectedValue as int?,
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
            if (IsReturn && q == 0) continue; // only lines with a quantity to return
            d.Lines.Add(new DocumentLine
            {
                ProductId = l.ProductId, UnitId = l.UnitId, Quantity = q, Price = price, LineDiscount = disc, SourceLineId = l.SourceLineId,
                BatchNo = l.BatchNo, ExpiryDate = l.Expiry is null ? null : DateOnly.FromDateTime(l.Expiry.Value), ToDamaged = l.ToDamaged,
            });
        }
        return d;
    }

    private async Task<int?> SaveDraft(bool notify)
    {
        var d = ReadForm();
        if (d is null) return null;
        var r = await _docs.SaveDraft(d);
        if (!SD.Report(r, notify ? Lang.Doc_DraftSaved : null)) return null;
        _doc = await _docs.Get(r.Value);
        IsDirty = false;
        ApplyState();
        await LoadHelper();
        return r.Value;
    }

    private async Task Save()
    {
        if (Editable) await SaveDraft(notify: true);
    }

    /// <summary>Saves, then posts with one key per attempt so a resend never posts twice.</summary>
    private async Task Post()
    {
        if (!Editable) return;
        var id = await SaveDraft(notify: false);
        if (id is null) return;
        _postKey ??= Guid.NewGuid().ToString("N");
        BtnPost.IsEnabled = false;
        try
        {
            var r = await _docs.Post(id.Value, _postKey);
            if (!SD.Report(r)) return;
            SD.Notify(string.Format(Lang.Doc_PostedMsg, r.Value!.Number), NotifyKind.Success);
            await Load(id.Value);
            await LoadHelper();
            if (_cashier) NewDocument();
        }
        finally
        {
            BtnPost.IsEnabled = Editable;
        }
    }

    private async void Post_Click(object sender, RoutedEventArgs e) => await Post();
    private async void Save_Click(object sender, RoutedEventArgs e) => await Save();
    private void New_Click(object sender, RoutedEventArgs e) => NewDocument();

    private async void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (_doc is null || !SD.Confirm(Lang.Ask_DeleteDraft)) return;
        if (SD.Report(await _docs.DeleteDraft(_doc.Id), Lang.Msg_Deleted)) { IsDirty = false; NewDocument(); await LoadHelper(); }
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

    private void Plan_Click(object sender, RoutedEventArgs e)
    {
        if (_doc is null) return;
        Installments.PageInstallments.PendingSaleId = _doc.Id;
        SD.Main?.OpenPage(SM.Find("plan")!);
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
