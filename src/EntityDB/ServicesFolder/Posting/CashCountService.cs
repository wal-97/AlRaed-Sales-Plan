using Domain;
using Domain.Models;
using Domain.Security;
using EntityDB.ContextFolder;
using EntityDB.ServicesFolder.MasterFolder;
using Microsoft.EntityFrameworkCore;
using Utility;

namespace EntityDB.ServicesFolder.Posting;

/// <summary>The money a kind of document moved through the box in the shift (a reversal counts on its own row).</summary>
public sealed record ShiftMoveRow(DocumentType Type, bool Reversal, int Count, decimal InIqd, decimal OutIqd, decimal InUsd, decimal OutUsd);

/// <summary>A cash box's current shift: since its last count, what moved through it, and what the books say it holds now.</summary>
public sealed record ShiftSummary(int CashBoxId, string CashBox, DateTime? ShiftStart, IReadOnlyList<ShiftMoveRow> Moves,
    decimal ExpectedIqd, decimal ExpectedUsd);

/// <summary>A saved count, for the report of counts.</summary>
public sealed record CashCountRow(int Id, DateTime At, string CashBox, string User, DateTime? ShiftStart,
    decimal ExpectedIqd, decimal CountedIqd, decimal DifferenceIqd, decimal ExpectedUsd, decimal CountedUsd, decimal DifferenceUsd, string? Notes);

/// <summary>
/// Closing a shift: the cashier counts the cash in their box and the count is kept beside what the books say it holds,
/// so a shortage or an excess is seen per box, per shift and per person. Nothing is posted: the books stay as they are.
/// A cashier bound to a cash box counts only that box.
/// </summary>
public sealed class CashCountService(AppDbContextFactory factory, UserContext ctx)
{
    /// <summary>The cash boxes this user may count: their own box when bound to one, else every active box.</summary>
    [RequiresAny(Permissions.SalesPost, Permissions.ReceiptPost)]
    public async Task<List<(int Id, string Name)>> Boxes()
    {
        ctx.RequireAny(Permissions.SalesPost, Permissions.ReceiptPost);
        using var db = factory.Create();
        var own = ctx.IsAdmin ? null : ctx.CashBoxId;
        return (await db.Accounts.AsNoTracking()
                .Where(a => a.Kind == AccountKind.CashBox && a.IsActive && (own == null || a.Id == own))
                .OrderBy(a => a.Name).Select(a => new { a.Id, a.Name }).ToListAsync())
            .Select(a => (a.Id, a.Name)).ToList();
    }

    [RequiresAny(Permissions.SalesPost, Permissions.ReceiptPost)]
    public async Task<Result<ShiftSummary>> Summary(int cashBoxId)
    {
        ctx.RequireAny(Permissions.SalesPost, Permissions.ReceiptPost);
        if (!MayCount(cashBoxId)) return Result<ShiftSummary>.Fail(ResultCode.Rejected, "Err_OwnCashBoxOnly");
        using var db = factory.Create();
        var box = await db.Accounts.AsNoTracking().Where(a => a.Id == cashBoxId && a.Kind == AccountKind.CashBox)
            .Select(a => a.Name).SingleOrDefaultAsync();
        if (box is null) return Result<ShiftSummary>.Fail(ResultCode.NotFound);
        var start = await LastCount(db, cashBoxId);

        var moves = await (from l in db.JournalLines
                           join e in db.JournalEntries on l.EntryId equals e.Id
                           join d in db.Documents on e.DocumentId equals d.Id
                           where l.AccountId == cashBoxId && (start == null || d.PostedAt > start)
                           select new { d.Id, d.Type, Reversal = d.ReversalOfId != null, l.Currency, l.Debit, l.Credit })
            .ToListAsync();
        var rows = moves.GroupBy(m => (m.Type, m.Reversal))
            .Select(g => new ShiftMoveRow(g.Key.Type, g.Key.Reversal, g.Select(x => x.Id).Distinct().Count(),
                g.Where(x => x.Currency == Currency.IQD).Sum(x => x.Debit), g.Where(x => x.Currency == Currency.IQD).Sum(x => x.Credit),
                g.Where(x => x.Currency == Currency.USD).Sum(x => x.Debit), g.Where(x => x.Currency == Currency.USD).Sum(x => x.Credit)))
            .OrderBy(r => r.Reversal).ThenBy(r => r.Type).ToList();
        var (iqd, usd) = await Balance(db, cashBoxId);
        return Result<ShiftSummary>.Ok(new ShiftSummary(cashBoxId, box, start, rows, iqd, usd));
    }

    /// <summary>Saves the count; what the books hold is read again at this moment, so a sale posted meanwhile is included.</summary>
    [RequiresAny(Permissions.SalesPost, Permissions.ReceiptPost)]
    public async Task<Result<int>> Record(int cashBoxId, decimal countedIqd, decimal countedUsd, string? notes)
    {
        ctx.RequireAny(Permissions.SalesPost, Permissions.ReceiptPost);
        if (!MayCount(cashBoxId)) return Result<int>.Fail(ResultCode.Rejected, "Err_OwnCashBoxOnly");
        if (countedIqd < 0 || countedUsd < 0) return Result<int>.Fail(ResultCode.Invalid, "Err_NegativeAmount");
        if ((notes?.Trim().Length ?? 0) > 500) return Result<int>.Fail(ResultCode.Invalid, "Err_FieldTooLong");
        var user = ctx.UserId;
        using var db = factory.Create();
        if (!await db.Accounts.AnyAsync(a => a.Id == cashBoxId && a.Kind == AccountKind.CashBox))
            return Result<int>.Fail(ResultCode.NotFound);
        var (iqd, usd) = await Balance(db, cashBoxId);
        var count = new CashCount
        {
            CashBoxId = cashBoxId, UserId = user, CountedAt = DateTime.Now, ShiftStart = await LastCount(db, cashBoxId),
            ExpectedIqd = iqd, CountedIqd = countedIqd, ExpectedUsd = usd, CountedUsd = countedUsd,
            Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim(),
        };
        db.CashCounts.Add(count);
        var saved = await Persist.Save(db);
        return saved.IsOk ? Result<int>.Ok(count.Id) : Result<int>.Fail(saved.Code, saved.Detail);
    }

    /// <summary>The counts saved in the period (by the day they were saved), the latest first.</summary>
    [Requires(Permissions.ReportsView)]
    public async Task<List<CashCountRow>> Counts(DateOnly from, DateOnly to)
    {
        ctx.Require(Permissions.ReportsView);
        var start = from.ToDateTime(TimeOnly.MinValue);
        var end = to.AddDays(1).ToDateTime(TimeOnly.MinValue);
        using var db = factory.Create();
        return (await db.CashCounts.AsNoTracking().Where(c => c.CountedAt >= start && c.CountedAt < end)
                .OrderByDescending(c => c.CountedAt)
                .Select(c => new { c, Box = c.CashBox!.Name, User = c.User!.Name }).ToListAsync())
            .Select(x => new CashCountRow(x.c.Id, x.c.CountedAt, x.Box, x.User, x.c.ShiftStart,
                x.c.ExpectedIqd, x.c.CountedIqd, x.c.CountedIqd - x.c.ExpectedIqd,
                x.c.ExpectedUsd, x.c.CountedUsd, x.c.CountedUsd - x.c.ExpectedUsd, x.c.Notes))
            .ToList();
    }

    private bool MayCount(int cashBoxId) => ctx.IsAdmin || ctx.CashBoxId is not { } own || own == cashBoxId;

    private static async Task<DateTime?> LastCount(AppDbContext db, int cashBoxId) =>
        await db.CashCounts.Where(c => c.CashBoxId == cashBoxId).MaxAsync(c => (DateTime?)c.CountedAt);

    private static async Task<(decimal Iqd, decimal Usd)> Balance(AppDbContext db, int cashBoxId)
    {
        var sums = await db.JournalLines.Where(l => l.AccountId == cashBoxId)
            .GroupBy(l => l.Currency).Select(g => new { g.Key, Balance = g.Sum(x => x.Debit - x.Credit) }).ToListAsync();
        return (sums.Where(s => s.Key == Currency.IQD).Sum(s => s.Balance), sums.Where(s => s.Key == Currency.USD).Sum(s => s.Balance));
    }
}
