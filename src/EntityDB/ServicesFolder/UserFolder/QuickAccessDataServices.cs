using Domain;
using Domain.Models;
using Domain.Security;
using EntityDB.ContextFolder;
using EntityDB.ServicesFolder;
using Microsoft.EntityFrameworkCore;
using Utility;

namespace EntityDB.ServicesFolder.UserFolder;

public sealed record QuickAccessChoice(
    string CategoryKey,
    string NameKey,
    string IconKey,
    string ColorHex,
    string FormKey,
    int SortOrder,
    int? UserSortOrder,
    bool IsSelected);

public sealed class QuickAccessDataServices(AppDbContextFactory factory, UserContext ctx)
{
    [Exempt("personal display preferences are limited to the signed-in user and their permissions")]
    public async Task<List<QuickAccessChoice>> Choices()
    {
        RequireSignedIn();
        using var db = factory.Create();
        var items = await db.QuickAccessItems.AsNoTracking()
            .OrderBy(x => x.CategoryKey).ThenBy(x => x.SortOrder).ToListAsync();
        var selected = await db.UserQuickAccess.AsNoTracking().Where(x => x.UserId == ctx.UserId)
            .ToDictionaryAsync(x => x.ItemId, x => x.SortOrder);
        return items
            .Where(x => x.PermissionKey is null || ctx.Has(x.PermissionKey))
            .Select(x => new QuickAccessChoice(x.CategoryKey, x.NameKey, x.IconKey, x.ColorHex, x.FormKey,
                x.SortOrder, selected.GetValueOrDefault(x.Id), selected.ContainsKey(x.Id)))
            .ToList();
    }

    [Exempt("personal display preferences are limited to the signed-in user and their permissions")]
    public Task<Result> SetSelection(string formKey, bool selected) =>
        SetSelections([formKey], selected);

    [Exempt("personal display preferences are limited to the signed-in user and their permissions")]
    public async Task<Result> SetSelections(IReadOnlyCollection<string> formKeys, bool selected)
    {
        RequireSignedIn();
        var keys = formKeys.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.Ordinal).ToList();
        if (keys.Count == 0) return Result.Ok();

        try
        {
            using var db = factory.Create();
            await using var tx = await db.Database.BeginTransactionAsync();
            var items = await db.QuickAccessItems.Where(x => keys.Contains(x.FormKey))
                .OrderBy(x => x.SortOrder).ToListAsync();
            if (items.Count != keys.Count) return Result.Fail(ResultCode.Invalid, "Err_QuickAccessScreen");
            if (items.Any(x => x.PermissionKey is not null && !ctx.Has(x.PermissionKey)))
                return Result.Fail(ResultCode.Rejected, "Err_QuickAccessPermission");

            var ids = items.Select(x => x.Id).ToList();
            var existing = await db.UserQuickAccess
                .Where(x => x.UserId == ctx.UserId && ids.Contains(x.ItemId)).ToListAsync();
            if (selected)
            {
                var existingIds = existing.Select(x => x.ItemId).ToHashSet();
                var lastOrder = await db.UserQuickAccess.Where(x => x.UserId == ctx.UserId)
                    .Select(x => (int?)x.SortOrder).MaxAsync() ?? -1;
                db.UserQuickAccess.AddRange(items.Where(x => !existingIds.Contains(x.Id))
                    .Select((x, i) => new UserQuickAccess { UserId = ctx.UserId, ItemId = x.Id, SortOrder = lastOrder + i + 1 }));
            }
            else
            {
                db.UserQuickAccess.RemoveRange(existing);
            }

            await db.SaveChangesAsync();
            await tx.CommitAsync();
            return Result.Ok();
        }
        catch (Exception ex) when (SqlErrors.IsDeadlock(ex) || SqlErrors.IsUnique(ex))
        {
            return Result.Fail(ResultCode.Conflict, "Err_TryAgain");
        }
    }

    private void RequireSignedIn()
    {
        if (!ctx.IsSignedIn) throw new InvalidOperationException("Quick access requires a signed-in user.");
    }
}
