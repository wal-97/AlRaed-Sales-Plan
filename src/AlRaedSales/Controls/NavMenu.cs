using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using AlRaedSales.Utils;
using Utility.Properties.Langs;

namespace AlRaedSales.Controls;

/// <summary>
/// Vertical main menu on the right: selecting a category replaces the category list with its screens.
/// Collapsed, category screens are shown in a flyout.
/// </summary>
public sealed class NavMenu : Border
{
    private readonly StackPanel _items = new();
    private readonly Button _toggle;
    private readonly TextBlock _title;
    private readonly Dictionary<string, Button> _sections = [];
    private readonly Dictionary<string, Button> _subButtons = [];
    private IReadOnlyList<NavSection> _visible = [];
    private string? _activeItem;
    private Popup? _flyout;

    public event Action<NavItem>? ItemInvoked;
    public event Action<bool>? CompactToggled;

    public bool IsCompact { get; private set; }

    public NavMenu()
    {
        SetResourceReference(BackgroundProperty, "Surface");
        SetResourceReference(BorderBrushProperty, "Border");
        BorderThickness = new Thickness(1, 0, 0, 0); // separator towards the workspace (left in RTL)

        var header = new DockPanel { Height = 64, Margin = new Thickness(12, 0, 12, 0) };
        var logo = new Border { Width = 36, Height = 36, CornerRadius = new CornerRadius(10), VerticalAlignment = VerticalAlignment.Center };
        logo.SetResourceReference(Border.BackgroundProperty, "Primary");
        var logoIcon = new Icon { Kind = "cart", Size = 20 };
        logoIcon.SetResourceReference(Control.ForegroundProperty, "Primary.On");
        logo.Child = logoIcon;
        DockPanel.SetDock(logo, Dock.Left);
        header.Children.Add(logo);
        _title = new TextBlock
        {
            Text = Lang.AppTitle, FontWeight = FontWeights.Bold, FontSize = 15, Margin = new Thickness(10, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
        };
        _title.SetResourceReference(TextBlock.ForegroundProperty, "Text.Primary");
        header.Children.Add(_title);
        var headerBox = new Border { BorderThickness = new Thickness(0, 0, 0, 1), Child = header };
        headerBox.SetResourceReference(BorderBrushProperty, "Border");

        _toggle = new Button { Content = Lang.Nav_Collapse, Height = 44 };
        _toggle.SetResourceReference(StyleProperty, "Nav.Main");
        Ui.SetIcon(_toggle, "sidebar");
        Ui.SetHint(_toggle, "leaf");
        _toggle.SetResourceReference(Ui.AccentProperty, "Text.Muted");
        _toggle.Click += (_, _) => CompactToggled?.Invoke(!IsCompact);
        var footer = new Border { BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(0, 6, 0, 6), Child = _toggle };
        footer.SetResourceReference(BorderBrushProperty, "Border");

        var dock = new DockPanel();
        DockPanel.SetDock(headerBox, Dock.Top);
        DockPanel.SetDock(footer, Dock.Bottom);
        dock.Children.Add(headerBox);
        dock.Children.Add(footer);
        dock.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _items, Padding = new Thickness(0, 8, 0, 8) });
        Child = dock;
    }

    /// <summary>Rebuilds the menu for the given visible sections (after sign-in or a permission change).</summary>
    public void Build(IReadOnlyList<NavSection> sections)
    {
        _visible = sections;
        RenderMain();
        if (_activeItem is not null) SetActive(_activeItem);
    }

    private void RenderMain()
    {
        _items.Children.Clear();
        _sections.Clear();
        _subButtons.Clear();
        foreach (var section in _visible)
        {
            var main = new Button { Content = section.Title, ToolTip = section.Title };
            main.SetResourceReference(StyleProperty, "Nav.Main");
            main.SetResourceReference(Ui.AccentProperty, section.AccentKey);
            Ui.SetIcon(main, section.Icon);
            Ui.SetHint(main, "leaf");
            main.Click += (_, _) => OnMain(section, main);
            _items.Children.Add(main);
            _sections[section.Key] = main;
            Ui.SetIsActive(main, section.Items.Any(i => i.Key == _activeItem));
        }
    }

    private void RenderSection(NavSection section)
    {
        _items.Children.Clear();
        _subButtons.Clear();

        var header = new Button { Content = section.Title, ToolTip = section.Title };
        header.SetResourceReference(StyleProperty, "Nav.Main");
        header.SetResourceReference(Ui.AccentProperty, section.AccentKey);
        Ui.SetIcon(header, section.Icon);
        Ui.SetHint(header, "leaf");
        header.Click += (_, _) => RenderMain();
        _items.Children.Add(header);

        foreach (var item in section.Items)
        {
            var button = SubButton(item, section);
            Ui.SetIsActive(button, item.Key == _activeItem);
            _items.Children.Add(button);
        }
    }

    private Button SubButton(NavItem item, NavSection s, bool register = true)
    {
        var b = new Button { Content = item.Title, IsEnabled = item.IsReady };
        b.SetResourceReference(StyleProperty, "Nav.SectionItem");
        b.SetResourceReference(Ui.AccentProperty, s.AccentKey);
        Ui.SetIcon(b, s.Icon);
        if (!item.IsReady) { Ui.SetHint(b, Lang.Nav_Soon); ToolTipService.SetShowOnDisabled(b, true); b.ToolTip = Lang.Nav_SoonTip; }
        b.Click += (_, _) => { CloseFlyout(); ItemInvoked?.Invoke(item); };
        if (register) _subButtons[item.Key] = b;
        return b;
    }

    private void OnMain(NavSection s, Button main)
    {
        if (s.IsLeaf) { ItemInvoked?.Invoke(s.Items[0]); return; }
        if (IsCompact) { OpenFlyout(s, main); return; }
        RenderSection(s);
    }

    /// <summary>Highlights the screen of the active tab and keeps its section open.</summary>
    public void SetActive(string itemKey)
    {
        _activeItem = itemKey;
        var owner = _visible.FirstOrDefault(s => s.Items.Any(i => i.Key == itemKey));
        foreach (var (k, main) in _sections) Ui.SetIsActive(main, owner?.Key == k);
        foreach (var (k, b) in _subButtons) Ui.SetIsActive(b, k == itemKey);
        if (owner is { IsLeaf: false } && !IsCompact) RenderSection(owner);
        else if (!IsCompact) RenderMain();
    }

    public void SetCompact(bool compact)
    {
        IsCompact = compact;
        Ui.SetCompact(this, compact);
        _title.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        _toggle.Content = compact ? Lang.Nav_Expand : Lang.Nav_Collapse;
        SetResourceReference(WidthProperty, compact ? "Width.NavCollapsed" : "Width.Nav");
        var owner = _visible.FirstOrDefault(s => s.Items.Any(i => i.Key == _activeItem));
        if (!compact && owner is { IsLeaf: false }) RenderSection(owner);
        else RenderMain();
    }

    private void OpenFlyout(NavSection s, Button anchor)
    {
        CloseFlyout();
        var panel = new StackPanel { MinWidth = 220 };
        var head = new TextBlock { Text = s.Title, Margin = new Thickness(12, 6, 12, 6) };
        head.SetResourceReference(StyleProperty, "Text.Overline");
        panel.Children.Add(head);
        foreach (var item in s.Items)
        {
            var b = SubButton(item, s, register: false);
            Ui.SetIsActive(b, item.Key == _activeItem);
            panel.Children.Add(b);
        }

        var card = new Border
        {
            Padding = new Thickness(4), Margin = new Thickness(8, 0, 8, 16), Child = panel, CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 24, ShadowDepth = 8, Direction = 270, Opacity = 0.16 },
        };
        card.SetResourceReference(Border.BackgroundProperty, "Surface");
        card.SetResourceReference(Border.BorderBrushProperty, "Border");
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
