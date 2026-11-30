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

public sealed record DueRow(int PlanId, int DueId, int SaleId, long? SaleNumber, string Customer, string? GuarantorName, string? GuarantorPhone,
    string? GuarantorAddress, decimal DownPayment, Currency Currency, int Seq, DateOnly DueDate,
    decimal Amount, decimal Paid, decimal Discounted, decimal Remaining, int DaysLate);

/// <summary>
/// Installment plans over a posted credit sale (docs/01 §3, analysis p.7). The plan is a schedule on top of the
/// customer's debt; it creates no entry. Dues are paid only through receipts allocated to the sale
/// (oldest first, in the posting transaction) and discounted only by installment-discount documents.
/// </summary>
public sealed class InstallmentService(AppDbContextFactory factory, UserContext ctx, DocumentService documents)
{
    /// <summary>Preview of the schedule for the sale's remaining amount.</summary>
    [Exempt("read-only preview")]
    public async Task<Result<List<(int Seq, DateOnly Due, decimal Amount)>>> Preview(int saleId, int count, DateOnly firstDue, decimal downPayment = 0)
    {
        using var db = factory.Create();
        var sale = await db.Documents.AsNoTracking().SingleOrDefaultAsync(d => d.Id == saleId);
        if (sale is null || sale.Type != DocumentType.Sale || sale.Status != DocumentStatus.Posted)
            return Result<List<(int, DateOnly, decimal)>>.Fail(ResultCode.Invalid, "Err_SourceRequired");
        if (!await HasInstallmentCustomer(db, sale.AccountId))
            return Result<List<(int, DateOnly, decimal)>>.Fail(ResultCode.Invalid, "Err_InstallmentCustomerRequired");
        var remaining = (await DocumentService.RemainingMap(db, [saleId])).GetValueOrDefault(saleId);
        if (remaining <= 0) return Result<List<(int, DateOnly, decimal)>>.Fail(ResultCode.Invalid, "Err_NothingRemaining");
        if (downPayment < 0 || downPayment >= remaining && downPayment > 0)
            return Result<List<(int, DateOnly, decimal)>>.Fail(ResultCode.Invalid, "Err_InstallmentDownPaymentInvalid");
        if (count is < 1 or > 120) return Result<List<(int, DateOnly, decimal)>>.Fail(ResultCode.Invalid, "Err_CountInvalid");
        remaining -= downPayment;
        return Result<List<(int, DateOnly, decimal)>>.Ok(Calc.Schedule(remaining, count, firstDue, Calc.InstallmentStep(sale.Currency)));
    }

    /// <summary>Creates the plan from the posted sale's remaining (analysis p.7: 100,000 − 10,000 paid → 4 × 22,500).</summary>
    [Requires(Permissions.InstallmentsManage)]
    public async Task<Result<int>> CreatePlan(int saleId, int count, DateOnly firstDue, string? guarantorName, string? guarantorPhone = null,
        string? guarantorAddress = null, decimal downPayment = 0, int? cashBoxId = null)
    {
        ctx.Require(Permissions.InstallmentsManage);
        if (count is < 1 or > 120) return Result<int>.Fail(ResultCode.Invalid, "Err_CountInvalid");
        if (downPayment < 0) return Result<int>.Fail(ResultCode.Invalid, "Err_InstallmentDownPaymentInvalid");
        if ((guarantorName?.Length ?? 0) > 200 || (guarantorPhone?.Length ?? 0) > 50 || (guarantorAddress?.Length ?? 0) > 400)
            return Result<int>.Fail(ResultCode.Invalid, "Err_FieldTooLong");

        guarantorName = string.IsNullOrWhiteSpace(guarantorName) ? null : guarantorName.Trim();
        guarantorPhone = string.IsNullOrWhiteSpace(guarantorPhone) ? null : guarantorPhone.Trim();
        guarantorAddress = string.IsNullOrWhiteSpace(guarantorAddress) ? null : guarantorAddress.Trim();

        PostResult? downPaymentReceipt = null;
        if (downPayment > 0)
        {
            ctx.Require(Permissions.ReceiptPost);
            if (cashBoxId is null) return Result<int>.Fail(ResultCode.Invalid, "Err_CashBoxRequired");

            using var check = factory.Create();
            var source = await check.Documents.AsNoTracking().SingleOrDefaultAsync(d => d.Id == saleId);
            if (source is null || source.Type != DocumentType.Sale || source.Status != DocumentStatus.Posted)
                return Result<int>.Fail(ResultCode.Invalid, "Err_SourceRequired");
            if (!await HasInstallmentCustomer(check, source.AccountId))
                return Result<int>.Fail(ResultCode.Invalid, "Err_InstallmentCustomerRequired");
            if (await check.Plans.AnyAsync(p => p.SaleDocumentId == saleId && !p.IsCancelled))
                return Result<int>.Fail(ResultCode.Duplicate, "Err_PlanExists");
            var balance = (await DocumentService.RemainingMap(check, [saleId])).GetValueOrDefault(saleId);
            if (downPayment >= balance)
                return Result<int>.Fail(ResultCode.Invalid, "Err_InstallmentDownPaymentInvalid");

            var draft = await documents.SaveDraft(new Document
            {
                Type = DocumentType.Receipt,
                AccountId = source.AccountId,
                CashBoxId = cashBoxId,
                Currency = source.Currency,
                Amount = downPayment,
                Applications = [new PaymentApplication { DocumentId = saleId, Amount = downPayment }],
            });
            if (!draft.IsOk) return Result<int>.From(draft);

            var posted = await documents.Post(draft.Value, Guid.NewGuid().ToString("N"));
            if (!posted.IsOk)
            {
                var deleted = await documents.DeleteDraft(draft.Value);
                if (!deleted.IsOk)
                    return Result<int>.Fail(posted.Code, "Err_DownPaymentDraftCleanupFailed", draft.Value.ToString());
                return Result<int>.From(posted);
            }
            downPaymentReceipt = posted.Value!;
        }

        var planResult = await Persist.Guard(async () =>
        {
            using var db = factory.Create();
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
            var sale = await db.Documents.FromSqlInterpolated($"SELECT * FROM Documents WITH (UPDLOCK, ROWLOCK) WHERE Id = {saleId}")
                .AsNoTracking().SingleOrDefaultAsync();
            if (sale is null || sale.Type != DocumentType.Sale || sale.Status != DocumentStatus.Posted)
                return Result<int>.Fail(ResultCode.Invalid, "Err_SourceRequired");
            if (!await HasInstallmentCustomer(db, sale.AccountId))
                return Result<int>.Fail(ResultCode.Invalid, "Err_InstallmentCustomerRequired");
            if (await db.Plans.AnyAsync(p => p.SaleDocumentId == saleId && !p.IsCancelled)) return Result<int>.Fail(ResultCode.Duplicate, "Err_PlanExists");
            var remaining = (await DocumentService.RemainingMap(db, [saleId])).GetValueOrDefault(saleId);
            if (remaining <= 0) return Result<int>.Fail(ResultCode.Invalid, "Err_NothingRemaining");
            if (downPayment > 0 && downPaymentReceipt is null)
                return Result<int>.Fail(ResultCode.Invalid, "Err_InstallmentDownPaymentInvalid");

            var plan = new Plan
            {
                SaleDocumentId = saleId, AccountId = sale.AccountId!.Value, GuarantorName = guarantorName, GuarantorPhone = guarantorPhone,
                GuarantorAddress = guarantorAddress, DownPayment = downPayment,
                DownPaymentVoucherId = downPaymentReceipt?.DocumentId,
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
        if (!planResult.IsOk && downPaymentReceipt is not null)
            return Result<int>.Fail(planResult.Code, "Err_DownPaymentPostedPlanFailed", downPaymentReceipt.Number.ToString());
        return planResult;
    }

    private static async Task<bool> HasInstallmentCustomer(AppDbContext db, int? accountId)
    {
        if (accountId is null) return false;
        var account = await db.Accounts.AsNoTracking().SingleOrDefaultAsync(a => a.Id == accountId.Value);
        return account is { Kind: AccountKind.Customer, IsSystem: false }
            && account.SystemCode != SystemAccounts.CashCustomer
            && !string.IsNullOrWhiteSpace(account.Name)
            && !string.IsNullOrWhiteSpace(account.Phone);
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
                select new { d, p, s.Number, s.Currency, a.Name };
        if (accountId is not null) q = q.Where(x => x.p.AccountId == accountId);
        if (saleId is not null) q = q.Where(x => x.p.SaleDocumentId == saleId);
        if (onlyOpen) q = q.Where(x => x.d.Amount - x.d.Paid - x.d.Discounted > 0);
        if (dueUntil is not null) q = q.Where(x => x.d.DueDate <= dueUntil);
        var rows = await q.OrderBy(x => x.d.DueDate).ThenBy(x => x.p.Id).ThenBy(x => x.d.Seq).ToListAsync();
        return rows.Select(x => new DueRow(x.p.Id, x.d.Id, x.p.SaleDocumentId, x.Number, x.Name, x.p.GuarantorName, x.p.GuarantorPhone,
            x.p.GuarantorAddress, x.p.DownPayment, x.Currency, x.d.Seq, x.d.DueDate,
            x.d.Amount, x.d.Paid, x.d.Discounted, x.d.Amount - x.d.Paid - x.d.Discounted,
            x.d.Amount - x.d.Paid - x.d.Discounted > 0 && x.d.DueDate < today ? today.DayNumber - x.d.DueDate.DayNumber : 0)).ToList();
    }
}
