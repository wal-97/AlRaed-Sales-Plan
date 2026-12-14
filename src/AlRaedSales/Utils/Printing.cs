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

    private const string Css = """
        body{font-family:'Cairo','Segoe UI',Tahoma,sans-serif;direction:rtl;margin:24px;font-size:13px}
        h1{font-size:20px;margin:0 0 4px} .muted{opacity:.7} table{width:100%;border-collapse:collapse;margin-top:16px}
        th,td{border-bottom:1px solid silver;padding:6px 8px;text-align:right} th{background:whitesmoke}
        .num{direction:ltr;text-align:left;font-variant-numeric:tabular-nums} .totals{margin-top:16px;width:320px;margin-right:auto}
        .totals td{border:none;padding:3px 8px} .big{font-size:16px;font-weight:700} @media print{body{margin:8mm}}
        """;

    public static string DocumentHtml(Document d)
    {
        var c = d.Currency;
        string M(decimal v) => AppCulture.FormatMoney(v, c);
        var sb = new StringBuilder();
        sb.Append($"<!doctype html><html lang=\"ar\" dir=\"rtl\"><head><meta charset=\"utf-8\"><title>{E(EnumText.For(d.Type))} {d.Number}</title><style>{Css}</style></head>");
        sb.Append("<body onload=\"window.print()\">");
        sb.Append($"<h1>{E(Lang.AppTitle)}</h1><div class=\"muted\">{E(EnumText.For(d.Type))} &nbsp; <b class=\"num\">#{d.Number}</b> &nbsp; {d.Date:yyyy/MM/dd}</div>");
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
        sb.Append("</body></html>");
        return sb.ToString();
    }

    /// <summary>A report table as printable HTML (headers and rows already formatted).</summary>
    public static string TableHtml(string title, string subtitle, IReadOnlyList<string> headers, IEnumerable<IReadOnlyList<string>> rows,
        IEnumerable<(string Label, string Value)>? summary = null)
    {
        var sb = new StringBuilder();
        sb.Append($"<!doctype html><html lang=\"ar\" dir=\"rtl\"><head><meta charset=\"utf-8\"><title>{E(title)}</title><style>{Css}</style></head>");
        sb.Append($"<body onload=\"window.print()\"><h1>{E(title)}</h1><div class=\"muted\">{E(subtitle)}</div><table><tr>");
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
        var dir = Path.Combine(Path.GetTempPath(), "AlRaedSales");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, $"print-{DateTime.Now:yyyyMMdd-HHmmss-fff}.html");
        File.WriteAllText(path, html, new UTF8Encoding(true));
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    }
}
