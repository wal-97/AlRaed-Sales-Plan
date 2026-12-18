using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using AlRaedSales.Controls;
using AlRaedSales.Utils;
using Domain.Models;
using EntityDB.ServicesFolder.MasterFolder;
using EntityDB.ServicesFolder.Posting;
using Utility;
using Utility.Properties.Langs;

namespace AlRaedSales.UI.Pages.Stock;

/// <summary>
/// Stock count (A3): load a warehouse's count sheet, type what was counted, and the differences become one stock
/// adjustment draft, opened in the document screen for review (batches, notes) and posting. Nothing posts from here.
/// </summary>
public partial class PageStockCount : UserControl, IDirtyAware
{
    /// <summary>A sheet line: the books' quantity and, once typed, the counted one and the difference.</summary>
    public sealed class CountLine(CountSheetRow row) : INotifyPropertyChanged
    {
        public CountSheetRow Row { get; } = row;
        public string Product => Row.Product;
        public string? Group => Row.Group;
        public string Unit => Row.Unit;
        public decimal Quantity => Row.Quantity;
        private decimal? _counted;
        public decimal? Counted
        {
            get => _counted;
            set
            {
                if (value < 0) value = null; // a count is never negative
                _counted = value;
                Changed();
                Changed(nameof(Difference));
            }
        }
        public decimal? Difference => Counted is { } c ? c - Quantity : null;
        public event PropertyChangedEventHandler? PropertyChanged;
        private void Changed([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    private readonly ObservableCollection<CountLine> _lines = [];
    private readonly ICollectionView _view;
    private int? _loadedWarehouse;

    public bool IsDirty => _lines.Any(l => l.Counted is not null);

    public PageStockCount()
    {
        InitializeComponent();
        _view = CollectionViewSource.GetDefaultView(_lines);
        _view.Filter = Visible;
        CountGrid.ItemsSource = _view;
        ExportBar.Target = CountGrid;
        ExportBar.Title = Lang.Nav_StockCount;
        ExportBar.Subtitle = () => $"{Lang.Lbl_Warehouse}: {(CmbWarehouse.SelectedItem as Choice<int>)?.Text} — {DateTime.Today:yyyy/MM/dd}";
        _lines.CollectionChanged += (_, _) => ShowState();
        CountGrid.CellEditEnding += (_, _) => Dispatcher.BeginInvoke(ShowState);
        InputBindings.Add(new KeyBinding(new RelayCommand(async () => await Create()), Key.S, ModifierKeys.Control));
        Loaded += async (_, _) => await Init();
        ShowState();
    }

    private bool _initialized;

    private async Task Init()
    {
        if (_initialized) return;
        _initialized = true;
        var whs = await SD.Get<WarehouseDataServices>().List(includeInactive: false);
        CmbWarehouse.ItemsSource = whs.Select(w => new Choice<int>(w.Id, w.Name)).ToList();
        CmbWarehouse.SelectedValue = whs.FirstOrDefault(w => w.IsDefault)?.Id ?? whs.FirstOrDefault()?.Id;
        var groups = new List<Choice<int?>> { new(null, Lang.All) };
        groups.AddRange((await SD.Get<GroupDataServices>().List(includeInactive: false)).Select(g => new Choice<int?>(g.Id, g.Name)));
        CmbGroup.ItemsSource = groups;
        CmbGroup.SelectedIndex = 0;
    }

    private async void Load_Click(object sender, RoutedEventArgs e)
    {
        if (CmbWarehouse.SelectedValue is not int warehouse) return;
        if (IsDirty && !DialogWindow.Confirm(Lang.Ask_DiscardChanges)) return;
        BtnLoad.IsEnabled = false;
        try
        {
            var rows = await SD.Get<ReportService>().CountSheet(warehouse, CmbGroup.SelectedValue as int?);
            _lines.Clear();
            foreach (var r in rows) _lines.Add(new CountLine(r));
            _loadedWarehouse = warehouse;
        }
        finally { BtnLoad.IsEnabled = true; }
    }

    private bool Visible(object o)
    {
        if (o is not CountLine l) return false;
        var term = TxtSearch.Text.Trim();
        if (term.Length > 0 && !l.Product.Contains(term, StringComparison.CurrentCultureIgnoreCase)) return false;
        return ChkOnlyDifferences.IsChecked != true || l.Difference is not (null or 0);
    }

    private void Search_Changed(object sender, RoutedEventArgs e)
    {
        if (CountGrid.IsLoaded) CountGrid.CommitEdit(DataGridEditingUnit.Row, true);
        _view.Refresh();
        ShowState();
    }

    private void ShowState()
    {
        EmptyState.Visibility = _lines.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        var counted = _lines.Count(l => l.Counted is not null);
        var differences = _lines.Count(l => l.Difference is not (null or 0));
        TxtSummary.Text = _lines.Count == 0 ? "" : string.Format(Lang.Count_Summary, _lines.Count, counted, differences);
        BtnCreate.IsEnabled = differences > 0;
    }

    private async void Create_Click(object sender, RoutedEventArgs e) => await Create();

    /// <summary>One adjustment draft for the warehouse, a line per difference in the base unit (positive adds, negative removes).</summary>
    private async Task Create()
    {
        CountGrid.CommitEdit(DataGridEditingUnit.Row, true);
        var diffs = _lines.Where(l => l.Difference is not (null or 0)).ToList();
        if (diffs.Count == 0 || _loadedWarehouse is not int warehouse) return;
        var doc = new Document
        {
            Type = DocumentType.StockAdjustment, WarehouseId = warehouse, Date = DateOnly.FromDateTime(DateTime.Today),
            Notes = string.Format(Lang.Count_Note, DateTime.Today.ToString("yyyy/MM/dd")),
            Lines = diffs.Select(l => new DocumentLine { ProductId = l.Row.ProductId, UnitId = l.Row.UnitId, Quantity = l.Difference!.Value }).ToList(),
        };
        BtnCreate.IsEnabled = false;
        try
        {
            var r = await SD.Get<DocumentService>().SaveDraft(doc);
            if (!SD.Report(r)) return;
            SD.Notify(Lang.Count_Created, NotifyKind.Success);
            foreach (var l in diffs) l.Counted = null;
            if (diffs.Any(l => l.Row.TrackBatches)) SD.Notify(Lang.Count_BatchHint);
            await SD.Main!.OpenDocument(DocumentType.StockAdjustment, r.Value);
        }
        finally { ShowState(); }
    }
}
