using AlRaedSales.Tests.Infrastructure;
using Domain.Models;
using Domain.Security;
using EntityDB.ServicesFolder;
using EntityDB.ServicesFolder.MasterFolder;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Utility;

namespace AlRaedSales.Tests.Integration;

public class BackupTests : DbTest
{
    [Fact]
    public async Task A_backup_restores_the_database_to_the_moment_it_was_taken()
    {
        await SignInAsAdmin();
        var accounts = Svc<AccountDataServices>();
        Assert.True((await accounts.Save(new Account { Name = "Before backup", Kind = AccountKind.Customer })).IsOk);

        var backup = await Svc<BackupService>().Backup();
        Assert.True(backup.IsOk, backup.ToString());
        try
        {
            Assert.True((await accounts.Save(new Account { Name = "After backup", Kind = AccountKind.Customer })).IsOk);
            var restored = await Svc<BackupService>().Restore(backup.Value!);
            Assert.True(restored.IsOk, restored.ToString());
            try
            {
                SqlConnection.ClearAllPools();
                await using (var db = Factory.Create())
                {
                    Assert.True(await db.Accounts.AnyAsync(a => a.Name == "Before backup"));
                    Assert.False(await db.Accounts.AnyAsync(a => a.Name == "After backup"));
                }

                // The safety copy taken before the restore holds the data that was replaced.
                Assert.NotEqual(backup.Value, restored.Value);
                SqlConnection.ClearAllPools();
                var back = await Svc<BackupService>().Restore(restored.Value!);
                Assert.True(back.IsOk, back.ToString());
                await DeleteOnServer(back.Value!);
                SqlConnection.ClearAllPools();
                await using (var db = Factory.Create())
                    Assert.True(await db.Accounts.AnyAsync(a => a.Name == "After backup"));
            }
            finally { await DeleteOnServer(restored.Value!); }
        }
        finally
        {
            await DeleteOnServer(backup.Value!);
        }
    }

    [Fact]
    public async Task The_last_backup_time_comes_from_the_servers_history()
    {
        await SignInAsAdmin();
        var svc = Svc<BackupService>();
        var before = await svc.LastBackupAt();
        Assert.True(before.IsOk, before.ToString());
        Assert.Null(before.Value); // a new database was never backed up
        var started = DateTime.Now.AddSeconds(-5);
        var backup = await svc.Backup();
        Assert.True(backup.IsOk, backup.ToString());
        try
        {
            var after = await svc.LastBackupAt();
            Assert.True(after.IsOk && after.Value >= started, after.ToString());
        }
        finally { await DeleteOnServer(backup.Value!); }
    }

    [Fact]
    public async Task A_backup_of_another_database_is_refused()
    {
        await SignInAsAdmin();
        var backup = await Svc<BackupService>().Backup();
        Assert.True(backup.IsOk, backup.ToString());
        try
        {
            // Rename the database in the eyes of the service: a second database that has never been backed up.
            var other = new DbTestProbe();
            await other.InitializeAsync();
            try
            {
                await other.SignIn();
                var r = await other.Backups.Restore(backup.Value!);
                Assert.Equal("Err_BackupOtherDatabase", r.Detail);
            }
            finally { await other.DisposeAsync(); }
        }
        finally
        {
            await DeleteOnServer(backup.Value!);
        }
    }

    [Fact]
    public async Task Backup_and_restore_need_the_settings_permission()
    {
        await SignInAs(RoleCodes.Accountant, "acc1");
        await Assert.ThrowsAsync<PermissionDeniedException>(() => Svc<BackupService>().Backup());
        await Assert.ThrowsAsync<PermissionDeniedException>(() => Svc<BackupService>().Restore("x.bak"));
    }

    [Fact]
    public async Task The_scheduled_backup_runs_for_any_user_and_keeps_only_the_newest_copies()
    {
        await SignInAs(RoleCodes.Cashier, "cash1"); // no settings permission: the schedule is the machine's, not the user's
        var made = new List<string>();
        try
        {
            for (var i = 0; i < 3; i++)
            {
                var r = await Svc<BackupService>().AutoBackup(keep: 2);
                Assert.True(r.IsOk, r.ToString());
                made.Add(r.Value!);
                await Task.Delay(20);
            }
            var folder = Path.GetDirectoryName(made[0])!;
            var left = await ServerFiles(folder);
            Assert.DoesNotContain(Path.GetFileName(made[0]), left);
            Assert.Contains(Path.GetFileName(made[1]), left);
            Assert.Contains(Path.GetFileName(made[2]), left);
        }
        finally
        {
            foreach (var f in made) await DeleteOnServer(f);
        }
    }

    private static async Task<List<string>> ServerFiles(string folder)
    {
        await using var cn = new SqlConnection(LocalSettings.Build(Server, "master"));
        await cn.OpenAsync();
        await using var cmd = new SqlCommand(
            "CREATE TABLE #f (name nvarchar(512), depth int, isfile int); INSERT #f EXEC master.sys.xp_dirtree @d, 1, 1; SELECT name FROM #f WHERE isfile = 1;", cn);
        cmd.Parameters.AddWithValue("@d", folder);
        var names = new List<string>();
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync()) names.Add(reader.GetString(0));
        return names;
    }

    /// <summary>The .bak lives on the SQL Server machine; xp_delete_file removes it there.</summary>
    private static async Task DeleteOnServer(string file)
    {
        await using var cn = new SqlConnection(LocalSettings.Build(Server, "master"));
        await cn.OpenAsync();
        await using var cmd = new SqlCommand("EXEC master.sys.xp_delete_file 0, @f", cn);
        cmd.Parameters.AddWithValue("@f", file);
        try { await cmd.ExecuteNonQueryAsync(); } catch (SqlException) { /* best effort */ }
    }

    private sealed class DbTestProbe : DbTest
    {
        public BackupService Backups => Svc<BackupService>();
        public Task SignIn() => SignInAsAdmin();
    }
}
