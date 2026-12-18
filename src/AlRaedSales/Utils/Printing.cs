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

    /// <summary>The shop's name (or the program's, until it is set), with its phone and address under it.</summary>
    private static string StoreHeader()
    {
        var sb = new StringBuilder($"<h1>{E(string.IsNullOrWhiteSpace(Store.Name) ? Lang.AppTitle : Store.Name)}</h1>");
        var contact = string.Join(" · ", new[] { Store.Phone, Store.Address }.Where(x => !string.IsNullOrWhiteSpace(x)));
        if (contact.Length > 0) sb.Append($"<div class=\"muted\">{E(contact)}</div>");
        return sb.ToString();
    }

    private static string StoreFooter() => string.IsNullOrWhiteSpace(Store.InvoiceFooter) ? ""
        : $"<p class=\"footer\">{E(Store.InvoiceFooter)}</p>";

    private const string BaseCss = """
        body{font-family:'Cairo','Segoe UI',Tahoma,sans-serif;direction:rtl;margin:24px;font-size:13px}
        h1{font-size:20px;margin:0 0 4px} .muted{opacity:.7} table{width:100%;border-collapse:collapse;margin-top:16px}
        th,td{border-bottom:1px solid silver;padding:6px 8px;text-align:right} th{background:whitesmoke}
        .num{direction:ltr;text-align:left;font-variant-numeric:tabular-nums} .totals{margin-top:16px;width:320px;margin-right:auto}
        .totals td{border:none;padding:3px 8px} .big{font-size:16px;font-weight:700} .footer{margin-top:20px;text-align:center;opacity:.8}
        .doc{margin-top:6px} h2{font-size:16px;margin:14px 0 2px} thead{display:table-header-group} tr{page-break-inside:avoid}
        .printed{margin-top:18px;font-size:11px} @media print{body{margin:8mm}}
        """;

    public static string DocumentHtml(Document d)
    {
        var c = d.Currency;
        string M(decimal v) => AppCulture.FormatMoney(v, c);
        var sb = new StringBuilder();
        sb.Append($"<!doctype html><html lang=\"ar\" dir=\"rtl\"><head><meta charset=\"utf-8\"><title>{E(EnumText.For(d.Type))} {d.Number}</title><style>{Css}</style></head>");
        sb.Append("<body onload=\"window.print()\">");
        sb.Append(StoreHeader()).Append($"<div class=\"muted doc\">{E(EnumText.For(d.Type))} &nbsp; <b class=\"num\">#{d.Number}</b> &nbsp; {d.Date:yyyy/MM/dd}</div>");
        var transfer = d.Type == DocumentType.AccountTransfer;
        var accountName = d.CustomerName ?? d.Account?.Name;
        if (accountName is not null)
            sb.Append($"<div>{E(transfer ? Lang.Vch_FromAccount : Lang.Lbl_Account)}: <b>{E(accountName)}</b></div>");
        if (transfer && d.TargetAccount is not null)
            sb.Append($"<div>{E(Lang.Vch_ToAccount)}: <b>{E(d.TargetAccount.Name)}</b></div>");
        if (!string.IsNullOrWhiteSpace(d.CustomerPhone))
            sb.Append($"<div>{E(Lang.Lbl_Phone)}: <b>{E(d.CustomerPhone)}</b></div>");
        if (d.ReversalOfId is not null) sb.Append($"<div><b>{E(Lang.Doc_StatusReversed)}</b></div>");

        if (d.Lines.Count > 0)
        {
            sb.Append($"<table><tr><th>{E(Lang.Lbl_ProductName)}</th><th>{E(Lang.Lbl_UnitName)}</th><th>{E(Lang.Doc_Quantity)}</th>")
              .Append($"<th>{E(Lang.Lbl_Price)}</th><th>{E(Lang.Doc_UnitDiscount)}</th><th>{E(Lang.Doc_LineTotal)}</th></tr>");
            foreach (var l in d.Lines)
                sb.Append($"<tr><td>{E(l.Product?.Name)}</td><td>{E(l.Unit?.Name)}</td><td class=\"num\">{AppCulture.FormatQuantity(l.Quantity)}</td>")
                  .Append($"<td class=\"num\">{M(l.Price)}</td><td class=\"num\">{M(l.LineDiscount)}</td><td class=\"num\">{M(l.NetAmount)}</td></tr>");
            sb.Append("</table>");
            var gross = d.Lines.Sum(l => l.Quantity * (l.Price - l.LineDiscount));
            sb.Append("<table class=\"totals\">")
              .Append($"<tr><td>{E(Lang.Doc_Total)}</td><td class=\"num\">{M(gross)}</td></tr>")
              .Append($"<tr><td>{E(Lang.Doc_HeaderDiscount)}</td><td class=\"num\">{M(d.HeaderDiscount)}</td></tr>")
              .Append($"<tr class=\"big\"><td>{E(Lang.Doc_Net)}</td><td class=\"num\">{M(d.LinesNet)}</td></tr>")
              .Append($"<tr><td>{E(Lang.Doc_Paid)}</td><td class=\"num\">{M(d.Paid)}</td></tr>")
              .Append($"<tr><td>{E(Lang.Doc_Remaining)}</td><td class=\"num\">{M(d.LinesNet - d.Paid)}</td></tr></table>");
        }
        else if (transfer)
        {
            sb.Append("<table class=\"totals\">")
              .Append($"<tr class=\"big\"><td>{E(Lang.Lbl_AmountIqd)}</td><td class=\"num\">{AppCulture.FormatMoney(d.Amount, Currency.IQD)}</td></tr>")
              .Append($"<tr class=\"big\"><td>{E(Lang.Lbl_AmountUsd)}</td><td class=\"num\">{AppCulture.FormatMoney(d.UsdAmount, Currency.USD)}</td></tr>")
              .Append("</table>");
        }
        else
        {
            sb.Append($"<table class=\"totals\"><tr class=\"big\"><td>{E(Lang.Lbl_Amount)}</td><td class=\"num\">{M(d.Amount)}</td></tr></table>");
        }
        if (!string.IsNullOrWhiteSpace(d.Notes)) sb.Append($"<p>{E(Lang.Lbl_Notes)}: {E(d.Notes)}</p>");
        sb.Append(StoreFooter()).Append("</body></html>");
        return sb.ToString();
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
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    }
}
