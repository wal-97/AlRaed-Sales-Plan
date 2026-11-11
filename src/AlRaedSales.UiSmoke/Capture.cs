using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AlRaedSales.UiSmoke;

internal static class Capture
{
    /// <summary>Renders an element to a PNG; false when the image is blank (one colour only).</summary>
    public static bool Save(FrameworkElement element, string path)
    {
        var w = (int)Math.Ceiling(element.ActualWidth);
        var h = (int)Math.Ceiling(element.ActualHeight);
        if (w <= 0 || h <= 0) return false;
        var bmp = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(element);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bmp));
        using (var f = File.Create(path)) png.Save(f);

        var pixels = new int[w * h];
        bmp.CopyPixels(pixels, w * 4, 0);
        return pixels.Distinct().Take(2).Count() > 1;
    }
}
