using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using AlRaedSales.Controls;
using AlRaedSales.UI.Pages.Documents;
using AlRaedSales.UI.Pages.Reports;
using AlRaedSales.Utils;
using AlRaedSales.Themes;
using Domain.Models;
using EntityDB.ServicesFolder.MasterFolder;
using EntityDB.ServicesFolder.Posting;
using Utility;
using Utility.Properties.Langs;

namespace AlRaedSales.UiSmoke;

/// <summary>
/// Work scenarios through the real screens, each as a user would do it from start to end, with the result checked
/// where the user would look for it (another screen, the printout, the books). Each step is one row of workflows.csv.
/// </summary>
internal sealed partial class Child
{
    private readonly List<(string Flow, string Step, bool Ok, string Note)> _flows = [];

    private void Step(string flow, string step, bool ok, string note = "")
    {
        _flows.Add((flow, step, ok, note));
        if (!ok) Fail("workflow", $"{flow} / {step}: {note}");
    }

    private void WriteWorkflowTable()
    {
        var lines = new List<string> { "flow,step,ok,note" };
        lines.AddRange(_flows.Select(f => $"\"{f.Flow}\",\"{f.Step}\",{(f.Ok ? "yes" : "NO")},\"{f.Note.Replace("\"", "'")}\""));
        File.WriteAllLines(Path.Combine(outDir, "workflows.csv"), lines, new System.Text.UTF8Encoding(true));
    }

    private async Task ExerciseWorkflows(SmokeData data)
    {
        await CalendarFlow();
        await WalkInSaleFlow(data);
        await RegisteredCustomerAddressFlow(data);
        await SettledCustomerReceiptFlow(data);
        foreach (var menu in new[] { "sale", "purchase", "sale-return" }) await LineDiscountFlow(data, menu);
        await CashierFlow();
        await CashierTilesFlow(data);
        await TypingFlow(data);
        await PaidAndContactFlow(data);
        await ShiftCloseFlow();
        await SettingsAdditionsFlow();
        await ProductStatementFlow(data);
        await PeriodProfitFlow();
        await DraftRecoveryFlow(data);
        await HomeFiguresFlow();
        await LastPriceFlow(data);
        await ReportsHeaderFlow();
        await ReportsFlow();
        await InstallmentsFormFlow();
        await PackagingNamesFlow();
    }

    /// <summary>The cashier's quick sale: one header row (customer, warehouse, number) and the amount to take in large type.</summary>
    private async Task CashierFlow()
    {
        const string flow = "قائمة الكاشير المبسطة";
        var page = await OpenNew("cashier");
        await Settle(300);
        string[] hidden = ["FAddress", "FPhone", "FCurrency", "FLevel", "FDate", "FNotes"];
        var shown = hidden.Where(n => page.FindName(n) is FrameworkElement { IsVisible: true }).ToList();
        var kept = new[] { "FAccount", "FWarehouse", "FNumber" }.All(n => page.FindName(n) is FrameworkElement { IsVisible: true });
        Step(flow, "صف واحد: الزبون والمخزن والرقم", kept && shown.Count == 0, shown.Count == 0 ? "only the three" : "also " + string.Join(", ", shown));
        var net = (TextBlock)page.FindName("TxtNet");
        var display = (double)Application.Current.FindResource("Size.Display");
        Step(flow, "المبلغ المطلوب بخط كبير", net.FontSize == display, $"{net.FontSize}");
        Shot(SD.Main!, "light/workflow-cashier");
    }

    /// <summary>
    /// The cashier's tiles: a click adds the product and a second click one more; the search and the groups narrow the tiles;
    /// what the customer hands over gives the change; "hold" keeps the invoice as a draft and clears the screen, and
    /// "held and previous" shows it. The held draft is deleted at the end.
    /// </summary>
    private async Task CashierTilesFlow(SmokeData data)
    {
        const string flow = "الكاشير: المواد والتعليق والباقي";
        var page = await OpenNew("cashier");
        if (Lines(page).Count > 0) { Discard(page); Press(ButtonOf(page, Lang.Btn_New)); }
        var tiles = (ItemsControl)page.FindName("CatalogTiles");
        await Until(() => tiles.Items.Count > 0, 10_000);
        await Settle(300);
        Step(flow, "مربعات المواد", tiles.Items.Count > 0 && ((FrameworkElement)page.FindName("CatalogPanel")).IsVisible, $"{tiles.Items.Count} tiles");
        Shot(SD.Main!, "light/workflow-cashier-tiles");

        Button TeaTile() => tiles.Items.OfType<Button>().First(b => b.Tag is CatalogItem { Id: var id } && id == data.TeaProduct);
        var tea = (CatalogItem)TeaTile().Tag;
        Press(TeaTile());
        await Until(() => Lines(page).Count == 1, 5_000);
        Press(TeaTile());
        await Settle(300);
        var lines = Lines(page);
        Step(flow, "النقر يضيف والنقر الثاني يزيد العدد", lines.Count == 1 && lines[0].Quantity == "2" && lines[0].ProductId == data.TeaProduct,
            $"{lines.Count} line(s), quantity {lines.FirstOrDefault()?.Quantity}");
        var post = (Button)page.FindName("BtnPost");
        Step(flow, "زر الاستلام يعرض المبلغ", post.Content is string caption && caption.Contains(((TextBlock)page.FindName("TxtNet")).Text),
            post.Content?.ToString() ?? "");

        var find = (TextBox)page.FindName("TxtCatalogFind");
        find.Text = tea.Name;
        await Settle(200);
        var found = tiles.Items.OfType<Button>().Select(b => ((CatalogItem)b.Tag).Name).ToList();
        Step(flow, "البحث يضيّق المربعات", found.Count >= 1 && found.All(n => n.Contains(tea.Name)), $"{found.Count} for '{tea.Name}'");
        find.Text = "";
        await Settle(200);
        var chips = Descendants<RadioButton>((Panel)page.FindName("CatalogGroups")).ToList();
        var chip = chips.FirstOrDefault(c => c.Tag is int g && g == tea.GroupId);
        if (chip is not null)
        {
            chip.IsChecked = true;
            await Settle(200);
            var inGroup = tiles.Items.OfType<Button>().All(b => ((CatalogItem)b.Tag).GroupId == tea.GroupId);
            Step(flow, "المجموعة تعرض موادها فقط", inGroup && tiles.Items.Count > 0, $"{chips.Count} chips, {tiles.Items.Count} tiles");
            chips[0].IsChecked = true;
            await Settle(200);
        }
        else Step(flow, "المجموعة تعرض موادها فقط", tea.GroupId is null, "the product has no group");

        var net = lines.Sum(l => l.Gross);
        ((TextBox)page.FindName("TxtTendered")).Text = Utility.AppCulture.FormatInput(net + 1000);
        await Settle(200);
        var change = (TextBlock)page.FindName("TxtChange");
        Step(flow, "الباقي للزبون", change.Text.Replace(",", "").StartsWith("1000"), $"net {net}, change {change.Text}");

        Press((Button)page.FindName("BtnSave"));
        await Until(() => Lines(page).Count == 0, 10_000);
        var held = await LatestDocument(DocumentType.Sale);
        Step(flow, "تعليق القائمة يحفظها مسودة ويفرغ الشاشة", held is { Status: DocumentStatus.Draft } && Lines(page).Count == 0
            && ((TextBox)page.FindName("TxtTendered")).Text.Length == 0, $"draft {held?.Id}");
        Press((Button)page.FindName("BtnToggleHelper"));
        await Settle(800);
        var list = (ListBox)page.FindName("LstDocs");
        await Until(() => list.Items.Count > 0, 5_000);
        Step(flow, "المعلقة تظهر بدل المواد", ((FrameworkElement)page.FindName("HelperPanel")).IsVisible
            && !((FrameworkElement)page.FindName("CatalogPanel")).IsVisible && list.Items.Count > 0, $"{list.Items.Count} held");
        Shot(SD.Main!, "light/workflow-cashier-held");
        Press((Button)page.FindName("BtnToggleHelper"));
        await Settle(200);
        if (held is not null) await SD.Get<DocumentService>().DeleteDraft(held.Id);
    }

    /// <summary>
    /// Typing as a keyboard does (the text goes through the input system, so a read-only or disabled box, or one that
    /// rejects what it gets, keeps its text) into every visible box of the sale (cash and named customer), the purchase
    /// and the purchase return. Only the paid box of a cash customer may refuse: that customer pays the whole amount.
    /// Nothing is saved.
    /// </summary>
    private async Task TypingFlow(SmokeData data)
    {
        foreach (var (menu, account, title) in new (string, int?, string)[]
                 {
                     ("sale", null, "بيع لزبون نقدي"), ("sale", data.CustomerAccount, "بيع لزبون مسجل"),
                     ("purchase", data.SupplierAccount, "شراء"), ("purchase-return", data.SupplierAccount, "إرجاع شراء"),
                 })
        {
            var flow = "الكتابة في الحقول: " + title;
            var page = await OpenNew(menu);
            if (Lines(page).Count > 0) { Discard(page); Press(ButtonOf(page, Lang.Btn_New)); await Until(() => Lines(page).Count == 0, 5_000); }
            if (account is int id)
            {
                ((ComboBox)page.FindName("CmbAccount")).SelectedValue = id;
                await Settle(400);
            }
            var refused = new List<string>();
            // The customer search is tried on its own flows (typing a name there sells to the cash customer under it);
            // the number and the line amount are worked out, not typed.
            string[] shownOnly = ["TxtNumberValue", "TxtEntryTotal"];
            var boxes = Descendants<TextBox>(page).Where(b => b.IsVisible && !Ancestor<DataGrid>(b) && !Ancestor<AccountPicker>(b)
                && b.Name != "PART_EditableTextBox" && !shownOnly.Contains(b.Name)).ToList();
            foreach (var box in boxes)
            {
                var name = FieldName(box);
                var before = box.Text;
                box.Focus();
                Keyboard.Focus(box);
                await Settle(30);
                box.SelectAll();
                foreach (var ch in "25")
                    TextCompositionManager.StartComposition(new TextComposition(InputManager.Current, box, ch.ToString()));
                await Settle(60);
                var took = box.Text.Contains("25");
                if (!took) refused.Add($"{name} ('{before}' -> '{box.Text}', readonly {box.IsReadOnly}, enabled {box.IsEnabled})");
                // Back as it was, so the next box starts from the same screen.
                box.SelectAll();
                box.Text = before;
            }
            Step(flow, "كل الحقول تقبل الكتابة", refused.Count == 0,
                refused.Count == 0 ? $"{boxes.Count} boxes" : string.Join(" | ", refused));
            Discard(page);
            Press(ButtonOf(page, Lang.Btn_New));
            await Settle(200);
        }
    }

    /// <summary>
    /// The cash customer's paid amount is typed: less than the net is refused on receiving, more posts the net and says
    /// the change. A purchase keeps the phone and address typed on it. The purchase draft is deleted at the end.
    /// </summary>
    private async Task PaidAndContactFlow(SmokeData data)
    {
        const string flow = "الواصل للزبون النقدي وهاتف الشراء";
        var product = (await SD.Get<ProductDataServices>().Get(data.TeaProduct))!;
        var page = await FreshSale();
        Lines(page).Add(TeaLine(data, product, "1"));
        await Settle(300);
        CashBoxOf((ComboBox)page.FindName("CmbCashBox"));
        var paid = (TextBox)page.FindName("TxtPaid");
        Step(flow, "الواصل يملأ نفسه بالصافي", Utility.AppCulture.TryParseInput(paid.Text, out var auto) && auto == 4000, paid.Text);
        paid.Text = "3000";
        await Settle(200);
        var before = await LatestDocument(DocumentType.Sale);
        var refused = await Notices(async () => { Press((Button)page.FindName("BtnPost")); await Settle(800); });
        var after = await LatestDocument(DocumentType.Sale);
        Step(flow, "الأقل من المبلغ يُرفض برسالة", refused.Any(n => n.StartsWith(Lang.Err_CashCustomerPaysLess.Split('.')[0]))
            && after?.Id == before?.Id && Lines(page).Count == 1, string.Join(" | ", refused));
        paid.Text = "5000";
        await Settle(200);
        var told = await Notices(async () => { Press((Button)page.FindName("BtnPost")); await Until(() => Lines(page).Count == 0, 15_000); });
        var posted = await LatestDocument(DocumentType.Sale);
        var change = string.Format(Lang.Msg_ChangeDue, Utility.AppCulture.FormatMoney(1000, Utility.Currency.IQD));
        Step(flow, "الأكثر يُعتمد بالصافي ويذكر الباقي", posted is { Status: DocumentStatus.Posted, Paid: 4000 } && told.Any(n => n.Contains(change)),
            $"#{posted?.Number} paid {posted?.Paid}; {string.Join(" | ", told)}");

        var purchase = await OpenNew("purchase");
        if (Lines(purchase).Count > 0) { Discard(purchase); Press(ButtonOf(purchase, Lang.Btn_New)); await Until(() => Lines(purchase).Count == 0, 5_000); }
        ((ComboBox)purchase.FindName("CmbAccount")).SelectedValue = data.SupplierAccount;
        await Settle(400);
        Lines(purchase).Add(TeaLine(data, product, "1", "3000"));
        ((TextBox)purchase.FindName("TxtCustomerPhone")).Text = "07700000009";
        ((TextBox)purchase.FindName("TxtCustomerAddress")).Text = "Basra";
        await Settle(200);
        Press((Button)purchase.FindName("BtnSave"));
        await Until(() => Lines(purchase).Count == 0, 10_000);
        var draft = await LatestDocument(DocumentType.Purchase);
        Step(flow, "هاتف الشراء وعنوانه يُحفظان", draft is { Status: DocumentStatus.Draft, CustomerPhone: "07700000009", CustomerAddress: "Basra" },
            $"draft {draft?.Id}: {draft?.CustomerPhone} {draft?.CustomerAddress}");
        if (draft is { Status: DocumentStatus.Draft }) await SD.Get<DocumentService>().DeleteDraft(draft.Id);
    }

    /// <summary>
    /// The cashier's keys and the shift's close: the key strip shows, F8 and F3 move to their boxes, and the close window
    /// shows what the box should hold; a count 500 short shows the difference in red, is saved (the books unchanged),
    /// is saved as a PDF, and appears in the report of counts.
    /// </summary>
    private async Task ShiftCloseFlow()
    {
        const string flow = "إغلاق الوردية واختصارات الكاشير";
        var page = await OpenNew("cashier");
        await Settle(300);
        var keys = (FrameworkElement)page.FindName("CashierKeys");
        var close = (Button)page.FindName("BtnShiftClose");
        Step(flow, "أيقونة الاختصارات وزر إغلاق الوردية", keys.IsVisible && Equals(keys.ToolTip, Lang.Cashier_Keys) && close.IsVisible,
            keys.ToolTip?.ToString() ?? "");

        void Key(Key key)
        {
            var source = PresentationSource.FromVisual(page);
            if (source is null) return;
            page.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
        }
        var tendered = (TextBox)page.FindName("TxtTendered");
        var find = (TextBox)page.FindName("TxtCatalogFind");
        Key(System.Windows.Input.Key.F8);
        await Settle(200);
        var onTendered = tendered.IsKeyboardFocusWithin;
        Key(System.Windows.Input.Key.F3);
        await Settle(200);
        Step(flow, "F8 للمستلم وF3 لبحث المربعات", onTendered && find.IsKeyboardFocusWithin, $"F8 {onTendered}, F3 {find.IsKeyboardFocusWithin}");
        Key(System.Windows.Input.Key.F2);
        await Settle(200);
        var picker = (FrameworkElement)page.FindName("ProductPicker");
        Step(flow, "F2 لبحث المادة", picker.IsKeyboardFocusWithin, picker.IsKeyboardFocusWithin.ToString());
        Key(System.Windows.Input.Key.F6);
        await Settle(800);
        var helperShown = ((FrameworkElement)page.FindName("HelperPanel")).IsVisible && !((FrameworkElement)page.FindName("CatalogPanel")).IsVisible;
        Key(System.Windows.Input.Key.F6);
        await Settle(300);
        Step(flow, "F6 يبدّل بين المعلقة والمواد", helperShown && ((FrameworkElement)page.FindName("CatalogPanel")).IsVisible, $"held list shown {helperShown}");
        var tiles = (ItemsControl)page.FindName("CatalogTiles");
        await Until(() => tiles.Items.Count > 0, 10_000);
        if (tiles.Items.OfType<Button>().FirstOrDefault(b => b.IsEnabled) is { } tile)
        {
            Press(tile);
            await Until(() => Lines(page).Count == 1, 5_000);
            Key(System.Windows.Input.Key.F4);
            await Until(() => Lines(page).Count == 0, 10_000);
            var held = await LatestDocument(DocumentType.Sale);
            Step(flow, "F4 يعلّق القائمة", held is { Status: DocumentStatus.Draft } && Lines(page).Count == 0, $"draft {held?.Id}");
            if (held is { Status: DocumentStatus.Draft }) await SD.Get<DocumentService>().DeleteDraft(held.Id);
        }
        else Step(flow, "F4 يعلّق القائمة", false, "no tile to add");

        var svc = SD.Get<CashCountService>();
        var today = DateOnly.FromDateTime(DateTime.Today);
        var countsBefore = (await svc.Counts(today, today)).Count;
        string? pdf = null;
        var checks = new List<(string Step, bool Ok, string Note)>();
        _ = System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(async () =>
        {
            ShiftCloseWindow? w = null;
            try
            {
                if (!await Until(() => Application.Current.Windows.OfType<ShiftCloseWindow>().Any(x => x.IsLoaded), 10_000)) return;
                w = Application.Current.Windows.OfType<ShiftCloseWindow>().First();
                var expectedText = (TextBlock)w.FindName("TxtExpected");
                await Until(() => expectedText.Text.Length > 0, 10_000);
                var shown = AppCulture.TryParseInput(expectedText.Text.Split(' ')[0], out var expected);
                checks.Add(("المفروض في الصندوق", shown, expectedText.Text));
                ((TextBox)w.FindName("TxtCountedIqd")).Text = AppCulture.FormatInput(expected - 500);
                await Settle(200);
                var diff = (TextBlock)w.FindName("TxtDifference");
                checks.Add(("الفرق نقص بالأحمر", diff.Text.StartsWith("-500") && diff.Foreground == Application.Current.FindResource("Danger"),
                    diff.Text));
                Shot(w, "light/workflow-shift-close");
                ThemeManager.Apply(PrimaryShades.DefaultHex, Utility.ThemeMode.Dark); // never saved
                await Settle(400);
                Shot(w, "dark/workflow-shift-close");
                ThemeManager.Apply(PrimaryShades.DefaultHex, Utility.ThemeMode.Light);
                await Settle(400);
                Press((Button)w.FindName("BtnSave"));
                await Settle(1_000);
                pdf = await FileAfter("*.pdf", () => Press((Button)w.FindName("BtnPdf")));
            }
            finally { w?.Close(); }
        });
        Press(close);
        await Settle(300);
        foreach (var (step, ok, note) in checks) Step(flow, step, ok, note);
        var counts = await svc.Counts(today, today);
        Step(flow, "الجرد يُحفظ بفرقه", counts.Count == countsBefore + 1 && counts[0].DifferenceIqd == -500,
            $"{counts.Count} counts, difference {counts.FirstOrDefault()?.DifferenceIqd}");
        Step(flow, "ملخص الوردية PDF", pdf is not null, pdf is null ? "no file" : Path.GetFileName(pdf));

        SD.Main!.OpenPage(SM.Find("rep-accounts")!);
        await Until(() => SD.Main.CurrentPage is PageReports { IsLoaded: true }, 10_000);
        var reports = (PageReports)SD.Main.CurrentPage!;
        await reports.ShowReport(ReportKind.CashCounts, DateTime.Today, DateTime.Today);
        var grid = (DataGrid)reports.FindName("ResultGrid");
        await Until(() => grid.Items.Count > 0, 10_000);
        var headers = grid.Columns.Where(c => c.Visibility == Visibility.Visible).Select(c => c.Header?.ToString() ?? "").ToList();
        Step(flow, "تقرير جرد الصناديق", grid.Items.Count == counts.Count && headers.Contains(Lang.Col_DifferenceIqd),
            $"{grid.Items.Count} rows; {string.Join(" | ", headers)}");
        Shot(SD.Main!, "light/workflow-cash-counts");
    }

    /// <summary>
    /// The product statement from the products page: the chosen product opens in the stock reports with its figures above
    /// its movements (each with its party), and its PDF carries the figures.
    /// </summary>
    private async Task ProductStatementFlow(SmokeData data)
    {
        const string flow = "كشف المادة وسجل حركتها";
        SD.Main!.OpenPage(SM.Find("products")!);
        await Until(() => SD.Main.CurrentPage is FrameworkElement { IsLoaded: true }, 10_000);
        var products = (FrameworkElement)SD.Main.CurrentPage!;
        var list = (DataGrid)products.FindName("ListGrid");
        await Until(() => list.Items.Count > 0, 10_000);
        list.SelectedItem = list.Items.Cast<object>().FirstOrDefault(r => r.GetType().GetProperty("Id")?.GetValue(r) is int id && id == data.TeaProduct);
        await Settle(300);
        Press((Button)products.FindName("BtnStatement"));
        await Until(() => SD.Main.CurrentPage is PageReports { IsLoaded: true }, 10_000);
        var page = (PageReports)SD.Main.CurrentPage!;
        var header = (FrameworkElement)page.FindName("ProductHeader");
        var grid = (DataGrid)page.FindName("ResultGrid");
        await Until(() => header.IsVisible && grid.Items.Count > 1, 15_000);
        await Settle(300);
        var cards = ((ItemsControl)page.FindName("ProductCards")).Items.Cast<ReportFigure>().ToList();
        var name = ((TextBlock)page.FindName("TxtProductName")).Text;
        Step(flow, "يفتح من بطاقة المادة بأرقامها", header.IsVisible && cards.Count >= 6 && name.Length > 0,
            $"{name}: {string.Join(" | ", cards.Select(c => c.Label + " " + c.Value))}");
        var movements = grid.Items.Cast<MovementRow>().ToList();
        var party = grid.Columns.Any(c => Equals(c.Header, Lang.Col_Party) && c.Visibility == Visibility.Visible);
        Step(flow, "كل حركة بطرفها", party && movements.Skip(1).Any(m => !string.IsNullOrEmpty(m.Party)), $"{movements.Count} rows");
        var totals = ((TextBlock)page.FindName("TxtTotals")).Text;
        Step(flow, "المجموع رصيد آخر الفترة", totals.StartsWith(Lang.Rep_ClosingBalance)
            && totals.Contains(AppCulture.FormatQuantity(movements[^1].Balance)), totals);
        Shot(SD.Main!, "light/workflow-product-statement");
        // The figures sit in one compact band and fold away, giving the movements their room back.
        var figures = (ItemsControl)page.FindName("ProductCards");
        var movementsGrid = (DataGrid)page.FindName("ResultGrid");
        var bandHeight = ((FrameworkElement)page.FindName("ProductHeader")).ActualHeight;
        var gridBefore = movementsGrid.ActualHeight;
        Press((Button)page.FindName("BtnProductFigures"));
        await Settle(300);
        var folded = !figures.IsVisible && movementsGrid.ActualHeight > gridBefore;
        var gridFolded = movementsGrid.ActualHeight;
        Press((Button)page.FindName("BtnProductFigures"));
        await Settle(300);
        Step(flow, "الأرقام تُطوى وتُفتح", folded && figures.IsVisible,
            $"band {bandHeight:0}px, movements {gridBefore:0}px -> {gridFolded:0}px folded");
        var bar = (ExportBar)page.FindName("ExportBar");
        var pdf = await FileAfter("*.pdf", () => Press(bar.PdfButton), 120_000);
        await Until(() => bar.PdfButton.IsEnabled, 30_000);
        Step(flow, "PDF كشف المادة", pdf is not null, pdf is null ? "no file" : Path.GetFileName(pdf));
    }

    /// <summary>Profit and costs by month and by year: the columns, a row for this month, and its PDF.</summary>
    private async Task PeriodProfitFlow()
    {
        const string flow = "الأرباح والتكاليف حسب الشهر والسنة";
        SD.Main!.OpenPage(SM.Find("rep-profit")!);
        await Until(() => SD.Main.CurrentPage is PageReports { IsLoaded: true }, 10_000);
        var page = (PageReports)SD.Main.CurrentPage!;
        await page.ShowReport(ReportKind.PeriodProfit, new DateTime(DateTime.Today.Year, 1, 1), DateTime.Today);
        var grid = (DataGrid)page.FindName("ResultGrid");
        await Until(() => grid.Items.Count > 0, 10_000);
        await Settle(300);
        var headers = grid.Columns.Where(c => c.Visibility == Visibility.Visible).Select(c => c.Header?.ToString() ?? "").ToList();
        var month = DateTime.Today.ToString("yyyy/MM", System.Globalization.CultureInfo.InvariantCulture);
        Step(flow, "شهري: المبيعات والكلفة والمصاريف وصافي الربح",
            headers.Contains(EnumText.For(PeriodBy.Month)) && headers.Contains(Lang.Col_Expenses) && headers.Contains(Lang.Col_NetProfit)
            && grid.Items.Cast<PeriodProfitRow>().Any(r => r.Key == month), string.Join(" | ", headers));
        Shot(SD.Main!, "light/workflow-period-profit");
        ((ComboBox)page.FindName("CmbBy")).SelectedValue = PeriodBy.Year;
        Press((Button)page.FindName("BtnRefresh"));
        await Until(() => grid.Items.Cast<object>().FirstOrDefault() is PeriodProfitRow { Key.Length: 4 }, 10_000);
        var year = grid.Items.Cast<PeriodProfitRow>().ToList();
        Step(flow, "سنوي", year.Count == 1 && year[0].Key == DateTime.Today.Year.ToString(System.Globalization.CultureInfo.InvariantCulture)
            && grid.Columns.Any(c => Equals(c.Header, EnumText.For(PeriodBy.Year))), $"{year.Count} rows, net {year.FirstOrDefault()?.NetProfit}");
        var bar = (ExportBar)page.FindName("ExportBar");
        var pdf = await FileAfter("*.pdf", () => Press(bar.PdfButton), 120_000);
        await Until(() => bar.PdfButton.IsEnabled, 30_000);
        Step(flow, "PDF الأرباح والتكاليف", pdf is not null, pdf is null ? "no file" : Path.GetFileName(pdf));
    }

    /// <summary>The settings' additions are there: the credit limit's choice, the backup folder and the number of copies kept.</summary>
    private async Task SettingsAdditionsFlow()
    {
        const string flow = "الإعدادات: حد الدين والنسخ التلقائي";
        SD.Main!.OpenPage(SM.Find("settings")!);
        await Until(() => SD.Main.CurrentPage is FrameworkElement { IsLoaded: true }, 10_000);
        var page = (FrameworkElement)SD.Main.CurrentPage!;
        await Settle(800);
        var refuse = (CheckBox)page.FindName("ChkRefuseCredit");
        Step(flow, "خيار رفض البيع فوق الحد", refuse.IsVisible && refuse.IsChecked == false, $"{refuse.IsVisible} {refuse.IsChecked}");
        var keep = (ComboBox)page.FindName("CmbAutoBackupKeep");
        var folder = (TextBox)page.FindName("TxtAutoBackupFolder");
        Step(flow, "مجلد النسخ وعددها", keep.IsVisible && keep.Items.Count == 4 && keep.SelectedValue is 7 && folder.IsVisible,
            $"{keep.Items.Count} choices, {keep.SelectedValue}");
        refuse.BringIntoView();
        await Settle(300);
        Shot(SD.Main!, "light/workflow-settings-additions");
    }

    private static string FieldName(TextBox box)
    {
        if (box.Name.Length > 0) return box.Name;
        for (DependencyObject? p = box; p is not null; p = VisualTreeHelper.GetParent(p))
            if (p is FrameworkElement { Name.Length: > 0 } named) return named.Name + "/" + box.GetType().Name;
        return "?";
    }

    /// <summary>Each home figure opens what it adds up: the day's sales open the invoices of today.</summary>
    private async Task HomeFiguresFlow()
    {
        const string flow = "أرقام الشاشة الرئيسية";
        SD.Main!.OpenPage(SM.Home);
        var home = (UI.Pages.General.PageHome)SD.Main.CurrentPage!;
        await Until(() => home.IsLoaded, 10_000);
        await home.Refresh();
        var kpis = (Panel)home.FindName("Kpis");
        await Until(() => kpis.IsVisible && kpis.Children.Count >= 5, 10_000);
        var cards = kpis.Children.OfType<Button>().ToList();
        Step(flow, "البطاقات قابلة للضغط", cards.Count == kpis.Children.Count && cards.Count > 0, $"{cards.Count} of {kpis.Children.Count}");
        if (cards.Count == 0) return;
        Press(cards[0]);
        await Until(() => SD.Main.CurrentPage is PageReports, 10_000);
        var page = SD.Main.CurrentPage as PageReports;
        var grid = page?.FindName("ResultGrid") as DataGrid;
        await Until(() => grid?.ItemsSource is not null, 10_000);
        var from = (page?.FindName("DpFrom") as DatePicker)?.SelectedDate;
        var rows = grid?.Items.OfType<DocReportRow>().ToList() ?? [];
        Step(flow, "مبيعات اليوم تفتح قوائم اليوم", page is not null && from == DateTime.Today
            && ((ComboBox)page.FindName("CmbReport")).SelectedValue is ReportKind.Sales && rows.All(r => r.Date == DateOnly.FromDateTime(DateTime.Today)),
            $"page {SD.Main.CurrentPage?.GetType().Name}, from {from:yyyy/MM/dd}, {rows.Count} rows");
    }

    /// <summary>
    /// A registered customer's last price shows under the entry row once a product is chosen, and the button puts it in
    /// the price and discount; on a purchase, the supplier's.
    /// </summary>
    private async Task LastPriceFlow(SmokeData data)
    {
        foreach (var (menu, account, type) in new[] { ("sale", data.CustomerAccount, DocumentType.Sale), ("purchase", data.SupplierAccount, DocumentType.Purchase) })
        {
            var flow = "آخر سعر: " + menu;
            var page = await OpenNew(menu);
            if (Lines(page).Count > 0 || ((DataGrid)page.FindName("LinesGrid")).IsReadOnly)
            {
                Discard(page);
                Press(ButtonOf(page, Lang.Btn_New));
                await Until(() => page.IsReady && Lines(page).Count == 0, 10_000);
            }
            var expected = await SD.Get<DocumentService>().LastPrice(account, data.TeaProduct, data.TeaUnit, type);
            ((ComboBox)page.FindName("CmbAccount")).SelectedValue = account;
            var tea = (await SD.Get<ProductDataServices>().Get(data.TeaProduct))!;
            await ChooseByKeyboard(page, tea.Name);
            var bar = (FrameworkElement)page.FindName("LastPriceBar");
            await Until(() => bar.IsVisible == expected is not null, 5_000);
            var text = ((TextBlock)page.FindName("TxtLastPrice")).Text;
            Step(flow, "يظهر تحت سطر الإدخال", expected is not null && bar.IsVisible && text.Contains(AppCulture.FormatMoney(expected.Price, expected.Currency)),
                expected is null ? "no earlier invoice in the smoke data" : text);
            if (expected is null) { Discard(page); continue; }
            Shot(SD.Main!, $"light/workflow-last-price-{menu}");
            ((TextBox)page.FindName("TxtEntryPrice")).Text = "1";
            Press((Button)page.FindName("BtnUseLastPrice"));
            await Settle(100);
            var price = ((TextBox)page.FindName("TxtEntryPrice")).Text;
            var discount = ((TextBox)page.FindName("TxtEntryDiscount")).Text;
            Step(flow, "زر «استخدم هذا السعر» يضعه", price == AppCulture.FormatInput(expected.Price) && discount == AppCulture.FormatInput(expected.UnitDiscount),
                $"price {price}, discount {discount}");
            ResetEntryRow(page);
            Discard(page);
        }
    }

    /// <summary>A report not run yet shows its hint, without an empty header bar above it.</summary>
    private async Task ReportsHeaderFlow()
    {
        const string flow = "التقارير قبل التحديث";
        SD.Main!.OpenPage(SM.Find("rep-sales")!);
        await Until(() => SD.Main.CurrentPage is PageReports { IsLoaded: true }, 10_000);
        await Settle(300);
        // The tab may still show a report run earlier: another report chosen starts over, not run yet.
        var choice = (ComboBox)((FrameworkElement)SD.Main.CurrentPage!).FindName("CmbReport");
        choice.SelectedIndex = choice.SelectedIndex == 0 ? 1 : 0;
        await Settle(200);
        var grid = (DataGrid)((FrameworkElement)SD.Main.CurrentPage!).FindName("ResultGrid");
        Step(flow, "بلا شريط عناوين فارغ", grid.HeadersVisibility == DataGridHeadersVisibility.None, grid.HeadersVisibility.ToString());
    }

    /// <summary>
    /// The sales list: "this month" sets the dates and runs it; detailed, each invoice's lines sit under one heading
    /// (the invoice's own columns hidden in the table but kept in the export); a row opens its invoice.
    /// </summary>
    private async Task ReportsFlow()
    {
        const string flow = "التقارير: الفترات والتجميع والفتح";
        SD.Main!.OpenPage(SM.Find("rep-lists")!);
        await Until(() => SD.Main.CurrentPage is PageReports { IsLoaded: true }, 10_000);
        var page = (PageReports)SD.Main.CurrentPage!;
        ((ComboBox)page.FindName("CmbReport")).SelectedValue = ReportKind.Sales;
        ((CheckBox)page.FindName("ChkDetailed")).IsChecked = false;
        await Settle(300);
        var grid = (DataGrid)page.FindName("ResultGrid");
        var month = Descendants<Button>((Panel)page.FindName("FPeriods")).First(b => (string?)b.Tag == "month");
        Press(month);
        await Until(() => grid.Items.Count > 0, 10_000);
        var today = DateTime.Today;
        var from = ((DatePicker)page.FindName("DpFrom")).SelectedDate;
        Step(flow, "هذا الشهر", from == new DateTime(today.Year, today.Month, 1) && grid.Items.Count > 0, $"{from:yyyy/MM/dd}, {grid.Items.Count} rows");
        var hint = (TextBlock)page.FindName("TxtOpenHint");
        Step(flow, "تلميح الفتح ظاهر", hint.IsVisible, hint.Visibility.ToString());

        ((CheckBox)page.FindName("ChkDetailed")).IsChecked = true;
        await Settle(200);
        Press((Button)page.FindName("BtnRefresh"));
        await Until(() => grid.Items.Groups is { Count: > 0 }, 10_000);
        await Settle(300);
        var groups = grid.Items.Groups?.Count ?? 0;
        var hidden = grid.Columns.Where(c => c.Visibility != Visibility.Visible).Select(c => (string)c.Header).ToList();
        Step(flow, "التفصيلي مجمّع بالفاتورة", groups > 0 && hidden.Count == 5, $"{groups} groups, hidden: {string.Join(" / ", hidden)}");
        var table = (AlRaedSales.Utils.ExportTable)typeof(PageReports).GetMethod("ScreenTable", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .Invoke(page, null)!;
        var exported = table.Columns.Select(c => c.Header).ToList();
        Step(flow, "التصدير يبقى جدولاً كاملاً", hidden.All(exported.Contains) && grid.Columns.Count(c => c.Visibility != Visibility.Visible) == hidden.Count,
            string.Join(" / ", exported));
        Shot(SD.Main!, "light/workflow-report-grouped");

        // A double click on a cell of the last invoice's line, as the grid hands it to the page.
        var row = grid.Items.OfType<DocReportRow>().Last();
        grid.ScrollIntoView(row);
        grid.UpdateLayout();
        var container = (DataGridRow)grid.ItemContainerGenerator.ContainerFromItem(row);
        var cell = Descendants<DataGridCell>(container).First();
        var click = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = Control.MouseDoubleClickEvent, Source = cell };
        typeof(PageReports).GetMethod("Result_DoubleClick", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .Invoke(page, [grid, click]);
        Step(flow, "النقر المزدوج يفتح الفاتورة", await OpenedDocument(row.DocumentId), $"row {row.DocumentId}");

        // Enter on the selected line opens it too.
        SD.Main.OpenPage(SM.Find("rep-lists")!);
        await Until(() => SD.Main.CurrentPage == page, 10_000);
        await Settle(300);
        var first = grid.Items.OfType<DocReportRow>().First();
        grid.SelectedItem = first;
        grid.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(grid)!, 0, Key.Enter) { RoutedEvent = Keyboard.KeyDownEvent });
        Step(flow, "Enter يفتح الفاتورة", await OpenedDocument(first.DocumentId), $"row {first.DocumentId}");
    }

    /// <summary>
    /// A packaged product's packaging names: one chosen from the list (carton) and one typed (piece) both show in their
    /// boxes. Nothing is saved.
    /// </summary>
    private async Task PackagingNamesFlow()
    {
        const string flow = "أسماء التعبئات في بطاقة المادة";
        SD.Main!.OpenPage(SM.Find("products")!);
        await Until(() => SD.Main.CurrentPage is FrameworkElement { IsLoaded: true }, 10_000);
        await Settle(500);
        var page = (FrameworkElement)SD.Main.CurrentPage!;
        Press(ButtonOf(page, Lang.Btn_New));
        await Settle(200);
        ((ComboBox)page.FindName("CmbKind")).SelectedValue = ProductKind.Packaged;
        await Settle(200);
        Press((Button)page.FindName("BtnAddUnit"));
        await Settle(300);
        var boxes = Descendants<ComboBox>((Panel)page.FindName("PackagingLevelsPanel")).Where(b => b.IsEditable).ToList();
        Step(flow, "تعبئتان", boxes.Count == 2, boxes.Count + " boxes");
        if (boxes.Count != 2) return;
        var units = Lang.SuggestedUnits.Split('|');
        boxes[0].SelectedItem = units[1];
        boxes[1].ApplyTemplate();
        var typed = (TextBox)boxes[1].Template.FindName("PART_EditableTextBox", boxes[1]);
        typed.Focus();
        typed.Text = units[0];
        await Settle(300);
        foreach (var (box, name) in new[] { (boxes[0], units[1]), (boxes[1], units[0]) })
        {
            var text = (TextBox)box.Template.FindName("PART_EditableTextBox", box);
            Step(flow, "يظهر الاسم: " + name, text is { IsVisible: true } && text.Text == name && text.ActualWidth > 40,
                $"text '{text?.Text}', width {text?.ActualWidth:0}");
        }
        Shot(SD.Main!, "light/workflow-packaging-names");
        Press(ButtonOf(page, Lang.Btn_New));
        await Settle(200);
    }

    /// <summary>Whether the current tab is the document page showing that document.</summary>
    private static async Task<bool> OpenedDocument(int id)
    {
        var field = typeof(PageDocument).GetField("_doc", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        return await Until(() => SD.Main!.CurrentPage is PageDocument { IsReady: true } doc && (field.GetValue(doc) as Document)?.Id == id, 10_000);
    }

    /// <summary>The new plan form starts with its fields under its title: the invoice lines take no room before an invoice is chosen.</summary>
    private async Task InstallmentsFormFlow()
    {
        const string flow = "نموذج التقسيط";
        SD.Main!.OpenPage(SM.Find("plan")!);
        await Until(() => SD.Main.CurrentPage is FrameworkElement { IsLoaded: true }, 10_000);
        await Settle(300);
        var page = (FrameworkElement)SD.Main.CurrentPage!;
        var empty = new[] { "TxtSaleInfo", "TxtRemaining" }.Where(n => page.FindName(n) is TextBlock { Text: "", Visibility: Visibility.Visible }).ToList();
        Step(flow, "لا فراغ تحت العنوان", empty.Count == 0, empty.Count == 0 ? "collapsed" : string.Join(", ", empty));
        Shot(SD.Main!, "light/workflow-plan");
    }

    /// <summary>
    /// The discount of one line, on the sale, the purchase and the sale return: 10% typed in the entry row before Enter,
    /// then changed in the table, after the line is added, to an amount of 150 a unit. The totals follow each change,
    /// and the saved draft keeps 150 a unit.
    /// </summary>
    private async Task LineDiscountFlow(SmokeData data, string menu)
    {
        var flow = "خصم المادة: " + menu;
        var page = await OpenNew(menu);
        if (Lines(page).Count > 0 || ((DataGrid)page.FindName("LinesGrid")).IsReadOnly)
        {
            Discard(page);
            Press(ButtonOf(page, Lang.Btn_New));
            await Until(() => page.IsReady && Lines(page).Count == 0, 10_000);
        }
        if (menu != "sale")
            ((ComboBox)page.FindName("CmbAccount")).SelectedValue = menu == "purchase" ? data.SupplierAccount : data.CustomerAccount;
        var tea = (await SD.Get<ProductDataServices>().Get(data.TeaProduct))!;
        await ChooseByKeyboard(page, tea.Name);
        ((TextBox)page.FindName("TxtEntryQuantity")).Text = "2";
        ((TextBox)page.FindName("TxtEntryPrice")).Text = "1000";
        ((ComboBox)page.FindName("CmbEntryDiscountKind")).SelectedValue = true;
        ((TextBox)page.FindName("TxtEntryDiscount")).Text = "10";
        await Settle(100);
        var entryTotal = ((TextBox)page.FindName("TxtEntryTotal")).Text;
        KeyPress((TextBox)page.FindName("TxtEntryDiscount"), Key.Enter);
        await Settle(200);
        var line = Lines(page).LastOrDefault();
        Step(flow, "نسبة قبل الإدخال", line is { Discount: "10", DiscountPercent: true } && entryTotal.Replace(",", "") == "1800"
            && Amount(page, "TxtTotal") == 1800, $"entry total {entryTotal}, lines {Lines(page).Count}, total {Amount(page, "TxtTotal")}");
        if (line is null) return;

        // In the table, as the user does it: the kind cell to an amount, then the discount cell to 150.
        var grid = (DataGrid)page.FindName("LinesGrid");
        var kindColumn = grid.Columns.First(c => c.Header as string == Lang.Doc_DiscountKind);
        var valueColumn = grid.Columns.First(c => c.Header as string == Lang.Doc_UnitDiscount);
        await EditCell(grid, line, kindColumn, e => ((ComboBox)e).SelectedValue = false);
        await EditCell(grid, line, valueColumn, e => ((TextBox)e).Text = "150");
        Step(flow, "تعديل الخصم بالجدول إلى مقطوعة", line is { Discount: "150", DiscountPercent: false } && Amount(page, "TxtTotal") == 1700,
            $"discount {line.Discount} percent={line.DiscountPercent}, total {Amount(page, "TxtTotal")}");
        await EditCell(grid, line, kindColumn, e => ((ComboBox)e).SelectedValue = true);
        await EditCell(grid, line, valueColumn, e => ((TextBox)e).Text = "25");
        var percentTotal = Amount(page, "TxtTotal");
        await EditCell(grid, line, kindColumn, e => ((ComboBox)e).SelectedValue = false);
        await EditCell(grid, line, valueColumn, e => ((TextBox)e).Text = "150");
        Step(flow, "وإلى نسبة مرة ثانية", percentTotal == 1500, $"25% total {percentTotal}");

        Press((Button)page.FindName("BtnSave"));
        await Until(() => Lines(page).Count == 0, 10_000);
        var type = menu switch { "sale" => DocumentType.Sale, "purchase" => DocumentType.Purchase, _ => DocumentType.SaleReturn };
        var draft = await LatestDocument(type);
        var saved = draft?.Lines.FirstOrDefault();
        Step(flow, "المسودة تحفظ الخصم", draft is { Status: DocumentStatus.Draft } && saved is { LineDiscount: 150, NetAmount: 1700 },
            $"draft {draft?.Id}: discount {saved?.LineDiscount}, net {saved?.NetAmount}");
    }

    /// <summary>Edits one cell of a table the way a click and typing do: enters edit mode, changes the editor, commits.</summary>
    private static async Task EditCell(DataGrid grid, object item, DataGridColumn column, Action<FrameworkElement> change)
    {
        grid.ScrollIntoView(item, column);
        grid.CurrentCell = new DataGridCellInfo(item, column);
        grid.BeginEdit();
        await Settle(100);
        change(column.GetCellContent(item));
        grid.CommitEdit(DataGridEditingUnit.Row, true);
        await Settle(200);
    }

    /// <summary>
    /// A sale to a walk-in customer: the name and address typed on the invoice, then posted. The previous lists show
    /// that name (not the cash customer), and the invoice opened again and its printout show the address.
    /// </summary>
    private async Task WalkInSaleFlow(SmokeData data)
    {
        const string flow = "بيع لزبون مكتوب";
        const string name = "Smoke walk-in";
        const string address = "Basra, Al-Ashar St. 5";
        var page = await FreshSale();
        var picker = (AccountPicker)page.FindName("CustomerPicker");
        var addressBox = (TextBox)page.FindName("TxtCustomerAddress");
        Step(flow, "حقل العنوان يقبل الكتابة", !addressBox.IsReadOnly && addressBox.IsEnabled, $"read-only={addressBox.IsReadOnly}");

        picker.FocusInput();
        picker.SetSearchText(name);
        addressBox.Text = address;
        ((TextBox)page.FindName("TxtPaid")).Text = "4000";
        var box = (ComboBox)page.FindName("CmbCashBox");
        if (box.SelectedValue is null && box.Items.Count > 0) box.SelectedIndex = 0;
        var product = (await SD.Get<ProductDataServices>().Get(data.TeaProduct))!;
        Lines(page).Add(new LineVm
        {
            ProductId = data.TeaProduct, ProductName = product.Name, Units = product.Units,
            UnitId = data.TeaUnit, Quantity = "1", Price = "4000", Discount = "0",
        });
        await Settle(300);
        Press((Button)page.FindName("BtnPost"));
        Document? sale = null;
        for (var i = 0; i < 30 && !(sale is { Status: DocumentStatus.Posted } && sale.CustomerName == name); i++)
        {
            await Settle(500);
            sale = await LatestDocument(DocumentType.Sale);
        }
        Step(flow, "استلام", sale is { Status: DocumentStatus.Posted } && sale.CustomerName == name && sale.CustomerAddress == address,
            $"#{sale?.Number}: name='{sale?.CustomerName}', address='{sale?.CustomerAddress}'");
        if (sale is not { Status: DocumentStatus.Posted }) return;

        await ShowReport("sales-log", ReportKind.Sales);
        var grid = (DataGrid)((FrameworkElement)SD.Main!.CurrentPage!).FindName("ResultGrid");
        var row = grid.Items.OfType<DocReportRow>().FirstOrDefault(r => r.DocumentId == sale.Id);
        Step(flow, "القوائم السابقة تعرض الاسم المكتوب", row?.Account == name, $"shown '{row?.Account}'");

        await SD.Main.OpenDocument(DocumentType.Sale, sale.Id);
        var opened = (PageDocument)SD.Main.CurrentPage!;
        await Until(() => opened.IsReady, 10_000);
        await Settle(300);
        var shownAddress = ((TextBox)opened.FindName("TxtCustomerAddress")).Text;
        Step(flow, "فتح الفاتورة يعرض العنوان", shownAddress == address, $"shown '{shownAddress}'");
        var html = await FileAfter("print-*.html", () => Press((Button)opened.FindName("BtnPrint")));
        var text = html is null ? "" : File.ReadAllText(html);
        Step(flow, "الطباعة فيها الاسم والعنوان", text.Contains(name) && text.Contains(address), html is null ? "no printout" : Path.GetFileName(html));
    }

    /// <summary>A registered customer with an address on the card: chosen on a sale, the address fills in and may be changed.</summary>
    private async Task RegisteredCustomerAddressFlow(SmokeData data)
    {
        const string flow = "عنوان زبون مسجل";
        var accounts = SD.Get<AccountDataServices>();
        var saved = await accounts.Save(new Account { Name = "Smoke addressed customer", Kind = AccountKind.Customer, Address = "Najaf, Kufa Rd." });
        Step(flow, "زبون ببطاقة فيها عنوان", saved.IsOk, saved.ToString());
        if (!saved.IsOk) return;

        // Chosen as the user chooses it: typed in the customer field and picked from the suggestions.
        var page = await FreshSale();
        var picker = (AccountPicker)page.FindName("CustomerPicker");
        picker.FocusInput();
        picker.SetSearchText("Smoke addressed customer");
        var suggestions = (ListBox)picker.FindName("SuggestionsList");
        var found = await Until(() => suggestions.Items.OfType<Account>().Any(a => a.Id == saved.Value), 5_000);
        Step(flow, "يظهر في اقتراحات البحث", found, $"{suggestions.Items.Count} suggestions");
        if (!found) return;
        typeof(AccountPicker).GetMethod("Choose", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .Invoke(picker, [suggestions.Items.OfType<Account>().First(a => a.Id == saved.Value)]);
        await Settle(500);
        var addressBox = (TextBox)page.FindName("TxtCustomerAddress");
        Step(flow, "العنوان يُملأ من البطاقة", addressBox.Text == "Najaf, Kufa Rd.", $"shown '{addressBox.Text}'");
        Step(flow, "ويقبل التعديل", !addressBox.IsReadOnly, $"read-only={addressBox.IsReadOnly}");
        // Only looked at: drop the change, so the screen asks nothing when it is left.
        Discard(page);
        Press(ButtonOf(page, Lang.Btn_New));
        await Settle(300);
    }

    /// <summary>
    /// A customer who paid everything with a voucher that names no invoice: the receipt screen lists nothing to allocate.
    /// One who paid part lists only what is still owed, on the newest invoice.
    /// </summary>
    private async Task SettledCustomerReceiptFlow(SmokeData data)
    {
        const string flow = "تخصيص سند القبض";
        var accounts = SD.Get<AccountDataServices>();
        var docs = SD.Get<DocumentService>();
        var settled = (await accounts.Save(new Account { Name = "Smoke settled customer", Kind = AccountKind.Customer })).Value;
        var partial = (await accounts.Save(new Account { Name = "Smoke partial customer", Kind = AccountKind.Customer })).Value;
        var box = (await accounts.List(AccountKind.CashBox)).First().Id;

        async Task<int> Post(Document d)
        {
            var draft = await docs.SaveDraft(d);
            if (!draft.IsOk) throw new InvalidOperationException($"setup draft: {draft}");
            var posted = await docs.Post(draft.Value);
            if (!posted.IsOk) throw new InvalidOperationException($"setup post: {posted}");
            return draft.Value;
        }
        DocumentLine Tea(decimal price) => new() { ProductId = data.TeaProduct, UnitId = data.TeaUnit, Quantity = 1, Price = price };
        await Post(new Document { Type = DocumentType.Sale, AccountId = settled, WarehouseId = data.MainWarehouse, Lines = [Tea(5_000)] });
        await Post(new Document { Type = DocumentType.Receipt, AccountId = settled, CashBoxId = box, Amount = 5_000 });
        await Post(new Document { Type = DocumentType.Sale, AccountId = partial, WarehouseId = data.MainWarehouse, Lines = [Tea(5_000)] });
        var newest = await Post(new Document { Type = DocumentType.Sale, AccountId = partial, WarehouseId = data.MainWarehouse, Lines = [Tea(4_000)] });
        await Post(new Document { Type = DocumentType.Receipt, AccountId = partial, CashBoxId = box, Amount = 6_000 });

        SD.Main!.OpenPage(SM.Find("receipt")!);
        var page = (PageVoucher)SD.Main.CurrentPage!;
        await Settle(1_000);
        Press(ButtonOf(page, Lang.Btn_New));
        await Settle(500);
        var grid = (DataGrid)page.FindName("AllocGrid");
        var account = (ComboBox)page.FindName("CmbAccount");

        account.SelectedValue = settled;
        await Settle(800);
        Step(flow, "زبون سدد كل شيء بلا تخصيص", grid.Items.Count == 0, $"{grid.Items.Count} open invoices listed");
        Shot(SD.Main, "light/workflow-receipt-settled");

        account.SelectedValue = partial;
        await Settle(800);
        var rows = grid.Items.OfType<AllocVm>().ToList();
        Step(flow, "زبون سدد جزءاً: المتبقي على الأحدث", rows.Count == 1 && rows[0].DocumentId == newest && rows[0].Remaining == 3_000,
            string.Join(", ", rows.Select(r => $"{r.Caption} {r.Remaining:0}")));
        Shot(SD.Main, "light/workflow-receipt-partial");
        Discard(page);
        Press(ButtonOf(page, Lang.Btn_New));
        await Settle(300);
    }

    /// <summary>The sale screen with a new, empty invoice (the tab may still show a document from an earlier step).</summary>
    private static async Task<PageDocument> FreshSale()
    {
        var page = await OpenNew("sale");
        if (page.FindName("TxtCustomerAddress") is TextBox { IsReadOnly: true })
        {
            Press(ButtonOf(page, Lang.Btn_New));
            await Until(() => page.IsReady && page.FindName("TxtCustomerAddress") is TextBox { IsReadOnly: false }, 10_000);
        }
        await Settle(300);
        return page;
    }

    /// <summary>The calendar of a date field, opened as the user opens it: its month arrows hold no stray text.</summary>
    private async Task CalendarFlow()
    {
        const string flow = "حقل التاريخ والتقويم";
        var page = await FreshSale();
        var picker = (DatePicker)page.FindName("DpDate");
        picker.IsDropDownOpen = true;
        await Settle(500);
        var popup = Descendants<System.Windows.Controls.Primitives.Popup>(picker).FirstOrDefault();
        var root = popup?.Child as FrameworkElement;
        Step(flow, "يفتح التقويم", root is { IsVisible: true }, popup is null ? "no popup" : "open");
        if (root is not null)
        {
            // Drawn by the program's own calendar (Themes/Calendar.xaml), not WPF's grey default.
            var days = Descendants<System.Windows.Controls.Primitives.CalendarDayButton>(root).ToList();
            var themed = days.Count > 0 && days[0].Template?.FindName("bd", days[0]) is Border;
            var nav = Descendants<Button>(root).FirstOrDefault(b => b.Name == "PART_PreviousButton");
            Step(flow, "التقويم بتصميم البرنامج", themed && nav?.Style == Application.Current.TryFindResource("CalNavButton"),
                $"days {days.Count}, themed day={themed}, arrow style={(nav?.Style == Application.Current.TryFindResource("CalNavButton"))}, calendar style={(Descendants<Calendar>(root).FirstOrDefault()?.Style is { } s ? "set" : "none")}");
            var arrows = Descendants<Button>(root).Where(b => b.Name is "PART_PreviousButton" or "PART_NextButton").ToList();
            // WPF fills their content with English names; none of it may show.
            var shownText = arrows.SelectMany(b => Descendants<TextBlock>(b)).Where(t => t.IsVisible && t.Text.Length > 0).Select(t => t.Text).ToList();
            Step(flow, "أسهم الشهر بلا نص زائد", arrows.Count == 2 && shownText.Count == 0,
                shownText.Count == 0 ? "arrows only" : string.Join(", ", shownText));
            var top = root;
            while (VisualTreeHelper.GetParent(top) is FrameworkElement up) top = up;
            Shot(top, "light/workflow-calendar");
        }
        picker.IsDropDownOpen = false;
        await Settle(200);
    }

    /// <summary>
    /// An invoice left unsaved when the program stops (a power cut) comes back at the next sign-in: its copy is written a
    /// moment after the change, the screen is lost without asking, the offer restores it unsaved with its line, and
    /// discarding it leaves no copy behind.
    /// </summary>
    private async Task DraftRecoveryFlow(SmokeData data)
    {
        const string flow = "استرجاع فاتورة غير محفوظة";
        foreach (var (file, _) in DraftRecovery.Pending()) DraftRecovery.Forget(file);
        var product = (await SD.Get<ProductDataServices>().Get(data.TeaProduct))!;
        var page = await FreshSale();
        Lines(page).Add(TeaLine(data, product, "3"));
        ((TextBox)page.FindName("TxtNotes")).Text = "recovery check";
        var written = await Until(() => DraftRecovery.Pending().Count == 1, 6_000);
        var copy = DraftRecovery.Pending().FirstOrDefault().Document;
        Step(flow, "نسخة تُكتب بعد التعديل", written && copy?.Lines.Count == 1 && copy.Lines[0].Quantity == "3",
            copy is null ? "no copy" : $"{copy.Lines.Count} lines, quantity {copy.Lines[0].Quantity}");

        // The power cut: the tab goes without the discard question, so its copy stays.
        var tab = SD.Main!.Tabs.Items.OfType<TabItem>().First(t => ReferenceEquals(t.Content, page));
        SD.Main.Tabs.Items.Remove(tab);
        await Settle(300);
        Headless.AnswerNextDialog = true;
        await SD.Main.OfferRecovery();
        var asked = Headless.AnsweredDialog ?? "";
        var back = SD.Main.CurrentPage as PageDocument;
        if (back is not null) await Until(() => back.IsReady && Lines(back).Count == 1, 10_000);
        var line = back is null ? null : Lines(back).FirstOrDefault();
        Step(flow, "يُعرض الاسترجاع عند الدخول", asked.Contains(string.Format(Lang.Recovery_Ask, 1)), asked);
        Step(flow, "الفاتورة ترجع بسطرها وملاحظتها غير محفوظة",
            back is { IsDirty: true } && line is { Quantity: "3" } && line.ProductId == data.TeaProduct
            && ((TextBox)back.FindName("TxtNotes")).Text == "recovery check",
            back is null ? "no screen" : $"{Lines(back).Count} lines, quantity {line?.Quantity}, dirty={back.IsDirty}");
        if (back is not null) Shot(SD.Main!, "light/workflow-draft-recovery");

        // Closing it on purpose (the discard question answered) leaves nothing to offer next time.
        if (back is not null)
        {
            await Until(() => DraftRecovery.Pending().Count == 1, 6_000);
            Headless.AnswerNextDialog = true;
            SD.Main.TabCloseForSmoke(SD.Main.Tabs.Items.OfType<TabItem>().First(t => ReferenceEquals(t.Content, back)));
            await Settle(300);
        }
        Step(flow, "الإغلاق بالتجاهل لا يترك نسخة", DraftRecovery.Pending().Count == 0, $"{DraftRecovery.Pending().Count} left");
    }

    /// <summary>Forgets a screen's unsaved changes (a scenario that only looked, and leaves nothing to ask about).</summary>
    private static void Discard(object page)
    {
        const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        if (page is PageDocument document)
        {
            typeof(PageDocument).GetField("_documentDirty", flags)!.SetValue(page, false);
            document.DiscardRecovery();
        }
        else
            page.GetType().GetProperty("IsDirty")!.GetSetMethod(true)!.Invoke(page, [false]);
    }
}
