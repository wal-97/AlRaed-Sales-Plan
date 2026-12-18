using System.IO;
using System.Printing;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Web.WebView2.Core;

namespace AlRaedSales.Utils;

/// <summary>
/// Prints an HTML page straight to a printer, without the browser and its print dialog, through the Edge WebView2 runtime
/// that comes with Windows. The page is laid out in a window that is never shown. An 80 mm receipt gets a page as long as
/// its content, so a roll printer feeds it in one piece; A4 pages keep the landscape a wide table asks for.
/// </summary>
public static class DirectPrinter
{
    private static CoreWebView2Environment? _env;
    private static Window? _host;

    private const double ReceiptWidthInches = 80 / 25.4;
    private const double A4WidthInches = 210 / 25.4;
    private const double A4HeightInches = 297 / 25.4;

    /// <summary>The printers of this device, the default one first; empty when the print spooler cannot be read.</summary>
    public static List<string> Printers()
    {
        try
        {
            using var server = new LocalPrintServer();
            var all = server.GetPrintQueues([EnumeratedPrintQueueTypes.Local, EnumeratedPrintQueueTypes.Connections])
                .Select(q => q.FullName).ToList();
            var preferred = DefaultPrinter();
            return all.OrderBy(n => n == preferred ? 0 : 1).ThenBy(n => n, StringComparer.CurrentCultureIgnoreCase).ToList();
        }
        catch (Exception ex) when (ex is PrintSystemException or InvalidOperationException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    public static string? DefaultPrinter()
    {
        try { return LocalPrintServer.GetDefaultPrintQueue().FullName; }
        catch (Exception ex) when (ex is PrintSystemException or InvalidOperationException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>
    /// Prints the page on <paramref name="printerName"/> (null or empty = the default printer). False when the page could
    /// not be laid out or the printer refused it; the caller then falls back to the browser.
    /// </summary>
    public static async Task<bool> Print(string html, string? printerName, bool receipt)
    {
        _env ??= await CoreWebView2Environment.CreateAsync(null,
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AlRaedSales", "WebView2"));
        _host ??= new Window { Width = 1, Height = 1, ShowInTaskbar = false, WindowStyle = WindowStyle.None, ShowActivated = false };
        var hwnd = new WindowInteropHelper(_host).EnsureHandle();
        var controller = await _env.CreateCoreWebView2ControllerAsync(hwnd);
        try
        {
            // The page is laid out at the paper's width (96 px to the inch), so its height is the printed height.
            controller.Bounds = new System.Drawing.Rectangle(0, 0, (int)((receipt ? ReceiptWidthInches : A4WidthInches) * 96), 1100);
            var web = controller.CoreWebView2;
            var loaded = new TaskCompletionSource<bool>();
            web.NavigationCompleted += (_, e) => loaded.TrySetResult(e.IsSuccess);
            // The page prints itself in the browser; here the print is sent from outside.
            web.NavigateToString(html.Replace(" onload=\"window.print()\"", ""));
            if (!await loaded.Task) return false;

            var settings = _env.CreatePrintSettings();
            settings.ShouldPrintBackgrounds = true;
            settings.ShouldPrintHeaderAndFooter = false;
            if (!string.IsNullOrWhiteSpace(printerName)) settings.PrinterName = printerName;
            if (receipt)
            {
                var height = double.TryParse(await web.ExecuteScriptAsync("document.documentElement.scrollHeight"),
                    System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var px) ? px : 600;
                settings.PageWidth = ReceiptWidthInches;
                settings.PageHeight = Math.Max(2, height / 96 + 0.4);
                settings.MarginTop = settings.MarginBottom = 0.1;
                settings.MarginLeft = settings.MarginRight = 0.05;
            }
            else
            {
                settings.PageWidth = A4WidthInches;
                settings.PageHeight = A4HeightInches;
                if (html.Contains("size:A4 landscape", StringComparison.Ordinal))
                    settings.Orientation = CoreWebView2PrintOrientation.Landscape;
            }
            return await web.PrintAsync(settings) == CoreWebView2PrintStatus.Succeeded;
        }
        finally
        {
            controller.Close();
        }
    }
}
