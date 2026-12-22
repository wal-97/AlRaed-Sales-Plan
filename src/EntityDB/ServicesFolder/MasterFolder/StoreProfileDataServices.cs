using Domain;
using Domain.Models;
using Domain.Security;
using EntityDB.ContextFolder;
using Microsoft.EntityFrameworkCore;
using Utility;

namespace EntityDB.ServicesFolder.MasterFolder;

/// <summary>The shop's name, phone, address and invoice footer, printed on every document and report.</summary>
public sealed class StoreProfileDataServices(AppDbContextFactory factory, UserContext ctx)
{
    public const int ProfileId = 1;

    [Exempt("read-only: every printout shows the shop, whoever prints it")]
    public async Task<StoreProfile> Get()
    {
        using var db = factory.Create();
        return await db.StoreProfiles.AsNoTracking().SingleOrDefaultAsync(x => x.Id == ProfileId) ?? new StoreProfile { Id = ProfileId };
    }

    [Requires(Permissions.SettingsManage)]
    public async Task<Result> Save(StoreProfile input)
    {
        ctx.Require(Permissions.SettingsManage);
        if (input is null) return Result.Fail(ResultCode.Invalid);
        var name = input.Name?.Trim() ?? "";
        if ((name.Length > 200) || (input.Phone?.Trim().Length ?? 0) > 50 || (input.Address?.Trim().Length ?? 0) > 400
            || (input.InvoiceFooter?.Trim().Length ?? 0) > 500)
            return Result.Fail(ResultCode.Invalid, "Err_FieldTooLong");
        if (input.Logo is { } logo && !IsLogo(logo)) return Result.Fail(ResultCode.Invalid, "Err_LogoInvalid");

        using var db = factory.Create();
        var e = await db.StoreProfiles.FindAsync(ProfileId);
        if (e is null) e = db.StoreProfiles.Add(new StoreProfile { Id = ProfileId }).Entity;
        e.Name = name;
        e.Phone = Clean(input.Phone);
        e.Address = Clean(input.Address);
        e.InvoiceFooter = Clean(input.InvoiceFooter);
        e.Logo = input.Logo is { Length: > 0 } ? input.Logo : null;
        e.RefuseOverCreditLimit = input.RefuseOverCreditLimit;
        return await Persist.Save(db);
    }

    public const int MaxLogoBytes = 512 * 1024;

    /// <summary>A PNG or JPEG picture (by its first bytes) of at most 512 KB; an empty array clears the logo.</summary>
    public static bool IsLogo(byte[] data) => data.Length == 0 || (data.Length <= MaxLogoBytes
        && (data.AsSpan().StartsWith(new byte[] { 0x89, 0x50, 0x4E, 0x47 }) || data.AsSpan().StartsWith(new byte[] { 0xFF, 0xD8, 0xFF })));

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
