using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using AlRaedSales.Themes;
using AlRaedSales.Utils;
using CommunityToolkit.Mvvm.ComponentModel;
using EntityDB.ServicesFolder.UserFolder;
using Utility.Properties.Langs;

namespace AlRaedSales.UI.Pages.General;

public partial class QuickAccessViewRow : ObservableObject
{
    public string Category { get; }
    public string ScreenName { get; }
    public string IconKey { get; }
    public string FormKey { get; }
    public int SortOrder { get; }
    public System.Windows.Media.Brush AccentBrush { get; }

    [ObservableProperty]
    private bool _isSelected;

    public QuickAccessViewRow(string category, string screenName, string iconKey, string formKey,
        int sortOrder, bool isSelected, string colorHex)
    {
        Category = category;
        ScreenName = screenName;
        IconKey = iconKey;
        FormKey = formKey;
        SortOrder = sortOrder;
        IsSelected = isSelected;
        AccentBrush = ThemeManager.SwatchBrush(colorHex);
    }
}

public partial class PageQuickAccess : UserControl
{
    private readonly QuickAccessDataServices _service = SD.Get<QuickAccessDataServices>();
    private readonly ObservableCollection<QuickAccessViewRow> _rows = [];
    private ICollectionView? _view;
    private bool _initialized;
    private bool _saving;

    public PageQuickAccess()
    {
        InitializeComponent();
        GridChoices.ItemsSource = _rows;
        Loaded += async (_, _) =>
        {
            if (_initialized) return;
            await LoadChoices();
            _initialized = true;
        };
    }

    private async Task LoadChoices()
    {
        var choices = await _service.Choices();
        var sections = SM.Sections().Select((section, index) => (section.Key, index))
            .ToDictionary(x => x.Key, x => x.index);
        _rows.Clear();
        foreach (var choice in choices.OrderBy(x => sections.GetValueOrDefault(x.CategoryKey, int.MaxValue))
                         .ThenBy(x => x.SortOrder))
        {
            var item = SM.Find(choice.FormKey)
                ?? throw new InvalidOperationException($"Quick-access form '{choice.FormKey}' is not registered.");
            var section = SM.Sections().FirstOrDefault(x => x.Key == choice.CategoryKey)
                ?? throw new InvalidOperationException($"Quick-access category '{choice.CategoryKey}' is not registered.");
            _rows.Add(new QuickAccessViewRow(section.Title, item.Title, choice.IconKey, choice.FormKey,
                choice.SortOrder, choice.IsSelected, choice.ColorHex));
        }

        _view = CollectionViewSource.GetDefaultView(_rows);
        _view.Filter = MatchesSearch;
        GridChoices.ItemsSource = _view;
    }

    private bool MatchesSearch(object value)
    {
        if (value is not QuickAccessViewRow row) return false;
        var search = TxtSearch.Text.Trim();
        return search.Length == 0
            || row.ScreenName.Contains(search, StringComparison.CurrentCultureIgnoreCase)
            || row.Category.Contains(search, StringComparison.CurrentCultureIgnoreCase);
    }

    private void Search_Changed(object sender, TextChangedEventArgs e) => _view?.Refresh();

    private async void Selection_Click(object sender, RoutedEventArgs e)
    {
        if (_saving || sender is not CheckBox { DataContext: QuickAccessViewRow row }) return;
        _saving = true;
        GridChoices.IsEnabled = false;
        try
        {
            var result = await _service.SetSelection(row.FormKey, row.IsSelected);
            if (!SD.Report(result)) row.IsSelected = !row.IsSelected;
        }
        finally
        {
            _saving = false;
            GridChoices.IsEnabled = true;
        }
    }

    private async void SelectAll_Click(object sender, RoutedEventArgs e) => await SetVisibleSelection(true);
    private async void ClearAll_Click(object sender, RoutedEventArgs e) => await SetVisibleSelection(false);

    private async Task SetVisibleSelection(bool selected)
    {
        if (_saving || _view is null) return;
        var visible = _view.Cast<QuickAccessViewRow>().ToList();
        if (visible.Count == 0) return;
        _saving = true;
        GridChoices.IsEnabled = false;
        try
        {
            var result = await _service.SetSelections(visible.Select(x => x.FormKey).ToList(), selected);
            if (!SD.Report(result)) return;
            foreach (var row in visible) row.IsSelected = selected;
        }
        finally
        {
            _saving = false;
            GridChoices.IsEnabled = true;
        }
    }
}
