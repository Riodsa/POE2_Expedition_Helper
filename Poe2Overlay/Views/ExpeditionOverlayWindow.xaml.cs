using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using Poe2Overlay.Models;
using Poe2Overlay.Native;
using Poe2Overlay.Services;

namespace Poe2Overlay.Views;

public partial class ExpeditionOverlayWindow : Window
{
    private readonly SettingsService _settings;
    private readonly DispatcherTimer _autoHideTimer;

    public ExpeditionOverlayWindow(SettingsService settings)
    {
        InitializeComponent();
        _settings = settings;

        _autoHideTimer = new DispatcherTimer();
        _autoHideTimer.Tick += (_, _) => ClearOverlay();

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            Win32Api.MakeWindowClickThrough(hwnd);
        };
    }

    public void RenderScanResult(ExpeditionScanResult scan, bool keepOpenUntilCleared = false)
    {
        Dispatcher.Invoke(() =>
        {
            if (!IsVisible) Show();
            PositionOverVirtualScreen();

            OverlayCanvas.Children.Clear();
            Opacity = _settings.Current.OverlayOpacity;

            var dpi = VisualTreeHelper.GetDpi(this);
            double scaleX = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0;
            double scaleY = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1.0;

            double vx = Win32Api.GetSystemMetrics(Win32Api.SM_XVIRTUALSCREEN) / scaleX;
            double vy = Win32Api.GetSystemMetrics(Win32Api.SM_YVIRTUALSCREEN) / scaleY;

            double ToCanvasX(double physicalX) => (physicalX / scaleX) - vx;
            double ToCanvasY(double physicalY) => (physicalY / scaleY) - vy;

            var usedBadgeRects = new List<Rect>();

            void AddElement(UIElement el, double x, double y, double w, double h)
            {
                usedBadgeRects.Add(new Rect(x, y, w, h));
                Canvas.SetLeft(el, x);
                Canvas.SetTop(el, y);
                OverlayCanvas.Children.Add(el);
            }

            void PlaceLabelBeside(UIElement labelElement, RectD anchorBounds)
            {
                labelElement.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
                double w = labelElement.DesiredSize.Width;
                double h = labelElement.DesiredSize.Height;

                double x = ToCanvasX(anchorBounds.Right) + 12;
                double y = ToCanvasY(anchorBounds.Y) - 2;

                if (x + w > Width - 12)
                    x = Math.Max(8, ToCanvasX(anchorBounds.X) - w - 12);

                foreach (var prev in usedBadgeRects)
                {
                    if (Math.Abs(prev.Left - x) < w && y < prev.Bottom + 3 && y + h > prev.Top - 3)
                        y = prev.Bottom + 4;
                }

                AddElement(labelElement, x, y, w, h);
            }

            // 1. Anchored Logbook Island Rumors block:
            //    Verdict sits right beside "ISLAND RUMORS", and every [S]/[A]/[B]/[C] row
            //    aligns cleanly on one vertical column locked to its exact rumor row Y.
            if (scan.Rumors.Count > 0)
            {
                var orderedRumors = scan.Rumors.OrderBy(r => r.ScreenBounds.Y).ToList();
                double blockLeftPx = orderedRumors.Min(r => r.ScreenBounds.X);
                double blockRightPx = orderedRumors.Max(r => r.ScreenBounds.Right);
                if (scan.RumorHeaderBounds.HasValue)
                {
                    blockLeftPx = Math.Min(blockLeftPx, scan.RumorHeaderBounds.Value.X);
                    blockRightPx = Math.Max(blockRightPx, scan.RumorHeaderBounds.Value.Right);
                }

                double blockLeft = ToCanvasX(blockLeftPx);
                double blockRight = ToCanvasX(blockRightPx);

                var verdictBanner = BuildRumorVerdictBanner(orderedRumors);
                verdictBanner.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
                double verdictW = verdictBanner.DesiredSize.Width;
                double verdictH = verdictBanner.DesiredSize.Height;
                double maxColWidth = verdictW;

                var measuredRumors = new List<(DetectedRumor rumor, Border el, double w, double h)>(orderedRumors.Count);
                foreach (var rumor in orderedRumors)
                {
                    var el = BuildRumorLabel(rumor);
                    el.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
                    double w = el.DesiredSize.Width;
                    double h = el.DesiredSize.Height;
                    if (w > maxColWidth) maxColWidth = w;
                    measuredRumors.Add((rumor, el, w, h));
                }

                // Place neatly to the right of the tooltip text; flip cleanly to the left if near screen edge
                double columnX = blockRight + 18;
                if (columnX + maxColWidth > Width - 14)
                    columnX = blockLeft - maxColWidth - 18;
                columnX = Math.Clamp(columnX, 10, Math.Max(10, Width - maxColWidth - 10));

                double verdictY = scan.RumorHeaderBounds.HasValue
                    ? ToCanvasY(scan.RumorHeaderBounds.Value.Y) - 1
                    : ToCanvasY(orderedRumors[0].ScreenBounds.Y) - verdictH - 4;
                verdictY = Math.Clamp(verdictY, 8, Math.Max(8, Height - verdictH - 10));

                AddElement(verdictBanner, columnX, verdictY, verdictW, verdictH);
                double prevBottom = verdictY + verdictH;

                foreach (var item in measuredRumors)
                {
                    double rowY = ToCanvasY(item.rumor.ScreenBounds.Y) - 1;
                    if (rowY < prevBottom + 3)
                        rowY = prevBottom + 3;
                    if (rowY + item.h > Height - 10)
                        rowY = Math.Max(prevBottom + 2, Height - item.h - 10);

                    AddElement(item.el, columnX, rowY, item.w, item.h);
                    prevBottom = rowY + item.h;
                }
            }

            // 2. Anchored Runeshape Reward prices + real PoE2 orbs
            if (scan.Rewards.Count > 0)
            {
                var orderedRewards = scan.Rewards.OrderBy(r => r.ScreenBounds.Y).ToList();
                var rewardSummary = BuildRewardSummaryBanner(scan);
                rewardSummary.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
                double sumW = rewardSummary.DesiredSize.Width;
                double sumH = rewardSummary.DesiredSize.Height;

                double minRewardLeft = orderedRewards.Min(r => ToCanvasX(r.ScreenBounds.X));
                double minRewardTop = orderedRewards.Min(r => ToCanvasY(r.ScreenBounds.Y));
                double sumX = Math.Clamp(minRewardLeft, 8, Math.Max(8, Width - sumW - 10));
                double sumY = Math.Max(8, minRewardTop - sumH - 6);
                AddElement(rewardSummary, sumX, sumY, sumW, sumH);

                foreach (var reward in orderedRewards)
                    PlaceLabelBeside(BuildRewardLabel(reward), reward.ScreenBounds);
            }

            // 3. Error / Manual-scan empty feedback (anchored near scanned region)
            if (!string.IsNullOrWhiteSpace(scan.Error) || !scan.HasFindings)
            {
                var statusBanner = BuildStatusBanner(scan);
                statusBanner.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
                double rx = ToCanvasX(scan.ScannedRegion.X);
                double ry = ToCanvasY(scan.ScannedRegion.Y);
                double sx = Math.Clamp(rx, 8, Math.Max(8, Width - statusBanner.DesiredSize.Width - 10));
                double sy = Math.Max(8, ry - 26);
                AddElement(statusBanner, sx, sy, statusBanner.DesiredSize.Width, statusBanner.DesiredSize.Height);
            }

            // Auto-hide after configured timeout (paused in Auto-Scan mode, which clears automatically when tooltip disappears)
            _autoHideTimer.Stop();
            if (!keepOpenUntilCleared)
            {
                int sec = Math.Max(5, _settings.Current.ExpeditionOverlayTimeoutSeconds);
                _autoHideTimer.Interval = TimeSpan.FromSeconds(sec);
                _autoHideTimer.Start();
            }
        });
    }

    public void ClearOverlay()
    {
        Dispatcher.Invoke(() =>
        {
            _autoHideTimer.Stop();
            OverlayCanvas.Children.Clear();
            Hide();
        });
    }

    private void PositionOverVirtualScreen()
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        double sx = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0;
        double sy = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1.0;

        Left = Win32Api.GetSystemMetrics(Win32Api.SM_XVIRTUALSCREEN) / sx;
        Top = Win32Api.GetSystemMetrics(Win32Api.SM_YVIRTUALSCREEN) / sy;
        Width = Win32Api.GetSystemMetrics(Win32Api.SM_CXVIRTUALSCREEN) / sx;
        Height = Win32Api.GetSystemMetrics(Win32Api.SM_CYVIRTUALSCREEN) / sy;
    }

    private static Border BuildRumorVerdictBanner(List<DetectedRumor> rumors)
    {
        var (shortText, topTier) = LogbookRumorService.GetShortVerdict(rumors);
        var panel = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
        panel.Children.Add(new TextBlock
        {
            Text = shortText,
            Foreground = GetRumorTierForeground(topTier),
            FontWeight = FontWeights.Bold,
            FontSize = 13
        });
        return WrapBorderlessFloatingText(panel);
    }

    private Border BuildRewardSummaryBanner(ExpeditionScanResult scan)
    {
        var panel = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };

        if (scan.BestReward != null)
        {
            string bestPrice = scan.BestReward.Item.FormatPrice(_settings.Current.DisplayCurrency, scan.BestReward.Quantity);
            string qtyPrefix = scan.BestReward.Quantity > 1 ? $"{scan.BestReward.Quantity}x " : "";
            panel.Children.Add(new TextBlock
            {
                Text = $"★ BEST: {qtyPrefix}{scan.BestReward.Item.Name} = {bestPrice}",
                Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0xFF, 0xD1, 0x66)),
                FontWeight = FontWeights.Bold,
                FontSize = 12.5,
                Margin = new Thickness(0, 0, 10, 0)
            });
        }

        panel.Children.Add(new TextBlock
        {
            Text = $"({scan.Rewards.Count} found • {scan.ElapsedMs}ms • Esc)",
            Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x9C, 0xA6, 0xB8)),
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center
        });

        return WrapBorderlessFloatingText(panel);
    }

    private static Border BuildStatusBanner(ExpeditionScanResult scan)
    {
        var panel = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };

        if (!string.IsNullOrWhiteSpace(scan.Error))
        {
            panel.Children.Add(new TextBlock
            {
                Text = $"⚠ {scan.Error}",
                Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0xFF, 0x6B, 0x6B)),
                FontWeight = FontWeights.SemiBold,
                FontSize = 12
            });
        }
        else
        {
            panel.Children.Add(new TextBlock
            {
                Text = $"Expedition OCR: ไม่พบรางวัลหรือหัวข้อ ISLAND RUMORS ({scan.RawLines.Count} lines, {scan.ElapsedMs}ms) — กด Alt+Shift+Q เพื่อปรับกรอบ",
                Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0xC9, 0xD1, 0xDF)),
                FontSize = 11.5
            });
        }

        return WrapBorderlessFloatingText(panel);
    }

    private static Border BuildRumorLabel(DetectedRumor detected)
    {
        var r = detected.Rumor;
        var fg = GetRumorTierForeground(r.Tier);
        var stack = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };

        string prefix = r.Tier == RumorTier.S ? "★ [S] " : $"[{r.TierLabel}] ";
        stack.Children.Add(new TextBlock
        {
            Text = $"{prefix}{r.IslandName}",
            Foreground = fg,
            FontWeight = FontWeights.Bold,
            FontSize = 13
        });

        stack.Children.Add(new TextBlock
        {
            Text = $" — {r.ShortHighlight}",
            Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0xE8, 0xEC, 0xF5)),
            FontWeight = FontWeights.SemiBold,
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center
        });

        return WrapBorderlessFloatingText(stack);
    }

    private Border BuildRewardLabel(DetectedReward reward)
    {
        var fg = GetTierForeground(reward.Tier, reward.IsBestPick);
        var mode = _settings.Current.DisplayCurrency;

        string totalPrice = reward.Item.FormatPrice(mode, reward.Quantity);
        string label = reward.Quantity > 1
            ? $"{reward.Quantity}x = {totalPrice}"
            : totalPrice;

        var stack = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };

        if (reward.IsBestPick)
        {
            stack.Children.Add(new TextBlock
            {
                Text = "★ ",
                Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0xFF, 0xD1, 0x66)),
                FontWeight = FontWeights.Bold,
                FontSize = 12.5
            });
        }

        string currencyKey = mode switch
        {
            DisplayCurrencyMode.Divine => "divine",
            DisplayCurrencyMode.Exalted => "exalted",
            DisplayCurrencyMode.Chaos => "chaos",
            _ => reward.TotalDivine >= 0.95
                ? "divine"
                : reward.TotalExalted >= 0.5
                    ? "exalted"
                    : (reward.Item.ChaosValue * reward.Quantity) >= 0.5
                        ? "chaos"
                        : "exalted"
        };

        var orbImage = CurrencyIconService.GetOrbImage(currencyKey);
        if (orbImage != null)
        {
            var img = new System.Windows.Controls.Image
            {
                Source = orbImage,
                Width = 15,
                Height = 15,
                Stretch = Stretch.Uniform,
                Margin = new Thickness(0, 0, 5, 0),
                VerticalAlignment = VerticalAlignment.Center,
                SnapsToDevicePixels = true
            };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            stack.Children.Add(img);
        }

        stack.Children.Add(new TextBlock
        {
            Text = label,
            Foreground = fg,
            FontWeight = FontWeights.Bold,
            FontSize = 12.5
        });

        if (reward.Quantity > 1)
        {
            string unit = reward.Item.FormatPrice(mode, 1);
            stack.Children.Add(new TextBlock
            {
                Text = $" ({unit}/ea)",
                Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0xA8, 0xB2, 0xC4)),
                FontSize = 10.5,
                VerticalAlignment = VerticalAlignment.Center
            });
        }

        if (Math.Abs(reward.Item.ChangePercent7d) >= 5)
        {
            bool up = reward.Item.ChangePercent7d > 0;
            stack.Children.Add(new TextBlock
            {
                Text = up ? $" ▲{reward.Item.ChangePercent7d:0}%" : $" ▼{Math.Abs(reward.Item.ChangePercent7d):0}%",
                Foreground = up
                    ? new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x34, 0xD3, 0x99))
                    : new SolidColorBrush(System.Windows.Media.Color.FromRgb(0xF8, 0x71, 0x71)),
                FontSize = 10.5,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(4, 0, 0, 0)
            });
        }

        return WrapBorderlessFloatingText(stack);
    }

    private static Border WrapBorderlessFloatingText(UIElement child) => new()
    {
        Background = System.Windows.Media.Brushes.Transparent,
        BorderThickness = new Thickness(0),
        Padding = new Thickness(2, 1, 2, 1),
        Child = child,
        Effect = new DropShadowEffect { Color = Colors.Black, BlurRadius = 4, ShadowDepth = 1.2, Opacity = 1.0 }
    };

    private static SolidColorBrush GetRumorTierForeground(RumorTier tier) => tier switch
    {
        RumorTier.S => new SolidColorBrush(System.Windows.Media.Color.FromRgb(0xFF, 0xD1, 0x66)), // Bright Gold
        RumorTier.A => new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x34, 0xD3, 0x99)), // Emerald
        RumorTier.B => new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x9C, 0xBE, 0xFF)), // Sky Blue
        _ => new SolidColorBrush(System.Windows.Media.Color.FromRgb(0xA4, 0xAC, 0xBC))            // Muted Gray
    };

    private static SolidColorBrush GetTierForeground(PriceTier tier, bool isBest)
    {
        if (tier == PriceTier.Divine || (isBest && tier >= PriceTier.High))
            return new SolidColorBrush(System.Windows.Media.Color.FromRgb(0xFF, 0xEA, 0x9E));

        return tier switch
        {
            PriceTier.High => new SolidColorBrush(System.Windows.Media.Color.FromRgb(0xFF, 0xD9, 0x7A)),
            PriceTier.Medium => new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x9C, 0xBE, 0xFF)),
            PriceTier.Low => new SolidColorBrush(System.Windows.Media.Color.FromRgb(0xE2, 0xE7, 0xF0)),
            _ => new SolidColorBrush(System.Windows.Media.Color.FromRgb(0xA0, 0xA8, 0xB8))
        };
    }
}
