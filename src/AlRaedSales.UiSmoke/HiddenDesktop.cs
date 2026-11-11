using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace AlRaedSales.UiSmoke;

/// <summary>
/// A desktop nobody sees: windows created by a process started on it never reach the user's screen.
/// The child process is started on it directly (no SetThreadDesktop), and checks its own desktop before any window.
/// </summary>
internal sealed class HiddenDesktop : IDisposable
{
    public string Name { get; } = "AlRaedSmoke_" + Guid.NewGuid().ToString("N")[..12];
    private IntPtr _handle;

    public HiddenDesktop()
    {
        _handle = CreateDesktopW(Name, IntPtr.Zero, IntPtr.Zero, 0, GenericAll, IntPtr.Zero);
        if (_handle == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(), "CreateDesktop");
    }

    /// <summary>Starts a process on this desktop, with no console window.</summary>
    public Child Start(string commandLine)
    {
        var si = new StartupInfo { cb = Marshal.SizeOf<StartupInfo>(), lpDesktop = @"WinSta0\" + Name };
        if (!CreateProcessW(null, new StringBuilder(commandLine), IntPtr.Zero, IntPtr.Zero, false, CreateNoWindow,
                IntPtr.Zero, null, ref si, out var pi))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "CreateProcess");
        CloseHandle(pi.hThread);
        return new Child(pi.hProcess, pi.dwProcessId);
    }

    /// <summary>The started process, held by its own handle (so its exit code stays readable).</summary>
    internal sealed class Child(IntPtr handle, int id) : IDisposable
    {
        public int Id => id;

        public bool WaitForExit(TimeSpan timeout) => WaitForSingleObject(handle, (uint)timeout.TotalMilliseconds) == 0;

        public int ExitCode => GetExitCodeProcess(handle, out var code) ? (int)code : -1;

        /// <summary>Ends the process and every process it started.</summary>
        public void Kill()
        {
            try { Process.GetProcessById(id).Kill(entireProcessTree: true); } catch (ArgumentException) { } catch (InvalidOperationException) { }
            WaitForSingleObject(handle, 10_000);
        }

        public void Dispose() => CloseHandle(handle);
    }

    [DllImport("kernel32.dll")]
    private static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);

    [DllImport("kernel32.dll")]
    private static extern bool GetExitCodeProcess(IntPtr process, out uint exitCode);

    /// <summary>The name of the desktop the calling thread is on.</summary>
    public static string CurrentName()
    {
        var desk = GetThreadDesktop(GetCurrentThreadId());
        var buffer = new byte[512];
        if (!GetUserObjectInformationW(desk, UoiName, buffer, buffer.Length, out var needed)) return "";
        return Encoding.Unicode.GetString(buffer, 0, Math.Max(0, needed - 2));
    }

    public void Dispose()
    {
        if (_handle != IntPtr.Zero) { CloseDesktop(_handle); _handle = IntPtr.Zero; }
    }

    private const uint GenericAll = 0x10000000;
    private const uint CreateNoWindow = 0x08000000;
    private const int UoiName = 2;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StartupInfo
    {
        public int cb;
        public string? lpReserved;
        public string? lpDesktop;
        public string? lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2;
        public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation
    {
        public IntPtr hProcess, hThread;
        public int dwProcessId, dwThreadId;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateDesktopW(string name, IntPtr device, IntPtr devMode, uint flags, uint access, IntPtr attributes);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool CloseDesktop(IntPtr desktop);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr GetThreadDesktop(uint threadId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetUserObjectInformationW(IntPtr obj, int index, byte[] info, int length, out int needed);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateProcessW(string? application, StringBuilder commandLine, IntPtr processAttributes,
        IntPtr threadAttributes, bool inheritHandles, uint flags, IntPtr environment, string? directory,
        ref StartupInfo startupInfo, out ProcessInformation processInformation);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);
}
