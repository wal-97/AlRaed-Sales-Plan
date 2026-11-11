using Microsoft.EntityFrameworkCore.Migrations;
using Utility.Properties.Langs;

namespace EntityDB.Migrations.Seed;

/// <summary>Seed of the Posting migration. Frozen literals: runs once with this migration.</summary>
internal static class PostingSeed
{
    public static void Up(MigrationBuilder mb)
    {
        string name = Lang.SysAcc_CurrencyPosition.Replace("'", "''");
        // AccountKind.System = 5
        mb.Sql($"INSERT INTO Accounts (Name, Kind, IsSystem, SystemCode, IsActive) VALUES (N'{name}', 5, 1, N'currency_position', 1);");
    }
}
