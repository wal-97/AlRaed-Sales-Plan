using System.IO;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using Utility;

namespace AlRaedSales.UiSmoke;

/// <summary>
/// The parent: a throw-away database, the child on a hidden desktop, a time limit, the report, and cleanup.
/// The working database, the local settings and the user's preferences are never touched.
/// </summary>
internal static class Parent
{
    private static readonly TimeSpan Limit = TimeSpan.FromMinutes(15);

    public static int Run()
    {
        var server = Environment.GetEnvironmentVariable("ALRAED_TEST_SERVER") ?? ".";
        var db = "AlRaedSales_UiSmoke_" + Guid.NewGuid().ToString("N");
        var outDir = Path.Combine(AppContext.BaseDirectory, "ui-smoke");
        if (Directory.Exists(outDir)) Directory.Delete(outDir, recursive: true);
        Directory.CreateDirectory(outDir);

        var failures = new List<Failure>();
        var shots = 0;
        try
        {
            DropOldDatabases(server);
            using var desktop = new HiddenDesktop();
            using var child = desktop.Start(Program.ChildCommand("--child", desktop.Name, LocalSettings.Build(server, db), outDir,
                Environment.ProcessId.ToString()));
            Console.WriteLine($"ui-smoke: running on a hidden desktop (limit {Limit.TotalMinutes} min)...");
            if (!child.WaitForExit(Limit))
            {
                child.Kill();
                failures.Add(new Failure(Progress(outDir), "hang", "the child did not finish in time and was killed"));
            }
            else if (child.ExitCode == 3)
                failures.Add(new Failure("startup", "desktop", "the child was not on the hidden desktop; nothing was shown"));
            else if (child.ExitCode != 0)
                failures.Add(new Failure(Progress(outDir), "crash", $"exit code {child.ExitCode}"));

            var report = Path.Combine(outDir, "report.json");
            if (File.Exists(report) && new FileInfo(report).Length > 0)
            {
                var r = JsonSerializer.Deserialize<Report>(File.ReadAllText(report))!;
                failures.AddRange(r.Failures);
                shots = r.Shots.Count;
            }
            else failures.Add(new Failure(Progress(outDir), "report", "no report was written"));
        }
        finally
        {
            Drop(server, db);
        }

        Console.WriteLine($"ui-smoke: {shots} screens captured in {outDir}");
        foreach (var f in failures) Console.WriteLine($"FAIL [{f.Screen}] {f.Kind}: {f.Message}");
        Console.WriteLine(failures.Count == 0 ? "ui-smoke: passed" : $"ui-smoke: {failures.Count} failure(s)");
        return failures.Count == 0 ? 0 : 1;
    }

    private sealed record Report(List<string> Shots, List<Failure> Failures);

    private static string Progress(string outDir)
    {
        var p = Path.Combine(outDir, "progress.txt");
        return File.Exists(p) ? File.ReadAllText(p) : "startup";
    }

    /// <summary>Leftovers of an earlier run that was itself killed (older than an hour).</summary>
    private static void DropOldDatabases(string server)
    {
        var names = new List<string>();
        using (var cn = new SqlConnection(LocalSettings.Build(server, "master")))
        {
            cn.Open();
            using var cmd = new SqlCommand("SELECT name FROM sys.databases WHERE name LIKE 'AlRaedSales[_]UiSmoke[_]%' AND create_date < DATEADD(HOUR, -1, GETDATE())", cn);
            using var reader = cmd.ExecuteReader();
            while (reader.Read()) names.Add(reader.GetString(0));
        }
        foreach (var n in names) Drop(server, n);
    }

    private static void Drop(string server, string db)
    {
        SqlConnection.ClearAllPools();
        using var cn = new SqlConnection(LocalSettings.Build(server, "master"));
        cn.Open();
        using var cmd = new SqlCommand(
            "IF DB_ID(@db) IS NOT NULL BEGIN DECLARE @sql nvarchar(max) = N'ALTER DATABASE ' + QUOTENAME(@db) + N' SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE ' + QUOTENAME(@db); EXEC (@sql); END", cn);
        cmd.Parameters.AddWithValue("@db", db);
        cmd.ExecuteNonQuery();
    }
}
