using System.Globalization;
using System.Text;

namespace AlRaedSales.Utils;

/// <summary>
/// Code 128 (set B, printable ASCII) as an SVG drawing, for barcode labels; any barcode the products hold is digits
/// or Latin text, which set B covers. Each symbol is six bar and space widths of eleven modules; the stop has seven.
/// </summary>
public static class Barcode
{
    private static readonly string[] Patterns =
    [
        "212222", "222122", "222221", "121223", "121322", "131222", "122213", "122312", "132212", "221213",
        "221312", "231212", "112232", "122132", "122231", "113222", "123122", "123221", "223211", "221132",
        "221231", "213212", "223112", "312131", "311222", "321122", "321221", "312212", "322112", "322211",
        "212123", "212321", "232121", "111323", "131123", "131321", "112313", "132113", "132311", "211313",
        "231113", "231311", "112133", "112331", "132131", "113123", "113321", "133121", "313121", "211331",
        "231131", "213113", "213311", "213131", "311123", "311321", "331121", "312113", "312311", "332111",
        "314111", "221411", "431111", "111224", "111422", "121124", "121421", "141122", "141221", "112214",
        "112412", "122114", "122411", "142112", "142211", "241211", "221114", "413111", "241112", "134111",
        "111242", "121142", "121241", "114212", "124112", "124211", "411212", "421112", "421211", "212141",
        "214121", "412121", "111143", "111341", "131141", "114113", "114311", "411113", "411311", "113141",
        "114131", "311141", "411131", "211412", "211214", "211232", "2331112",
    ];

    private const int StartB = 104, Stop = 106;

    /// <summary>True when the text can be drawn (printable ASCII only).</summary>
    public static bool CanEncode(string? text) => !string.IsNullOrEmpty(text) && text.All(ch => ch is >= ' ' and <= '~');

    /// <summary>The symbol values: start B, the characters, the checksum, stop.</summary>
    public static List<int> Symbols(string text)
    {
        if (!CanEncode(text)) throw new ArgumentException("Code 128 B takes printable ASCII only.", nameof(text));
        var codes = new List<int> { StartB };
        codes.AddRange(text.Select(ch => ch - 32));
        var sum = StartB;
        for (var i = 1; i < codes.Count; i++) sum += codes[i] * i;
        codes.Add(sum % 103);
        codes.Add(Stop);
        return codes;
    }

    /// <summary>The bars as an SVG of the given height in millimetres, with the quiet zones (ten modules) on both sides.</summary>
    public static string Svg(string text, double heightMm = 12, double moduleMm = 0.33)
    {
        var x = 10;
        var bars = new StringBuilder();
        foreach (var code in Symbols(text))
        {
            var pattern = Patterns[code];
            for (var i = 0; i < pattern.Length; i++)
            {
                var w = pattern[i] - '0';
                if (i % 2 == 0) bars.Append(CultureInfo.InvariantCulture, $"<rect x=\"{x}\" y=\"0\" width=\"{w}\" height=\"1\"/>");
                x += w;
            }
        }
        var width = x + 10;
        return string.Create(CultureInfo.InvariantCulture,
            $"<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"{width * moduleMm:0.##}mm\" height=\"{heightMm:0.##}mm\" viewBox=\"0 0 {width} 1\" preserveAspectRatio=\"none\" shape-rendering=\"crispEdges\">{bars}</svg>");
    }
}
