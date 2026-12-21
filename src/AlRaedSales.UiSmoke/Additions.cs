using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AlRaedSales.UI.Pages.Documents;
using AlRaedSales.UI.Pages.General;
using AlRaedSales.Utils;
using EntityDB.ServicesFolder.MasterFolder;
using EntityDB.ServicesFolder.Posting;
using Utility;
using Utility.Properties.Langs;

namespace AlRaedSales.UiSmoke;

/// <summary>
/// The buttons the first rounds left unpressed and the later additions: the home figures, expense and income vouchers,
/// the automatic allocation of a receipt, a quotation turned into a sale, the credit limit warning, "receive and print"
/// on the sale and cashier screens, and the shop logo on printouts.
/// </summary>
internal sealed partial class Child
{
    private async Task ExerciseAdditions(SmokeData data)
    {
        await ExerciseHomeFigures();
        await ExerciseCashVouchers();
        await ExerciseAutoAllocate(data);
        await ExerciseQuotationConvert(data);
        await ExerciseCreditLimit(data);
        await ExerciseCashier(data);
        await ExerciseLogo(data);
    }

    private static int CashBoxOf(ComboBox box)
    {
        if (box.SelectedValue is null && box.Items.Count > 0) box.SelectedIndex = 0;
        return box.SelectedValue as int? ?? 0;
    }

    private static LineVm TeaLine(SmokeData data, Domain.Models.Product product, string quantity, string price = "4000") => new()
    {
        ProductId = data.TeaProduct, ProductName = product.Name, Units = product.Units,
        UnitId = data.TeaUnit, Quantity = quantity, Price = price, Discount = "0",
    };

    /// <summary>The home figures show the same amounts as the service computes from the books.</summary>
    private async Task ExerciseHomeFigures()
    {
        SD.Main!.OpenPage(SM.Home);
        var home = (PageHome)SD.Main.CurrentPage!;
        await Until(() => home.IsLoaded, 10_000);
        await home.Refresh();
        var kpis = (Panel)home.FindName("Kpis");
        await Until(() => kpis.IsVisible && kpis.Children.Count >= 5, 10_000);
        var d = await SD.Get<ReportService>().Dashboard();
        string Iqd(decimal v) => AppCulture.FormatMoney(v, Currency.IQD);
        var expected = new[] { Iqd(d.SalesToday), Iqd(d.SalesMonth), Iqd(d.ProfitMonth ?? 0), Iqd(d.CashIqd), Iqd(d.CustomersIqd), Iqd(d.SuppliersIqd) };
        // A refresh started when the page was shown may still be finishing: wait for the cards to show the books.
        List<string> shown = [];
        List<string> missing = [];
        await Until(() =>
        {
            shown = Descendants<TextBlock>(kpis).Select(t => t.Text).ToList();
            missing = expected.Where(e => !shown.Contains(e)).ToList();
            return missing.Count == 0;
        }, 15_000);
        Record("home", Lang.Home_SalesMonth, kpis.Children.Count == 6 && missing.Count == 0,
            $"{kpis.Children.Count} cards, expected {string.Join(" / ", expected)}; shown {string.Join(" / ", shown)}");
    }

    /// <summary>An expense paid from the cash box and an income taken into it, from a revenue account made for it.</summary>
    private async Task ExerciseCashVouchers()
    {
        var accounts = SD.Get<AccountDataServices>();
        var expense = (await accounts.List()).First(a => a.Kind == AccountKind.Expense).Id;
        var revenue = (await accounts.Save(new Domain.Models.Account { Name = "إيجار مستلم تجريبي", Kind = AccountKind.Revenue })).Value;
        foreach (var (menu, type, account, amount, sign) in new[]
        {
            ("expense", DocumentType.Expense, expense, 12_000m, -1),
            ("income", DocumentType.Income, revenue, 30_000m, 1),
        })
        {
            SD.Main!.OpenPage(SM.Find(menu)!);
            var page = (PageVoucher)SD.Main.CurrentPage!;
            await Settle(1_000);
            Press(ButtonOf(page, Lang.Btn_New));
            await Settle(500);
            ((ComboBox)page.FindName("CmbAccount")).SelectedValue = account;
            ((TextBox)page.FindName("TxtAmount")).Text = amount.ToString("0");
            var box = CashBoxOf((ComboBox)page.FindName("CmbCashBox"));
            var before = await Balance(box);
            await Settle(200);
            Press((Button)page.FindName("BtnPost"));
            Domain.Models.Document? posted = null;
            for (var i = 0; i < 30 && posted?.Status != Domain.Models.DocumentStatus.Posted; i++)
            {
                await Settle(500);
                posted = await LatestDocument(type);
            }
            var after = await Balance(box);
            Record(menu, Lang.Doc_Post, posted is { Status: Domain.Models.DocumentStatus.Posted } && after - before == sign * amount,
                $"#{posted?.Number}: cash box {before:0} -> {after:0}");
        }
    }

    /// <summary>A receipt spread over the customer's open invoices by the automatic allocation button, then posted.</summary>
    private async Task ExerciseAutoAllocate(SmokeData data)
    {
        SD.Main!.OpenPage(SM.Find("receipt")!);
        var page = (PageVoucher)SD.Main.CurrentPage!;
        await Settle(1_000);
        // The receipt screen still shows the receipt posted by the voucher round: start a new one.
        Press(ButtonOf(page, Lang.Btn_New));
        await Settle(500);
        ((ComboBox)page.FindName("CmbAccount")).SelectedValue = data.CustomerAccount;
        ((TextBox)page.FindName("TxtAmount")).Text = "3000";
        CashBoxOf((ComboBox)page.FindName("CmbCashBox"));
        await Settle(200);
        var allocs = (System.Collections.ObjectModel.ObservableCollection<AllocVm>)typeof(PageVoucher)
            .GetField("_allocs", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(page)!;
        await Until(() => allocs.Count > 0, 10_000); // the customer's open invoices load after the customer is chosen
        await Settle(300);
        Press(ButtonOf(page, Lang.Vch_AutoAllocate));
        await Settle(400);
        var spread = allocs.Sum(a => Numbers.TryParse(a.Amount, out var v) ? v : 0);
        Record("receipt", Lang.Vch_AutoAllocate, allocs.Count > 0 && spread == 3000, $"{allocs.Count} invoices, {spread:0} allocated");
        Press((Button)page.FindName("BtnPost"));
        Domain.Models.Document? posted = null;
        for (var i = 0; i < 30 && posted is not { Status: Domain.Models.DocumentStatus.Posted, Amount: 3000 }; i++)
        {
            await Settle(500);
            posted = await LatestDocument(DocumentType.Receipt);
        }
        Record("receipt", Lang.Doc_Post + " (" + Lang.Vch_Allocation + ")", posted is { Status: Domain.Models.DocumentStatus.Posted }
            && posted.Applications.Sum(a => a.Amount) == 3000, $"#{posted?.Number}: {posted?.Applications.Count} allocations");
    }

    /// <summary>A quotation posted, then turned into a sale draft with the same line by its button.</summary>
    private async Task ExerciseQuotationConvert(SmokeData data)
    {
        var product = (await SD.Get<ProductDataServices>().Get(data.TeaProduct))!;
        var page = await OpenNew("quotation");
        ((ComboBox)page.FindName("CmbAccount")).SelectedValue = data.CustomerAccount;
        Lines(page).Add(TeaLine(data, product, "3"));
        await Settle(200);
        Press((Button)page.FindName("BtnPost"));
        await Until(() => Lines(page).Count == 0, 15_000);
        var quotation = await LatestDocument(DocumentType.Quotation);
        Record("quotation", Lang.Doc_Post, quotation is { Status: Domain.Models.DocumentStatus.Posted }, $"#{quotation?.Number}");

        await SD.Main!.OpenDocument(DocumentType.Quotation, quotation!.Id);
        page = (PageDocument)SD.Main.CurrentPage!;
        await Until(() => page.IsReady, 10_000);
        Press((Button)page.FindName("BtnConvert"));
        await Until(() => SD.Main.CurrentPage is PageDocument { IsReady: true } p && p != page, 15_000);
        var sale = await LatestDocument(DocumentType.Sale);
        Record("quotation", Lang.Doc_Convert, sale is { Status: Domain.Models.DocumentStatus.Draft } && sale.SourceDocumentId == quotation.Id
            && sale.Lines.Count == 1 && sale.Lines[0].Quantity == 3, $"sale draft {sale?.Id} from quotation {quotation.Id}");
        // The draft is deleted through its screen, so the screen does not keep a document that is gone.
        var converted = (PageDocument)SD.Main.CurrentPage!;
        Headless.AnswerNextDialog = true;
        Press((Button)converted.FindName("BtnDelete"));
        await Until(() => Lines(converted).Count == 0, 10_000);
        Headless.AnswerNextDialog = null;
    }

    /// <summary>
    /// A credit sale past the customer's limit: the warning is shown and declining it posts nothing; accepting it posts
    /// the sale, and "receive and print" prints it.
    /// </summary>
    private async Task ExerciseCreditLimit(SmokeData data)
    {
        var accounts = SD.Get<AccountDataServices>();
        var customer = (await accounts.List()).First(a => a.Id == data.CustomerAccount);
        var owes = await Balance(data.CustomerAccount);
        customer.CreditLimit = Math.Max(owes, 0) + 1_000;
        await accounts.Save(customer);

        var product = (await SD.Get<ProductDataServices>().Get(data.TeaProduct))!;
        var page = await OpenNew("sale");
        ((ComboBox)page.FindName("CmbAccount")).SelectedValue = data.CustomerAccount;
        await Settle(300);
        Lines(page).Add(TeaLine(data, product, "1"));
        ((TextBox)page.FindName("TxtPaid")).Text = "0";
        await Settle(200);

        Headless.AnsweredDialog = null;
        Headless.AnswerNextDialog = false;
        Press((Button)page.FindName("BtnPost"));
        await Until(() => Headless.AnsweredDialog is not null, 10_000);
        var draft = await LatestDocument(DocumentType.Sale);
        var warned = Headless.AnsweredDialog ?? "";
        Record("sale", Lang.Lbl_CreditLimit, warned.Contains(Lang.Ask_CreditLimit.Split('\n')[0]) && draft is { Status: Domain.Models.DocumentStatus.Draft }
            && Lines(page).Count == 1, $"warned, declined: sale {draft?.Id} stays a draft");

        Headless.AnswerNextDialog = true;
        Press((Button)page.FindName("BtnPost"));
        await Until(() => Lines(page).Count == 0, 15_000);
        var posted = await LatestDocument(DocumentType.Sale);
        var html = await FileAfter("print-*.html", () => Press((Button)page.FindName("BtnPrint")));
        var text = html is null ? "" : File.ReadAllText(html);
        Record("sale", Lang.Doc_Pay, posted is { Status: Domain.Models.DocumentStatus.Posted } && posted.Id == draft?.Id
            && text.Contains(Lang.Doc_Net) && text.Contains($">{posted.Number}<"), $"#{posted?.Number} posted after the warning and printed");
        Headless.AnswerNextDialog = null;

        customer.CreditLimit = null;
        await accounts.Save(customer);
    }

    /// <summary>The cashier screen: a cash sale on the cash customer, received, then printed from the cleared form.</summary>
    private async Task ExerciseCashier(SmokeData data)
    {
        var product = (await SD.Get<ProductDataServices>().Get(data.TeaProduct))!;
        var page = await OpenNew("cashier");
        Lines(page).Add(TeaLine(data, product, "2"));
        await Settle(300);
        var box = CashBoxOf((ComboBox)page.FindName("CmbCashBox"));
        var paid = (TextBox)page.FindName("TxtPaid");
        if (paid.Text is "" or "0") paid.Text = "8000";
        await Settle(200);
        var before = await Balance(box);
        Press((Button)page.FindName("BtnPost"));
        await Until(() => Lines(page).Count == 0, 15_000);
        var sale = await LatestDocument(DocumentType.Sale);
        var after = await Balance(box);
        var html = await FileAfter("print-*.html", () => Press((Button)page.FindName("BtnPrint")));
        Record("cashier", Lang.Doc_Pay, sale is { Status: Domain.Models.DocumentStatus.Posted, Paid: 8000 } && after - before == 8000
            && html is not null && File.ReadAllText(html).Contains($">{sale.Number}<"), $"#{sale?.Number}: cash box +{after - before:0}, printed");
    }

    /// <summary>
    /// The connection card: LocalDB shows its fixed server read-only, SQL Server brings the typed name back, and
    /// saving in the smoke run neither writes this machine's settings nor restarts. Ends scrolled to the card for the shot.
    /// </summary>
    private async Task ExerciseConnection()
    {
        SD.Main!.OpenPage(SM.Find("settings")!);
        var page = (FrameworkElement)SD.Main.CurrentPage!;
        var card = (FrameworkElement)page.FindName("ConnectionCard");
        await Until(() => card.IsVisible, 10_000);
        await Settle(300);
        var mode = (ComboBox)page.FindName("CmbConnMode");
        var server = (TextBox)page.FindName("TxtConnServer");
        var hint = (TextBlock)page.FindName("TxtConnHint");

        mode.SelectedValue = DbConnectionMode.SqlServer;
        server.Text = @"SALES-PC\SQLEXPRESS";
        mode.SelectedValue = DbConnectionMode.LocalDb;
        await Settle(150);
        Record("settings", Lang.ConnMode_LocalDb, server.Text == LocalSettings.LocalDbServer && !server.IsEnabled && hint.Text == Lang.Hint_LocalDb,
            $"server '{server.Text}', enabled {server.IsEnabled}");
        mode.SelectedValue = DbConnectionMode.SqlServer;
        await Settle(150);
        Record("settings", Lang.ConnMode_SqlServer, server.Text == @"SALES-PC\SQLEXPRESS" && server.IsEnabled && hint.Text == Lang.Hint_NetworkServer,
            $"server '{server.Text}'");

        var file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AlRaedSales", "settings.json");
        var before = File.Exists(file) ? File.ReadAllText(file) : null;
        mode.SelectedValue = DbConnectionMode.LocalDb;
        var errors = await Notices(async () => { Press((Button)page.FindName("BtnSaveConnection")); await Settle(300); });
        Record("settings", Lang.Btn_SaveRestart, (File.Exists(file) ? File.ReadAllText(file) : null) == before && errors.Count == 0,
            errors.Count > 0 ? string.Join(" | ", errors) : "settings untouched in the smoke run");

        card.BringIntoView();
        await Settle(400);
    }

    /// <summary>
    /// The activation card shows this machine's code; the activation window shows it too and refuses a wrong key
    /// (a right key is never entered here: it would activate this machine). Ends scrolled to the card for the shot.
    /// </summary>
    private async Task ExerciseActivation()
    {
        SD.Main!.OpenPage(SM.Find("settings")!);
        var page = (FrameworkElement)SD.Main.CurrentPage!;
        var card = (FrameworkElement)page.FindName("ActivationCard");
        await Until(() => card.IsVisible, 10_000);
        await Settle(300);
        var code = ((TextBox)page.FindName("TxtLicenseMachine")).Text;
        Record("settings", Lang.Lbl_MachineCode, code == LicenseGate.MachineCode && code.Length == 19, code);

        var window = new FrmActivation(atStartup: false);
        window.Show();
        await Until(() => window.IsLoaded, 10_000);
        await Settle(400);
        Shot(window, "light/activation");
        ((TextBox)window.FindName("TxtKey")).Text = "ABCDE-FGHJK-MNPQR";
        Press((Button)window.FindName("BtnActivate"));
        await Settle(200);
        var error = ((TextBlock)window.FindName("TxtError")).Text;
        Record("activation", Lang.Btn_Activate, error == Lang.Err_ActivationKeyInvalid && !LicenseGate.Activated
                                               && ((TextBox)window.FindName("TxtMachineCode")).Text == code, error);
        window.Close();

        card.BringIntoView();
        await Settle(400);
    }

    /// <summary>A logo picked in the settings and saved prints on the invoice; removed, it is gone. The test page prints.</summary>
    private async Task ExerciseLogo(SmokeData data)
    {
        var png = Path.Combine(FilesDir, "logo.png");
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen()) dc.DrawEllipse(Brushes.SteelBlue, null, new Point(32, 32), 30, 30);
        var bitmap = new RenderTargetBitmap(64, 64, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using (var file = File.Create(png)) encoder.Save(file);

        SD.Main!.OpenPage(SM.Find("settings")!);
        var settings = (FrameworkElement)SD.Main.CurrentPage!;
        await Until(() => ((FrameworkElement)settings.FindName("StoreCard")).IsVisible, 10_000);
        await Settle(500);
        Headless.OpenFile = png;
        Press((Button)settings.FindName("BtnLogo"));
        Headless.OpenFile = null;
        Record("settings", Lang.Btn_ChooseLogo, ((Image)settings.FindName("ImgLogo")).Source is not null, "preview shown");
        Press((Button)settings.FindName("BtnSaveStore"));
        await Until(() => Printing.Store.Logo is { Length: > 0 }, 10_000);

        await SD.Main.OpenDocument(DocumentType.Sale, data.PostedSale);
        var sale = (PageDocument)SD.Main.CurrentPage!;
        await Until(() => sale.IsReady, 10_000);
        var html = await FileAfter("print-*.html", () => Press((Button)sale.FindName("BtnPrint")));
        var text = html is null ? "" : File.ReadAllText(html);
        Record("settings", Lang.Lbl_Logo, text.Contains("data:image/png;base64,"), html is null ? "no printout" : "logo on the invoice");
        if (html is not null) await PrintoutPdf(text, "invoice-logo-A4");

        SD.Main.OpenPage(SM.Find("settings")!);
        settings = (FrameworkElement)SD.Main.CurrentPage!;
        await Settle(800);
        var test = await FileAfter("print-*.html", () => Press((Button)settings.FindName("BtnTestPrint")));
        Record("settings", Lang.Btn_TestPrint, test is not null && File.ReadAllText(test).Contains(Lang.Btn_TestPrint), test is null ? "no printout" : "");
        Press((Button)settings.FindName("BtnRemoveLogo"));
        Press((Button)settings.FindName("BtnSaveStore"));
        await Until(() => Printing.Store.Logo is null, 10_000);
        Record("settings", Lang.Btn_RemoveLogo, (await SD.Get<StoreProfileDataServices>().Get()).Logo is null, "");
    }
}
