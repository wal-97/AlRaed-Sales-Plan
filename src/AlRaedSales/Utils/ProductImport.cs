using System.Globalization;
using ClosedXML.Excel;
using Domain.Models;
using EntityDB.ServicesFolder.MasterFolder;
using Utility;
using Utility.Properties.Langs;

namespace AlRaedSales.Utils;

/// <summary>
/// Products from an Excel sheet (B3): one row per product with its base unit, barcode and prices in dinars. Columns are
/// found by their header text, so their order does not matter; the template the program writes has them all.
/// Missing groups and companies are created; a row that fails (a duplicate name or barcode, a bad price) is reported
/// with its row number and the rest still import.
/// </summary>
public static class ProductImport
{
    public sealed record Row(int Line, string Name, string? Group, string? Company, string Unit, string? Barcode,
        decimal? Retail, decimal? Wholesale, decimal? Installment, decimal? Purchase);

    public sealed record Outcome(int Imported, List<string> Errors);

    private static string[] Headers => [Lang.Imp_Name, Lang.Imp_Group, Lang.Imp_Company, Lang.Imp_Unit, Lang.Imp_Barcode,
        Lang.Imp_Retail, Lang.Imp_Wholesale, Lang.Imp_Installment, Lang.Imp_Purchase];

    /// <summary>An empty sheet with the headers (right to left), and a second sheet that explains each column.</summary>
    public static void WriteTemplate(string path)
    {
        using var wb = new XLWorkbook();
        var ws = wb.AddWorksheet(Lang.Imp_SheetProducts);
        ws.RightToLeft = true;
        for (var i = 0; i < Headers.Length; i++)
        {
            ws.Cell(1, i + 1).Value = Headers[i];
            ws.Cell(1, i + 1).Style.Font.Bold = true;
            ws.Cell(1, i + 1).Style.Fill.BackgroundColor = XLColor.FromArgb(0xEE, 0xF1, 0xF6);
        }
        ws.Column(5).Style.NumberFormat.Format = "@"; // barcodes stay text (leading zeros)
        ws.Columns().AdjustToContents(14, 40);
        ws.SheetView.FreezeRows(1);
        var help = wb.AddWorksheet(Lang.Imp_SheetHelp);
        help.RightToLeft = true;
        var lines = Lang.Imp_Help.Split('|');
        for (var i = 0; i < lines.Length; i++) help.Cell(i + 1, 1).Value = lines[i];
        help.Column(1).Width = 90;
        wb.SaveAs(path);
    }

    /// <summary>Reads the first sheet: the header row locates the columns; rows without a name are skipped.</summary>
    public static (List<Row> Rows, List<string> Errors) Read(string path)
    {
        var rows = new List<Row>();
        var errors = new List<string>();
        using var wb = new XLWorkbook(path);
        var ws = wb.Worksheets.First();
        var header = ws.FirstRowUsed();
        if (header is null) return (rows, [Lang.Imp_Empty]);
        var columns = header.CellsUsed().ToDictionary(c => c.GetString().Trim(), c => c.Address.ColumnNumber);
        int? Col(string name) => columns.TryGetValue(name, out var n) ? n : null;
        if (Col(Lang.Imp_Name) is null || Col(Lang.Imp_Unit) is null)
            return (rows, [string.Format(Lang.Imp_MissingColumns, Lang.Imp_Name, Lang.Imp_Unit)]);

        foreach (var r in ws.RowsUsed().Where(r => r.RowNumber() > header.RowNumber()))
        {
            string? Text(string name) => Col(name) is { } c && r.Cell(c).GetString().Trim() is { Length: > 0 } s ? s : null;
            var line = r.RowNumber();
            var name = Text(Lang.Imp_Name);
            if (name is null) continue;
            var unit = Text(Lang.Imp_Unit);
            if (unit is null)
            {
                errors.Add(string.Format(Lang.Imp_RowError, line, Lang.Imp_UnitRequired));
                continue;
            }
            decimal? Number(string col)
            {
                if (Col(col) is not { } c || r.Cell(c).IsEmpty()) return null;
                var cell = r.Cell(c);
                if (cell.DataType == XLDataType.Number) return (decimal)cell.GetDouble();
                return decimal.TryParse(cell.GetString().Replace(",", ""), NumberStyles.Number, CultureInfo.InvariantCulture, out var v) ? v : -1;
            }
            var prices = new[] { Number(Lang.Imp_Retail), Number(Lang.Imp_Wholesale), Number(Lang.Imp_Installment), Number(Lang.Imp_Purchase) };
            if (prices.Any(p => p < 0))
            {
                errors.Add(string.Format(Lang.Imp_RowError, line, Lang.Imp_BadPrice));
                continue;
            }
            rows.Add(new Row(line, name, Text(Lang.Imp_Group), Text(Lang.Imp_Company), unit, Text(Lang.Imp_Barcode),
                prices[0], prices[1], prices[2], prices[3]));
        }
        return (rows, errors);
    }

    /// <summary>Saves the rows through the product service (its validation applies), creating missing groups and companies.</summary>
    public static async Task<Outcome> Import(List<Row> rows, List<string> errors)
    {
        var groups = (await SD.Get<GroupDataServices>().List()).ToDictionary(g => g.Name, g => g.Id, StringComparer.CurrentCultureIgnoreCase);
        var companies = (await SD.Get<CompanyDataServices>().List()).ToDictionary(c => c.Name, c => c.Id, StringComparer.CurrentCultureIgnoreCase);
        var imported = 0;
        foreach (var r in rows)
        {
            int? groupId = null, companyId = null;
            if (r.Group is not null)
            {
                if (!groups.TryGetValue(r.Group, out var g))
                {
                    var saved = await SD.Get<GroupDataServices>().Save(new ProductGroup { Name = r.Group });
                    if (!saved.IsOk) { errors.Add(string.Format(Lang.Imp_RowError, r.Line, UiText.For(saved))); continue; }
                    groups[r.Group] = g = saved.Value;
                }
                groupId = g;
            }
            if (r.Company is not null)
            {
                if (!companies.TryGetValue(r.Company, out var c))
                {
                    var saved = await SD.Get<CompanyDataServices>().Save(new Company { Name = r.Company });
                    if (!saved.IsOk) { errors.Add(string.Format(Lang.Imp_RowError, r.Line, UiText.For(saved))); continue; }
                    companies[r.Company] = c = saved.Value;
                }
                companyId = c;
            }
            var prices = new List<ProductPrice>();
            void Price(decimal? v, ProductPriceKind kind, PriceLevel level)
            {
                if (v is > 0) prices.Add(new ProductPrice { PriceKind = kind, PriceLevel = level, Currency = Currency.IQD, Value = v.Value, IsManual = true });
            }
            Price(r.Retail, ProductPriceKind.Sale, PriceLevel.Retail);
            Price(r.Wholesale, ProductPriceKind.Sale, PriceLevel.Wholesale);
            Price(r.Installment, ProductPriceKind.Sale, PriceLevel.Installment);
            Price(r.Purchase, ProductPriceKind.Purchase, PriceLevel.Retail);
            var product = new Product
            {
                Name = r.Name, GroupId = groupId, CompanyId = companyId,
                Units = [new ProductUnit { Name = r.Unit, Factor = 1, IsBase = true, Barcode = r.Barcode, Prices = prices }],
            };
            var result = await SD.Get<ProductDataServices>().Save(product);
            if (result.IsOk) imported++;
            else errors.Add(string.Format(Lang.Imp_RowError, r.Line, $"{r.Name}: {UiText.For(result)}"));
        }
        return new Outcome(imported, errors);
    }
}
