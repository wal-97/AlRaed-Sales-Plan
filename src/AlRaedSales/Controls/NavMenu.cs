using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using AlRaedSales.Utils;
using Utility.Properties.Langs;

namespace AlRaedSales.Controls;

/// <summary>
/// Vertical main menu on the right (design system §1): main buttons expand their sub-buttons underneath
/// (accordion), the main button owning the active screen stays open and highlighted. Collapsed it is
/// 64 px of icons and a main button opens its sub-buttons in a flyout.
/// </summary>
public sealed class NavMenu : Border
{
    private readonly StackPanel _items = new();
    private readonly Button _toggle;
    private readonly TextBlock _title;
    private readonly Dictionary<string, (Button Main, Border Tray)> _sections = [];
    private readonly Dictionary<string, Button> _subButtons = [];
    private IReadOnlyList<NavSection> _visible = [];
    private string? _expanded;
    private string? _activeItem;
    private Popup? _flyout;

    public event Action<NavItem>? ItemInvoked;
    public event Action<bool>? CompactToggled;

    public bool IsCompact { get; private set; }

    public NavMenu()
    {
        SetResourceReference(BackgroundProperty, "Nav.Bg");
        SetResourceReference(BorderBrushProperty, "Nav.Edge");
        BorderThickness = new Thickness(1, 0, 0, 0); // separator towards the workspace (left in RTL)

        // Brand block: as tall as the top bar so the coloured bar meets it in one line.
        var header = new DockPanel { Margin = new Thickness(14, 0, 14, 0) };
        header.SetResourceReference(HeightProperty, "Height.TopBar");
        var logo = new Border { Width = 34, Height = 34, CornerRadius = new CornerRadius(9), VerticalAlignment = VerticalAlignment.Center };
        logo.SetResourceReference(Border.BackgroundProperty, "Nav.Open");
        var logoIcon = new Icon { Kind = "cart", Size = 18 };
        logoIcon.SetResourceReference(Control.ForegroundProperty, "Nav.Fg");
        logo.Child = logoIcon;
        DockPanel.SetDock(logo, Dock.Left);
        header.Children.Add(logo);
        _title = new TextBlock
        {
            Text = Lang.AppTitle, FontWeight = FontWeights.SemiBold, FontSize = 15, Margin = new Thickness(10, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
        };
        _title.SetResourceReference(TextBlock.ForegroundProperty, "Nav.Fg");
        header.Children.Add(_title);

        _toggle = new Button { Content = Lang.Nav_Collapse };
        _toggle.SetResourceReference(StyleProperty, "Nav.Main");
        Ui.SetIcon(_toggle, "sidebar");
        Ui.SetHint(_toggle, "leaf");
        _toggle.Click += (_, _) => CompactToggled?.Invoke(!IsCompact);
        var divider = new Border { Height = 1, Margin = new Thickness(12, 4, 12, 6) };
        divider.SetResourceReference(Border.BackgroundProperty, "Nav.Divider");

        var dock = new DockPanel();
        DockPanel.SetDock(header, Dock.Top);
        DockPanel.SetDock(_toggle, Dock.Top);
        DockPanel.SetDock(divider, Dock.Top);
        dock.Children.Add(header);
        dock.Children.Add(_toggle);
        dock.Children.Add(divider);
        dock.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _items, Padding = new Thickness(0, 0, 0, 10) });
        Child = dock;
    }

    /// <summary>Rebuilds the menu for the given visible sections (after sign-in or a permission change).</summary>
    public void Build(IReadOnlyList<NavSection> sections)
    {
        _visible = sections;
        _items.Children.Clear();
        _sections.Clear();
        _subButtons.Clear();
        foreach (var s in sections)
        {
            var main = new Button { Content = s.Title, ToolTip = s.Title };
            main.SetResourceReference(StyleProperty, "Nav.Main");
            Ui.SetIcon(main, s.Icon);
            if (s.IsLeaf) Ui.SetHint(main, "leaf");
            // The section's screens sit in a darker tray joined to the bottom of the open section.
            var subs = new StackPanel();
            var tray = new Border
            {
                Child = subs, Visibility = Visibility.Collapsed, Padding = new Thickness(0, 4, 0, 4),
                Margin = new Thickness(8, 0, 8, 4), CornerRadius = new CornerRadius(0, 0, 14, 14),
            };
            tray.SetResourceReference(Border.BackgroundProperty, "Nav.Tray");
            if (!s.IsLeaf)
                foreach (var item in s.Items) subs.Children.Add(SubButton(item));
            main.Click += (_, _) => OnMain(s, main);
            _items.Children.Add(main);
            _items.Children.Add(tray);
            _sections[s.Key] = (main, tray);
        }
        if (_activeItem is not null) SetActive(_activeItem);
    }

    private Button SubButton(NavItem item, bool register = true)
    {
        var b = new Button { Content = item.Title, IsEnabled = item.IsReady };
        b.SetResourceReference(StyleProperty, "Nav.Sub");
        if (!item.IsReady) { Ui.SetHint(b, Lang.Nav_Soon); ToolTipService.SetShowOnDisabled(b, true); b.ToolTip = Lang.Nav_SoonTip; }
        b.Click += (_, _) => { CloseFlyout(); ItemInvoked?.Invoke(item); };
        if (register) _subButtons[item.Key] = b;
        return b;
    }

    private void OnMain(NavSection s, Button main)
    {
        if (s.IsLeaf) { ItemInvoked?.Invoke(s.Items[0]); return; }
        if (IsCompact) { OpenFlyout(s, main); return; }
        Expand(_expanded == s.Key ? null : s.Key);
    }

    private void Expand(string? key)
    {
        _expanded = key;
        foreach (var (k, (main, tray)) in _sections)
        {
            var open = k == key && !IsCompact;
            tray.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            Ui.SetIsExpanded(main, open);
        }
    }

    /// <summary>Highlights the screen of the active tab and keeps its section open.</summary>
    public void SetActive(string itemKey)
    {
        _activeItem = itemKey;
        var owner = _visible.FirstOrDefault(s => s.Items.Any(i => i.Key == itemKey));
        foreach (var (k, (main, _)) in _sections) Ui.SetIsActive(main, owner?.Key == k);
        foreach (var (k, b) in _subButtons) Ui.SetIsActive(b, k == itemKey);
        if (owner is { IsLeaf: false } && !IsCompact) Expand(owner.Key);
    }

    public void SetCompact(bool compact)
    {
        IsCompact = compact;
        Ui.SetCompact(this, compact);
        _title.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        _toggle.Content = compact ? Lang.Nav_Expand : Lang.Nav_Collapse;
        SetResourceReference(WidthProperty, compact ? "Width.NavCollapsed" : "Width.Nav");
        Expand(compact ? null : _visible.FirstOrDefault(s => s.Items.Any(i => i.Key == _activeItem))?.Key);
    }

    private void OpenFlyout(NavSection s, Button anchor)
    {
        CloseFlyout();
        var panel = new StackPanel { MinWidth = 220 };
        var head = new TextBlock { Text = s.Title, Margin = new Thickness(12, 6, 12, 6) };
        head.SetResourceReference(StyleProperty, "Text.Overline");
        head.SetResourceReference(TextBlock.ForegroundProperty, "Nav.Fg");
        panel.Children.Add(head);
        foreach (var item in s.Items)
        {
            var b = SubButton(item, register: false);
            Ui.SetIsActive(b, item.Key == _activeItem);
            panel.Children.Add(b);
        }

        var card = new Border
        {
            // Same colours as the bar, so the light text of the menu items stays readable.
            Padding = new Thickness(4), Margin = new Thickness(8, 0, 8, 16), Child = panel, CornerRadius = new CornerRadius(14),
            BorderThickness = new Thickness(1), // dark mode: the card has the colour of a Surface page, the edge keeps it apart
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 24, ShadowDepth = 8, Direction = 270, Opacity = 0.16 },
        };
        card.SetResourceReference(Border.BackgroundProperty, "Nav.Bg");
        card.SetResourceReference(Border.BorderBrushProperty, "Nav.Edge");
        TextElement.SetFontFamily(card, (FontFamily)FindResource("Font.Cairo"));

        _flyout = new Popup
        {
            Child = card, PlacementTarget = anchor, Placement = PlacementMode.Left, StaysOpen = false, AllowsTransparency = true,
            PopupAnimation = PopupAnimation.Fade, FlowDirection = FlowDirection.RightToLeft, HorizontalOffset = -4,
        };
        _flyout.Closed += (_, _) => _flyout = null;
        _flyout.IsOpen = true;
    }

    private void CloseFlyout()
    {
        if (_flyout is not null) _flyout.IsOpen = false;
    }
}
