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

    /// <summary>
    /// The A4 invoice: a band in the program's main colour, the shop and the document's title at the top, a card for the
    /// party and one for the document, the lines under a tinted header, and the totals with the net on the main colour.
    /// Colours print as shown, and the program's own font is embedded so a PDF looks the same on every computer.
    /// </summary>
    private const string InvoiceCss = """
        @page{size:A4;margin:11mm 12mm}
        :root{--ink:#1b1f24;--muted:#5b6470;--line:#e4e7ec;--panel:#f6f7f9;--danger:#b42318;--ok:#1e8e5a}
        *{box-sizing:border-box} html{-webkit-print-color-adjust:exact;print-color-adjust:exact}
        body{font-family:'Cairo Doc','Cairo','Segoe UI',Tahoma,sans-serif;direction:rtl;margin:0;font-size:12.5px;color:var(--ink);line-height:1.55}
        .num{direction:ltr;unicode-bidi:embed;font-variant-numeric:tabular-nums} .muted{color:var(--muted)}
        .band{height:6px;border-radius:3px;background:var(--brand);margin-bottom:16px}
        .top{display:flex;justify-content:space-between;align-items:flex-start;gap:24px}
        .shop{display:flex;gap:14px;align-items:center} .shop h1{font-size:20px;font-weight:700;margin:0;line-height:1.3}
        .shop .muted{font-size:11.5px}
        .title{text-align:left} .title h2{margin:0;font-size:26px;font-weight:700;color:var(--brand);line-height:1.2}
        .chips{display:flex;gap:6px;justify-content:flex-end;margin-top:8px;flex-wrap:wrap}
        .chip{border:1px solid var(--line);border-radius:999px;padding:2px 12px;font-size:11.5px;color:var(--muted)}
        .chip b{font-weight:700;margin-right:6px;color:var(--ink)} .chip.warn{border-color:var(--danger);color:var(--danger);font-weight:700}
        .cards{display:grid;grid-template-columns:3fr 2fr;gap:12px;margin:18px 0 14px} .cards.one{grid-template-columns:1fr}
        .card{border:1px solid var(--line);border-radius:10px;padding:10px 14px;background:var(--panel)}
        .card h3{margin:0 0 4px;font-size:11px;font-weight:700;color:var(--brand)} .card .lead{font-size:15px;font-weight:700;margin-bottom:2px}
        .card .row{display:flex;justify-content:space-between;gap:12px;padding:1px 0} .card .row span{color:var(--muted)}
        .card .row b{font-weight:600;text-align:left}
        table.lines{width:100%;border-collapse:separate;border-spacing:0;border:1px solid var(--line);border-radius:10px;overflow:hidden}
        table.lines th{background:var(--brand-soft);color:var(--brand);font-weight:700;font-size:11.5px;padding:8px 10px;text-align:right}
        table.lines td{padding:7px 10px;border-top:1px solid var(--line)} table.lines tr:nth-child(even) td{background:var(--panel)}
        table.lines .num{text-align:left} table.lines td.n{color:var(--muted);width:30px} table.lines td.name{font-weight:600}
        thead{display:table-header-group} tr{page-break-inside:avoid}
        .bottom{display:flex;justify-content:space-between;align-items:flex-start;gap:24px;margin-top:14px;page-break-inside:avoid}
        .notes{flex:1} .notes .card{background:transparent;margin-top:8px}
        .totals{width:300px;border:1px solid var(--line);border-radius:10px;overflow:hidden}
        .totals .row{display:flex;justify-content:space-between;gap:12px;padding:6px 14px} .totals .row+.row{border-top:1px solid var(--line)}
        .totals .net{background:var(--brand);color:#fff;font-size:16px;font-weight:700}
        .totals .due b{color:var(--danger)} .totals .settled b{color:var(--ok)}
        .sign{display:flex;justify-content:space-between;margin-top:48px;page-break-inside:avoid}
        .sign div{width:190px;border-top:1px solid var(--muted);text-align:center;padding-top:4px;color:var(--muted);font-size:11.5px}
        .footer{margin-top:26px;padding-top:8px;border-top:1px solid var(--line);display:flex;justify-content:space-between;gap:12px;
        color:var(--muted);font-size:10.5px} .footer .thanks{color:var(--ink);font-weight:600;font-size:12px}
        """;

    /// <summary>
    /// The 80 mm receipt, in the spirit of the A4 invoice but in black only (a thermal printer): the program's own font,
    /// the document's title on a black bar, each line under its product with dotted rules between, and the net on a black
    /// box. Black and white print as shown.
    /// </summary>
    private const string ReceiptCss = """
        @page{size:80mm auto;margin:3mm 4mm}
        *{box-sizing:border-box} html{-webkit-print-color-adjust:exact;print-color-adjust:exact}
        body{font-family:'Cairo Doc','Cairo','Segoe UI',Tahoma,sans-serif;direction:rtl;margin:0;font-size:11.5px;width:72mm;color:#000;line-height:1.45}
        .num{direction:ltr;unicode-bidi:embed;font-variant-numeric:tabular-nums} .c{text-align:center} .muted{font-size:10.5px}
        .shop h1{font-size:17px;font-weight:700;margin:2px 0 0;line-height:1.25}
        .bar{display:flex;justify-content:space-between;align-items:center;background:#000;color:#fff;border-radius:4px;
        padding:3px 8px;margin:8px 0 6px;font-weight:700;font-size:13px}
        .row{display:flex;justify-content:space-between;gap:6px} .row span:first-child{white-space:nowrap}
        .row b{font-weight:600;text-align:left}
        .rule{border-top:1px dashed #000;margin:6px 0} .solid{border-top:1.5px solid #000;margin:6px 0 4px}
        .head{display:flex;justify-content:space-between;font-size:10.5px;font-weight:700}
        .item{padding:3px 0} .item+.item{border-top:1px dotted #000} .item .name{font-weight:700}
        .item .unit{font-weight:400;font-size:10.5px} .item .row{font-size:11px}
        .net{display:flex;justify-content:space-between;align-items:center;background:#000;color:#fff;border-radius:4px;
        padding:4px 8px;margin:5px 0;font-size:15px;font-weight:700}
        .due b{font-weight:700} .badge{display:inline-block;border:1.5px solid #000;border-radius:4px;padding:0 8px;font-weight:700;margin-top:4px}
        .thanks{font-weight:700;font-size:12px;margin-top:2px}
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

    /// <summary>A stored document as a PDF: always the A4 invoice (a file is read on a screen or sent on), without the print dialog.</summary>
    public static string DocumentPdfHtml(Document d) => InvoiceHtml(d, print: false);

    /// <summary>The program's font, embedded once per run: a PDF then shows it on a computer that does not have it.</summary>
    private static string? _fontCss;

    private static string FontCss => _fontCss ??= string.Concat(
        new[] { ("Regular", 400), ("SemiBold", 600), ("Bold", 700) }.Select(f => FontFace(f.Item1, f.Item2)));

    private static string FontFace(string file, int weight)
    {
        try
        {
            var info = System.Windows.Application.GetResourceStream(new Uri($"pack://application:,,,/AlRaedSales;component/Fonts/Cairo-{file}.ttf"));
            if (info is null) return "";
            using var stream = info.Stream;
            using var copy = new MemoryStream();
            stream.CopyTo(copy);
            return $"@font-face{{font-family:'Cairo Doc';font-weight:{weight};src:url(data:font/ttf;base64,{Convert.ToBase64String(copy.ToArray())}) format('truetype')}}";
        }
        // Without the embedded font the page falls back to Cairo if installed, then to the system's Arabic font.
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UriFormatException) { return ""; }
    }

    /// <summary>The program's main colour (as set in the settings) and a light tint of it for the table header.</summary>
    private static string BrandCss()
    {
        var brand = Rgb.TryParse(SD.Prefs.PrimaryColor, out var c) ? c.Hex : PrimaryShades.DefaultHex;
        return $":root{{--brand:{brand};--brand-soft:{brand}1C}}";
    }

    private static string InvoiceHead(Document d, bool print) =>
        $"<!doctype html><html lang=\"ar\" dir=\"rtl\"><head><meta charset=\"utf-8\"><title>{E(EnumText.For(d.Type))} {d.Number}</title>"
        + $"<style>{FontCss}{BrandCss()}{InvoiceCss}</style></head><body{(print ? " onload=\"window.print()\"" : "")}>";

    /// <summary>A card of label and value rows under a small title; a lead line (the party's name) shows large above them.</summary>
    private static string Card(string title, string? lead, IEnumerable<(string Label, string Value)> rows)
    {
        var sb = new StringBuilder($"<div class=\"card\"><h3>{E(title)}</h3>");
        if (!string.IsNullOrWhiteSpace(lead)) sb.Append($"<div class=\"lead\">{E(lead)}</div>");
        foreach (var (label, value) in rows) sb.Append($"<div class=\"row\"><span>{E(label)}</span><b>{E(value)}</b></div>");
        return sb.Append("</div>").ToString();
    }

    private static string InvoiceHtml(Document d, bool print = true)
    {
        var sb = new StringBuilder(InvoiceHead(d, print));
        var contact = string.Join(" · ", new[] { Store.Phone, Store.Address }.Where(x => !string.IsNullOrWhiteSpace(x)));
        sb.Append("<div class=\"band\"></div><div class=\"top\"><div class=\"shop\">").Append(Logo(64)).Append("<div>")
          .Append($"<h1>{E(string.IsNullOrWhiteSpace(Store.Name) ? Lang.AppTitle : Store.Name)}</h1>")
          .Append(contact.Length > 0 ? $"<div class=\"muted\">{E(contact)}</div>" : "")
          .Append("</div></div>")
          .Append($"<div class=\"title\"><h2>{E(EnumText.For(d.Type))}</h2><div class=\"chips\">")
          .Append($"<span class=\"chip\">{E(Lang.Col_Number)}<b class=\"num\">{d.Number}</b></span>")
          .Append($"<span class=\"chip\">{E(Lang.Lbl_Date)}<b class=\"num\">{d.Date:yyyy/MM/dd}</b></span>")
          .Append(d.ReversalOfId is not null ? $"<span class=\"chip warn\">{E(Lang.Doc_StatusReversed)}</span>" : "")
          .Append("</div></div></div>");

        // Who the document is for in one card (the name large), where it was kept in the other.
        string[] kept = [Lang.Lbl_Warehouse, Lang.Lbl_TargetWarehouse, Lang.Lbl_CashBox, Lang.Lbl_Currency];
        var fields = PartyFields(d);
        var party = fields.Where(f => !kept.Contains(f.Label)).ToList();
        var place = fields.Where(f => kept.Contains(f.Label)).ToList();
        var lead = party.FirstOrDefault(f => f.Label == PartyLabel(d)).Value;
        var cards = new List<string>();
        if (party.Count > 0) cards.Add(Card(PartyLabel(d), lead, party.Where(f => f.Label != PartyLabel(d))));
        if (place.Count > 0) cards.Add(Card(Lang.Print_DocDetails, null, place));
        if (cards.Count > 0) sb.Append($"<div class=\"cards{(cards.Count == 1 ? " one" : "")}\">").Append(string.Concat(cards)).Append("</div>");

        if (d.Lines.Count > 0)
        {
            var discounts = d.Lines.Any(l => l.LineDiscount != 0);
            sb.Append($"<table class=\"lines\"><thead><tr><th>{E(Lang.Lbl_RowNumber)}</th><th>{E(Lang.Lbl_ProductName)}</th>")
              .Append($"<th>{E(Lang.Lbl_UnitName)}</th><th class=\"num\">{E(Lang.Doc_Quantity)}</th><th class=\"num\">{E(Lang.Lbl_Price)}</th>")
              .Append(discounts ? $"<th class=\"num\">{E(Lang.Doc_UnitDiscount)}</th>" : "")
              .Append($"<th class=\"num\">{E(Lang.Doc_LineTotal)}</th></tr></thead><tbody>");
            var n = 0;
            foreach (var l in d.Lines)
                sb.Append($"<tr><td class=\"n\">{++n}</td><td class=\"name\">{E(l.Product?.Name)}</td><td>{E(l.Unit?.Name)}</td>")
                  .Append($"<td class=\"num\">{AppCulture.FormatQuantity(l.Quantity)}</td><td class=\"num\">{Money(d, l.Price)}</td>")
                  .Append(discounts ? $"<td class=\"num\">{Money(d, l.LineDiscount)}</td>" : "")
                  .Append($"<td class=\"num\">{Money(d, LineAmount(l))}</td></tr>");
            sb.Append("</tbody></table>");
        }

        sb.Append("<div class=\"bottom\"><div class=\"notes\">");
        if (d.Lines.Count > 0) sb.Append($"<div class=\"muted\">{E(string.Format(Lang.Print_ItemsCount, d.Lines.Count))}</div>");
        if (!string.IsNullOrWhiteSpace(d.Notes)) sb.Append(Card(Lang.Lbl_Notes, d.Notes, []));
        sb.Append("</div><div class=\"totals\">");
        foreach (var (label, value, css) in Totals(d))
        {
            var row = css.Contains("big") ? "net" : css == "due" ? (value > 0 ? "due" : "settled") : "";
            sb.Append($"<div class=\"row {row}\"><span>{E(label)}</span><b class=\"num\">{TotalText(d, value, css)}</b></div>");
        }
        sb.Append("</div></div>");

        sb.Append($"<div class=\"sign\"><div>{E(Lang.Print_SignReceiver)}</div><div>{E(Lang.Print_SignAccountant)}</div></div>");
        sb.Append("<div class=\"footer\"><div class=\"thanks\">").Append(E(Store.InvoiceFooter)).Append("</div>")
          .Append($"<div>{E(string.Format(Lang.Export_PrintedAt, DateTime.Now.ToString("yyyy/MM/dd HH:mm", AppCulture.Culture)))}</div></div>");
        return sb.Append("</body></html>").ToString();
    }

    private static string ReceiptHtml(Document d)
    {
        var sb = new StringBuilder("<!doctype html><html lang=\"ar\" dir=\"rtl\"><head><meta charset=\"utf-8\">")
            .Append($"<title>{E(EnumText.For(d.Type))} {d.Number}</title><style>{FontCss}{ReceiptCss}</style></head>")
            .Append("<body onload=\"window.print()\">");
        // A thermal printer prints in black only: the logo is printed in greys.
        sb.Append($"<div class=\"c shop\">{Logo(54, "display:block;margin:0 auto 2px;filter:grayscale(1)")}")
          .Append($"<h1>{E(string.IsNullOrWhiteSpace(Store.Name) ? Lang.AppTitle : Store.Name)}</h1>");
        foreach (var x in new[] { Store.Phone, Store.Address }.Where(x => !string.IsNullOrWhiteSpace(x)))
            sb.Append($"<div class=\"muted\">{E(x)}</div>");
        sb.Append("</div>")
          .Append($"<div class=\"bar\"><span>{E(EnumText.For(d.Type))}</span><span class=\"num\">#{d.Number}</span></div>");
        var when = d.PostedAt is { } posted ? posted.ToString("yyyy/MM/dd  HH:mm", AppCulture.Culture) : d.Date.ToString("yyyy/MM/dd", AppCulture.Culture);
        sb.Append($"<div class=\"row\"><span>{E(Lang.Lbl_Date)}</span><b class=\"num\">{when}</b></div>");
        foreach (var (label, value) in PartyFields(d).Where(f => f.Label != Lang.Lbl_Warehouse))
            sb.Append($"<div class=\"row\"><span>{E(label)}</span><b>{E(value)}</b></div>");
        if (d.ReversalOfId is not null) sb.Append($"<div class=\"c\"><span class=\"badge\">{E(Lang.Doc_StatusReversed)}</span></div>");

        if (d.Lines.Count > 0)
        {
            sb.Append("<div class=\"solid\"></div>")
              .Append($"<div class=\"head\"><span>{E(Lang.Lbl_ProductName)}</span><span>{E(Lang.Doc_LineTotal)}</span></div>")
              .Append("<div class=\"solid\" style=\"margin-top:3px\"></div>");
            foreach (var l in d.Lines)
            {
                var price = l.LineDiscount != 0 ? $"{Money(d, l.Price)} - {Money(d, l.LineDiscount)}" : Money(d, l.Price);
                sb.Append($"<div class=\"item\"><div class=\"name\">{E(l.Product?.Name)} <span class=\"unit\">({E(l.Unit?.Name)})</span></div>")
                  .Append($"<div class=\"row\"><span class=\"num\">{AppCulture.FormatQuantity(l.Quantity)} &#215; {price}</span>")
                  .Append($"<b class=\"num\">{Money(d, LineAmount(l))}</b></div></div>");
            }
            sb.Append("<div class=\"solid\"></div>")
              .Append($"<div class=\"muted\">{E(string.Format(Lang.Print_ItemsCount, d.Lines.Count))}</div>");
        }
        else sb.Append("<div class=\"rule\"></div>");

        foreach (var (label, value, css) in Totals(d))
        {
            var text = TotalText(d, value, css);
            sb.Append(css.Contains("big")
                ? $"<div class=\"net\"><span>{E(label)}</span><span class=\"num\">{text}</span></div>"
                : $"<div class=\"row{(css == "due" ? " due" : "")}\"><span>{E(label)}</span><b class=\"num\">{text}</b></div>");
        }
        if (!string.IsNullOrWhiteSpace(d.Notes)) sb.Append($"<div class=\"rule\"></div><div>{E(d.Notes)}</div>");
        sb.Append("<div class=\"rule\"></div><div class=\"c\">");
        if (!string.IsNullOrWhiteSpace(Store.InvoiceFooter)) sb.Append($"<div class=\"thanks\">{E(Store.InvoiceFooter)}</div>");
        sb.Append($"<div class=\"muted\">{E(string.Format(Lang.Export_PrintedAt, DateTime.Now.ToString("yyyy/MM/dd HH:mm", AppCulture.Culture)))}</div></div>");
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

    /// <summary>A column of a printed list: its header, and whether its values are numbers (read left to right, aligned left).</summary>
    public sealed record ReportColumn(string Header, bool Numeric);

    /// <summary>
    /// Every list and report on A4 and as a PDF, in the invoice's look: the band in the program's colour, the shop beside
    /// the report's title with its period and row count, the table under a tinted header with every other row shaded,
    /// the totals as cards under it, and the time printed with the page number at the foot of each page.
    /// A table of more than eight columns takes a landscape page, and smaller type past ten.
    /// </summary>
    public static string ReportHtml(string title, string subtitle, IReadOnlyList<ReportColumn> columns,
        IReadOnlyList<IReadOnlyList<string>> rows, IEnumerable<(string Label, string Value)>? summary, bool print)
    {
        var printed = string.Format(Lang.Export_PrintedAt, DateTime.Now.ToString("yyyy/MM/dd HH:mm", AppCulture.Culture));
        var page = $"@page{{size:A4{(columns.Count > 8 ? " landscape" : "")};margin:11mm 11mm 14mm;"
            + "@bottom-left{content:counter(page) \" / \" counter(pages);font:10px 'Segoe UI',Tahoma,sans-serif;color:#5b6470}"
            + $"@bottom-right{{content:\"{CssText(printed)}\";font:10px 'Segoe UI',Tahoma,sans-serif;color:#5b6470;direction:rtl}}}}"
            + (columns.Count > 10 ? "body{font-size:10.5px} table.lines th,table.lines td{padding:5px 6px}" : "");
        var sb = new StringBuilder("<!doctype html><html lang=\"ar\" dir=\"rtl\"><head><meta charset=\"utf-8\">")
            .Append($"<title>{E(title)}</title><style>{FontCss}{BrandCss()}{InvoiceCss}{ReportCss}{page}</style></head>")
            .Append(print ? "<body onload=\"window.print()\">" : "<body>");
        var contact = string.Join(" · ", new[] { Store.Phone, Store.Address }.Where(x => !string.IsNullOrWhiteSpace(x)));
        sb.Append("<div class=\"band\"></div><div class=\"top\"><div class=\"shop\">").Append(Logo(52)).Append("<div>")
          .Append($"<h1>{E(string.IsNullOrWhiteSpace(Store.Name) ? Lang.AppTitle : Store.Name)}</h1>")
          .Append(contact.Length > 0 ? $"<div class=\"muted\">{E(contact)}</div>" : "")
          .Append("</div></div>")
          .Append($"<div class=\"title\"><h2>{E(title)}</h2><div class=\"chips\">");
        // The subtitle's parts (the period, the account) each in a chip of their own.
        foreach (var part in subtitle.Split("  ", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            sb.Append($"<span class=\"chip\"><b>{E(part)}</b></span>");
        var sums = summary?.ToList() ?? [];
        // The row count once: as a chip, unless the totals already carry it.
        if (!sums.Any(s => s.Label == Lang.Export_RowCount))
            sb.Append($"<span class=\"chip\">{E(string.Format(Lang.Fmt_Count, rows.Count))}</span>");
        sb.Append("</div></div></div>");

        sb.Append("<table class=\"lines report\"><thead><tr>");
        foreach (var c in columns) sb.Append(c.Numeric ? $"<th class=\"num\">{E(c.Header)}</th>" : $"<th>{E(c.Header)}</th>");
        sb.Append("</tr></thead><tbody>");
        foreach (var r in rows)
        {
            sb.Append("<tr>");
            for (var i = 0; i < columns.Count; i++)
            {
                var cell = i < r.Count ? r[i] : "";
                sb.Append(columns[i].Numeric ? $"<td class=\"num\">{E(cell)}</td>" : $"<td>{E(cell)}</td>");
            }
            sb.Append("</tr>");
        }
        if (rows.Count == 0) sb.Append($"<tr><td class=\"empty\" colspan=\"{Math.Max(1, columns.Count)}\">{E(Lang.Export_Nothing)}</td></tr>");
        sb.Append("</tbody></table>");

        if (sums.Count > 0)
        {
            sb.Append("<div class=\"sums\">");
            foreach (var (label, value) in sums)
                sb.Append($"<div class=\"sum\"><span>{E(label)}</span><b>{E(value)}</b></div>");
            sb.Append("</div>");
        }
        return sb.Append("</body></html>").ToString();
    }

    /// <summary>The list's own additions to the invoice style: the totals as cards, the line of an empty table.</summary>
    private const string ReportCss = """
        table.report{margin-top:16px} table.report td{vertical-align:top}
        table.report td.empty{text-align:center;color:var(--muted);padding:18px}
        .sums{display:flex;flex-wrap:wrap;gap:10px;margin-top:14px;page-break-inside:avoid}
        .sum{flex:1 1 160px;max-width:260px;border:1px solid var(--line);border-radius:10px;padding:8px 14px;background:var(--panel)}
        .sum span{display:block;color:var(--muted);font-size:11px}
        .sum b{display:block;font-size:15px;font-weight:700;color:var(--brand);unicode-bidi:plaintext;text-align:right}
        """;

    /// <summary>Text for a CSS string: quotes and backslashes escaped.</summary>
    private static string CssText(string s) => s.Replace("\\", "\\\\").Replace("\"", "\\\"");

    /// <summary>A report table as printable HTML (headers and rows already formatted): the settings' test page.</summary>
    public static string TableHtml(string title, string subtitle, IReadOnlyList<string> headers, IEnumerable<IReadOnlyList<string>> rows,
        IEnumerable<(string Label, string Value)>? summary = null)
    {
        if (SD.Prefs.PaperSize == PaperSize.A4)
            return ReportHtml(title, subtitle, headers.Select(h => new ReportColumn(h, false)).ToList(), rows.ToList(), summary, print: true);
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
