using System.Windows;
using System.Windows.Input;
using System.Windows.Shell;

namespace AlRaedSales.Controls;

/// <summary>
/// Window with the system's custom frame (design system §8): WindowChrome keeps snapping, double-click
/// maximise, edge resizing and Alt+F4, while caption buttons and borders are drawn by Themes/Containers.xaml.
/// The style is the implicit AppWindow style even for derived windows.
/// </summary>
public class AppWindow : Window
{
    public static readonly DependencyProperty CaptionHeightProperty = DependencyProperty.Register(nameof(CaptionHeight),
        typeof(double), typeof(AppWindow), new PropertyMetadata(40d, (d, e) => ((AppWindow)d).UpdateChrome()));

    public double CaptionHeight { get => (double)GetValue(CaptionHeightProperty); set => SetValue(CaptionHeightProperty, value); }

    public AppWindow()
    {
        SetResourceReference(StyleProperty, typeof(AppWindow));
        UpdateChrome();
        CommandBindings.Add(new CommandBinding(SystemCommands.CloseWindowCommand, (_, _) => SystemCommands.CloseWindow(this)));
        CommandBindings.Add(new CommandBinding(SystemCommands.MinimizeWindowCommand, (_, _) => SystemCommands.MinimizeWindow(this)));
        CommandBindings.Add(new CommandBinding(SystemCommands.MaximizeWindowCommand, (_, _) => SystemCommands.MaximizeWindow(this)));
        CommandBindings.Add(new CommandBinding(SystemCommands.RestoreWindowCommand, (_, _) => SystemCommands.RestoreWindow(this)));
    }

    private void UpdateChrome() => WindowChrome.SetWindowChrome(this, new WindowChrome
    {
        CaptionHeight = CaptionHeight,
        ResizeBorderThickness = new Thickness(6),
        GlassFrameThickness = new Thickness(0),
        CornerRadius = new CornerRadius(0),
        UseAeroCaptionButtons = false,
    });
}
