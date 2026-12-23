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
using EntityDB.ServicesFolder.Posting;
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
        await Until(() => bar.PdfButton.IsEnabled, 30_000); // the conversion ends with a notice: let it land on this screen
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
                (Utility.PaperSize.A4, "A4", "<tr><td class=\"n\">", 2), (Utility.PaperSize.Receipt80, "80mm", "class=\"item\"", 2),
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
                    var pdf = await PrintoutPdf(text, $"invoice-{name}");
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

    /// <summary>A printout kept as PDF to be looked at; waits for the conversion to end (its notice included).</summary>
    private async Task<string?> PrintoutPdf(string html, string title)
    {
        Task<bool>? convert = null;
        var file = await FileAfter("*.pdf", () => convert = Exporter.SavePdf(html.Replace("onload=\"window.print()\"", ""), title), 120_000);
        if (convert is not null) await convert;
        return file;
    }

    /// <summary>Opens a document screen of the type and waits until it is ready.</summary>
    private static async Task<PageDocument> OpenNew(string menu)
    {
        SD.Main!.OpenPage(SM.Find(menu)!);
        var page = SD.Main.CurrentPage as PageDocument ?? throw new InvalidOperationException($"{menu} did not open");
        if (!await Until(() => page.IsReady, 15_000)) throw new InvalidOperationException($"{menu} did not finish loading");
        return page;
    }

    private static System.Collections.ObjectModel.ObservableCollection<LineVm> Lines(PageDocument page) =>
        (System.Collections.ObjectModel.ObservableCollection<LineVm>)typeof(PageDocument)
            .GetField("_lines", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(page)!;

    /// <summary>Fills a purchase: the supplier, one tea line, and the invoice discount as a percent.</summary>
    private static async Task FillPurchase(PageDocument page, SmokeData data, string quantity, string price, string percent, string paid)
    {
        ((ComboBox)page.FindName("CmbAccount")).SelectedValue = data.SupplierAccount;
        var product = (await SD.Get<ProductDataServices>().Get(data.TeaProduct))!;
        Lines(page).Add(new LineVm
        {
            ProductId = data.TeaProduct, ProductName = product.Name, Units = product.Units,
            UnitId = data.TeaUnit, Quantity = quantity, Price = price, Discount = "0",
        });
        ((ComboBox)page.FindName("CmbHeaderDiscountKind")).SelectedValue = true;
        ((TextBox)page.FindName("TxtDiscount")).Text = percent;
        ((TextBox)page.FindName("TxtPaid")).Text = paid;
        var box = (ComboBox)page.FindName("CmbCashBox");
        if (paid.Length > 0 && box.SelectedValue is null && box.Items.Count > 0) box.SelectedIndex = 0;
        await Settle(200);
    }

    private static async Task<decimal> TeaStock(SmokeData data) =>
        (await SD.Get<ReportService>().CountSheet(data.MainWarehouse, null))
            .Where(r => r.ProductId == data.TeaProduct).Sum(r => r.Quantity);

    private static async Task<decimal> Balance(int account) =>
        (await SD.Get<EntityDB.ServicesFolder.Posting.DocumentService>().AccountBalances(account)).GetValueOrDefault(Utility.Currency.IQD);

    private static async Task<Domain.Models.Document?> LatestDocument(Utility.DocumentType type)
    {
        var docs = SD.Get<EntityDB.ServicesFolder.Posting.DocumentService>();
        var row = (await docs.List(type)).OrderByDescending(r => r.Id).FirstOrDefault();
        return row is null ? null : await docs.Get(row.Id);
    }

    /// <summary>
    /// The purchase section through its buttons: a draft saved with a 10% invoice discount, a draft deleted, a purchase
    /// posted with part paid (stock and supplier balance checked), the posted purchase printed, and the list exported.
    /// </summary>
    private async Task ExercisePurchases(SmokeData data)
    {
        var page = await OpenNew("purchase");
        await FillPurchase(page, data, "10", "3000", "10", "");
        var net = (TextBlock)page.FindName("TxtNet");
        Record("purchase", Lang.Doc_DiscountPercent, net.Text.Replace(",", "") == "27000", $"net shown {net.Text}");
        Press((Button)page.FindName("BtnSave"));
        await Until(() => Lines(page).Count == 0, 10_000);
        var draft = await LatestDocument(Utility.DocumentType.Purchase);
        Record("purchase", Lang.Doc_SaveDraft, draft is { Status: Domain.Models.DocumentStatus.Draft, HeaderDiscount: 3000 },
            $"draft {draft?.Id}, discount {draft?.HeaderDiscount}");

        await SD.Main!.OpenDocument(Utility.DocumentType.Purchase, draft!.Id);
        page = (PageDocument)SD.Main.CurrentPage!;
        await Until(() => page.IsReady && Lines(page).Count == 1, 10_000);
        Headless.AnsweredDialog = null;
        Headless.AnswerNextDialog = true;
        Press((Button)page.FindName("BtnDelete"));
        await Until(() => Headless.AnsweredDialog is not null && Lines(page).Count == 0, 10_000);
        var gone = (await SD.Get<EntityDB.ServicesFolder.Posting.DocumentService>().Get(draft.Id)) is null;
        Record("purchase", Lang.Doc_DeleteDraft, gone, Headless.AnsweredDialog ?? "no confirmation");
        Headless.AnswerNextDialog = null;

        var stockBefore = await TeaStock(data);
        var balanceBefore = await Balance(data.SupplierAccount);
        page = await OpenNew("purchase");
        Press((Button)page.FindName("BtnNew"));
        await FillPurchase(page, data, "20", "3000", "10", "20000");
        Press((Button)page.FindName("BtnPost"));
        await Until(() => Lines(page).Count == 0, 15_000);
        var posted = await LatestDocument(Utility.DocumentType.Purchase);
        var stockAfter = await TeaStock(data);
        var balanceAfter = await Balance(data.SupplierAccount);
        // 20 x 3,000 = 60,000; 10% off = 54,000 owed; 20,000 paid leaves 34,000 on the supplier.
        Record("purchase", Lang.Doc_Post, posted is { Status: Domain.Models.DocumentStatus.Posted, HeaderDiscount: 6000, Paid: 20000 }
            && stockAfter - stockBefore == 20 && Math.Abs(balanceAfter - balanceBefore) == 34000,
            $"#{posted?.Number}: discount {posted?.HeaderDiscount}, paid {posted?.Paid}, stock +{stockAfter - stockBefore}, "
            + $"supplier balance {balanceBefore:0} -> {balanceAfter:0}");

        await SD.Main.OpenDocument(Utility.DocumentType.Purchase, posted!.Id);
        page = (PageDocument)SD.Main.CurrentPage!;
        await Until(() => page.IsReady, 10_000);
        var html = await FileAfter("print-*.html", () => Press((Button)page.FindName("BtnPrint")));
        var text = html is null ? "" : File.ReadAllText(html);
        Record("purchase", Lang.Btn_Print, text.Contains(Lang.Lbl_Supplier) && text.Contains(Lang.Doc_HeaderDiscount) && text.Contains("34,000")
            && text.Contains("<td class=\"num\">60,000</td></tr>"),
            html is null ? "no printout" : "supplier, line 60,000, discount, 34,000 remaining");
        if (html is not null) await PrintoutPdf(text, "purchase-A4");

        await ShowReport("purchases-log", AlRaedSales.UI.Pages.Reports.ReportKind.Purchases);
        var log = (FrameworkElement)SD.Main.CurrentPage!;
        await ExerciseExport("purchases-log", (ExportBar)log.FindName("ExportBar"), (DataGrid)log.FindName("ResultGrid"));
    }

    /// <summary>
    /// The returns section through its buttons: a sale return against the posted sale (stock back, customer owes less),
    /// a purchase return from the last purchase (stock out, supplier owed less), printed, then reversed with a reason.
    /// </summary>
    private async Task ExerciseReturns(SmokeData data)
    {
        var product = (await SD.Get<ProductDataServices>().Get(data.TeaProduct))!;

        var stock0 = await TeaStock(data);
        var customer0 = await Balance(data.CustomerAccount);
        var page = await OpenNew("sale-return");
        ((ComboBox)page.FindName("CmbAccount")).SelectedValue = data.CustomerAccount;
        var source = (ComboBox)page.FindName("CmbSource");
        await Until(() => source.Items.Count > 0, 10_000);
        source.SelectedValue = data.PostedSale;
        await Settle(500);
        Lines(page).Add(new LineVm
        {
            ProductId = data.TeaProduct, ProductName = product.Name, Units = product.Units,
            UnitId = data.TeaUnit, Quantity = "2", Price = "4000", Discount = "0",
        });
        await Settle(200);
        Press((Button)page.FindName("BtnPost"));
        await Until(() => Lines(page).Count == 0, 15_000);
        var saleReturn = await LatestDocument(Utility.DocumentType.SaleReturn);
        var stock1 = await TeaStock(data);
        var customer1 = await Balance(data.CustomerAccount);
        Record("sale-return", Lang.Doc_Post, saleReturn is { Status: Domain.Models.DocumentStatus.Posted } && saleReturn.SourceDocumentId == data.PostedSale
            && stock1 - stock0 == 2 && customer0 - customer1 == 8000,
            $"#{saleReturn?.Number}: stock +{stock1 - stock0}, customer balance {customer0:0} -> {customer1:0}");

        await SD.Main!.OpenDocument(Utility.DocumentType.SaleReturn, saleReturn!.Id);
        page = (PageDocument)SD.Main.CurrentPage!;
        await Until(() => page.IsReady, 10_000);
        var html = await FileAfter("print-*.html", () => Press((Button)page.FindName("BtnPrint")));
        var text = html is null ? "" : File.ReadAllText(html);
        Record("sale-return", Lang.Btn_Print, text.Contains(Lang.Lbl_Customer) && text.Contains("8,000"), html is null ? "no printout" : "customer and 8,000");

        var purchase = await LatestDocument(Utility.DocumentType.Purchase);
        var supplier0 = await Balance(data.SupplierAccount);
        page = await OpenNew("purchase-return");
        ((ComboBox)page.FindName("CmbAccount")).SelectedValue = data.SupplierAccount;
        source = (ComboBox)page.FindName("CmbSource");
        await Until(() => source.Items.Count > 0, 10_000);
        source.SelectedValue = purchase!.Id;
        await Until(() => Lines(page).Count > 0, 10_000);
        var loaded = Lines(page)[0];
        Record("purchase-return", Lang.Lbl_SourceOptional, loaded.MaxQuantity == 20 && loaded.Price == "2,700",
            $"source lines loaded: max {loaded.MaxQuantity}, price {loaded.Price} (after the 10% invoice discount)");
        // The returned quantity is typed in the table's own cell, as the user does it.
        var returnGrid = (DataGrid)page.FindName("LinesGrid");
        var quantityColumn = returnGrid.Columns.First(c => (c.Header as string) == Lang.Doc_Quantity);
        await EditCell(returnGrid, loaded, quantityColumn, e => ((TextBox)e).Text = "5");
        Record("purchase-return", Lang.Doc_Quantity, loaded.Quantity == "5" && !returnGrid.IsReadOnly,
            $"typed in the cell: {loaded.Quantity}");
        await Settle(200);
        Press((Button)page.FindName("BtnPost"));
        await Until(() => Lines(page).Count == 0, 15_000);
        var purchaseReturn = await LatestDocument(Utility.DocumentType.PurchaseReturn);
        var stock2 = await TeaStock(data);
        var supplier1 = await Balance(data.SupplierAccount);
        Record("purchase-return", Lang.Doc_Post, purchaseReturn is { Status: Domain.Models.DocumentStatus.Posted }
            && stock1 - stock2 == 5 && Math.Abs(supplier1 - supplier0) == 13500,
            $"#{purchaseReturn?.Number}: stock -{stock1 - stock2}, supplier balance {supplier0:0} -> {supplier1:0}");

        await SD.Main.OpenDocument(Utility.DocumentType.PurchaseReturn, purchaseReturn!.Id);
        page = (PageDocument)SD.Main.CurrentPage!;
        await Until(() => page.IsReady, 10_000);
        Headless.AnsweredDialog = null;
        Headless.AnswerNextPrompt = "smoke reversal";
        Press((Button)page.FindName("BtnReverse"));
        await Until(() => Headless.AnsweredDialog is not null, 10_000);
        Domain.Models.Document? reversed = null;
        for (var i = 0; i < 30 && reversed?.Status != Domain.Models.DocumentStatus.Reversed; i++)
        {
            await Settle(500);
            reversed = await SD.Get<DocumentService>().Get(purchaseReturn.Id);
        }
        var stock3 = await TeaStock(data);
        var supplier2 = await Balance(data.SupplierAccount);
        Record("purchase-return", Lang.Doc_Reverse, reversed?.Status == Domain.Models.DocumentStatus.Reversed && stock3 == stock1 && supplier2 == supplier0,
            $"status {reversed?.Status}, stock back to {stock3:0}, supplier back to {supplier2:0}");
        Headless.AnswerNextPrompt = null;
    }

    /// <summary>A screen's export bar pressed when its grid has rows (an empty grid has nothing to export, and says so).</summary>
    /// <summary>The cash box balances list the employees' boxes only: an employee box is listed, the main box is not.</summary>
    private async Task CashBoxBalancesScreen()
    {
        var accounts = SD.Get<AccountDataServices>();
        // Before any employee box: the list says so (the main box alone is never listed).
        SD.Main!.OpenPage(SM.Find("cashbox-balances")!);
        var before = (FrameworkElement)SD.Main.CurrentPage!;
        await Settle(800);
        var emptyNote = (FrameworkElement)before.FindName("BoxesEmpty");
        var noBoxes = ((DataGrid)before.FindName("CashBoxesGrid")).Items.Count == 0;
        Record("cashbox-balances", Lang.CashBoxBalances_NoBoxes.Split('.')[0], !noBoxes || emptyNote.IsVisible,
            noBoxes ? $"empty note shown={emptyNote.IsVisible}" : "boxes already listed");
        var tab = SD.Main.Tabs.Items.OfType<TabItem>().First(t => ReferenceEquals(t.Content, before));
        SD.Main.TabCloseForSmoke(tab);
        await Settle(200);
        var employeeBox = (await accounts.Save(new Domain.Models.Account { Name = "صندوق موظف تجريبي", Kind = Utility.AccountKind.CashBox })).Value;
        var main = (await accounts.GetBySystemCode(Domain.Models.SystemAccounts.MainCashBox))!.Id;
        SD.Main!.OpenPage(SM.Find("cashbox-balances")!);
        var grid = (DataGrid)((FrameworkElement)SD.Main.CurrentPage!).FindName("CashBoxesGrid");
        await Until(() => grid.Items.Count > 0, 10_000);
        var shownNote = ((FrameworkElement)((FrameworkElement)SD.Main.CurrentPage!).FindName("BoxesEmpty")).IsVisible;
        var ids = grid.Items.Cast<object>().Select(r => (int)r.GetType().GetProperty("Id")!.GetValue(r)!).ToList();
        Record("cashbox-balances", Lang.Nav_CashBoxBalances, ids.Contains(employeeBox) && !ids.Contains(main) && !shownNote,
            $"{ids.Count} boxes, employee listed={ids.Contains(employeeBox)}, main listed={ids.Contains(main)}");
        await ExportScreen("cashbox-balances", "CashBoxesGrid");
    }

    private async Task ExportScreen(string menu, string gridName, Func<Task>? prepare = null)
    {
        SD.Main!.OpenPage(SM.Find(menu)!);
        var page = (FrameworkElement)SD.Main.CurrentPage!;
        if (prepare is not null) await prepare();
        var grid = (DataGrid)page.FindName(gridName);
        if (!await Until(() => grid.Items.Count > 0, 10_000))
        {
            Record(menu, Lang.Btn_Excel, true, "no rows to export");
            return;
        }
        var bar = Descendants<ExportBar>(page).First(b => b.IsVisible);
        await ExerciseExport(menu, bar, grid, pdf: false);
    }

    /// <summary>
    /// Vouchers and accounts through their buttons: the balance column of the customers, a receipt and a payment
    /// posted (balances checked) and printed, the debt aging report, and the export bars of the account screens.
    /// </summary>
    private async Task ExerciseVouchers(SmokeData data)
    {
        SD.Main!.OpenPage(SM.Find("customers")!);
        var customers = (FrameworkElement)SD.Main.CurrentPage!;
        var list = (DataGrid)customers.FindName("ListGrid");
        await Until(() => list.Items.Count > 0, 10_000);
        var owes = await Balance(data.CustomerAccount);
        var column = list.Columns.OfType<DataGridTextColumn>().FirstOrDefault(c => c.SortMemberPath == "Balance");
        var shown = column?.Binding is System.Windows.Data.Binding { Converter: { } conv } b
            ? conv.Convert(list.Items.Cast<Domain.Models.Account>().First(a => a.Id == data.CustomerAccount).Id, typeof(string), b.ConverterParameter, null) as string
            : null;
        Record("customers", Lang.Col_Owes, shown?.Replace(",", "") == owes.ToString("0"), $"column '{column?.Header}' shows {shown}, books {owes:0}");
        await ExerciseExport("customers", (ExportBar)customers.FindName("ExportBar"), list, pdf: false);

        foreach (var (menu, type, account, amount) in new[]
        {
            ("receipt", Utility.DocumentType.Receipt, data.CustomerAccount, 25_000m),
            ("payment", Utility.DocumentType.Payment, data.SupplierAccount, 15_000m),
        })
        {
            var before = await Balance(account);
            SD.Main.OpenPage(SM.Find(menu)!);
            var page = (PageVoucher)SD.Main.CurrentPage!;
            await Settle(1_000);
            // The screen may still show a posted voucher (the receipt shot opens the seeded one there): start a new one.
            Press(ButtonOf(page, Lang.Btn_New));
            await Settle(500);
            ((ComboBox)page.FindName("CmbAccount")).SelectedValue = account;
            await Settle(500);
            ((TextBox)page.FindName("TxtAmount")).Text = amount.ToString("0");
            var box = (ComboBox)page.FindName("CmbCashBox");
            if (box.SelectedValue is null && box.Items.Count > 0) box.SelectedIndex = 0;
            await Settle(200);
            var count0 = (await SD.Get<EntityDB.ServicesFolder.Posting.DocumentService>().List(type, take: 5000)).Count;
            Press((Button)page.FindName("BtnPost"));
            Press((Button)page.FindName("BtnPost")); // a double click: the second press must do nothing
            Domain.Models.Document? posted = null;
            for (var i = 0; i < 30 && posted?.Status != Domain.Models.DocumentStatus.Posted; i++)
            {
                await Settle(500);
                posted = await LatestDocument(type);
            }
            await Settle(500);
            var after = await Balance(account);
            var added = (await SD.Get<EntityDB.ServicesFolder.Posting.DocumentService>().List(type, take: 5000)).Count - count0;
            Record(menu, Lang.Doc_Post + " x2", posted is { Status: Domain.Models.DocumentStatus.Posted } && posted.Amount == amount
                && Math.Abs(after - before) == amount && added == 1,
                $"#{posted?.Number} {posted?.Amount:0}: balance {before:0} -> {after:0}, documents added {added}");
            // posting brings the screen back to a new voucher: the posted one is opened from the list to print it
            Record(menu, Lang.Btn_New + " (after posting)", ((ComboBox)page.FindName("CmbAccount")).SelectedValue is null
                && ((TextBox)page.FindName("TxtAmount")).Text.Length == 0 && !page.IsDirty, "empty voucher");
            await SD.Main.OpenDocument(type, posted!.Id);
            page = (PageVoucher)SD.Main.CurrentPage!;
            await Until(() => ((Button)page.FindName("BtnPrint")).IsEnabled, 5_000);
            var html = await FileAfter("print-*.html", () => Press((Button)page.FindName("BtnPrint")));
            var text = html is null ? "" : File.ReadAllText(html);
            Record(menu, Lang.Btn_Print, text.Contains(amount.ToString("#,0")), html is null ? "no printout" : "amount shown");
            if (html is not null) await PrintoutPdf(text, $"{menu}-A4");
        }

        await ShowReport("rep-accounts", AlRaedSales.UI.Pages.Reports.ReportKind.DebtAging);
        var report = (FrameworkElement)SD.Main.CurrentPage!;
        var grid = (DataGrid)report.FindName("ResultGrid");
        var aging = grid.Items.Cast<AgingRow>().ToList();
        var customerOwes = Math.Abs(await Balance(data.CustomerAccount));
        Record("rep-accounts", Lang.Enum_ReportKind_DebtAging, aging.Any(r => r.AccountId == data.CustomerAccount && r.Balance == customerOwes)
            && aging.Any(r => r.AccountId == data.SupplierAccount), $"{aging.Count} accounts");
        await ExerciseExport("debt-aging", (ExportBar)report.FindName("ExportBar"), grid);

        await ExportScreen("suppliers", "ListGrid");
        await CashBoxBalancesScreen();
        await ExportScreen("plan-due", "DuesGrid");
        await ExportScreen("users", "ListGrid");
        await ExportScreen("rates", "ListGrid");
    }

    /// <summary>
    /// Every report of every report menu: shown (with an account or a product where it needs one), printed and
    /// exported to Excel; the first report of each menu also to PDF. A report without rows here is listed as such.
    /// </summary>
    private async Task ExerciseReports(SmokeData data)
    {
        foreach (var menu in new[] { "rep-lists", "rep-sales", "rep-profit", "rep-stock", "rep-accounts", "rep-installments", "audit" })
        {
            SD.Main!.OpenPage(SM.Find(menu)!);
            var page = (AlRaedSales.UI.Pages.Reports.PageReports)SD.Main.CurrentPage!;
            var reports = (ComboBox)page.FindName("CmbReport");
            await Until(() => page.IsLoaded && ((ComboBox)page.FindName("CmbWarehouse")).ItemsSource is not null, 10_000);
            var kinds = reports.Items.Cast<Choice<AlRaedSales.UI.Pages.Reports.ReportKind>>().ToList();
            var first = true;
            foreach (var kind in kinds)
            {
                reports.SelectedValue = kind.Value;
                if (kind.Value is AlRaedSales.UI.Pages.Reports.ReportKind.Statement)
                    ((ComboBox)page.FindName("CmbAccount")).SelectedValue = data.CustomerAccount;
                if (kind.Value is AlRaedSales.UI.Pages.Reports.ReportKind.ItemMovement)
                    ((ComboBox)page.FindName("CmbProduct")).SelectedValue = data.TeaProduct;
                if (kind.Value is AlRaedSales.UI.Pages.Reports.ReportKind.Statement)
                    Press((Button)page.FindName("BtnStatementAll"));
                else
                    await page.ShowReport(kind.Value);
                var grid = (DataGrid)page.FindName("ResultGrid");
                await Until(() => grid.Items.Count > 0, 5_000);
                var screen = $"{menu}/{kind.Text}";
                if (grid.Items.Count == 0)
                {
                    Record(screen, Lang.Btn_Excel, true, "no rows here");
                    continue;
                }
                var bar = (ExportBar)page.FindName("ExportBar");
                var html = await FileAfter("print-*.html", () => Press(bar.PrintButton));
                Record(screen, Lang.Btn_Print, html is not null && File.ReadAllText(html).Contains(kind.Text), html is null ? "no printout" : "");
                var xlsx = await FileAfter("*.xlsx", () => Press(bar.ExcelButton));
                var rows = 0;
                if (xlsx is not null)
                {
                    using var wb = new XLWorkbook(xlsx);
                    rows = wb.Worksheets.First().RowsUsed().Count();
                }
                Record(screen, Lang.Btn_Excel, xlsx is not null && rows > grid.Items.Count, $"{grid.Items.Count} rows, {rows} sheet rows");
                if (!first) continue;
                first = false;
                var pdf = await FileAfter("*.pdf", () => Press(bar.PdfButton), 120_000);
                await Until(() => bar.PdfButton.IsEnabled, 30_000);
                Record(screen, Lang.Btn_Pdf, pdf is not null, pdf is null ? "no file" : Path.GetFileName(pdf));
            }
        }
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
