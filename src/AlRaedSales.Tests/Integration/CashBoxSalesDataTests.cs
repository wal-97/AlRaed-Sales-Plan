using AlRaedSales.Tests.Infrastructure;
using Domain.Models;
using EntityDB.ServicesFolder.Posting;
using Microsoft.EntityFrameworkCore;
using Utility;

namespace AlRaedSales.Tests.Integration;

public class CashBoxSalesDataTests : BooksTest
{
    [Fact]
    public async Task Daily_totals_subtract_returns_exclude_drafts_and_keep_currencies_separate()
    {
        var (product, unit, _) = await Product("Daily sales");
        var date = DateOnly.FromDateTime(DateTime.Today);
        var sale = new Document
        {
            Type = DocumentType.Sale, Status = DocumentStatus.Posted, Date = date, CashBoxId = CashBox,
            Currency = Currency.IQD,
            Lines = [new DocumentLine { ProductId = product, UnitId = unit, Quantity = 2, BaseQuantity = 2, Price = 500, NetAmount = 1_000 }],
        };
        await using (var db = Factory.Create())
        {
            db.Documents.Add(sale);
            await db.SaveChangesAsync();
            db.Documents.AddRange(
                new Document
                {
                    Type = DocumentType.SaleReturn, Status = DocumentStatus.Posted, Date = date, CashBoxId = CashBox,
                    SourceDocumentId = sale.Id, Currency = Currency.IQD,
                    Lines = [new DocumentLine { ProductId = product, UnitId = unit, Quantity = 1, BaseQuantity = 1, Price = 500, NetAmount = 500 }],
                },
                new Document
                {
                    Type = DocumentType.Sale, Status = DocumentStatus.Posted, Date = date, CashBoxId = CashBox,
                    Currency = Currency.USD,
                    Lines = [new DocumentLine { ProductId = product, UnitId = unit, Quantity = 1, BaseQuantity = 1, Price = 10, NetAmount = 10 }],
                },
                new Document
                {
                    Type = DocumentType.SaleReturn, Status = DocumentStatus.Posted, Date = date, CashBoxId = CashBox,
                    Currency = Currency.USD,
                    Lines = [new DocumentLine { ProductId = product, UnitId = unit, Quantity = 1, BaseQuantity = 1, Price = 2, NetAmount = 2 }],
                },
                new Document
                {
                    Type = DocumentType.Sale, Status = DocumentStatus.Draft, Date = date, CashBoxId = CashBox,
                    Currency = Currency.IQD,
                    Lines = [new DocumentLine { ProductId = product, UnitId = unit, Quantity = 1, BaseQuantity = 1, Price = 900, NetAmount = 900 }],
                });
            await db.SaveChangesAsync();
        }

        var rows = await Svc<CashBoxSalesDataServices>().TotalsByCashBox(date);
        await using (var db = Factory.Create())
        {
            var main = await db.Accounts.Where(a => a.SystemCode == SystemAccounts.MainCashBox).Select(a => a.Id).SingleAsync();
            Assert.DoesNotContain(rows, row => row.CashBoxId == main);
        }
        var total = Assert.Single(rows, row => row.CashBoxId == CashBox);
        Assert.Equal(500m, total.TotalIqd);
        Assert.Equal(8m, total.TotalUsd);

        var details = await Svc<CashBoxSalesDataServices>().SalesDetails(CashBox, date);
        Assert.Equal(4, details.Count);
        Assert.Equal(500m, details.Where(row => row.Currency == Currency.IQD).Sum(row => row.Total));
        Assert.Equal(8m, details.Where(row => row.Currency == Currency.USD).Sum(row => row.Total));
    }
}
