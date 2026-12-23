using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Poe2Overlay.Native;
using Color = System.Windows.Media.Color;

namespace Poe2Overlay.Views;

public partial class AutoStatusOverlayWindow : Window
{
    private static readonly SolidColorBrush OnDotBrush = FreezeBrush(0x34, 0xD3, 0x99);
    private static readonly SolidColorBrush OnTextBrush = FreezeBrush(0x34, 0xD3, 0x99);
    private static readonly SolidColorBrush OnHintBrush = FreezeBrush(0xC2, 0xCB, 0xD9);

    private static readonly SolidColorBrush OffDotBrush = FreezeBrush(0x8D, 0x96, 0xA8);
    private static readonly SolidColorBrush OffTextBrush = FreezeBrush(0x9E, 0xA7, 0xB8);
    private static readonly SolidColorBrush OffHintBrush = FreezeBrush(0x7D, 0x86, 0x98);

    private readonly DispatcherTimer _repositionTimer;

    public AutoStatusOverlayWindow()
    {
        InitializeComponent();

        _repositionTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
        _repositionTimer.Tick += (_, _) =>
        {
            if (IsVisible && !App.IsShuttingDown)
                PositionBottomRight();
        };

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            Win32Api.MakeWindowClickThrough(hwnd);
            PositionBottomRight();
        };

        Loaded += (_, _) =>
        {
            PositionBottomRight();
            _repositionTimer.Start();
        };
        SizeChanged += (_, _) => PositionBottomRight();
        Closed += (_, _) => _repositionTimer.Stop();
    }

    public void ApplyVisualState(bool isAutoEnabled, string? toggleHotkey = null)
    {
        if (isAutoEnabled)
        {
            DotText.Text = "●";
            DotText.Foreground = OnDotBrush;
            StatusText.Text = "AUTO: ON";
            StatusText.Foreground = OnTextBrush;
            HotkeyHintText.Foreground = OnHintBrush;
            Opacity = 0.94;
        }
        else
        {
            DotText.Text = "○";
            DotText.Foreground = OffDotBrush;
            StatusText.Text = "AUTO: OFF";
            StatusText.Foreground = OffTextBrush;
            HotkeyHintText.Foreground = OffHintBrush;
            Opacity = 0.72;
        }

        HotkeyHintText.Text = string.IsNullOrWhiteSpace(toggleHotkey)
            ? string.Empty
            : $" ({toggleHotkey.Trim()})";
    }

    public void UpdateStatus(bool isAutoEnabled, string? toggleHotkey = null)
    {
        Dispatcher.Invoke(() =>
        {
            ApplyVisualState(isAutoEnabled, toggleHotkey);

            if (!IsVisible && !App.IsShuttingDown)
                Show();

            PositionBottomRight();
        });
    }

    public void PositionBottomRight()
    {
        Dispatcher.Invoke(() =>
        {
            double w = ActualWidth;
            double h = ActualHeight;
            if (w <= 0 || h <= 0)
            {
                Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
                w = DesiredSize.Width > 0 ? DesiredSize.Width : 130;
                h = DesiredSize.Height > 0 ? DesiredSize.Height : 22;
            }

            double targetLeft;
            double targetTop;

            if (Win32Api.IsPathOfExile2Focused(out IntPtr poe) &&
                Win32Api.GetClientRect(poe, out var client) &&
                client.Width > 300 && client.Height > 200)
            {
                var pt = new Win32Api.POINT { X = 0, Y = 0 };
                if (Win32Api.ClientToScreen(poe, ref pt))
                {
                    var dpi = VisualTreeHelper.GetDpi(this);
                    double sx = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0;
                    double sy = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1.0;

                    double rightDip = (pt.X + client.Width) / sx;
                    double bottomDip = (pt.Y + client.Height) / sy;

                    targetLeft = rightDip - w - 14;
                    targetTop = bottomDip - h - 10;
                    ApplyPositionIfChanged(targetLeft, targetTop);
                    return;
                }
            }

            var work = SystemParameters.WorkArea;
            targetLeft = work.Right - w - 14;
            targetTop = work.Bottom - h - 8;
            ApplyPositionIfChanged(targetLeft, targetTop);
        });
    }

    private void ApplyPositionIfChanged(double targetLeft, double targetTop)
    {
        if (double.IsNaN(Left) || Math.Abs(Left - targetLeft) > 1.0)
            Left = targetLeft;
        if (double.IsNaN(Top) || Math.Abs(Top - targetTop) > 1.0)
            Top = targetTop;
    }

    private static SolidColorBrush FreezeBrush(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}
