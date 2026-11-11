namespace Domain.Security;

/// <summary>
/// The signed-in user for this process. Injected into every data service; services check
/// permissions here, the UI only hides buttons. Permissions are loaded at sign-in and
/// reloaded when the current user's role is edited; other machines pick changes up at next sign-in.
/// </summary>
public sealed class UserContext
{
    private HashSet<string> _permissions = [];

    /// <summary>Raised after every sign-in, permission reload and sign-out (may be raised on a worker thread).</summary>
    public event Action? Changed;

    public int UserId { get; private set; }
    public string UserName { get; private set; } = "";
    public int RoleId { get; private set; }
    public string? RoleCode { get; private set; }
    public bool IsSignedIn => UserId != 0;
    public bool IsAdmin => RoleCode == RoleCodes.Admin;

    public void SignIn(int userId, string userName, int roleId, string? roleCode, IEnumerable<string> permissions)
    {
        UserId = userId;
        UserName = userName;
        RoleId = roleId;
        RoleCode = roleCode;
        _permissions = new HashSet<string>(permissions, StringComparer.Ordinal);
        Changed?.Invoke();
    }

    public void SignOut()
    {
        UserId = 0;
        UserName = "";
        RoleId = 0;
        RoleCode = null;
        CashBoxId = null;
        _permissions = [];
        Changed?.Invoke();
    }

    public bool Has(string permission) => IsSignedIn && (IsAdmin || _permissions.Contains(permission));

    public void Require(string permission)
    {
        if (!Has(permission)) throw new PermissionDeniedException(permission);
    }

    public void RequireAny(params string[] permissions)
    {
        if (!permissions.Any(Has)) throw new PermissionDeniedException(permissions[0]);
    }

    /// <summary>The cash box this user is bound to (a cashier), if any.</summary>
    public int? CashBoxId { get; set; }
}
