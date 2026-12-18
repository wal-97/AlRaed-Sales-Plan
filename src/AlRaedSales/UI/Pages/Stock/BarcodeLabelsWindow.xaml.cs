using System.Windows;
using System.Windows.Controls;
using AlRaedSales.Controls;
using AlRaedSales.Utils;
using Domain.Models;
using Utility;
using Utility.Properties.Langs;

namespace AlRaedSales.UI.Pages.Stock;

/// <summary>Prints barcode labels for one unit of a product: its name, retail price and barcode, as many copies as asked.</summary>
public partial class BarcodeLabelsWindow : AppWindow
{
    private readonly Product _product;
    private readonly List<ProductUnit> _units;

    public BarcodeLabelsWindow(Product product)
    {
        InitializeComponent();
        _product = product;
        TxtProduct.Text = product.Name;
        _units = product.Units.Where(u => u.IsActive && Barcode.CanEncode(u.Barcode)).OrderBy(u => u.Factor).ToList();
        CmbUnit.ItemsSource = _units.Select(u => new Choice<int>(u.Id, $"{u.Name} — {u.Barcode}")).ToList();
        CmbUnit.SelectedIndex = 0;
        Loaded += (_, _) => { TxtCopies.Focus(); TxtCopies.SelectAll(); };
    }

    /// <summary>The units that can be printed: active ones whose barcode is plain digits or Latin letters.</summary>
    public bool HasUnits => _units.Count > 0;

    private ProductUnit? Unit => _units.FirstOrDefault(u => Equals(u.Id, CmbUnit.SelectedValue));

    /// <summary>The unit's retail price in its sale currency, or nothing when it has none.</summary>
    private string Price(ProductUnit u) =>
        u.Prices.FirstOrDefault(p => p.PriceKind == ProductPriceKind.Sale && p.PriceLevel == PriceLevel.Retail && p.Currency == _product.SaleCurrency)
            is { } price ? AppCulture.FormatMoney(price.Value, price.Currency) : "";

    private void Unit_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (Unit is { } u) TxtPreview.Text = $"{_product.Name} — {u.Name}   {Price(u)}";
    }

    private void Print_Click(object sender, RoutedEventArgs e)
    {
        if (Unit is not { } u) return;
        if (!int.TryParse(TxtCopies.Text.Trim(), out var copies) || copies is < 1 or > 1000)
        {
            TxtError.Text = Lang.Labels_CopiesInvalid;
            TxtError.Visibility = Visibility.Visible;
            return;
        }
        Printing.Open(Printing.LabelsHtml([(new Printing.Label(_product.Name, u.Name, Price(u), u.Barcode!), copies)]));
        DialogResult = true;
    }
}
