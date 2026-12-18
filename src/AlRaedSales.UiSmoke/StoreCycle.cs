using System.Windows;
using System.Windows.Controls;
using AlRaedSales.UI.Pages.Documents;
using AlRaedSales.Utils;
using Domain.Models;
using EntityDB.ContextFolder;
using EntityDB.ServicesFolder.MasterFolder;
using EntityDB.ServicesFolder.Posting;
using Microsoft.EntityFrameworkCore;
using Utility;
using Utility.Properties.Langs;

namespace AlRaedSales.UiSmoke;

/// <summary>
/// The store cycle through the screens, as a person would do it: a packaged item (dozen = 4 cartons, carton = 20 pieces)
/// is found by typing, its carton or piece chosen in the entry row (the chosen name must show there and in the line),
/// the document posted with F9's button, and the stock and the counterparty checked against hand-worked numbers.
/// </summary>
internal sealed partial class Child
{
    private const string PackName = "مشروب دورة تجريبي";

    private async Task ExerciseStoreCycle(SmokeData data)
    {
        var products = SD.Get<ProductDataServices>();
        static ProductPrice Price(ProductPriceKind kind, decimal v) =>
            new() { PriceKind = kind, PriceLevel = PriceLevel.Retail, Currency = Currency.IQD, Value = v, IsManual = true };
        var pack = await products.Save(new Product
        {
            Name = PackName, Kind = ProductKind.Packaged,
            Units =
            [
                new ProductUnit { Name = "قطعة", Factor = 1, IsBase = true, Barcode = "9990000200011", Prices = [Price(ProductPriceKind.Sale, 250), Price(ProductPriceKind.Purchase, 200)] },
                new ProductUnit { Name = "كرتون", Factor = 20, Barcode = "9990000200028", Prices = [Price(ProductPriceKind.Sale, 4800), Price(ProductPriceKind.Purchase, 3800)] },
                new ProductUnit { Name = "درزن", Factor = 80, Barcode = "9990000200035", Prices = [Price(ProductPriceKind.Sale, 18000), Price(ProductPriceKind.Purchase, 14800)] },
            ],
        });
        var card = (await products.Get(pack.Value))!;
        int Unit(decimal factor) => card.Units.Single(u => u.Factor == factor).Id;
        var second = (await SD.Get<WarehouseDataServices>().Save(new Warehouse { Name = "مخزن دورة تجريبي", Kind = WarehouseKind.Sellable })).Value;
        var accounts = await SD.Get<AccountDataServices>().List(includeInactive: false);
        var expense = accounts.First(a => a.Kind == AccountKind.Expense).Id;

        // opening stock (through the service): 2 dozen at 14,800 = 160 pieces at 185
        var docs = SD.Get<DocumentService>();
        var opening = await docs.SaveDraft(new Document { Type = DocumentType.OpeningStock, WarehouseId = data.MainWarehouse,
            Lines = [new DocumentLine { ProductId = card.Id, UnitId = Unit(80), Quantity = 2, Price = 14800 }] });
        await docs.Post(opening.Value, Guid.NewGuid().ToString("N"));
        Record("store-cycle", "opening", await Qty(card.Id, data.MainWarehouse) == 160, $"main {await Qty(card.Id, data.MainWarehouse)}");

        // stock in 1 carton at 4,000 from the supplier: main 160 → 180, the supplier owed 4,000 more
        var s0 = await Bal(data.SupplierAccount);
        await StoreDocument("stock-in", card.Id, Unit(20), "كرتون", 1, 4000, page => ((ComboBox)page.FindName("CmbAccount")).SelectedValue = data.SupplierAccount);
        var s1 = await Bal(data.SupplierAccount);
        Record("stock-in", "posted (numbers)", await Qty(card.Id, data.MainWarehouse) == 180 && s0 - s1 == 4000,
            $"main 160 -> {await Qty(card.Id, data.MainWarehouse):0}; supplier {s0:#,0} -> {s1:#,0}");

        // transfer 1 carton to the second warehouse: main 180 → 160, second 0 → 20
        await StoreDocument("transfer", card.Id, Unit(20), "كرتون", 1, null, page => ((ComboBox)page.FindName("CmbTarget")).SelectedValue = second);
        Record("transfer", "posted (numbers)", await Qty(card.Id, data.MainWarehouse) == 160 && await Qty(card.Id, second) == 20,
            $"main 180 -> {await Qty(card.Id, data.MainWarehouse):0}; second 0 -> {await Qty(card.Id, second):0}");

        // count adjustment +3 pieces: main 160 → 163; then −5 pieces: 163 → 158
        await StoreDocument("adjustment", card.Id, Unit(1), "قطعة", 3, null, null);
        var afterUp = await Qty(card.Id, data.MainWarehouse);
        await StoreDocument("adjustment", card.Id, Unit(1), "قطعة", -5, null, null);
        Record("adjustment", "posted (numbers)", afterUp == 163 && await Qty(card.Id, data.MainWarehouse) == 158,
            $"main 160 -> {afterUp:0} -> {await Qty(card.Id, data.MainWarehouse):0}");

        // damage 2 pieces: main 158 → 156
        await StoreDocument("damage", card.Id, Unit(1), "قطعة", 2, null, null);
        Record("damage", "posted (numbers)", await Qty(card.Id, data.MainWarehouse) == 156, $"main 158 -> {await Qty(card.Id, data.MainWarehouse):0}");

        // stock out 1 dozen to an expense: main 156 → 76; the expense takes 80 pieces at the average cost
        var e0 = await Bal(expense);
        await StoreDocument("stock-out", card.Id, Unit(80), "درزن", 1, null, page => ((ComboBox)page.FindName("CmbAccount")).SelectedValue = expense);
        Record("stock-out", "posted (numbers)", await Qty(card.Id, data.MainWarehouse) == 76 && await Bal(expense) > e0,
            $"main 156 -> {await Qty(card.Id, data.MainWarehouse):0}; expense {e0:#,0} -> {await Bal(expense):#,0}");

        // the movement card explains the balance: 160 + 20 − 20 + 3 − 5 − 2 − 80 = 76
        var card76 = (await SD.Get<ReportService>().ItemMovement(card.Id, DateOnly.FromDateTime(DateTime.Today).AddDays(-1), DateOnly.FromDateTime(DateTime.Today), data.MainWarehouse)).Last().Balance;
        Record("store-cycle", "item movement card", card76 == 76, $"last balance {card76:0}");
    }

    /// <summary>Opens a new document, fills the header, adds one line choosing the unit in the entry row, and posts it.</summary>
    private async Task StoreDocument(string menu, int product, int unitId, string unitName, decimal quantity, decimal? price, Action<PageDocument>? header)
    {
        var page = await OpenNew(menu);
        header?.Invoke(page);
        await Settle(200);
        var lines = Lines(page);
        var chosen = await ChooseByKeyboard(page, PackName);
        var entryUnit = (ComboBox)page.FindName("CmbEntryUnit");
        entryUnit.SelectedValue = unitId;
        await Settle(150);
        var entryShows = entryUnit.Text == unitName;
        ((TextBox)page.FindName("TxtEntryQuantity")).Text = quantity.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (price is { } p) ((TextBox)page.FindName("TxtEntryPrice")).Text = p.ToString(System.Globalization.CultureInfo.InvariantCulture);
        Press((Button)page.FindName("BtnAddLine"));
        await Settle(250);
        var line = lines.FirstOrDefault();
        var cellShows = line is not null && UnitCellText(page, line) == unitName;
        Record(menu, Lang.Lbl_UnitName, chosen && entryShows && line?.UnitName == unitName && cellShows,
            $"entry '{entryUnit.Text}', line '{line?.UnitName}', cell '{(line is null ? "" : UnitCellText(page, line))}'");

        var type = TypeOf(menu);
        var before = (await SD.Get<DocumentService>().List(type, take: 5000)).Count;
        var errors = await Notices(async () =>
        {
            Headless.AnswerNextDialog = true;
            Press((Button)page.FindName("BtnPost"));
            Press((Button)page.FindName("BtnPost")); // a double click: the second press must do nothing
            await Until(() => lines.Count == 0, 15_000);
            Headless.AnswerNextDialog = null;
        });
        await Settle(300);
        var posted = await LatestDocument(type);
        var added = (await SD.Get<DocumentService>().List(type, take: 5000)).Count - before;
        Record(menu, Lang.Doc_Post + " x2", posted?.Status == DocumentStatus.Posted && added == 1 && lines.Count == 0 && !page.IsDirty
                                         && !errors.Any(e => e != string.Format(Lang.Doc_PostedMsg, posted.Number)),
            $"#{posted?.Number} {posted?.Status}, documents added {added}{(errors.Count > 0 ? " | " + string.Join(" | ", errors) : "")}");
    }

    private static DocumentType TypeOf(string menu) => menu switch
    {
        "stock-in" => DocumentType.StockIn, "stock-out" => DocumentType.StockOut, "transfer" => DocumentType.Transfer,
        "damage" => DocumentType.Damage, "adjustment" => DocumentType.StockAdjustment, _ => throw new ArgumentOutOfRangeException(menu),
    };

    /// <summary>What the unit cell of a line shows (the closed combo box of the grid).</summary>
    private static string UnitCellText(PageDocument page, LineVm line)
    {
        var grid = (DataGrid)page.FindName("LinesGrid");
        grid.ScrollIntoView(line);
        grid.UpdateLayout();
        var row = (DataGridRow?)grid.ItemContainerGenerator.ContainerFromItem(line);
        return row is null ? "" : Descendants<ComboBox>(row).FirstOrDefault()?.Text ?? "";
    }

    private static async Task<decimal> Qty(int product, int warehouse)
    {
        await using var db = SD.Get<AppDbContextFactory>().Create();
        return await db.StockBalances.Where(b => b.ProductId == product && b.WarehouseId == warehouse).SumAsync(b => (decimal?)b.Quantity) ?? 0;
    }

    private static async Task<decimal> Bal(int account)
    {
        await using var db = SD.Get<AppDbContextFactory>().Create();
        return await db.AccountBalances.Where(b => b.AccountId == account && b.Currency == Currency.IQD).SumAsync(b => (decimal?)b.Balance) ?? 0;
    }
}
