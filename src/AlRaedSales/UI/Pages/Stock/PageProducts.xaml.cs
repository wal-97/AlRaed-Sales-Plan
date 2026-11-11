using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using AlRaedSales.Controls;
using AlRaedSales.Utils;
using CommunityToolkit.Mvvm.ComponentModel;
using Domain.Models;
using EntityDB.ServicesFolder.MasterFolder;
using Utility;
using Utility.Properties.Langs;

namespace AlRaedSales.UI.Pages.Stock;

/// <summary>Editable packaging row. Numbers are kept as typed text so a save without edits stores the exact value.</summary>
public partial class UnitVm : ObservableObject
{
    public int Id { get; init; }
    [ObservableProperty] private string _name = "";
    [ObservableProperty] private string _factor = "1";
    [ObservableProperty] private string? _barcode;
    [ObservableProperty] private bool _isBase;
    [ObservableProperty] private bool _isActive = true;
    public ObservableCollection<PriceVm> Prices { get; } = [];
}

public partial class PriceVm : ObservableObject
{
    [ObservableProperty] private PriceLevel _priceLevel = PriceLevel.Retail;
    [ObservableProperty] private Currency _currency = Currency.IQD;
    [ObservableProperty] private string _value = "0";
}

/// <summary>Product card (analysis p.3): basic data, packagings with barcode and factor, prices per packaging.</summary>
public partial class PageProducts : UserControl, IDirtyAware
{
    private readonly ProductDataServices _svc = SD.Get<ProductDataServices>();
    private readonly ObservableCollection<UnitVm> _units = [];
    private int _id;
    private int? _storedGroupId;
    private int? _storedCompanyId;
    private bool _initialized;

    public bool IsDirty => Layout.IsDirty;

    public PageProducts()
    {
        InitializeComponent();
        CmbKind.ItemsSource = EnumText.Items<ProductKind>();
        CmbCurrency.ItemsSource = EnumText.Items<Currency>();
        BuildUnitColumns();
        BuildPriceColumns();
        UnitsGrid.ItemsSource = _units;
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
        // Inactive entries are included so a product that still points at one keeps it when saved unchanged.
        var groups = await SD.Get<GroupDataServices>().List(includeInactive: true);
        var companies = await SD.Get<CompanyDataServices>().List(includeInactive: true);

        var groupItems = new List<Choice<int?>> { new(null, Lang.None) };
        groupItems.AddRange(groups.Select(g => new Choice<int?>(g.Id, g.Name)));
        CmbGroup.ItemsSource = groupItems;
        var companyItems = new List<Choice<int?>> { new(null, Lang.None) };
        companyItems.AddRange(companies.Select(c => new Choice<int?>(c.Id, c.Name)));
        CmbCompany.ItemsSource = companyItems;

        var keepGroup = CmbFilterGroup.SelectedValue;
        var keepCompany = CmbFilterCompany.SelectedValue;
        var fg = new List<Choice<int?>> { new(null, Lang.AllGroups) };
        fg.AddRange(groups.Select(g => new Choice<int?>(g.Id, g.Name)));
        CmbFilterGroup.ItemsSource = fg;
        if (keepGroup is null) CmbFilterGroup.SelectedIndex = 0; else CmbFilterGroup.SelectedValue = keepGroup;
        var fc = new List<Choice<int?>> { new(null, Lang.AllCompanies) };
        fc.AddRange(companies.Select(c => new Choice<int?>(c.Id, c.Name)));
        CmbFilterCompany.ItemsSource = fc;
        if (keepCompany is null) CmbFilterCompany.SelectedIndex = 0; else CmbFilterCompany.SelectedValue = keepCompany;
    }

    private void BuildUnitColumns()
    {
        UnitsGrid.Columns.Add(EditText(Lang.Lbl_UnitName, nameof(UnitVm.Name), 1.2, false, 60));
        UnitsGrid.Columns.Add(EditText(Lang.Lbl_Factor, nameof(UnitVm.Factor), 0.9, true, 18));
        UnitsGrid.Columns.Add(EditText(Lang.Lbl_Barcode, nameof(UnitVm.Barcode), 1.4, true, 64));
        UnitsGrid.Columns.Add(CheckColumn(Lang.Lbl_IsBase, nameof(UnitVm.IsBase)));
        UnitsGrid.Columns.Add(CheckColumn(Lang.Lbl_Active, nameof(UnitVm.IsActive)));
    }

    private void BuildPriceColumns()
    {
        PricesGrid.Columns.Add(ComboColumn(Lang.Lbl_PriceLevel, EnumText.Items<PriceLevel>(), nameof(PriceVm.PriceLevel)));
        PricesGrid.Columns.Add(ComboColumn(Lang.Lbl_Currency, EnumText.Items<Currency>(), nameof(PriceVm.Currency)));
        PricesGrid.Columns.Add(EditText(Lang.Lbl_Price, nameof(PriceVm.Value), 1, true, 18));
    }

    // Editing elements use the named styles of Themes/DataGrid.xaml (never a bare new Style).
    private DataGridTextColumn EditText(string header, string path, double star, bool ltr, int maxLength)
    {
        var edit = new Style(typeof(TextBox), (Style)FindResource(ltr ? "Grid.EditBox.Ltr" : "Grid.EditBox"));
        edit.Setters.Add(new Setter(TextBox.MaxLengthProperty, maxLength));
        return new DataGridTextColumn
        {
            Header = header, Width = new DataGridLength(star, DataGridLengthUnitType.Star),
            Binding = new Binding(path) { UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged },
            EditingElementStyle = edit,
            ElementStyle = ltr ? (Style)FindResource("Grid.Text.Ltr") : null,
        };
    }

    private DataGridCheckBoxColumn CheckColumn(string header, string path) => new()
    {
        Header = header, Width = new DataGridLength(64),
        Binding = new Binding(path) { UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged },
        ElementStyle = (Style)FindResource("Grid.CheckBox"),
        EditingElementStyle = (Style)FindResource("Grid.CheckBox"),
    };

    private DataGridComboBoxColumn ComboColumn<T>(string header, List<Choice<T>> items, string path) => new()
    {
        Header = header, ItemsSource = items, DisplayMemberPath = "Text", SelectedValuePath = "Value",
        SelectedValueBinding = new Binding(path), Width = new DataGridLength(1, DataGridLengthUnitType.Star),
        ElementStyle = (Style)FindResource("Grid.ComboBox.Display"),
        EditingElementStyle = (Style)FindResource("Grid.ComboBox"),
    };

    private async Task Reload(int? select = null)
    {
        if (!_initialized) return;
        var rows = await _svc.Search(TxtSearch.Text, (int?)CmbFilterGroup.SelectedValue, (int?)CmbFilterCompany.SelectedValue,
            includeInactive: ChkShowInactive.IsChecked == true);
        ListGrid.ItemsSource = rows;
        TxtCount.Text = string.Format(Lang.Fmt_Count, rows.Count);
        if (select is not null) ListGrid.SelectedItem = rows.FirstOrDefault(r => r.Id == select);
    }

    private async void Clear()
    {
        await LoadLookups(); // pick up groups / companies added meanwhile
        // Reset the identity together with the fields, after the await: if a row was opened while the lists were
        // loading, a blank "new" form must never keep that row's id (saving it would overwrite the product).
        _id = 0;
        _storedGroupId = _storedCompanyId = null;
        Layout.FormTitle = Lang.Product_New;
        TxtName.Text = TxtNotes.Text = "";
        CmbKind.SelectedValue = ProductKind.Standard;
        CmbCurrency.SelectedValue = Currency.IQD;
        CmbGroup.SelectedIndex = 0;
        CmbCompany.SelectedIndex = 0;
        ChkBatches.IsChecked = false;
        ChkCashier.IsChecked = true;
        ChkActive.IsChecked = true;
        _units.Clear();
        var baseUnit = new UnitVm { Name = Lang.Default_BaseUnit, Factor = "1", IsBase = true };
        baseUnit.Prices.Add(new PriceVm());
        _units.Add(baseUnit);
        UnitsGrid.SelectedItem = baseUnit;
        ListGrid.SelectedItem = null;
        Layout.MarkClean();
        TxtName.Focus();
    }

    private async void List_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ListGrid.SelectedItem is not ProductRow row) return;
        var p = await _svc.Get(row.Id);
        if (p is null) return;
        await Show(p);
    }

    private async Task Show(Product p)
    {
        // A group or company created on another machine after the lists were loaded: reload them first,
        // so the card never shows (and then saves) an empty choice for a stored value.
        if (!Contains(CmbGroup, p.GroupId) || !Contains(CmbCompany, p.CompanyId)) await LoadLookups();

        _id = p.Id;
        _storedGroupId = p.GroupId;
        _storedCompanyId = p.CompanyId;
        Layout.FormTitle = p.Name;
        TxtName.Text = p.Name;
        CmbKind.SelectedValue = p.Kind;
        CmbCurrency.SelectedValue = p.CostCurrency;
        // A null value cannot be selected through SelectedValue; index 0 is the "none" choice.
        if (p.GroupId is null) CmbGroup.SelectedIndex = 0; else CmbGroup.SelectedValue = p.GroupId;
        if (p.CompanyId is null) CmbCompany.SelectedIndex = 0; else CmbCompany.SelectedValue = p.CompanyId;
        ChkBatches.IsChecked = p.TrackBatches;
        ChkCashier.IsChecked = p.ShowInCashier;
        ChkActive.IsChecked = p.IsActive;
        TxtNotes.Text = p.Notes ?? "";
        _units.Clear();
        foreach (var u in p.Units)
        {
            var vm = new UnitVm
            {
                Id = u.Id, Name = u.Name, Factor = Numbers.Edit(u.Factor), Barcode = u.Barcode, IsBase = u.IsBase, IsActive = u.IsActive,
            };
            foreach (var price in u.Prices.OrderBy(x => x.PriceLevel).ThenBy(x => x.Currency))
                vm.Prices.Add(new PriceVm { PriceLevel = price.PriceLevel, Currency = price.Currency, Value = Numbers.Edit(price.Value) });
            _units.Add(vm);
        }
        UnitsGrid.SelectedItem = _units.FirstOrDefault();
        Layout.MarkClean();
    }

    private static bool Contains(ComboBox box, int? id) =>
        id is null || (box.ItemsSource as IEnumerable<Choice<int?>>)?.Any(c => c.Value == id) == true;

    private void Units_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var unit = UnitsGrid.SelectedItem as UnitVm;
        PricesGrid.ItemsSource = unit?.Prices;
        TxtPricesTitle.Text = unit is null ? Lang.Lbl_Prices : string.Format(Lang.Fmt_PricesOf, unit.Name);
    }

    /// <summary>Builds the entity from the form. Returns null (after notifying) when a number cannot be read.</summary>
    private Product? ReadForm()
    {
        UnitsGrid.CommitEdit(DataGridEditingUnit.Row, true);
        PricesGrid.CommitEdit(DataGridEditingUnit.Row, true);

        var p = new Product
        {
            Id = _id, Name = TxtName.Text, Kind = (ProductKind)(CmbKind.SelectedValue ?? ProductKind.Standard),
            CostCurrency = (Currency)(CmbCurrency.SelectedValue ?? Currency.IQD),
            // No selection (-1) means the list did not offer the stored value: keep it rather than clear it.
            GroupId = CmbGroup.SelectedIndex >= 0 ? (int?)CmbGroup.SelectedValue : _storedGroupId,
            CompanyId = CmbCompany.SelectedIndex >= 0 ? (int?)CmbCompany.SelectedValue : _storedCompanyId,
            TrackBatches = ChkBatches.IsChecked == true, ShowInCashier = ChkCashier.IsChecked == true,
            IsActive = ChkActive.IsChecked == true, Notes = TxtNotes.Text,
        };
        foreach (var vm in _units)
        {
            if (!Numbers.TryParse(vm.Factor, out var factor)) { SD.Notify(Lang.Err_FactorPositive, NotifyKind.Error); return null; }
            var unit = new ProductUnit
            {
                Id = vm.Id, Name = vm.Name ?? "", Factor = factor, Barcode = vm.Barcode, IsBase = vm.IsBase, IsActive = vm.IsActive,
            };
            foreach (var pv in vm.Prices)
            {
                if (!Numbers.TryParse(pv.Value, out var value)) { SD.Notify(Lang.Err_PriceInvalid, NotifyKind.Error); return null; }
                unit.Prices.Add(new ProductPrice { PriceLevel = pv.PriceLevel, Currency = pv.Currency, Value = value });
            }
            p.Units.Add(unit);
        }
        return p;
    }

    private async Task Save()
    {
        var p = ReadForm();
        if (p is null) return;
        var r = await _svc.Save(p);
        if (!SD.Report(r, Lang.Msg_Saved)) return;
        var saved = await _svc.Get(r.Value);
        if (saved is not null) await Show(saved);
        await Reload(r.Value);
        Layout.MarkClean();
    }

    private async void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (_id == 0 || !SD.Confirm(Lang.Ask_DeleteProduct)) return;
        if (SD.Report(await _svc.Delete(_id), Lang.Msg_Deleted)) { Clear(); await Reload(); }
    }

    private void AddUnit_Click(object sender, RoutedEventArgs e)
    {
        var unit = new UnitVm { Name = "", Factor = "1" };
        unit.Prices.Add(new PriceVm());
        _units.Add(unit);
        UnitsGrid.SelectedItem = unit;
        Layout.MarkDirty();
    }

    private void RemoveUnit_Click(object sender, RoutedEventArgs e)
    {
        if (UnitsGrid.SelectedItem is UnitVm u && _units.Remove(u)) Layout.MarkDirty();
    }

    private void AddPrice_Click(object sender, RoutedEventArgs e)
    {
        if (UnitsGrid.SelectedItem is not UnitVm u) return;
        var used = u.Prices.Select(p => (p.PriceLevel, p.Currency)).ToHashSet();
        var next = Enum.GetValues<Currency>().SelectMany(c => Enum.GetValues<PriceLevel>().Select(l => (l, c)))
            .FirstOrDefault(x => !used.Contains(x), (PriceLevel.Retail, Currency.IQD));
        u.Prices.Add(new PriceVm { PriceLevel = next.Item1, Currency = next.Item2 });
        Layout.MarkDirty();
    }

    private void RemovePrice_Click(object sender, RoutedEventArgs e)
    {
        if (UnitsGrid.SelectedItem is UnitVm u && PricesGrid.SelectedItem is PriceVm p && u.Prices.Remove(p)) Layout.MarkDirty();
    }

    private void New_Click(object sender, RoutedEventArgs e) => Clear();
    private async void Save_Click(object sender, RoutedEventArgs e) => await Save();
    private async void Filter_Changed(object sender, RoutedEventArgs e) => await Reload();
}
