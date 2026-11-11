using System.Data;
using Domain;
using Domain.Models;
using Domain.Posting;
using Domain.Security;
using EntityDB.ContextFolder;
using EntityDB.ServicesFolder.MasterFolder;
using Microsoft.EntityFrameworkCore;
using Utility;

namespace EntityDB.ServicesFolder.Posting;

public sealed record DueRow(int PlanId, int DueId, int SaleId, long? SaleNumber, string Customer, string? Guarantor, int Seq, DateOnly DueDate,
    decimal Amount, decimal Paid, decimal Discounted, decimal Remaining, int DaysLate);

/// <summary>
/// Installment plans over a posted credit sale (docs/01 §3, analysis p.7). The plan is a schedule on top of the
/// customer's debt; it creates no entry. Dues are paid only through receipts allocated to the sale
/// (oldest first, in the posting transaction) and discounted only by installment-discount documents.
/// </summary>
public sealed class InstallmentService(AppDbContextFactory factory, UserContext ctx)
{
    /// <summary>Preview of the schedule for the sale's remaining amount.</summary>
    [Exempt("read-only preview")]
    public async Task<Result<List<(int Seq, DateOnly Due, decimal Amount)>>> Preview(int saleId, int count, DateOnly firstDue)
    {
        using var db = factory.Create();
        var remaining = (await DocumentService.RemainingMap(db, [saleId])).GetValueOrDefault(saleId);
        if (remaining <= 0) return Result<List<(int, DateOnly, decimal)>>.Fail(ResultCode.Invalid, "Err_NothingRemaining");
        if (count is < 1 or > 120) return Result<List<(int, DateOnly, decimal)>>.Fail(ResultCode.Invalid, "Err_CountInvalid");
        var currency = await db.Documents.Where(d => d.Id == saleId).Select(d => d.Currency).SingleAsync();
        return Result<List<(int, DateOnly, decimal)>>.Ok(Calc.Schedule(remaining, count, firstDue, Calc.InstallmentStep(currency)));
    }

    /// <summary>Creates the plan from the posted sale's remaining (analysis p.7: 100,000 − 10,000 paid → 4 × 22,500).</summary>
    [Requires(Permissions.InstallmentsManage)]
    public async Task<Result<int>> CreatePlan(int saleId, int count, DateOnly firstDue, string? guarantor)
    {
        ctx.Require(Permissions.InstallmentsManage);
        if (count is < 1 or > 120) return Result<int>.Fail(ResultCode.Invalid, "Err_CountInvalid");
        return await Persist.Guard(async () =>
        {
            using var db = factory.Create();
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
            var sale = await db.Documents.FromSqlInterpolated($"SELECT * FROM Documents WITH (UPDLOCK, ROWLOCK) WHERE Id = {saleId}")
                .AsNoTracking().SingleOrDefaultAsync();
            if (sale is null || sale.Type != DocumentType.Sale || sale.Status != DocumentStatus.Posted)
                return Result<int>.Fail(ResultCode.Invalid, "Err_SourceRequired");
            if (await db.Plans.AnyAsync(p => p.SaleDocumentId == saleId && !p.IsCancelled)) return Result<int>.Fail(ResultCode.Duplicate, "Err_PlanExists");
            var remaining = (await DocumentService.RemainingMap(db, [saleId])).GetValueOrDefault(saleId);
            if (remaining <= 0) return Result<int>.Fail(ResultCode.Invalid, "Err_NothingRemaining");

            var plan = new Plan
            {
                SaleDocumentId = saleId, AccountId = sale.AccountId!.Value, Guarantor = string.IsNullOrWhiteSpace(guarantor) ? null : guarantor.Trim(),
                Total = remaining, Count = count, FirstDueDate = firstDue,
            };
            foreach (var (seq, due, amount) in Calc.Schedule(remaining, count, firstDue, Calc.InstallmentStep(sale.Currency)))
                plan.Dues.Add(new PlanDue { Seq = seq, DueDate = due, Amount = amount });
            db.Plans.Add(plan);
            db.AuditLog.Add(new AuditEntry { UserId = ctx.UserId, At = DateTime.Now, Action = "PlanCreate", DocumentId = saleId, After = $"{count} x {remaining}" });
            await db.SaveChangesAsync();
            await tx.CommitAsync();
            return Result<int>.Ok(plan.Id);
        });
    }

    /// <summary>Cancels a plan with nothing paid or discounted yet.</summary>
    [Requires(Permissions.InstallmentsManage)]
    public async Task<Result> CancelPlan(int planId)
    {
        ctx.Require(Permissions.InstallmentsManage);
        return await Persist.Guard(async () =>
        {
            using var db = factory.Create();
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
            var saleId = await db.Plans.Where(p => p.Id == planId).Select(p => (int?)p.SaleDocumentId).SingleOrDefaultAsync();
            if (saleId is null) return Result.Fail(ResultCode.NotFound);
            // Lock the sale first, as receipts do, so a concurrent payment cannot slip in before the check.
            await db.Documents.FromSqlInterpolated($"SELECT * FROM Documents WITH (UPDLOCK, ROWLOCK) WHERE Id = {saleId}").AsNoTracking().SingleAsync();
            var plan = await db.Plans.Include(p => p.Dues).SingleAsync(p => p.Id == planId);
            // Already cancelled (e.g. replaced by a rebuilt plan after a return): say so, do not report a cancel that did nothing.
            if (plan.IsCancelled) return Result.Fail(ResultCode.Conflict, "Err_PlanAlreadyCancelled");
            if (plan.Dues.Any(d => d.Paid > 0 || d.Discounted > 0)) return Result.Fail(ResultCode.Rejected, "Err_PlanHasPayments");
            plan.IsCancelled = true;
            await db.SaveChangesAsync();
            await tx.CommitAsync();
            return Result.Ok();
        });
    }

    /// <summary>Dues of active plans, filtered (statement / due list).</summary>
    [Requires(Permissions.InstallmentsManage)]
    public async Task<List<DueRow>> Dues(int? accountId = null, bool onlyOpen = false, DateOnly? dueUntil = null, int? saleId = null)
    {
        ctx.Require(Permissions.InstallmentsManage);
        using var db = factory.Create();
        var today = DateOnly.FromDateTime(DateTime.Today);
        var q = from d in db.PlanDues
                join p in db.Plans on d.PlanId equals p.Id
                join s in db.Documents on p.SaleDocumentId equals s.Id
                join a in db.Accounts on p.AccountId equals a.Id
                where !p.IsCancelled
                select new { d, p, s.Number, a.Name };
        if (accountId is not null) q = q.Where(x => x.p.AccountId == accountId);
        if (saleId is not null) q = q.Where(x => x.p.SaleDocumentId == saleId);
        if (onlyOpen) q = q.Where(x => x.d.Amount - x.d.Paid - x.d.Discounted > 0);
        if (dueUntil is not null) q = q.Where(x => x.d.DueDate <= dueUntil);
        var rows = await q.OrderBy(x => x.d.DueDate).ThenBy(x => x.p.Id).ThenBy(x => x.d.Seq).ToListAsync();
        return rows.Select(x => new DueRow(x.p.Id, x.d.Id, x.p.SaleDocumentId, x.Number, x.Name, x.p.Guarantor, x.d.Seq, x.d.DueDate,
            x.d.Amount, x.d.Paid, x.d.Discounted, x.d.Amount - x.d.Paid - x.d.Discounted,
            x.d.Amount - x.d.Paid - x.d.Discounted > 0 && x.d.DueDate < today ? today.DayNumber - x.d.DueDate.DayNumber : 0)).ToList();
    }
}
