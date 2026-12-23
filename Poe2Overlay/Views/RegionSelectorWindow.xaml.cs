using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Poe2Overlay.Models;
using Poe2Overlay.Native;

namespace Poe2Overlay.Views;

public partial class RegionSelectorWindow : Window
{
    private System.Windows.Point _startPoint;
    private bool _isDragging;

    public ScreenRegion? SelectedRegion { get; private set; }

    public RegionSelectorWindow()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            double sx = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0;
            double sy = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1.0;

            Left = Win32Api.GetSystemMetrics(Win32Api.SM_XVIRTUALSCREEN) / sx;
            Top = Win32Api.GetSystemMetrics(Win32Api.SM_YVIRTUALSCREEN) / sy;
            Width = Win32Api.GetSystemMetrics(Win32Api.SM_CXVIRTUALSCREEN) / sx;
            Height = Win32Api.GetSystemMetrics(Win32Api.SM_CYVIRTUALSCREEN) / sy;
            Activate();
        };
    }

    private void Window_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            SelectedRegion = null;
            DialogResult = false;
            Close();
        }
    }

    private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _startPoint = e.GetPosition(RootCanvas);
        _isDragging = true;
        SelectionBox.Visibility = Visibility.Visible;
        UpdateSelectionRect(_startPoint);
        CaptureMouse();
    }

    private void Window_MouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!_isDragging) return;
        UpdateSelectionRect(e.GetPosition(RootCanvas));
    }

    private void Window_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDragging) return;
        _isDragging = false;
        ReleaseMouseCapture();

        var endPoint = e.GetPosition(RootCanvas);
        double x = Math.Min(_startPoint.X, endPoint.X);
        double y = Math.Min(_startPoint.Y, endPoint.Y);
        double w = Math.Abs(endPoint.X - _startPoint.X);
        double h = Math.Abs(endPoint.Y - _startPoint.Y);

        var dpi = VisualTreeHelper.GetDpi(this);
        double sx = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0;
        double sy = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1.0;

        int physX = (int)Math.Round((Left + x) * sx);
        int physY = (int)Math.Round((Top + y) * sy);
        int physW = (int)Math.Round(w * sx);
        int physH = (int)Math.Round(h * sy);

        if (physW >= 80 && physH >= 60)
        {
            SelectedRegion = new ScreenRegion
            {
                Name = "Runeshape Panel",
                X = physX,
                Y = physY,
                Width = physW,
                Height = physH
            };
            DialogResult = true;
        }
        else
        {
            SelectedRegion = null;
            DialogResult = false;
        }
        Close();
    }

    private void UpdateSelectionRect(System.Windows.Point current)
    {
        double x = Math.Min(_startPoint.X, current.X);
        double y = Math.Min(_startPoint.Y, current.Y);
        double w = Math.Max(1, Math.Abs(current.X - _startPoint.X));
        double h = Math.Max(1, Math.Abs(current.Y - _startPoint.Y));

        Canvas.SetLeft(SelectionBox, x);
        Canvas.SetTop(SelectionBox, y);
        SelectionBox.Width = w;
        SelectionBox.Height = h;
        SizeLabel.Text = $"{(int)w} × {(int)h}";
    }
}
