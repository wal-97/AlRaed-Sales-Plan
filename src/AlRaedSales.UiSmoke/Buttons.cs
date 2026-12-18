using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using AlRaedSales.Controls;
using AlRaedSales.UI.Pages.Documents;
using AlRaedSales.UI.Pages.Stock;
using AlRaedSales.Utils;
using ClosedXML.Excel;
using EntityDB.ServicesFolder.MasterFolder;
using Utility.Properties.Langs;

namespace AlRaedSales.UiSmoke;

/// <summary>
/// Presses the buttons of each section and checks what they did (a file written, a row saved or removed, a page
/// opened), so a button that only looks like it works fails the run. Every press is listed in buttons.csv.
/// </summary>
internal sealed partial class Child
{
    private readonly List<(string Screen, string Button, bool Ok, string Note)> _buttons = [];

    private string FilesDir => Path.Combine(outDir, "files");

    private void Record(string screen, string button, bool ok, string note = "")
    {
        _buttons.Add((screen, button, ok, note));
        if (!ok) Fail("button", $"{screen} / {button}: {note}");
    }

    private void WriteButtonTable()
    {
        var lines = new List<string> { "screen,button,ok,note" };
        lines.AddRange(_buttons.Select(b => $"\"{b.Screen}\",\"{b.Button}\",{(b.Ok ? "yes" : "NO")},\"{b.Note.Replace("\"", "'")}\""));
        File.WriteAllLines(Path.Combine(outDir, "buttons.csv"), lines, new System.Text.UTF8Encoding(true));
    }

    private static void Press(Button b) => b.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

    internal static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T t) yield return t;
            foreach (var d in Descendants<T>(child)) yield return d;
        }
    }

    /// <summary>The visible button of a page whose caption is the given text.</summary>
    private static Button ButtonOf(DependencyObject page, string caption) =>
        Descendants<Button>(page).FirstOrDefault(b => b.IsVisible && Equals(b.Content, caption))
        ?? throw new InvalidOperationException($"button '{caption}' was not found");

    /// <summary>Runs an action and waits for a file matching the pattern to be written after it started.</summary>
    private async Task<string?> FileAfter(string pattern, Action act, int timeoutMs = 20_000)
    {
        Directory.CreateDirectory(FilesDir);
        // Files already there count only when rewritten: a timestamp window would also catch the end of an earlier export.
        var before = Directory.GetFiles(FilesDir, pattern).ToDictionary(f => f, File.GetLastWriteTimeUtc);
        act();
        string? found = null;
        await Until(() =>
        {
            found = Directory.GetFiles(FilesDir, pattern)
                .Where(f => !before.TryGetValue(f, out var at) || File.GetLastWriteTimeUtc(f) > at)
                .OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
            return found is not null && new FileInfo(found).Length > 0 && !IsLocked(found);
        }, timeoutMs);
        return found;
    }

    private static bool IsLocked(string path)
    {
        try { using var _ = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None); return false; }
        catch (IOException) { return true; }
    }

    /// <summary>The export bar of a screen: the printout page, a real PDF and a right-to-left workbook with the grid's rows.</summary>
    private async Task ExerciseExport(string screen, ExportBar bar, DataGrid? grid, bool pdf = true)
    {
        var html = await FileAfter("print-*.html", () => Press(bar.PrintButton));
        Record(screen, Lang.Btn_Print, html is not null && File.ReadAllText(html).Contains("<table"), html is null ? "no printout" : "");

        var xlsx = await FileAfter("*.xlsx", () => Press(bar.ExcelButton));
        var excelOk = false;
        var note = "no file";
        if (xlsx is not null)
        {
            using var wb = new XLWorkbook(xlsx);
            var ws = wb.Worksheets.First();
            var firstHeader = grid?.Columns.FirstOrDefault(c => c.Visibility == Visibility.Visible)?.Header?.ToString();
            var headerCell = ws.CellsUsed().FirstOrDefault(c => c.GetString() == firstHeader);
            var dataRows = headerCell is null ? 0 : ws.Column(headerCell.Address.ColumnNumber).CellsUsed()
                .Count(c => c.Address.RowNumber > headerCell.Address.RowNumber && c.Address.RowNumber <= headerCell.Address.RowNumber + (grid?.Items.Count ?? 0));
            excelOk = ws.RightToLeft && headerCell is not null && (grid is null || dataRows >= Math.Min(grid.Items.Count, 1));
            note = $"{Path.GetFileName(xlsx)}: rtl={ws.RightToLeft}, header={(headerCell is not null)}, rows={dataRows}/{grid?.Items.Count}";
        }
        Record(screen, Lang.Btn_Excel, excelOk, note);

        if (!pdf) return;
        var file = await FileAfter("*.pdf", () => Press(bar.PdfButton), 120_000);
        var pdfOk = file is not null && File.ReadAllBytes(file).Take(4).SequenceEqual("%PDF"u8.ToArray());
        Record(screen, Lang.Btn_Pdf, pdfOk, file is null ? "no file" : Path.GetFileName(file));
    }

    /// <summary>A definition screen: new, save (the row appears), delete (confirmed, the row goes), and its export bar.</summary>
    private async Task ExerciseDefinition(string menu, string name)
    {
        SD.Main!.OpenPage(SM.Find(menu)!);
        var page = SD.Main.CurrentPage as FrameworkElement ?? throw new InvalidOperationException($"{menu} did not open");
        if (!await Until(() => page.IsLoaded, 10_000)) throw new InvalidOperationException($"{menu} did not load");
        await Settle(600);
        var grid = (DataGrid)page.FindName("ListGrid");
        var txtName = (TextBox)page.FindName("TxtName");

        Press(ButtonOf(page, Lang.Btn_New));
        await Settle(300);
        Record(menu, Lang.Btn_New, txtName.Text.Length == 0, $"name='{txtName.Text}'");

        txtName.Text = name;
        Press(ButtonOf(page, Lang.Btn_Save));
        bool Listed() => grid.Items.Cast<object>().Any(i => i.GetType().GetProperty("Name")?.GetValue(i) as string == name);
        Record(menu, Lang.Btn_Save, await Until(Listed, 10_000));

        await ExerciseExport(menu, (ExportBar)page.FindName("ExportBar"), grid);

        grid.SelectedItem = grid.Items.Cast<object>().FirstOrDefault(i => i.GetType().GetProperty("Name")?.GetValue(i) as string == name);
        await Settle(400);
        Headless.AnswerNextDialog = true;
        Press(ButtonOf(page, Lang.Btn_Delete));
        Record(menu, Lang.Btn_Delete, await Until(() => !Listed(), 10_000), Headless.AnsweredDialog ?? "no confirmation");
        Headless.AnswerNextDialog = null;
    }

    /// <summary>The stock section: products (import, template, labels, export), groups, companies, warehouses, the count.</summary>
    private async Task ExerciseStock(SmokeData data)
    {
        await ExerciseDefinition("groups", "مجموعة زر تجريبي");
        await ExerciseDefinition("companies", "شركة زر تجريبي");
        await ExerciseDefinition("warehouses", "مخزن زر تجريبي");
        await ExerciseDefinition("products", "مادة زر تجريبي");

        SD.Main!.OpenPage(SM.Find("products")!);
        var page = (PageProducts)SD.Main.CurrentPage!;
        await Settle(800);

        var template = await FileAfter("*.xlsx", () => Press((Button)page.FindName("BtnTemplate")));
        Record("products", Lang.Imp_Template, template is not null, template is null ? "no file" : Path.GetFileName(template));
        if (template is not null)
        {
            using (var wb = new XLWorkbook(template))
            {
                var ws = wb.Worksheet(1);
                ws.Cell(2, 1).Value = "مادة مستوردة تجريبي";
                ws.Cell(2, 2).Value = "مجموعة مستوردة تجريبي";
                ws.Cell(2, 4).Value = "قطعة";
                ws.Cell(2, 5).Value = "9990001112223";
                ws.Cell(2, 6).Value = 2500;
                ws.Cell(3, 1).Value = "صف بلا وحدة تجريبي";
                wb.SaveAs(Path.Combine(FilesDir, "import.xlsx"));
            }
            Headless.OpenFile = Path.Combine(FilesDir, "import.xlsx");
            Headless.AnsweredDialog = null;
            Headless.AnswerNextDialog = true;
            Press((Button)page.FindName("BtnImport"));
            await Until(() => Headless.AnsweredDialog is not null, 20_000);
            var imported = (await SD.Get<ProductDataServices>().Search("مادة مستوردة تجريبي")).Count == 1;
            Record("products", Lang.Imp_Import, imported && Headless.AnsweredDialog?.Contains('3') == true,
                Headless.AnsweredDialog ?? "no summary");
            Headless.AnswerNextDialog = null;
            Headless.OpenFile = null;
        }

        var grid = (DataGrid)page.FindName("ListGrid");
        await Until(() => grid.Items.Count > 0, 5_000);
        grid.SelectedItem = grid.Items.Cast<ProductRow>().FirstOrDefault(r => r.Id == data.TeaProduct);
        await Settle(400);
        _ = System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(async () =>
        {
            if (await Until(() => Application.Current.Windows.OfType<BarcodeLabelsWindow>().Any(w => w.IsLoaded), 10_000))
            {
                var w = Application.Current.Windows.OfType<BarcodeLabelsWindow>().First();
                ((TextBox)w.FindName("TxtCopies")).Text = "3";
                Press((Button)w.FindName("BtnPrint"));
            }
        });
        var labels = await FileAfter("print-*.html", () => Press((Button)page.FindName("BtnLabels")));
        var labelHtml = labels is null ? "" : File.ReadAllText(labels);
        Record("products", Lang.Labels_Print, labelHtml.Split("class=\"label\"").Length - 1 == 3 && labelHtml.Contains("<svg"),
            labels is null ? "no printout" : "3 labels with barcodes");

        await ExerciseStockCount();
    }

    /// <summary>
    /// The sales section: a posted sale printed on A4 and on an 80 mm receipt (kept as PDF too, to be looked at), and the
    /// previous sales list exported.
    /// </summary>
    private async Task ExerciseSales(SmokeData data)
    {
        await SD.Main!.OpenDocument(Utility.DocumentType.Sale, data.PostedSale);
        var page = SD.Main.CurrentPage as PageDocument ?? throw new InvalidOperationException("sale did not open");
        await Until(() => page.IsReady, 15_000);
        var print = (Button)page.FindName("BtnPrint");
        Record("sale", Lang.Btn_Print + " (enabled)", print.IsEnabled);

        var paper = SD.Prefs.PaperSize;
        try
        {
            foreach (var (size, name, marker, count) in new[]
            {
                (Utility.PaperSize.A4, "A4", "<tr><td>", 2), (Utility.PaperSize.Receipt80, "80mm", "class=\"item\"", 2),
            })
            {
                SD.Prefs.PaperSize = size;
                var html = await FileAfter("print-*.html", () => Press(print));
                var text = html is null ? "" : File.ReadAllText(html);
                var lines = text.Split(marker).Length - 1;
                var ok = lines >= count && text.Contains(Lang.Doc_Net) && text.Contains(Lang.Doc_Remaining);
                Record("sale", $"{Lang.Btn_Print} {name}", ok, $"{lines} lines");
                if (html is not null)
                {
                    var pdf = await FileAfter("*.pdf", () => _ = Exporter.SavePdf(text.Replace("onload=\"window.print()\"", ""), $"invoice-{name}"), 120_000);
                    Record("sale", $"PDF {name}", pdf is not null, pdf is null ? "no file" : Path.GetFileName(pdf));
                }
            }
        }
        finally { SD.Prefs.PaperSize = paper; }

        await ShowReport("sales-log", AlRaedSales.UI.Pages.Reports.ReportKind.Sales);
        var log = (FrameworkElement)SD.Main.CurrentPage!;
        var grid = (DataGrid)log.FindName("ResultGrid");
        await Until(() => grid.Items.Count > 0, 15_000);
        await ExerciseExport("sales-log", (ExportBar)log.FindName("ExportBar"), grid);
    }

    /// <summary>The count: load the sheet, count one product two more than the books, create the adjustment draft.</summary>
    private async Task ExerciseStockCount()
    {
        SD.Main!.OpenPage(SM.Find("stock-count")!);
        var page = (PageStockCount)SD.Main.CurrentPage!;
        await Settle(800);
        var grid = (DataGrid)page.FindName("CountGrid");
        Press((Button)page.FindName("BtnLoad"));
        Record("stock-count", Lang.Count_Load, await Until(() => grid.Items.Count > 0, 10_000), $"{grid.Items.Count} products");
        var line = grid.Items.Cast<PageStockCount.CountLine>().First(l => l.Quantity > 0);
        line.Counted = line.Quantity + 2;
        await Settle(200);
        await ExerciseExport("stock-count", (ExportBar)page.FindName("ExportBar"), grid, pdf: false);
        Press((Button)page.FindName("BtnCreate"));
        var opened = await Until(() => SD.Main.CurrentPage is PageDocument { IsReady: true }, 15_000);
        var draft = (await SD.Get<EntityDB.ServicesFolder.Posting.DocumentService>().List(Utility.DocumentType.StockAdjustment))
            .OrderByDescending(r => r.Id).FirstOrDefault();
        var doc = draft is null ? null : await SD.Get<EntityDB.ServicesFolder.Posting.DocumentService>().Get(draft.Id);
        Record("stock-count", Lang.Count_CreateAdjustment, opened && doc?.Lines.Count == 1 && doc.Lines[0].Quantity == 2,
            doc is null ? "no draft" : $"draft {doc.Id}, line qty {doc.Lines.FirstOrDefault()?.Quantity}");
    }
}
