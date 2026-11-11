using System.IO;

namespace AlRaedSales.UiSmoke;

/// <summary>
/// Screen smoke check (CLAUDE.md). With no arguments: the parent, which starts this same program as the child on a
/// hidden desktop. "--child desktop connection outDir parentPid": the child, which runs the UI there.
/// </summary>
internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length == 5 && args[0] == "--child") return new Child(args[1], args[2], args[3], int.Parse(args[4])).Run();
        return Parent.Run();
    }

    /// <summary>This program again, whether started as its own .exe or through dotnet.</summary>
    internal static string ChildCommand(params string[] args)
    {
        var exe = Environment.ProcessPath!;
        var self = Path.GetFileName(exe).Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase)
            ? $"\"{exe}\" \"{typeof(Program).Assembly.Location}\""
            : $"\"{exe}\"";
        return self + " " + string.Join(' ', args.Select(a => $"\"{a}\""));
    }
}
