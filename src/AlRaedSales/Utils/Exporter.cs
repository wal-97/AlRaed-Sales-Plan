using System.Collections;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using ClosedXML.Excel;
using Microsoft.Win32;
using Utility;
using Utility.Properties.Langs;

namespace AlRaedSales.Utils;

/// <summary>How a column's values are written: numbers stay numbers in Excel and read left to right in print.</summary>
public enum ExportKind { Text, Number, Date }

public sealed record ExportColumn(string Header, ExportKind Kind);

/// <summary>
/// A table as the screen shows it (visible columns, the rows left after filtering, in their order), with the lines
/// to print under it (totals, balances). One shape for printing, PDF and Excel, so every screen exports the same way.
/// </summary>
public sealed record ExportTable(string Title, string Subtitle, IReadOnlyList<ExportColumn> Columns, IReadOnlyList<object?[]> Rows,
    IReadOnlyList<(string Label, string Value)> Summary);

/// <summary>Printing, PDF and Excel for any table in the program (the shared export of every list and report).</summary>
public static class Exporter
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    // ── reading a grid ─────────────────────────────────────────

    /// <summary>
    /// The grid as shown: its visible bound columns (template columns by their sort path; action columns are left out)
    /// and its current items, so a filter or a sort on screen is what gets exported.
    /// </summary>
    public static ExportTable FromGrid(DataGrid grid, string title, string subtitle = "", IEnumerable<(string, string)>? summary = null)
    {
        var columns = new List<(string Header, Func<object, int, object?> Read)>();
        foreach (var c in grid.Columns.Where(c => c.Visibility == Visibility.Visible).OrderBy(c => c.DisplayIndex))
        {
            var header = c.Header as string ?? (c.Header as TextBlock)?.Text ?? c.Header?.ToString() ?? "";
            if (c is DataGridBoundColumn { Binding: Binding b })
            {
                if (b.RelativeSource is not null) columns.Add((header, (_, i) => i + 1)); // the row number column
                else columns.Add((header, (item, _) => Read(item, b)));
            }
            else if (!string.IsNullOrEmpty(c.SortMemberPath))
            {
                var path = c.SortMemberPath;
                columns.Add((header, (item, _) => Plain(Property(item, path))));
            }
        }
        var items = grid.Items.Cast<object>().Where(i => i != CollectionView.NewItemPlaceholder).ToList();
        var rows = items.Select((item, i) => columns.Select(c => c.Read(item, i)).ToArray()).ToList();
        var kinds = columns.Select((_, ci) => KindOf(rows.Select(r => r[ci]))).ToList();
        return new ExportTable(title, subtitle, columns.Select((c, ci) => new ExportColumn(c.Header, kinds[ci])).ToList(), rows,
            (summary ?? []).Concat([(Lang.Export_RowCount, rows.Count.ToString(Inv))]).ToList());
    }

    private static object? Read(object item, Binding b)
    {
        var path = b.Path?.Path;
        var value = string.IsNullOrEmpty(path) || path == "." ? item : Property(item, path);
        if (b.Converter is INumberConverter number)
            return Plain(number.Number(value, b.ConverterParameter));
        if (b.Converter is not null)
            return Plain(b.Converter.Convert(value!, typeof(string), b.ConverterParameter, AppCulture.Culture));
        return Plain(value);
    }

    private static object? Property(object? item, string path)
    {
        foreach (var part in path.Split('.'))
        {
            if (item is null) return null;
            item = item.GetType().GetProperty(part)?.GetValue(item);
        }
        return item;
    }

    /// <summary>Numbers and dates keep their type; enums and flags read as the screen shows them; the rest is text.</summary>
    private static object? Plain(object? v) => v switch
    {
        null => null,
        decimal or int or long or double or float or short => Convert.ToDecimal(v, Inv),
        DateOnly or DateTime => v,
        bool flag => flag ? Lang.Yes : Lang.No,
        Enum e => EnumText.For(e),
        _ => v.ToString(),
    };

    private static ExportKind KindOf(IEnumerable<object?> values)
    {
        var present = values.Where(v => v is not null).ToList();
        if (present.Count == 0) return ExportKind.Text;
        if (present.All(v => v is decimal)) return ExportKind.Number;
        if (present.All(v => v is DateOnly or DateTime)) return ExportKind.Date;
        return ExportKind.Text;
    }

    private static string Text(object? v) => v switch
    {
        null => "",
        decimal d => d.ToString("#,0.####", Inv),
        DateOnly d => d.ToString("yyyy/MM/dd", Inv),
        DateTime d => d.TimeOfDay == TimeSpan.Zero ? d.ToString("yyyy/MM/dd", Inv) : d.ToString("yyyy/MM/dd HH:mm", Inv),
        _ => v.ToString() ?? "",
    };

    // ── file names ─────────────────────────────────────────────

    /// <summary>"&lt;title&gt;-2026-12-18.xlsx": the title, then today's date; characters a file name cannot hold are dropped.</summary>
    public static string FileName(string title, string extension)
    {
        var bad = Path.GetInvalidFileNameChars();
        var stem = new string(title.Where(ch => !bad.Contains(ch)).ToArray()).Trim().Replace(' ', '-');
        if (stem.Length == 0) stem = "export";
        return $"{stem}-{DateTime.Today:yyyy-MM-dd}.{extension}";
    }

    /// <summary>Asks where to save, suggesting "&lt;title&gt;-&lt;date&gt;.&lt;extension&gt;"; null when cancelled.</summary>
    public static string? AskPath(string title, string extension, string filter)
    {
        if (Headless.Active) return Headless.FileDir is { } dir ? Path.Combine(dir, FileName(title, extension)) : null;
        var dlg = new SaveFileDialog { Filter = filter, FileName = FileName(title, extension), AddExtension = true, DefaultExt = extension };
        return dlg.ShowDialog() == true ? dlg.FileName : null;
    }

    /// <summary>Asks for a file to open; null when cancelled.</summary>
    /// <summary>
    /// A file name inside an Arabic sentence, kept left to right as Windows shows it: without the embedding its digits,
    /// "#1" and ".pdf" are reordered by the right-to-left text around them (e.g. "pdf.1-...").
    /// </summary>
    public static string ShownName(string path) => "\u202A" + Path.GetFileName(path) + "\u202C";

    /// <summary>A folder chosen in the system's folder dialog, starting at <paramref name="start"/>; null when cancelled (and in the smoke check).</summary>
    public static string? AskFolder(string? start)
    {
        if (Headless.Active) return null;
        var dlg = new OpenFolderDialog();
        if (!string.IsNullOrWhiteSpace(start) && System.IO.Directory.Exists(start)) dlg.InitialDirectory = start;
        return dlg.ShowDialog() == true ? dlg.FolderName : null;
    }

    public static string? AskOpenPath(string filter)
    {
        if (Headless.Active) return Headless.OpenFile;
        var dlg = new OpenFileDialog { Filter = filter };
        return dlg.ShowDialog() == true ? dlg.FileName : null;
    }

    // ── HTML (printing and PDF) ────────────────────────────────

    private static string E(string? s) => WebUtility.HtmlEncode(s ?? "");

    /// <summary>The table as an HTML page in the program's print style; <paramref name="print"/> opens the print dialog on load.</summary>
    public static string Html(ExportTable t, bool print)
    {
        // A4 and every PDF: the program's report design. Only a list printed on an 80 mm roll keeps the narrow plain page.
        if (!print || SD.Prefs.PaperSize == PaperSize.A4)
            return Printing.ReportHtml(t.Title, t.Subtitle, t.Columns.Select(c => new Printing.ReportColumn(c.Header, c.Kind != ExportKind.Text)).ToList(),
                t.Rows.Select(r => (IReadOnlyList<string>)r.Select(Text).ToList()).ToList(), t.Summary, print);
        var sb = new StringBuilder();
        sb.Append($"<!doctype html><html lang=\"ar\" dir=\"rtl\"><head><meta charset=\"utf-8\"><title>{E(t.Title)}</title>")
          // A wide table (a statement has twelve columns) prints across a landscape page instead of wrapping every cell.
          .Append($"<style>{Printing.PageCss}{(t.Columns.Count > 8 && SD.Prefs.PaperSize == PaperSize.A4 ? "@page{size:A4 landscape}" : "")}</style></head>")
          .Append(print ? "<body onload=\"window.print()\">" : "<body>")
          .Append(Printing.StoreHeaderHtml())
          .Append($"<h2>{E(t.Title)}</h2>");
        if (t.Subtitle.Length > 0) sb.Append($"<div class=\"muted\">{E(t.Subtitle)}</div>");
        sb.Append("<table><thead><tr>");
        foreach (var c in t.Columns) sb.Append($"<th>{E(c.Header)}</th>");
        sb.Append("</tr></thead><tbody>");
        foreach (var r in t.Rows)
        {
            sb.Append("<tr>");
            for (var i = 0; i < t.Columns.Count; i++)
                sb.Append(t.Columns[i].Kind == ExportKind.Text ? $"<td>{E(Text(r[i]))}</td>" : $"<td class=\"num\">{E(Text(r[i]))}</td>");
            sb.Append("</tr>");
        }
        sb.Append("</tbody></table>");
        if (t.Summary.Count > 0)
        {
            sb.Append("<table class=\"totals\">");
            foreach (var (label, value) in t.Summary) sb.Append($"<tr><td>{E(label)}</td><td class=\"num\">{E(value)}</td></tr>");
            sb.Append("</table>");
        }
        sb.Append($"<p class=\"muted printed\">{E(string.Format(Lang.Export_PrintedAt, DateTime.Now.ToString("yyyy/MM/dd HH:mm", Inv)))}</p>");
        sb.Append("</body></html>");
        return sb.ToString();
    }

    public static void Print(ExportTable t) => Printing.Open(Html(t, print: true));

    /// <summary>Asks where to save, then writes the PDF (Edge prints the same page the printer gets). False if cancelled or failed.</summary>
    public static async Task<bool> SavePdf(ExportTable t) => await SavePdf(Html(t, print: false), t.Title);

    public static async Task<bool> SavePdf(string html, string title)
    {
        var path = AskPath(title, "pdf", "PDF|*.pdf");
        if (path is null) return false;
        SD.Notify(Lang.Export_PdfWorking);
        try
        {
            await HtmlToPdf(html, path);
            SD.Notify(string.Format(Lang.Export_Saved, ShownName(path)), NotifyKind.Success);
            return true;
        }
        catch (Exception ex)
        {
            ErrorLog.Write(ex);
            SD.Notify(ex is FileNotFoundException ? Lang.Export_NoEdge : Lang.Export_Failed, NotifyKind.Error);
            return false;
        }
    }

    /// <summary>The Edge that ships with Windows, from its usual folders or the App Paths registry key.</summary>
    private static string? EdgePath()
    {
        foreach (var root in new[] { Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.LocalApplicationData })
        {
            var p = Path.Combine(Environment.GetFolderPath(root), "Microsoft", "Edge", "Application", "msedge.exe");
            if (File.Exists(p)) return p;
        }
        using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\msedge.exe");
        return key?.GetValue(null) as string is { } reg && File.Exists(reg) ? reg : null;
    }

    /// <summary>Prints an HTML page to a PDF file with headless Edge, in a profile of its own so an open Edge is not touched.</summary>
    public static async Task HtmlToPdf(string html, string pdfPath)
    {
        var edge = EdgePath() ?? throw new FileNotFoundException("msedge.exe");
        var dir = Path.Combine(Path.GetTempPath(), "AlRaedSales", "pdf-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var page = Path.Combine(dir, "page.html");
            // A printout opens the print dialog on load; in headless Edge that dialog stops the PDF from being written.
            await File.WriteAllTextAsync(page, html.Replace(" onload=\"window.print()\"", ""), new UTF8Encoding(true));
            if (File.Exists(pdfPath)) File.Delete(pdfPath);
            var psi = new ProcessStartInfo(edge) { UseShellExecute = false, CreateNoWindow = true };
            foreach (var a in new[] { "--headless=new", "--disable-gpu", "--no-first-run", "--no-pdf-header-footer",
                         $"--user-data-dir={Path.Combine(dir, "profile")}", $"--print-to-pdf={pdfPath}", new Uri(page).AbsoluteUri })
                psi.ArgumentList.Add(a);
            using var p = Process.Start(psi) ?? throw new InvalidOperationException("edge did not start");
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(90));
            await p.WaitForExitAsync(cts.Token);
            if (!File.Exists(pdfPath) || new FileInfo(pdfPath).Length == 0) throw new InvalidOperationException("edge wrote no pdf");
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    // ── Excel ──────────────────────────────────────────────────

    /// <summary>Asks where to save, then writes the .xlsx. False if cancelled or failed.</summary>
    public static bool SaveExcel(ExportTable t)
    {
        var path = AskPath(t.Title, "xlsx", "Excel|*.xlsx");
        if (path is null) return false;
        try
        {
            WriteExcel(t, path);
            SD.Notify(string.Format(Lang.Export_Saved, ShownName(path)), NotifyKind.Success);
            return true;
        }
        catch (IOException ex)
        {
            ErrorLog.Write(ex);
            SD.Notify(Lang.Export_FileBusy, NotifyKind.Error);
            return false;
        }
    }

    /// <summary>A right-to-left sheet: the title, the table with Arabic headers, numbers as numbers with grouped digits, then the summary.</summary>
    public static void WriteExcel(ExportTable t, string path)
    {
        using var wb = new XLWorkbook();
        var ws = wb.AddWorksheet(SheetName(t.Title));
        ws.RightToLeft = true;
        var row = 1;
        ws.Cell(row, 1).Value = t.Title;
        ws.Cell(row, 1).Style.Font.Bold = true;
        ws.Cell(row, 1).Style.Font.FontSize = 14;
        if (t.Subtitle.Length > 0) ws.Cell(++row, 1).Value = t.Subtitle;
        row += 2;
        var headerRow = row;
        for (var i = 0; i < t.Columns.Count; i++)
        {
            var cell = ws.Cell(row, i + 1);
            cell.Value = t.Columns[i].Header;
            cell.Style.Font.Bold = true;
            cell.Style.Fill.BackgroundColor = XLColor.FromArgb(0xEE, 0xF1, 0xF6);
            cell.Style.Border.BottomBorder = XLBorderStyleValues.Thin;
        }
        foreach (var r in t.Rows)
        {
            row++;
            for (var i = 0; i < t.Columns.Count; i++)
            {
                var cell = ws.Cell(row, i + 1);
                switch (r[i])
                {
                    case null: break;
                    case decimal d:
                        cell.Value = d;
                        cell.Style.NumberFormat.Format = d == decimal.Truncate(d) ? "#,##0" : "#,##0.####";
                        break;
                    case DateOnly d:
                        cell.Value = d.ToDateTime(TimeOnly.MinValue);
                        cell.Style.DateFormat.Format = "yyyy/mm/dd";
                        break;
                    case DateTime d:
                        cell.Value = d;
                        cell.Style.DateFormat.Format = d.TimeOfDay == TimeSpan.Zero ? "yyyy/mm/dd" : "yyyy/mm/dd hh:mm";
                        break;
                    default:
                        cell.Value = r[i]!.ToString();
                        break;
                }
            }
        }
        if (t.Rows.Count > 0 && t.Columns.Count > 0)
            ws.Range(headerRow, 1, row, t.Columns.Count).SetAutoFilter();
        row++;
        foreach (var (label, value) in t.Summary)
        {
            row++;
            ws.Cell(row, 1).Value = label;
            ws.Cell(row, 1).Style.Font.Bold = true;
            ws.Cell(row, 2).Value = value;
        }
        ws.Columns().AdjustToContents(8, 60);
        ws.SheetView.FreezeRows(headerRow);
        wb.SaveAs(path);
    }

    private static string SheetName(string title)
    {
        var name = new string(title.Where(ch => !"[]:*?/\\".Contains(ch)).ToArray()).Trim();
        return name.Length == 0 ? "Sheet1" : name.Length > 31 ? name[..31] : name;
    }
}
