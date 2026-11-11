using System.Windows;
using System.Windows.Controls;
using Utility.Properties.Langs;

namespace AlRaedSales.Controls;

/// <summary>
/// Pagination under a table (design system §7): right side "show [n] of total N", left side
/// first / previous / page numbers / next / last. 32×32 buttons, the current page in Primary.
/// </summary>
public sealed class Pager : DockPanel
{
    private readonly ComboBox _size = new() { Width = 76, Height = 32 };
    private readonly TextBlock _summary = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
    private readonly StackPanel _pages = new() { Orientation = Orientation.Horizontal };
    private int _page;
    private int _total;

    public event Action<int, int>? PageChanged;

    public int PageSize => (int)(_size.SelectedItem ?? 50);
    public int PageIndex => _page;

    public Pager()
    {
        LastChildFill = false;
        var info = new StackPanel { Orientation = Orientation.Horizontal };
        var show = new TextBlock { Text = Lang.Pager_Show, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        show.SetResourceReference(StyleProperty, "Text.Caption");
        _summary.SetResourceReference(StyleProperty, "Text.Caption");
        _size.ItemsSource = new[] { 25, 50, 100, 200 };
        _size.SelectedItem = 50;
        _size.SetResourceReference(StyleProperty, "Grid.ComboBox");
        _size.SelectionChanged += (_, _) => { _page = 0; Render(); PageChanged?.Invoke(_page, PageSize); };
        info.Children.Add(show);
        info.Children.Add(_size);
        info.Children.Add(_summary);
        SetDock(info, Dock.Left);
        SetDock(_pages, Dock.Right);
        Children.Add(info);
        Children.Add(_pages);
    }

    public void SetTotal(int total)
    {
        _total = total;
        _page = Math.Min(_page, Math.Max(0, PageCount - 1));
        Render();
    }

    private int PageCount => Math.Max(1, (int)Math.Ceiling(_total / (double)PageSize));

    private void Go(int page)
    {
        page = Math.Clamp(page, 0, PageCount - 1);
        if (page == _page) return;
        _page = page;
        Render();
        PageChanged?.Invoke(_page, PageSize);
    }

    private void Render()
    {
        _summary.Text = string.Format(Lang.Pager_Of, _total);
        _pages.Children.Clear();
        _pages.Children.Add(Nav("chevrons-right", 0, _page > 0, Lang.Pager_First));
        _pages.Children.Add(Nav("chevron-right", _page - 1, _page > 0, Lang.Pager_Prev));
        foreach (var p in Window(_page, PageCount))
        {
            if (p < 0)
            {
                var gap = new TextBlock { Text = "…", Width = 24, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                gap.SetResourceReference(TextBlock.ForegroundProperty, "Text.Muted");
                _pages.Children.Add(gap);
                continue;
            }
            var b = new Button { Content = (p + 1).ToString(), Width = 32, Height = 32, MinWidth = 32, Padding = new Thickness(0), Margin = new Thickness(2, 0, 2, 0) };
            b.SetResourceReference(StyleProperty, p == _page ? "Btn.Primary" : "Btn.Ghost");
            var target = p;
            b.Click += (_, _) => Go(target);
            _pages.Children.Add(b);
        }
        _pages.Children.Add(Nav("chevron-left", _page + 1, _page < PageCount - 1, Lang.Pager_Next));
        _pages.Children.Add(Nav("chevrons-left", PageCount - 1, _page < PageCount - 1, Lang.Pager_Last));
    }

    private Button Nav(string icon, int target, bool enabled, string tip)
    {
        var b = new Button { IsEnabled = enabled, ToolTip = tip, Margin = new Thickness(2, 0, 2, 0) };
        b.SetResourceReference(StyleProperty, "Btn.Icon");
        Ui.SetIcon(b, icon);
        b.Click += (_, _) => Go(target);
        return b;
    }

    /// <summary>Page numbers around the current one; -1 marks a gap.</summary>
    private static IEnumerable<int> Window(int current, int count)
    {
        if (count <= 7) { for (var i = 0; i < count; i++) yield return i; yield break; }
        yield return 0;
        var from = Math.Max(1, current - 1);
        var to = Math.Min(count - 2, current + 1);
        if (from > 1) yield return -1;
        for (var i = from; i <= to; i++) yield return i;
        if (to < count - 2) yield return -1;
        yield return count - 1;
    }
}
