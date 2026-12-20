using System.Diagnostics;
using System.IO;
using System.Net;
using System.Text;
using Domain.Models;
using EntityDB.ServicesFolder.Posting;
using Utility;
using Utility.Properties.Langs;

namespace AlRaedSales.Utils;

/// <summary>
/// Printing through an HTML template opened in the default browser (docs/02: no commercial report library).
/// Reprinting always comes from the stored document, so a failed print never changes anything (analysis p.5).
/// </summary>
public static class Printing
{
    private static string E(string? s) => WebUtility.HtmlEncode(s ?? "");

    /// <summary>The shop at the top of every printout; loaded at sign-in and after it is edited in the settings.</summary>
    public static StoreProfile Store { get; set; } = new();

    /// <summary>The style for this device's paper: A4 pages, or an 80 mm receipt roll.</summary>
    /// <summary>The print style for this device's paper (shared with the exports).</summary>
    public static string PageCss => Css;

    /// <summary>The shop block at the top of a printout.</summary>
    public static string StoreHeaderHtml() => StoreHeader();

    private static string Css => SD.Prefs.PaperSize == PaperSize.Receipt80
        ? BaseCss + "@page{size:80mm auto;margin:3mm} body{margin:0;font-size:11px;width:74mm} h1{font-size:15px}"
          + " th,td{padding:3px 2px} .totals{width:100%} @media print{body{margin:0}}"
        : BaseCss;

    /// <summary>The shop's name (or the program's, until it is set), with its phone and address under it, beside its logo.</summary>
    private static string StoreHeader()
    {
        var sb = new StringBuilder($"<div style=\"display:flex;align-items:center;gap:12px\">{Logo(56)}<div>");
        sb.Append($"<h1>{E(string.IsNullOrWhiteSpace(Store.Name) ? Lang.AppTitle : Store.Name)}</h1>");
        var contact = string.Join(" · ", new[] { Store.Phone, Store.Address }.Where(x => !string.IsNullOrWhiteSpace(x)));
        if (contact.Length > 0) sb.Append($"<div class=\"muted\">{E(contact)}</div>");
        return sb.Append("</div></div>").ToString();
    }

    /// <summary>The shop's logo as an inline picture at most <paramref name="height"/> pixels high; empty when there is none.</summary>
    private static string Logo(int height, string style = "")
    {
        if (Store.Logo is not { Length: > 0 } logo) return "";
        var mime = logo[0] == 0x89 ? "image/png" : "image/jpeg";
        return $"<img src=\"data:{mime};base64,{Convert.ToBase64String(logo)}\" alt=\"\" style=\"max-height:{height}px;max-width:{height * 3}px;{style}\">";
    }


    private const string BaseCss = """
        body{font-family:'Cairo','Segoe UI',Tahoma,sans-serif;direction:rtl;margin:24px;font-size:13px}
        h1{font-size:20px;margin:0 0 4px} .muted{opacity:.7} table{width:100%;border-collapse:collapse;margin-top:16px}
        th,td{border-bottom:1px solid silver;padding:6px 8px;text-align:right} th{background:whitesmoke}
        .num{direction:ltr;text-align:left;font-variant-numeric:tabular-nums} .totals{margin-top:16px;width:320px;margin-right:auto}
        .totals td{border:none;padding:3px 8px} .big{font-size:16px;font-weight:700} .footer{margin-top:20px;text-align:center;opacity:.8}
        .doc{margin-top:6px} h2{font-size:16px;margin:14px 0 2px} thead{display:table-header-group} tr{page-break-inside:avoid}
        .printed{margin-top:18px;font-size:11px} @media print{body{margin:8mm}}
        """;

    /// <summary>
    /// A stored document as a printout for this device's paper: an A4 invoice (store and document blocks, the party,
    /// numbered lines, totals, signatures) or an 80 mm receipt (one column, each line under its product).
    /// </summary>
    public static string DocumentHtml(Document d) => SD.Prefs.PaperSize == PaperSize.Receipt80 ? ReceiptHtml(d) : InvoiceHtml(d);

    private const string InvoiceCss = """
        body{font-family:'Cairo','Segoe UI',Tahoma,sans-serif;direction:rtl;margin:0;font-size:13px;color:#1b1f24}
        @page{size:A4;margin:12mm} .num{direction:ltr;unicode-bidi:embed;font-variant-numeric:tabular-nums}
        .top{display:flex;justify-content:space-between;align-items:flex-start;border-bottom:2px solid #1b1f24;padding-bottom:10px}
        .top h1{font-size:22px;margin:0 0 4px} .muted{color:#5b6470}
        .docbox{border:1px solid #c9ced6;border-radius:6px;min-width:220px} .docbox .title{background:#1b1f24;color:#fff;font-weight:700;
        font-size:16px;text-align:center;padding:6px;border-radius:5px 5px 0 0} .docbox table{width:100%;border-collapse:collapse}
        .docbox td{padding:4px 10px;border-top:1px solid #e3e6ea} .docbox td:last-child{text-align:left;font-weight:700}
        .party{display:grid;grid-template-columns:repeat(3,1fr);gap:6px 18px;margin:12px 0;padding:10px;background:#f4f5f7;border-radius:6px}
        .party span{color:#5b6470;margin-left:6px}
        table.lines{width:100%;border-collapse:collapse} table.lines th{background:#1b1f24;color:#fff;padding:7px 8px;text-align:right;font-weight:600}
        table.lines td{padding:6px 8px;border-bottom:1px solid #e3e6ea} table.lines tr:nth-child(even) td{background:#fafbfc}
        table.lines td.num,table.lines th.num{text-align:left} thead{display:table-header-group} tr{page-break-inside:avoid}
        .bottom{display:flex;justify-content:space-between;gap:24px;margin-top:14px;page-break-inside:avoid}
        .notes{flex:1} table.totals{width:300px;border-collapse:collapse} table.totals td{padding:5px 10px}
        table.totals td:last-child{text-align:left} table.totals tr.big td{background:#1b1f24;color:#fff;font-size:16px;font-weight:700}
        table.totals tr.due td{border-top:2px solid #1b1f24;font-weight:700}
        .badge{display:inline-block;padding:2px 10px;border-radius:10px;background:#fde8e8;color:#b42318;font-weight:700}
        .sign{display:flex;justify-content:space-between;margin-top:56px;page-break-inside:avoid}
        .sign div{width:200px;border-top:1px solid #5b6470;text-align:center;padding-top:4px;color:#5b6470}
        .footer{margin-top:28px;text-align:center;color:#5b6470;border-top:1px dashed #c9ced6;padding-top:8px}
        """;

    private const string ReceiptCss = """
        body{font-family:'Cairo','Segoe UI',Tahoma,sans-serif;direction:rtl;margin:0;font-size:11.5px;width:72mm;color:#000}
        @page{size:80mm auto;margin:3mm 4mm} .num{direction:ltr;unicode-bidi:embed} .c{text-align:center}
        h1{font-size:16px;margin:0} .rule{border-top:1px dashed #000;margin:6px 0} .row{display:flex;justify-content:space-between;gap:6px}
        .title{font-weight:700;font-size:13px} .item{margin:3px 0} .item .name{font-weight:600}
        .big{font-size:14px;font-weight:700} .badge{border:1px solid #000;padding:0 6px;font-weight:700}
        """;

    /// <summary>A line as typed: quantity times its price after its own discount (the invoice discount is shown once, under the lines).</summary>
    private static decimal LineAmount(DocumentLine l) => l.Quantity * (l.Price - l.LineDiscount);

    private static string Money(Document d, decimal v) => AppCulture.FormatMoney(v, d.Currency);

    /// <summary>The label of the document's account: customer, supplier, or plain account.</summary>
    private static string PartyLabel(Document d) => d.Type switch
    {
        DocumentType.Sale or DocumentType.SaleReturn or DocumentType.Quotation or DocumentType.InstallmentPlan
            or DocumentType.InstallmentDiscount => Lang.Lbl_Customer,
        DocumentType.Purchase or DocumentType.PurchaseReturn => Lang.Lbl_Supplier,
        DocumentType.AccountTransfer => Lang.Vch_FromAccount,
        _ => Lang.Lbl_Account,
    };

    /// <summary>Paid and remaining mean something only where money changes hands with the party.</summary>
    private static bool HasPayment(Document d) =>
        d.Type is DocumentType.Sale or DocumentType.SaleReturn or DocumentType.Purchase or DocumentType.PurchaseReturn;

    /// <summary>The party block: who the document is for and where it was kept, without empty fields.</summary>
    private static List<(string Label, string Value)> PartyFields(Document d)
    {
        var f = new List<(string, string)>();
        if ((d.CustomerName ?? d.Account?.Name) is { } name) f.Add((PartyLabel(d), name));
        if (d.Type == DocumentType.AccountTransfer && d.TargetAccount is not null) f.Add((Lang.Vch_ToAccount, d.TargetAccount.Name));
        if (!string.IsNullOrWhiteSpace(d.CustomerPhone)) f.Add((Lang.Lbl_Phone, d.CustomerPhone));
        if (!string.IsNullOrWhiteSpace(d.CustomerAddress)) f.Add((Lang.Lbl_Address, d.CustomerAddress));
        if (d.Warehouse is not null) f.Add((Lang.Lbl_Warehouse, d.Warehouse.Name));
        if (d.TargetWarehouse is not null) f.Add((Lang.Lbl_TargetWarehouse, d.TargetWarehouse.Name));
        if (d.CashBox is not null) f.Add((Lang.Lbl_CashBox, d.CashBox.Name));
        if (d.Currency != Currency.IQD) f.Add((Lang.Lbl_Currency, EnumText.For(d.Currency)));
        return f;
    }

    /// <summary>Total before the invoice discount, the discount, the net, and (for sales and purchases) paid and remaining.</summary>
    private static List<(string Label, decimal Value, string Css)> Totals(Document d)
    {
        var t = new List<(string, decimal, string)>();
        if (d.Lines.Count == 0)
        {
            if (d.Type == DocumentType.AccountTransfer)
            {
                t.Add((Lang.Lbl_AmountIqd, d.Amount, "big"));
                if (d.UsdAmount != 0) t.Add((Lang.Lbl_AmountUsd, d.UsdAmount, "big usd"));
            }
            else t.Add((Lang.Lbl_Amount, d.Amount, "big"));
            return t;
        }
        var gross = d.Lines.Sum(LineAmount);
        if (d.HeaderDiscount != 0)
        {
            t.Add((Lang.Doc_Total, gross, ""));
            t.Add((Lang.Doc_HeaderDiscount, d.HeaderDiscount, ""));
        }
        t.Add((Lang.Doc_Net, d.LinesNet, "big"));
        if (HasPayment(d))
        {
            t.Add((Lang.Doc_Paid, d.Paid, ""));
            t.Add((Lang.Doc_Remaining, d.LinesNet - d.Paid, "due"));
        }
        return t;
    }

    private static string TotalText(Document d, decimal v, string css) =>
        css.Contains("usd") ? AppCulture.FormatMoney(v, Currency.USD) : Money(d, v);

    private static string Head(Document d, string css) =>
        $"<!doctype html><html lang=\"ar\" dir=\"rtl\"><head><meta charset=\"utf-8\"><title>{E(EnumText.For(d.Type))} {d.Number}</title>"
        + $"<style>{css}</style></head><body onload=\"window.print()\">";

    private static string InvoiceHtml(Document d)
    {
        var sb = new StringBuilder(Head(d, InvoiceCss));
        var contact = string.Join(" · ", new[] { Store.Phone, Store.Address }.Where(x => !string.IsNullOrWhiteSpace(x)));
        sb.Append($"<div class=\"top\"><div style=\"display:flex;gap:14px;align-items:flex-start\">{Logo(70)}<div>")
          .Append($"<h1>{E(string.IsNullOrWhiteSpace(Store.Name) ? Lang.AppTitle : Store.Name)}</h1>")
          .Append(contact.Length > 0 ? $"<div class=\"muted\">{E(contact)}</div>" : "")
          .Append(d.ReversalOfId is not null ? $"<div style=\"margin-top:6px\"><span class=\"badge\">{E(Lang.Doc_StatusReversed)}</span></div>" : "")
          .Append("</div></div><div class=\"docbox\">")
          .Append($"<div class=\"title\">{E(EnumText.For(d.Type))}</div><table>")
          .Append($"<tr><td>{E(Lang.Col_Number)}</td><td class=\"num\">{d.Number}</td></tr>")
          .Append($"<tr><td>{E(Lang.Lbl_Date)}</td><td class=\"num\">{d.Date:yyyy/MM/dd}</td></tr>")
          .Append("</table></div></div>");

        var party = PartyFields(d);
        if (party.Count > 0)
        {
            sb.Append("<div class=\"party\">");
            foreach (var (label, value) in party) sb.Append($"<div><span>{E(label)}:</span><b>{E(value)}</b></div>");
            sb.Append("</div>");
        }

        if (d.Lines.Count > 0)
        {
            var discounts = d.Lines.Any(l => l.LineDiscount != 0);
            sb.Append($"<table class=\"lines\"><thead><tr><th>{E(Lang.Lbl_RowNumber)}</th><th>{E(Lang.Lbl_ProductName)}</th>")
              .Append($"<th>{E(Lang.Lbl_UnitName)}</th><th class=\"num\">{E(Lang.Doc_Quantity)}</th><th class=\"num\">{E(Lang.Lbl_Price)}</th>")
              .Append(discounts ? $"<th class=\"num\">{E(Lang.Doc_UnitDiscount)}</th>" : "")
              .Append($"<th class=\"num\">{E(Lang.Doc_LineTotal)}</th></tr></thead><tbody>");
            var n = 0;
            foreach (var l in d.Lines)
                sb.Append($"<tr><td>{++n}</td><td>{E(l.Product?.Name)}</td><td>{E(l.Unit?.Name)}</td>")
                  .Append($"<td class=\"num\">{AppCulture.FormatQuantity(l.Quantity)}</td><td class=\"num\">{Money(d, l.Price)}</td>")
                  .Append(discounts ? $"<td class=\"num\">{Money(d, l.LineDiscount)}</td>" : "")
                  .Append($"<td class=\"num\">{Money(d, LineAmount(l))}</td></tr>");
            sb.Append("</tbody></table>");
        }

        sb.Append("<div class=\"bottom\"><div class=\"notes\">");
        if (d.Lines.Count > 0) sb.Append($"<div class=\"muted\">{E(string.Format(Lang.Print_ItemsCount, d.Lines.Count))}</div>");
        if (!string.IsNullOrWhiteSpace(d.Notes)) sb.Append($"<p><b>{E(Lang.Lbl_Notes)}:</b> {E(d.Notes)}</p>");
        sb.Append("</div><table class=\"totals\">");
        foreach (var (label, value, css) in Totals(d))
            sb.Append($"<tr class=\"{css}\"><td>{E(label)}</td><td class=\"num\">{TotalText(d, value, css)}</td></tr>");
        sb.Append("</table></div>");

        sb.Append($"<div class=\"sign\"><div>{E(Lang.Print_SignReceiver)}</div><div>{E(Lang.Print_SignAccountant)}</div></div>");
        if (!string.IsNullOrWhiteSpace(Store.InvoiceFooter)) sb.Append($"<div class=\"footer\">{E(Store.InvoiceFooter)}</div>");
        sb.Append($"<div class=\"muted\" style=\"font-size:10px;margin-top:6px\">{E(string.Format(Lang.Export_PrintedAt, DateTime.Now.ToString("yyyy/MM/dd HH:mm", AppCulture.Culture)))}</div>");
        return sb.Append("</body></html>").ToString();
    }

    private static string ReceiptHtml(Document d)
    {
        var sb = new StringBuilder(Head(d, ReceiptCss));
        // A thermal printer prints in black only: the logo is printed in greys.
        sb.Append($"<div class=\"c\">{Logo(54, "display:block;margin:0 auto 4px;filter:grayscale(1)")}<h1>{E(string.IsNullOrWhiteSpace(Store.Name) ? Lang.AppTitle : Store.Name)}</h1>");
        foreach (var x in new[] { Store.Phone, Store.Address }.Where(x => !string.IsNullOrWhiteSpace(x))) sb.Append($"<div>{E(x)}</div>");
        sb.Append("</div><div class=\"rule\"></div>")
          .Append($"<div class=\"row title\"><span>{E(EnumText.For(d.Type))}</span><span class=\"num\">#{d.Number}</span></div>")
          .Append($"<div class=\"row\"><span>{E(Lang.Lbl_Date)}</span><span class=\"num\">{d.Date:yyyy/MM/dd}</span></div>");
        if (d.ReversalOfId is not null) sb.Append($"<div class=\"c\"><span class=\"badge\">{E(Lang.Doc_StatusReversed)}</span></div>");
        foreach (var (label, value) in PartyFields(d).Where(f => f.Label != Lang.Lbl_Warehouse))
            sb.Append($"<div class=\"row\"><span>{E(label)}</span><b>{E(value)}</b></div>");
        sb.Append("<div class=\"rule\"></div>");

        foreach (var l in d.Lines)
        {
            var price = l.LineDiscount != 0 ? $"{Money(d, l.Price)} - {Money(d, l.LineDiscount)}" : Money(d, l.Price);
            sb.Append($"<div class=\"item\"><div class=\"name\">{E(l.Product?.Name)} <span style=\"font-weight:400\">({E(l.Unit?.Name)})</span></div>")
              .Append($"<div class=\"row\"><span class=\"num\">{AppCulture.FormatQuantity(l.Quantity)} &#215; {price}</span>")
              .Append($"<span class=\"num\">{Money(d, LineAmount(l))}</span></div></div>");
        }
        if (d.Lines.Count > 0) sb.Append("<div class=\"rule\"></div>");

        foreach (var (label, value, css) in Totals(d))
            sb.Append($"<div class=\"row{(css.Contains("big") ? " big" : "")}\"><span>{E(label)}</span><span class=\"num\">{TotalText(d, value, css)}</span></div>");
        if (!string.IsNullOrWhiteSpace(d.Notes)) sb.Append($"<div class=\"rule\"></div><div>{E(d.Notes)}</div>");
        if (!string.IsNullOrWhiteSpace(Store.InvoiceFooter)) sb.Append($"<div class=\"rule\"></div><div class=\"c\">{E(Store.InvoiceFooter)}</div>");
        return sb.Append("</body></html>").ToString();
    }

    /// <summary>A label to print: the product and unit, its price, and the barcode drawn under it with its digits.</summary>
    public sealed record Label(string Product, string Unit, string Price, string Code);

    /// <summary>
    /// Barcode labels, 48 x 28 mm each, laid out across the page (A4 sheets of labels, or one per row on a label roll);
    /// each label repeats as many times as asked.
    /// </summary>
    public static string LabelsHtml(IEnumerable<(Label Label, int Copies)> labels)
    {
        const string css = """
            body{font-family:'Cairo','Segoe UI',Tahoma,sans-serif;direction:rtl;margin:6mm}
            .labels{display:flex;flex-wrap:wrap;gap:2mm} .label{width:48mm;height:28mm;border:1px dashed silver;padding:1.5mm 2mm;
            box-sizing:border-box;text-align:center;overflow:hidden;page-break-inside:avoid}
            .n{font-size:10px;font-weight:700;white-space:nowrap;overflow:hidden;text-overflow:ellipsis}
            .p{font-size:11px;font-weight:700;direction:ltr} .c{font-family:Consolas,monospace;font-size:9px;direction:ltr;letter-spacing:1px}
            svg{display:block;margin:1mm auto 0;max-width:100%} @media print{body{margin:0} .label{border:none}}
            """;
        var sb = new StringBuilder();
        sb.Append($"<!doctype html><html lang=\"ar\" dir=\"rtl\"><head><meta charset=\"utf-8\"><title>{E(Lang.Labels_Title)}</title><style>{css}</style></head>");
        sb.Append("<body onload=\"window.print()\"><div class=\"labels\">");
        foreach (var (l, copies) in labels)
            for (var i = 0; i < copies; i++)
                sb.Append($"<div class=\"label\"><div class=\"n\">{E(l.Product)} — {E(l.Unit)}</div><div class=\"p\">{E(l.Price)}</div>")
                  .Append(Barcode.Svg(l.Code, 11)).Append($"<div class=\"c\">{E(l.Code)}</div></div>");
        sb.Append("</div></body></html>");
        return sb.ToString();
    }

    /// <summary>A report table as printable HTML (headers and rows already formatted).</summary>
    public static string TableHtml(string title, string subtitle, IReadOnlyList<string> headers, IEnumerable<IReadOnlyList<string>> rows,
        IEnumerable<(string Label, string Value)>? summary = null)
    {
        var sb = new StringBuilder();
        sb.Append($"<!doctype html><html lang=\"ar\" dir=\"rtl\"><head><meta charset=\"utf-8\"><title>{E(title)}</title><style>{Css}</style></head>");
        sb.Append("<body onload=\"window.print()\">").Append(StoreHeader())
          .Append($"<h2>{E(title)}</h2><div class=\"muted\">{E(subtitle)}</div><table><tr>");
        foreach (var h in headers) sb.Append($"<th>{E(h)}</th>");
        sb.Append("</tr>");
        foreach (var r in rows)
        {
            sb.Append("<tr>");
            foreach (var cell in r) sb.Append($"<td>{E(cell)}</td>");
            sb.Append("</tr>");
        }
        sb.Append("</table>");
        if (summary is not null)
        {
            sb.Append("<table class=\"totals\">");
            foreach (var (label, value) in summary)
                sb.Append($"<tr><td>{E(label)}</td><td class=\"num\">{E(value)}</td></tr>");
            sb.Append("</table>");
        }
        sb.Append("</body></html>");
        return sb.ToString();
    }

    public static void Open(string html)
    {
        var dir = Headless.Active && Headless.FileDir is { } smoke ? smoke : Path.Combine(Path.GetTempPath(), "AlRaedSales");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, $"print-{DateTime.Now:yyyyMMdd-HHmmss-fff}.html");
        File.WriteAllText(path, html, new UTF8Encoding(true));
        if (Headless.Active) return; // the smoke check keeps the page and opens no browser
        if (SD.Prefs.DirectPrint)
        {
            _ = PrintDirect(html, path);
            return;
        }
        OpenInBrowser(path);
    }

    private static void OpenInBrowser(string path) => Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });

    /// <summary>Sends the page to the chosen printer; if that fails (no printer, no WebView2), the browser opens as before.</summary>
    private static async Task PrintDirect(string html, string path)
    {
        try
        {
            if (await DirectPrinter.Print(html, SD.Prefs.PrinterName, SD.Prefs.PaperSize == PaperSize.Receipt80))
            {
                SD.Notify(Lang.Msg_SentToPrinter, NotifyKind.Success);
                return;
            }
        }
        catch (Exception ex)
        {
            ErrorLog.Write(ex);
        }
        SD.Notify(Lang.Err_DirectPrintFailed, NotifyKind.Info);
        OpenInBrowser(path);
    }
}
