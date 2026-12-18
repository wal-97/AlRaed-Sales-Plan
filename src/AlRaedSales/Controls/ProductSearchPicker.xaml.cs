using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Runtime.InteropServices;
using System.ComponentModel;
using Domain.Models;
using EntityDB.ServicesFolder.MasterFolder;

namespace AlRaedSales.Controls;

public partial class ProductSearchPicker : UserControl
{
    private bool _settingText;

    public event EventHandler? SearchTextChanged;
    public event Action<SaleReturnItemRow>? ProductChosen;

    public ProductSearchPicker()
    {
        InitializeComponent();
        ResultsPopup.CustomPopupPlacementCallback = PlacePopup;
    }

    public string SearchText => SearchBox.Text;
    public bool IsPopupOpen => ResultsPopup.IsOpen;

    public void SetSearchText(string text)
    {
        _settingText = true;
        SearchBox.Text = text;
        _settingText = false;
    }

    public void ClearSearch() => SearchBox.Clear();

    public void SetResults(IReadOnlyList<SaleReturnItemRow> rows)
    {
        ResultsList.ItemsSource = rows;
        ResultsList.SelectedIndex = rows.Count == 0 ? -1 : 0;
        if (rows.Count == 0)
        {
            ResultsPopup.IsOpen = false;
            return;
        }

        PreparePopupSize();
        ResultsPopup.IsOpen = true;
    }

    public void ClosePopup() => ResultsPopup.IsOpen = false;

    public void FocusSearch()
    {
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    private void PreparePopupSize()
    {
        var target = SearchBox.PointToScreen(new Point(0, 0));
        var workArea = GetWorkArea(target);
        var transform = GetScreenTransform();
        var targetPoint = transform.Transform(target);
        var targetWidth = SearchBox.ActualWidth;
        // Wide enough for the six fixed columns even when the search box is narrow, never wider than the screen.
        ResultsPopup.Width = Math.Min(Math.Max(targetWidth, 760), workArea.Width);
        var availableHeight = Math.Max(
            workArea.Bottom - targetPoint.Y - SearchBox.ActualHeight,
            targetPoint.Y - workArea.Top);
        ResultsList.MaxHeight = Math.Max(0, Math.Min(320, availableHeight - 48));
    }

    private CustomPopupPlacement[] PlacePopup(Size popupSize, Size targetSize, Point offset)
    {
        var screenPoint = SearchBox.PointToScreen(new Point(0, 0));
        var transform = GetScreenTransform();
        var targetPoint = transform.Transform(screenPoint);
        var workArea = GetWorkArea(screenPoint, transform);
        var below = targetPoint.Y + targetSize.Height + popupSize.Height <= workArea.Bottom
                    || targetPoint.Y - popupSize.Height < workArea.Top;
        var y = below ? targetSize.Height : -popupSize.Height;
        var x = targetSize.Width - popupSize.Width;
        if (targetPoint.X + x < workArea.Left) x += workArea.Left - (targetPoint.X + x);
        if (targetPoint.X + x + popupSize.Width > workArea.Right)
            x -= targetPoint.X + x + popupSize.Width - workArea.Right;
        return [new CustomPopupPlacement(new Point(x, y), PopupPrimaryAxis.Vertical)];
    }

    private Rect GetWorkArea(Point screenPoint) => GetWorkArea(screenPoint, GetScreenTransform());

    private Rect GetWorkArea(Point screenPoint, Matrix transform)
    {
        var monitor = MonitorFromPoint(new NativePoint((int)screenPoint.X, (int)screenPoint.Y), 2);
        if (monitor == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(monitor, ref info)) throw new Win32Exception(Marshal.GetLastWin32Error());
        var topLeft = transform.Transform(new Point(info.Work.Left, info.Work.Top));
        var bottomRight = transform.Transform(new Point(info.Work.Right, info.Work.Bottom));
        return new Rect(topLeft, bottomRight);
    }

    private Matrix GetScreenTransform() =>
        PresentationSource.FromVisual(SearchBox)?.CompositionTarget?.TransformFromDevice ?? Matrix.Identity;

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(NativePoint point, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct NativePoint(int x, int y)
    {
        public readonly int X = x;
        public readonly int Y = y;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MonitorInfo
    {
        public int Size;
        public NativeRect Monitor;
        public NativeRect Work;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_settingText) SearchTextChanged?.Invoke(this, EventArgs.Empty);
    }

    private void SearchBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Down && ResultsPopup.IsOpen)
        {
            if (ResultsList.SelectedIndex < 0 && ResultsList.Items.Count > 0) ResultsList.SelectedIndex = 0;
            ResultsList.Focus();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && ResultsPopup.IsOpen && ResultsList.SelectedItem is SaleReturnItemRow row)
        {
            Choose(row);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && ResultsPopup.IsOpen)
        {
            ResultsPopup.IsOpen = false;
            e.Handled = true;
        }
    }

    private void ResultsList_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && ResultsList.SelectedItem is SaleReturnItemRow row)
        {
            Choose(row);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            ResultsPopup.IsOpen = false;
            FocusSearch();
            e.Handled = true;
        }
    }

    private void ResultsList_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (ResultsList.SelectedItem is SaleReturnItemRow row) Choose(row);
    }

    private void Choose(SaleReturnItemRow row)
    {
        ResultsPopup.IsOpen = false;
        ProductChosen?.Invoke(row);
    }
}
