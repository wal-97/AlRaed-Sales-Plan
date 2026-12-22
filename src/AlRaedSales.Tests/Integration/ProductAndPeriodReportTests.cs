using AlRaedSales.Tests.Infrastructure;
using Domain.Models;
using EntityDB.ServicesFolder.Posting;
using Utility;

namespace AlRaedSales.Tests.Integration;

/// <summary>A product's movements with their party, its statement, and profit and costs by month and year.</summary>
public class ProductAndPeriodReportTests : BooksTest
{
    private ReportService Reports => Svc<ReportService>();
    private static DateOnly Today => DateOnly.FromDateTime(DateTime.Today);

    [Fact]
    public async Task A_product_statement_adds_up_its_movements_its_stock_and_its_profit()
    {
        var (item, unit, _) = await Product("Statement item");
        await Posted(new Document { Type = DocumentType.Purchase, AccountId = Supplier, WarehouseId = MainWh, Lines = [Line(item, unit, 10, 1_000)] });
        await Posted(new Document
        {
            Type = DocumentType.Sale, AccountId = Customer, WarehouseId = MainWh, PriceLevel = PriceLevel.Retail, Lines = [Line(item, unit, 4, 1_500)],
        });

        var rows = await Reports.ItemMovement(item, Today, Today);
        Assert.Equal(3, rows.Count);                      // the opening line, the purchase, the sale
        Assert.Null(rows[0].Party);
        Assert.All(rows.Skip(1), r => Assert.False(string.IsNullOrEmpty(r.Party)));

        var s = (await Reports.ProductStatement(item, Today, Today))!;
        Assert.Equal((0m, 10m, 4m, 6m), (s.Opening, s.In, s.Out, s.Closing));
        Assert.Equal((4m, 6_000m, 4_000m, 2_000m), (s.SoldQuantity, s.NetSales, s.Cost, s.Profit));
        Assert.Equal((1_000m, 6_000m), (s.AverageCost, s.StockValue));
        Assert.Equal(rows.Count, s.Rows.Count);
        Assert.Null(await Reports.ProductStatement(-1, Today, Today));

        // Before the period: everything is the opening balance.
        var later = (await Reports.ProductStatement(item, Today.AddDays(1), Today.AddDays(2)))!;
        Assert.Equal((6m, 0m, 0m, 6m, 0m), (later.Opening, later.In, later.Out, later.Closing, later.NetSales));
    }

    [Fact]
    public async Task Profit_and_costs_by_month_take_the_expenses_off_the_gross_profit()
    {
        var (item, unit, _) = await Product("Period item");
        await Posted(new Document { Type = DocumentType.Purchase, AccountId = Supplier, WarehouseId = MainWh, Lines = [Line(item, unit, 10, 1_000)] });
        await Posted(new Document
        {
            Type = DocumentType.Sale, AccountId = Customer, WarehouseId = MainWh, PriceLevel = PriceLevel.Retail, Lines = [Line(item, unit, 5, 2_000)],
        });
        await Posted(new Document { Type = DocumentType.Expense, AccountId = ExpenseAcc, CashBoxId = CashBox, Amount = 1_500 });

        var month = Assert.Single(await Reports.PeriodProfit(PeriodBy.Month, Today, Today));
        Assert.Equal(Today.ToString("yyyy/MM", System.Globalization.CultureInfo.InvariantCulture), month.Key);
        Assert.Equal((10_000m, 5_000m, 5_000m, 1_500m, 3_500m, 35m),
            (month.NetSales, month.Cost, month.GrossProfit, month.Expenses, month.NetProfit, month.MarginPercent));
        var year = Assert.Single(await Reports.PeriodProfit(PeriodBy.Year, Today, Today));
        Assert.Equal((Today.Year.ToString(System.Globalization.CultureInfo.InvariantCulture), 3_500m), (year.Key, year.NetProfit));

        // A period with no sale and no expense shows nothing.
        Assert.Empty(await Reports.PeriodProfit(PeriodBy.Month, Today.AddDays(1), Today.AddDays(2)));
        await AssertBooks();
    }
}
