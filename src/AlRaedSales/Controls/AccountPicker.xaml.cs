using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Domain.Models;

namespace AlRaedSales.Controls;

public partial class AccountPicker : UserControl
{
    private List<Account> _accounts = [];
    private bool _settingText;

    public event EventHandler? SearchTextChanged;
    public event Action<Account>? AccountChosen;

    public AccountPicker()
    {
        InitializeComponent();
    }

    public string SearchText => SearchBox.Text;
    public bool IsPopupOpen => SuggestionsPopup.IsOpen;

    public void SetAccounts(IEnumerable<Account> accounts)
    {
        _accounts = accounts.ToList();
        FilterSuggestions();
    }

    public void SetSearchText(string text)
    {
        _settingText = true;
        SearchBox.Text = text;
        _settingText = false;
        FilterSuggestions();
        SuggestionsPopup.IsOpen = false;
    }

    public void ClosePopup() => SuggestionsPopup.IsOpen = false;

    public void FocusInput()
    {
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    private void FilterSuggestions()
    {
        var term = SearchBox.Text.Trim();
        var matches = _accounts.Where(account => term.Length == 0
                || account.Name.Contains(term, StringComparison.CurrentCultureIgnoreCase)
                || (account.Phone?.Contains(term, StringComparison.CurrentCultureIgnoreCase) ?? false))
            .Take(30)
            .ToList();
        SuggestionsList.ItemsSource = matches;
        SuggestionsList.SelectedIndex = matches.Count == 0 ? -1 : 0;
        SuggestionsPopup.IsOpen = SearchBox.IsKeyboardFocusWithin && matches.Count > 0;
        if (SuggestionsPopup.IsOpen)
            SuggestionsPopup.Width = Math.Min(Math.Max(SearchBox.ActualWidth, 360), SystemParameters.WorkArea.Width);
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        FilterSuggestions();
        if (!_settingText) SearchTextChanged?.Invoke(this, EventArgs.Empty);
    }

    private void SearchBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Down && SuggestionsPopup.IsOpen)
        {
            if (SuggestionsList.SelectedIndex < 0 && SuggestionsList.Items.Count > 0) SuggestionsList.SelectedIndex = 0;
            SuggestionsList.Focus();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && SuggestionsList.SelectedItem is Account account)
        {
            Choose(account);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && SuggestionsPopup.IsOpen)
        {
            SuggestionsPopup.IsOpen = false;
            e.Handled = true;
        }
    }

    private void SuggestionsList_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && SuggestionsList.SelectedItem is Account account)
        {
            Choose(account);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            SuggestionsPopup.IsOpen = false;
            SearchBox.Focus();
            e.Handled = true;
        }
    }

    private void SuggestionsList_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (SuggestionsList.SelectedItem is Account account) Choose(account);
    }

    private void Choose(Account account)
    {
        SuggestionsPopup.IsOpen = false;
        AccountChosen?.Invoke(account);
    }
}
