using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using AlRaedSales.Controls;
using AlRaedSales.Themes;
using AlRaedSales.UI.Pages.Documents;
using AlRaedSales.Utils;
using Domain.Models;
using EntityDB.ServicesFolder.MasterFolder;
using EntityDB.ServicesFolder.Posting;
using Utility;
using Utility.Properties.Langs;

namespace AlRaedSales.UiSmoke;

/// <summary>
/// The shared document layout used as a person would, at 1366 × 768: a product found by typing and chosen with the
/// arrows and Enter, lines added with a percent and an amount discount, a discount above the price refused, a line
/// removed from its bin, a customer typed by hand, posting, and the screen coming back empty. Every other list then
/// adds and removes a line the same way, and each is captured filled in.
/// </summary>
internal sealed partial class Child
{
    private const string GuestName = "زبون مكتوب يدوياً";
    private const string GuestPhone = "07800000001";

    private async Task ExerciseDocumentLayout(SmokeData data)
    {
        ThemeManager.Apply(PrimaryShades.DefaultHex, Utility.ThemeMode.Light); // the captures of this round are in the light theme
        SD.Main!.Width = 1366;
        SD.Main.Height = 768;
        await Settle(400);
        try
        {
            var tea = (await SD.Get<ProductDataServices>().Get(data.TeaProduct))!;
            await ExerciseSaleLayout(data, tea);
            foreach (var menu in new[] { "cashier", "quotation", "sale-return", "purchase", "stock-in", "opening-stock",
                         "stock-out", "damage", "transfer", "adjustment" })
                await ExerciseListLayout(menu, tea);
            await ExercisePurchaseReturnLayout();
            await ExerciseVoucherLayout(data);
        }
        finally
        {
            SD.Main.Width = 1440;
            SD.Main.Height = 900;
            await Settle(400);
        }
    }

    // ── the sale list, as the worked example ─────────────────────

    private async Task ExerciseSaleLayout(SmokeData data, Product tea)
    {
        var page = await OpenNew("sale");
        Press((Button)page.FindName("BtnNew"));
        CheckActionBar("sale", page);
        var keys = page.InputBindings.OfType<KeyBinding>().Select(k => (k.Key, k.Modifiers)).ToList();
        Record("sale", "F1 / Ctrl+S / F9", keys.Contains((Key.F1, ModifierKeys.None)) && keys.Contains((Key.S, ModifierKeys.Control))
            && keys.Contains((Key.F9, ModifierKeys.None)), string.Join(" ", keys));

        // A registered customer fills the address and phone from the card; a typed name needs no card at all.
        var accounts = (ComboBox)page.FindName("CmbAccount");
        var phone = (TextBox)page.FindName("TxtCustomerPhone");
        accounts.SelectedValue = data.CustomerAccount;
        var card = (await SD.Get<AccountDataServices>().List(AccountKind.Customer, includeInactive: false)).Single(a => a.Id == data.CustomerAccount);
        await Settle(200);
        Record("sale", Lang.Lbl_Phone, phone.Text == (card.Phone ?? "")
            && ((TextBox)page.FindName("TxtCustomerAddress")).Text == (card.Address ?? ""), $"phone {phone.Text} from the card");
        var picker = (AccountPicker)page.FindName("CustomerPicker");
        var typedName = (TextBox)picker.FindName("SearchBox");
        typedName.Text = GuestName;
        phone.Text = GuestPhone;
        await Settle(200);
        var cash = accounts.SelectedItem is Account { SystemCode: SystemAccounts.CashCustomer };
        Record("sale", Lang.Lbl_Customer, cash && phone.Text == GuestPhone, "typed name sells to the cash customer, phone kept");

        var price = tea.Units.First(u => u.IsBase).Prices.First(p => p.PriceKind == ProductPriceKind.Sale).Value;
        var lines = Lines(page);

        // Percent discount on the line: 2 x price, 10% off each unit.
        Record("sale", Lang.Hint_ProductPick, await ChooseByKeyboard(page, tea.Name), "typed, arrow down, Enter");
        var quantity = (TextBox)page.FindName("TxtEntryQuantity");
        Record("sale", Lang.Doc_Quantity + " (focus)", quantity.IsKeyboardFocusWithin || Keyboard.FocusedElement == quantity,
            $"focus on {(Keyboard.FocusedElement as FrameworkElement)?.Name}");
        quantity.Text = "2";
        ((ComboBox)page.FindName("CmbEntryDiscountKind")).SelectedValue = true;
        ((TextBox)page.FindName("TxtEntryDiscount")).Text = "10";
        Press((Button)page.FindName("BtnAddLine"));
        await Settle(200);
        Record("sale", Lang.Doc_DiscountPercentShort, lines.Count == 1 && lines[0].Discount == "10" && lines[0].DiscountPercent
            && Amount(page, "TxtTotal") == 2 * price * 0.9m, $"line discount {lines.FirstOrDefault()?.Discount}, total {Amount(page, "TxtTotal")}");

        // Amount discount on the line, entered with Enter from field to field.
        await ChooseByKeyboard(page, tea.Name);
        quantity.Text = "1";
        KeyPress(quantity, Key.Enter);
        var focusedPrice = Keyboard.FocusedElement == page.FindName("TxtEntryPrice");
        ((TextBox)page.FindName("TxtEntryDiscount")).Text = "500";
        KeyPress((TextBox)page.FindName("TxtEntryPrice"), Key.Enter);
        KeyPress((TextBox)page.FindName("TxtEntryDiscount"), Key.Enter);
        await Settle(200);
        Record("sale", Lang.Doc_DiscountAmountShort, lines.Count == 2 && lines[1].Discount == "500"
            && Amount(page, "TxtTotal") == 2 * price * 0.9m + price - 500, $"Enter moved to the price: {focusedPrice}; total {Amount(page, "TxtTotal")}");

        // A discount above the price is refused with a clear message and adds nothing.
        await ChooseByKeyboard(page, tea.Name);
        ((ComboBox)page.FindName("CmbEntryDiscountKind")).SelectedValue = false;
        ((TextBox)page.FindName("TxtEntryDiscount")).Text = AppCulture.FormatInput(price + 1);
        var refused = await Notices(() => { Press((Button)page.FindName("BtnAddLine")); return Task.CompletedTask; });
        Record("sale", Lang.Err_DiscountExceedsPrice, lines.Count == 2 && refused.Contains(Lang.Err_DiscountExceedsPrice), string.Join(" | ", refused));
        ResetEntryRow(page);

        // The invoice discount, as a percent and as an amount, and one above the total refused on saving.
        var gross = 2 * price * 0.9m + price - 500;
        var kind = (ComboBox)page.FindName("CmbHeaderDiscountKind");
        var discount = (TextBox)page.FindName("TxtDiscount");
        kind.SelectedValue = true;
        discount.Text = "10";
        await Settle(100);
        var percentNet = Amount(page, "TxtNet");
        kind.SelectedValue = false;
        discount.Text = "1000";
        await Settle(100);
        Record("sale", Lang.Doc_HeaderDiscount, percentNet == gross * 0.9m && Amount(page, "TxtNet") == gross - 1000,
            $"10% -> {percentNet}, 1000 -> {Amount(page, "TxtNet")}");
        discount.Text = AppCulture.FormatInput(gross + 1);
        var tooMuch = await Notices(() => { Press((Button)page.FindName("BtnSave")); return Task.CompletedTask; });
        Record("sale", Lang.Doc_HeaderDiscount + " > " + Lang.Doc_Total, tooMuch.Contains(Lang.Err_DiscountTooLarge) && lines.Count == 2,
            string.Join(" | ", tooMuch));
        discount.Text = "";

        // The bin of a line asks first, then the totals follow at once.
        var before = Amount(page, "TxtTotal");
        Headless.AnsweredDialog = null;
        Headless.AnswerNextDialog = true;
        Press(RowBin(page, lines[1]));
        await Settle(200);
        Record("sale", Lang.Btn_RemoveRow, lines.Count == 1 && Headless.AnsweredDialog is not null && Amount(page, "TxtTotal") == before - (price - 500),
            $"{Headless.AnsweredDialog}; total {before} -> {Amount(page, "TxtTotal")}");
        Headless.AnswerNextDialog = null;

        // A short quantity is said at once (posting would refuse it); the line can still be fixed before posting.
        await ChooseByKeyboard(page, tea.Name);
        quantity.Text = "100000";
        var shortNotice = await Notices(() => { Press((Button)page.FindName("BtnAddLine")); return Task.CompletedTask; });
        Record("sale", Lang.Warn_QuantityShort.Split('«')[0].Trim(), shortNotice.Any(n => n.StartsWith(Lang.Warn_QuantityShort.Split('«')[0])),
            string.Join(" | ", shortNotice));
        Headless.AnswerNextDialog = true;
        Press(RowBin(page, lines[^1]));
        await Settle(200);
        Headless.AnswerNextDialog = null;

        Shot(SD.Main!, "light/layout-sale");

        CashBoxOf((ComboBox)page.FindName("CmbCashBox"));

        // Receiving does not print: it keeps the typed customer in the document and brings the screen back to a new invoice,
        // where "print" prints the invoice just received.
        var printed = await FileAfter("print-*.html", () => Press((Button)page.FindName("BtnPost")), 4_000);
        await Until(() => lines.Count == 0, 15_000);
        var posted = await LatestDocument(DocumentType.Sale);
        Record("sale", Lang.Doc_Pay, printed is null && posted is { Status: DocumentStatus.Posted, CustomerName: GuestName, CustomerPhone: GuestPhone },
            $"#{posted?.Number} {posted?.CustomerName} {posted?.CustomerPhone}, {(printed is null ? "not printed" : "printed")}");
        await Settle(200);
        var printLast = (Button)page.FindName("BtnPrint");
        var last = printLast.IsVisible ? await FileAfter("print-*.html", () => Press(printLast)) : null;
        Record("sale", Lang.Btn_Print, last is not null && System.IO.File.ReadAllText(last).Contains($">{posted?.Number}<") && System.IO.File.ReadAllText(last).Contains(GuestName),
            printLast.IsVisible ? "the invoice just received, from the new form" : "no print button on the new form");
        await Settle(200);
        var fresh = lines.Count == 0 && phone.Text.Length == 0 && accounts.SelectedItem is Account { SystemCode: SystemAccounts.CashCustomer }
            && Amount(page, "TxtTotal") == 0 && ((TextBox)page.FindName("TxtEntryQuantity")).Text == "1"
            && ((TextBox)page.FindName("TxtDiscount")).Text.Length == 0 && !page.IsDirty;
        Record("sale", Lang.Btn_New + " (after posting)", fresh, $"customer {picker.SearchText}, phone '{phone.Text}', total {Amount(page, "TxtTotal")}");

        // New after edits asks first, then empties the screen in the same way.
        typedName.Text = GuestName;
        await ChooseByKeyboard(page, tea.Name);
        Press((Button)page.FindName("BtnAddLine"));
        Headless.AnswerNextDialog = true;
        Press((Button)page.FindName("BtnNew"));
        await Settle(200);
        Headless.AnswerNextDialog = null;
        Record("sale", Lang.Btn_New, lines.Count == 0 && accounts.SelectedItem is Account { SystemCode: SystemAccounts.CashCustomer }
            && picker.SearchText != GuestName, $"customer {picker.SearchText}");

        // The posted sale: print, PDF and Excel of the document.
        await SD.Main!.OpenDocument(DocumentType.Sale, posted!.Id);
        page = (PageDocument)SD.Main.CurrentPage!;
        await Until(() => page.IsReady && Lines(page).Count > 0, 10_000);
        CheckActionBar("sale (posted)", page);
        var pdf = await FileAfter("*.pdf", () => Press((Button)page.FindName("BtnPdf")), 120_000);
        Record("sale", Lang.Btn_Pdf, pdf is not null, pdf is null ? "no file" : System.IO.Path.GetFileName(pdf));
        var xlsx = await FileAfter("*.xlsx", () => Press((Button)page.FindName("BtnExcel")));
        Record("sale", Lang.Btn_Excel, xlsx is not null && ExcelHas(xlsx, tea.Name), xlsx is null ? "no file" : System.IO.Path.GetFileName(xlsx));
        Shot(SD.Main, "light/layout-sale-posted");
    }

    // ── every other list: add a line, remove it, add it again for the capture, then New ──

    private async Task ExerciseListLayout(string menu, Product tea)
    {
        var page = await OpenNew(menu);
        Press((Button)page.FindName("BtnNew"));
        CheckActionBar(menu, page);
        var lines = Lines(page);
        var chosen = await ChooseByKeyboard(page, tea.Name);
        var quantity = (TextBox)page.FindName("TxtEntryQuantity");
        quantity.Text = "3";
        var price = (TextBox)page.FindName("TxtEntryPrice");
        if (price.IsVisible && price.Text is "" or "0") price.Text = "2500";
        Press((Button)page.FindName("BtnAddLine"));
        await Settle(200);
        Record(menu, Lang.Btn_Add, chosen && lines.Count == 1 && lines[0].Quantity == "3", $"{lines.Count} line(s)");
        if (FieldShown(page, "FTotal"))
            Record(menu, Lang.Doc_Total, Amount(page, "TxtTotal") == lines.Sum(l => l.Gross) && Amount(page, "TxtTotal") > 0,
                $"total {Amount(page, "TxtTotal")}");

        Headless.AnswerNextDialog = true;
        Press(RowBin(page, lines[0]));
        await Settle(200);
        Headless.AnswerNextDialog = null;
        Record(menu, Lang.Btn_RemoveRow, lines.Count == 0 && (!FieldShown(page, "FTotal") || Amount(page, "TxtTotal") == 0),
            $"{lines.Count} line(s)");

        await ChooseByKeyboard(page, tea.Name);
        quantity.Text = "3";
        if (price.IsVisible && price.Text is "" or "0") price.Text = "2500";
        Press((Button)page.FindName("BtnAddLine"));
        await Settle(300);
        Shot(SD.Main!, $"light/layout-{menu}");

        Headless.AnswerNextDialog = true;
        Press((Button)page.FindName("BtnNew"));
        await Settle(200);
        Headless.AnswerNextDialog = null;
        Record(menu, Lang.Btn_New, lines.Count == 0 && !page.IsDirty, $"{lines.Count} line(s)");
    }

    /// <summary>The purchase return takes its lines from the chosen purchase: no entry row, its hint instead.</summary>
    private async Task ExercisePurchaseReturnLayout()
    {
        var page = await OpenNew("purchase-return");
        CheckActionBar("purchase-return", page);
        var hint = (TextBlock)page.FindName("TxtEntryHint");
        Record("purchase-return", Lang.Hint_PurchaseReturnLines, hint.IsVisible && !((FrameworkElement)page.FindName("EntryBar")).IsVisible);
        Shot(SD.Main!, "light/layout-purchase-return");
    }

    /// <summary>A posted receipt: the same action bar (only working buttons, each with a text) and its PDF.</summary>
    private async Task ExerciseVoucherLayout(SmokeData data)
    {
        await SD.Main!.OpenDocument(DocumentType.Receipt, data.PostedReceipt);
        var page = (PageVoucher)SD.Main.CurrentPage!;
        await Settle(800);
        var bar = (Panel)((FrameworkElement)page.FindName("BtnPost")).Parent;
        var shown = bar.Children.OfType<Button>().Where(b => b.Visibility == Visibility.Visible).ToList();
        Record("receipt", "action bar", shown.All(b => b.Content is string { Length: > 0 } && b.IsEnabled)
            && !((Button)page.FindName("BtnPost")).IsVisible, string.Join(" ", shown.Select(b => b.Content)));
        // The file appears before the export reports it: wait for its notice too, or it may land after the sign-out
        // that follows, as a dialog.
        var saved = false;
        var savedPrefix = Lang.Export_Saved.Split('{')[0];
        var before = Headless.Notice;
        Headless.Notice = m => { before?.Invoke(m); if (m.StartsWith(savedPrefix)) saved = true; };
        string? pdf;
        try
        {
            pdf = await FileAfter("*.pdf", () => Press((Button)page.FindName("BtnPdf")), 120_000);
            await Until(() => saved, 30_000);
        }
        finally { Headless.Notice = before; }
        Record("receipt", Lang.Btn_Pdf, pdf is not null && saved, pdf is null ? "no file" : System.IO.Path.GetFileName(pdf));
        Shot(SD.Main, "light/layout-receipt");
    }

    // ── helpers ──────────────────────────────────────────────────

    /// <summary>Every button left in the action bar shows a text, and only buttons that work for the document show.</summary>
    private void CheckActionBar(string screen, PageDocument page)
    {
        var bar = (Panel)page.FindName("ActionBar");
        var shown = bar.Children.OfType<Button>().Where(b => b.Visibility == Visibility.Visible).ToList();
        var silent = shown.Where(b => b.Content is not string { Length: > 0 }).Select(b => b.Name).ToList();
        var dead = shown.Where(b => !b.IsEnabled).Select(b => b.Name).ToList();
        Record(screen, "action bar", silent.Count == 0 && dead.Count == 0,
            $"{string.Join(" ", shown.Select(b => b.Content))}{(silent.Count + dead.Count > 0 ? " | without text: " + string.Join(",", silent) + " disabled: " + string.Join(",", dead) : "")}");
    }

    /// <summary>Types the name in the product search, then arrow down and Enter in the results, as a person would.</summary>
    private static async Task<bool> ChooseByKeyboard(PageDocument page, string name)
    {
        var picker = (ProductSearchPicker)page.FindName("ProductPicker");
        var box = (TextBox)picker.FindName("SearchBox");
        var list = (ListBox)picker.FindName("ResultsList");
        picker.FocusSearch();
        box.Text = "";
        box.Text = name;
        if (!await Until(() => picker.IsPopupOpen && list.Items.Count > 0, 10_000)) return false;
        await Settle(100);
        KeyPress(box, Key.Down);
        KeyPress(list, Key.Enter);
        var unit = (ComboBox)page.FindName("CmbEntryUnit");
        return await Until(() => unit.SelectedValue is int && !picker.IsPopupOpen, 5_000);
    }

    private static void ResetEntryRow(PageDocument page)
    {
        var box = (TextBox)((ProductSearchPicker)page.FindName("ProductPicker")).FindName("SearchBox");
        box.Text = "";
    }

    private static void KeyPress(UIElement target, Key key)
    {
        var source = PresentationSource.FromVisual((System.Windows.Media.Visual)target) ?? throw new InvalidOperationException("no presentation source");
        var preview = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        target.RaiseEvent(preview);
        if (preview.Handled) return;
        target.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = Keyboard.KeyDownEvent });
    }

    /// <summary>The notices shown while the action runs (errors included, which then do not fail the run: they are expected).</summary>
    private async Task<List<string>> Notices(Func<Task> act)
    {
        var seen = new List<string>();
        var report = Headless.Report;
        Headless.Notice = seen.Add;
        Headless.Report = (kind, message) => { if (kind != "toast") report?.Invoke(kind, message); };
        try
        {
            await act();
            await Settle(300);
        }
        finally
        {
            Headless.Report = report;
            Headless.Notice = null;
        }
        return seen;
    }

    private static Button RowBin(PageDocument page, LineVm line)
    {
        var grid = (DataGrid)page.FindName("LinesGrid");
        grid.ScrollIntoView(line);
        grid.UpdateLayout();
        var row = (DataGridRow)grid.ItemContainerGenerator.ContainerFromItem(line);
        return Descendants<Button>(row).First(b => Equals(b.ToolTip, Lang.Btn_RemoveRow));
    }

    private static decimal Amount(PageDocument page, string name)
    {
        var text = ((TextBlock)page.FindName(name)).Text;
        var digits = new string(text.Where(c => char.IsDigit(c) || c is '.' or '-').ToArray());
        return decimal.TryParse(digits, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : -1;
    }

    private static bool FieldShown(PageDocument page, string name) =>
        page.FindName(name) is FrameworkElement { Visibility: Visibility.Visible } f
        && ((FrameworkElement)page.FindName("AmountsPanel")).Visibility == Visibility.Visible && f.IsVisible;

    private static bool ExcelHas(string path, string text)
    {
        using var book = new ClosedXML.Excel.XLWorkbook(path);
        return book.Worksheets.First().CellsUsed().Any(c => c.GetString().Contains(text));
    }
}
