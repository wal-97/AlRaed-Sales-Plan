using System.Windows;
using System.Windows.Controls;
using Utility.Properties.Langs;

namespace AlRaedSales.Controls;

/// <summary>Logo tile and product name at the top of the startup, sign-in and setup cards.</summary>
public sealed class BrandHeader : StackPanel
{
    public BrandHeader()
    {
        Orientation = Orientation.Horizontal;
        Margin = new Thickness(0, 0, 0, 20);
        var tile = new Border { Width = 44, Height = 44, CornerRadius = new CornerRadius(12) };
        tile.SetResourceReference(Border.BackgroundProperty, "Primary");
        var icon = new Icon { Kind = "cart", Size = 24 };
        icon.SetResourceReference(Control.ForegroundProperty, "Primary.On");
        tile.Child = icon;
        var name = new StackPanel { Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        var title = new TextBlock { Text = Lang.AppTitle };
        title.SetResourceReference(StyleProperty, "Text.H2");
        var tag = new TextBlock { Text = Lang.AppTagline };
        tag.SetResourceReference(StyleProperty, "Text.Caption");
        name.Children.Add(title);
        name.Children.Add(tag);
        Children.Add(tile);
        Children.Add(name);
    }
}
