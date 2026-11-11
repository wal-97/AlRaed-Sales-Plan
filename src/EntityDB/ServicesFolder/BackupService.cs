using Domain;
using Domain.Security;
using EntityDB.ContextFolder;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Utility;

namespace EntityDB.ServicesFolder;

/// <summary>
/// Full backup and restore of the working database (docs/01 §4: the administrator owns backups).
/// Paths are on the SQL Server machine: a backup goes to the instance's default backup folder unless another is
/// given, and is verified with its checksum before success is reported. A restore first takes a safety backup of the
/// current data next to the chosen file. A restore accepts only a backup of this
/// same database (so REPLACE can never overwrite another database's files), drops other connections, and leaves
/// the database in multi-user mode even when it fails. The application must restart afterwards.
/// </summary>
public sealed class BackupService(AppDbContextFactory factory, UserContext ctx)
{
    private const int Timeout = 1800;

    [Requires(Permissions.SettingsManage)]
    public async Task<string?> DefaultFolder()
    {
        ctx.Require(Permissions.SettingsManage);
        await using var db = factory.Create();
        var cn = db.Database.GetDbConnection();
        await cn.OpenAsync();
        await using var cmd = cn.CreateCommand();
        // InstanceDefaultBackupPath exists from SQL Server 2019; older versions keep the folder in the instance registry.
        cmd.CommandText = """
            DECLARE @p nvarchar(4000) = CAST(SERVERPROPERTY('InstanceDefaultBackupPath') AS nvarchar(4000));
            IF @p IS NULL EXEC master.dbo.xp_instance_regread N'HKEY_LOCAL_MACHINE',
                N'Software\Microsoft\MSSQLServer\MSSQLServer', N'BackupDirectory', @p OUTPUT;
            SELECT @p;
            """;
        return await cmd.ExecuteScalarAsync() as string;
    }

    /// <summary>Backs up to &lt;folder&gt;\&lt;database&gt;_yyyyMMdd_HHmmss.bak and verifies it; returns the file path.</summary>
    [Requires(Permissions.SettingsManage)]
    public async Task<Result<string>> Backup(string? folder = null)
    {
        ctx.Require(Permissions.SettingsManage);
        return await BackupAs(folder, "");
    }

    private async Task<Result<string>> BackupAs(string? folder, string tag)
    {
        try
        {
            folder = string.IsNullOrWhiteSpace(folder) ? await DefaultFolder() : folder.Trim();
            if (string.IsNullOrWhiteSpace(folder)) return Result<string>.Fail(ResultCode.Invalid, "Err_BackupFolder");
            await using var db = factory.Create();
            db.Database.SetCommandTimeout(Timeout);
            var name = db.Database.GetDbConnection().Database;
            var file = Path.Combine(folder, $"{name}{tag}_{DateTime.Now:yyyyMMdd_HHmmss_fff}.bak");
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                DECLARE @sql nvarchar(max) = N'BACKUP DATABASE ' + QUOTENAME({name}) + N' TO DISK = @f WITH COPY_ONLY, CHECKSUM, INIT';
                EXEC sp_executesql @sql, N'@f nvarchar(4000)', @f = {file};
                RESTORE VERIFYONLY FROM DISK = {file} WITH CHECKSUM;
                """);
            return Result<string>.Ok(file);
        }
        catch (SqlException ex)
        {
            return Result<string>.Fail(ResultCode.Failed, "Err_BackupFailed", Reason(ex));
        }
    }

    /// <summary>Restores a backup of this database over it, after a safety backup (its path is returned). Other sessions are disconnected.</summary>
    [Requires(Permissions.SettingsManage)]
    public async Task<Result<string>> Restore(string file)
    {
        ctx.Require(Permissions.SettingsManage);
        if (string.IsNullOrWhiteSpace(file)) return Result<string>.Fail(ResultCode.Invalid, "Err_BackupFile");

        string connection, name;
        await using (var db = factory.Create())
        {
            connection = db.Database.GetConnectionString()!;
            name = db.Database.GetDbConnection().Database;
        }
        var master = new SqlConnectionStringBuilder(connection) { InitialCatalog = "master", Pooling = false }.ConnectionString;
        try
        {
            await using var cn = new SqlConnection(master);
            await cn.OpenAsync();

            // Only a backup of this same database, and a sound one.
            string? source;
            await using (var head = Command(cn, "RESTORE HEADERONLY FROM DISK = @f", file))
            await using (var reader = await head.ExecuteReaderAsync())
                source = await reader.ReadAsync() ? reader["DatabaseName"] as string : null;
            if (!string.Equals(source, name, StringComparison.OrdinalIgnoreCase))
                return Result<string>.Fail(ResultCode.Rejected, "Err_BackupOtherDatabase");
            await using (var verify = Command(cn, "RESTORE VERIFYONLY FROM DISK = @f WITH CHECKSUM", file))
                await verify.ExecuteNonQueryAsync();

            // A safety copy of the current data first: choosing an old file by mistake must not lose what came after.
            var safety = await BackupAs(Path.GetDirectoryName(file), "_before_restore");
            if (!safety.IsOk) return Result<string>.Fail(ResultCode.Failed, "Err_SafetyBackupFailed", safety.Arg);

            SqlConnection.ClearAllPools(); // this application's pooled connections to the database
            await using var restore = Command(cn, """
                DECLARE @db sysname = @name, @sql nvarchar(max);
                SET @sql = N'ALTER DATABASE ' + QUOTENAME(@db) + N' SET SINGLE_USER WITH ROLLBACK IMMEDIATE';
                EXEC (@sql);
                BEGIN TRY
                    SET @sql = N'RESTORE DATABASE ' + QUOTENAME(@db) + N' FROM DISK = @f WITH REPLACE, CHECKSUM';
                    EXEC sp_executesql @sql, N'@f nvarchar(4000)', @f = @f;
                END TRY
                BEGIN CATCH
                    SET @sql = N'ALTER DATABASE ' + QUOTENAME(@db) + N' SET MULTI_USER';
                    EXEC (@sql);
                    THROW;
                END CATCH
                SET @sql = N'ALTER DATABASE ' + QUOTENAME(@db) + N' SET MULTI_USER';
                EXEC (@sql);
                """, file);
            restore.Parameters.AddWithValue("@name", name);
            await restore.ExecuteNonQueryAsync();
            return Result<string>.Ok(safety.Value!);
        }
        catch (SqlException ex)
        {
            return Result<string>.Fail(ResultCode.Failed, "Err_RestoreFailed", Reason(ex));
        }
    }

    /// <summary>The server's own reason (e.g. "Access is denied" on the folder), shown to the administrator.</summary>
    private static string Reason(SqlException ex) => ex.Message.Replace('|', '/').Replace('{', '(').Replace('}', ')');

    private static SqlCommand Command(SqlConnection cn, string sql, string file)
    {
        var cmd = new SqlCommand(sql, cn) { CommandTimeout = Timeout };
        cmd.Parameters.AddWithValue("@f", file);
        return cmd;
    }
}
