using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AlRaedSales.Controls;

/// <summary>The program's logo (Assets/logo.png; the same drawing is Assets/logo.ico, the exe's icon).</summary>
public static class Logo
{
    private static readonly BitmapImage Source = Load();

    private static BitmapImage Load()
    {
        var image = new BitmapImage();
        image.BeginInit();
        image.UriSource = new Uri("pack://application:,,,/AlRaedSales;component/Assets/logo.png", UriKind.Absolute);
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.EndInit();
        image.Freeze();
        return image;
    }

    public static Image Image(double size)
    {
        var image = new Image { Source = Source, Width = size, Height = size, Stretch = Stretch.Uniform };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        return image;
    }
}
