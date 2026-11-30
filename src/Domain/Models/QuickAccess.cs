namespace Domain.Models;

public class QuickAccessItem
{
    public int Id { get; set; }
    public string CategoryKey { get; set; } = "";
    public string NameKey { get; set; } = "";
    public string IconKey { get; set; } = "";
    public string ColorHex { get; set; } = "#27245F";
    public string FormKey { get; set; } = "";
    public string? PermissionKey { get; set; }
    public int SortOrder { get; set; }
}

public class UserQuickAccess
{
    public int UserId { get; set; }
    public int ItemId { get; set; }
    public int SortOrder { get; set; }
}

public static class QuickAccessDefaults
{
    public static readonly string[] FormKeys = ["products", "sale", "purchase", "receipt"];
}
