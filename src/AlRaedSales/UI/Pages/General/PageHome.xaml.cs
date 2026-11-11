using System.Windows.Controls;
using AlRaedSales.Controls;
using AlRaedSales.Utils;
using Utility;
using Utility.Properties.Langs;

namespace AlRaedSales.UI.Pages.General;

public partial class PageHome : UserControl
{
    public PageHome()
    {
        InitializeComponent();
        TxtWelcome.Text = string.Format(Lang.Home_Welcome, SD.User.UserName);
        TxtDate.Text = DateTime.Today.ToString("dddd  yyyy/MM/dd", AppCulture.Culture);
        Loaded += (_, _) => Build();
    }

    private void Build()
    {
        Shortcuts.Children.Clear();
        foreach (var section in SM.Visible(SD.User.Has).Where(s => !s.IsLeaf))
            foreach (var item in section.Items.Where(i => i.IsReady))
            {
                var tile = new Button { Content = item.Title };
                tile.SetResourceReference(StyleProperty, "Btn.Tile");
                tile.SetResourceReference(Ui.AccentProperty, section.AccentKey);
                Ui.SetIcon(tile, section.Icon);
                Ui.SetHint(tile, section.Title);
                tile.Click += (_, _) => SD.Main?.OpenPage(item);
                Shortcuts.Children.Add(tile);
            }
    }
}
