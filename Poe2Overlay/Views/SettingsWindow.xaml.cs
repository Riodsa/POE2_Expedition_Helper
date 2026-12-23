using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using Poe2Overlay.Models;
using Poe2Overlay.Native;
using Poe2Overlay.Services;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace Poe2Overlay.Views;

public class MarketRowVm
{
    public MarketItem Model { get; }
    public string Name => Model.Name;
    public string Category => Model.Category;
    public string ExaltedDisplay => $"{MarketItem.FormatNumber(Model.ExaltedValue)} ex";
    public string DivineDisplay => Model.DivineValue >= 0.01 ? $"{MarketItem.FormatNumber(Model.DivineValue)} div" : "<0.01 div";
    public string ChaosDisplay => $"{MarketItem.FormatNumber(Model.ChaosValue)} c";
    public string TrendDisplay => Math.Abs(Model.ChangePercent7d) < 0.1
        ? "0%"
        : (Model.ChangePercent7d > 0 ? $"+{Model.ChangePercent7d:0.#}%" : $"{Model.ChangePercent7d:0.#}%");
    public string VolumeDisplay => Model.Volume > 0
        ? MarketItem.FormatNumber(Model.Volume)
        : (Model.ListingCount > 0 ? Model.ListingCount.ToString() : "-");

    public MarketRowVm(MarketItem model) => Model = model;
}

public class RumorRowVm
{
    public LogbookRumorInfo Model { get; }
    public string TierLabel => Model.TierLabel;
    public string RumorPhrase => Model.RumorPhrase;
    public string IslandName => Model.IslandName;
    public string Category => Model.Category;
    public string DetailNote => Model.DetailNote;

    public Brush TierFg { get; }
    public Brush TierBg { get; }
    public Brush TierBorder { get; }

    public RumorRowVm(LogbookRumorInfo model)
    {
        Model = model;
        (TierFg, TierBg, TierBorder) = model.Tier switch
        {
            RumorTier.S => (MakeBrush(0xFF, 0xD1, 0x66), MakeBrush(0x36, 0x26, 0x0C), MakeBrush(0xB8, 0x8E, 0x3D)),
            RumorTier.A => (MakeBrush(0x34, 0xD3, 0x99), MakeBrush(0x0D, 0x2A, 0x22), MakeBrush(0x28, 0x8C, 0x6B)),
            RumorTier.B => (MakeBrush(0x9C, 0xBE, 0xFF), MakeBrush(0x14, 0x20, 0x38), MakeBrush(0x47, 0x67, 0xA6)),
            _ => (MakeBrush(0xA4, 0xAC, 0xBC), MakeBrush(0x1C, 0x20, 0x2A), MakeBrush(0x46, 0x4E, 0x5E))
        };
    }

    private static SolidColorBrush MakeBrush(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}

public partial class SettingsWindow : Window
{
    private readonly SettingsService _settings;
    private readonly MarketDataService _market;
    private readonly LogbookRumorService _rumors;
    private readonly WindowsOcrService _ocr;
    private readonly RuneshapeScannerService _scanner;

    private MarketItem? _selectedMarketItem;
    private RumorTier? _activeRumorTierFilter;
    private bool _suppressCategoryEvent;

    public event Action<string>? RefreshMarketRequested;
    public event Action? CalibrateRegionRequested;
    public event Action? TestScanRequested;
    public event Action<ExpeditionScanResult>? DemoOverlayRequested;
    public event Action? SettingsApplied;

    public SettingsWindow(
        SettingsService settings,
        MarketDataService market,
        LogbookRumorService rumors,
        WindowsOcrService ocr,
        RuneshapeScannerService scanner)
    {
        InitializeComponent();
        _settings = settings;
        _market = market;
        _rumors = rumors;
        _ocr = ocr;
        _scanner = scanner;

        CurrencyModeCombo.ItemsSource = Enum.GetValues<DisplayCurrencyMode>();

        OcrEngineBadge.Text = _ocr.IsAvailable
            ? $"✓ OCR Ready ({_ocr.LanguageTag})"
            : "⚠ OCR Unavailable";

        LoadDemoRuneshapeSample();
        PopulateCategoryFilter();
        BindFromSettings();
        RefreshMarketBrowser();
        RefreshRumorsTable();

        _market.SnapshotUpdated += snap => Dispatcher.Invoke(() =>
        {
            PopulateCategoryFilter();
            UpdateMarketSummary(snap);
            RefreshMarketBrowser();
        });

        Closing += (_, e) =>
        {
            if (!App.IsShuttingDown)
            {
                e.Cancel = true;
                Hide();
            }
        };
    }

    public void FocusQuickSearch()
    {
        MainTabs.SelectedItem = PriceSearchTab;
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;

        // Reliably raise above other desktop apps when re-activated via hotkey or app icon
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero)
            Win32Api.BringWindowToForeground(hwnd);

        Topmost = true;
        Topmost = false;
        Activate();
        MarketSearchBox.Focus();
        MarketSearchBox.SelectAll();
    }

    public async Task LoadLeaguesAsync()
    {
        var leagues = await _market.FetchLeaguesAsync();
        Dispatcher.Invoke(() =>
        {
            LeagueCombo.ItemsSource = leagues.Select(l => l.Name).ToList();
            LeagueCombo.Text = _settings.Current.League;
        });
    }

    public void BindFromSettings()
    {
        var s = _settings.Current;
        LeagueCombo.Text = s.League;
        CurrencyModeCombo.SelectedItem = s.DisplayCurrency;
        OnlyPoe2FocusedCb.IsChecked = s.OnlyWhenPoe2Focused;
        StartWithWindowsCb.IsChecked = StartupRegistrationService.IsEnabled();
        OpacitySlider.Value = s.OverlayOpacity;

        HkQuickSearchBox.Text = s.Hotkeys.QuickSearch;
        HkScanExpBox.Text = s.Hotkeys.ScanExpedition;
        HkToggleAutoBox.Text = s.Hotkeys.ToggleAutoScan;
        HkCalibrateBox.Text = s.Hotkeys.CalibrateRegion;
        HkClearBox.Text = s.Hotkeys.ClearOverlay;

        AutoScanCb.IsChecked = s.AutoScanExpedition;
        AutoScanIntervalBox.Text = s.AutoScanIntervalMs.ToString();
        OverlayTimeoutBox.Text = s.ExpeditionOverlayTimeoutSeconds.ToString();
        FuzzyThresholdBox.Text = s.MinFuzzyMatchScore.ToString("0.00", CultureInfo.InvariantCulture);
        OcrScaleSlider.Value = s.OcrScaleFactor;
        OcrContrastSlider.Value = s.OcrContrastBoost;

        UpdateRegionStatusText();
        UpdateMarketSummary(_market.Snapshot);
    }

    public void UpdateRegionStatusText()
    {
        var r = _settings.Current.ExpeditionRegion;
        RegionStatusText.Text = r.IsValid
            ? $"Scan Region (Calibrated): X={r.X}, Y={r.Y}, {r.Width} × {r.Height} px"
            : "Scan Region: Auto (ตรวจจับกลางหน้าต่าง Path of Exile 2 อัตโนมัติ)";
    }

    public void UpdateMarketSummary(MarketSnapshot snap, bool isRefreshing = false)
    {
        if (isRefreshing)
        {
            HeaderRateText.Text = "Syncing...";
            return;
        }

        if (snap.Items.Count == 0)
        {
            HeaderRateText.Text = "1 div = -- ex";
            MarketSummaryBox.Text = "ยังไม่มีข้อมูลราคาในหน่วยความจำ กดปุ่ม Sync เพื่อดึงราคาตลาดล่าสุดจาก poe.ninja";
            return;
        }

        HeaderRateText.Text = $"1 div = {MarketItem.FormatNumber(snap.ExaltedPerDivine)} ex ({snap.League})";
        MarketSummaryBox.Text =
            $"League: {snap.League}\n" +
            $"Items indexed: {snap.Items.Count:N0} items ({snap.LoadedSources.Count} categories)\n" +
            $"1 Divine = {MarketItem.FormatNumber(snap.ExaltedPerDivine)} Exalted  |  {MarketItem.FormatNumber(snap.ChaosPerDivine)} Chaos\n" +
            $"Updated: {snap.UpdatedAtUtc.ToLocalTime():HH:mm:ss}";
    }

    private void PopulateCategoryFilter()
    {
        _suppressCategoryEvent = true;
        string? current = CategoryFilterCombo.SelectedItem as string;
        var cats = new List<string> { "All" };
        cats.AddRange(_market.GetCategories());
        CategoryFilterCombo.ItemsSource = cats;
        CategoryFilterCombo.SelectedItem = current != null && cats.Contains(current) ? current : "All";
        _suppressCategoryEvent = false;
    }

    public void RefreshMarketBrowser()
    {
        string? cat = CategoryFilterCombo.SelectedItem as string;
        var results = _market.SearchItems(MarketSearchBox.Text, cat, 100);
        var rows = results.Select(i => new MarketRowVm(i)).ToList();
        MarketGrid.ItemsSource = rows;

        if (rows.Count > 0)
        {
            MarketGrid.SelectedIndex = 0;
            UpdateHeroPriceCard(rows[0].Model);
        }
        else
        {
            UpdateHeroPriceCard(null);
        }
    }

    private void UpdateHeroPriceCard(MarketItem? item)
    {
        _selectedMarketItem = item;
        if (item == null)
        {
            HeroItemNameText.Text = string.IsNullOrWhiteSpace(MarketSearchBox.Text)
                ? "กำลังโหลดข้อมูลราคาตลาด..."
                : $"ไม่พบไอเทมที่ตรงกับ \"{MarketSearchBox.Text.Trim()}\"";
            HeroCategoryBadge.Visibility = Visibility.Collapsed;
            HeroBaseTypeText.Visibility = Visibility.Collapsed;
            HeroPriceRow.Visibility = Visibility.Collapsed;
            HeroStackPanel.Visibility = Visibility.Collapsed;
            HeroSparklineCanvas.Visibility = Visibility.Collapsed;
            HeroTrendLabel.Visibility = Visibility.Collapsed;
            HeroMetaText.Text = "ลองพิมพ์ชื่อสั้น ๆ เช่น Divine, Storm Rune, Blazing Flux, Omen หรือเลือก Category เป็น All";
            return;
        }

        HeroItemNameText.Text = item.Name;
        HeroCategoryText.Text = item.Category;
        HeroCategoryBadge.Visibility = Visibility.Visible;

        if (!string.IsNullOrWhiteSpace(item.BaseType))
        {
            HeroBaseTypeText.Text = item.BaseType;
            HeroBaseTypeText.Visibility = Visibility.Visible;
        }
        else
        {
            HeroBaseTypeText.Visibility = Visibility.Collapsed;
        }

        // Primary price hero display with real PoE2 orb image
        bool showDiv = item.DivineValue >= 0.95;
        if (showDiv)
        {
            HeroPrimaryValueText.Text = MarketItem.FormatNumber(item.DivineValue);
            HeroPrimaryOrbImg.Source = CurrencyIconService.GetOrbImage("divine");
        }
        else
        {
            HeroPrimaryValueText.Text = MarketItem.FormatNumber(item.ExaltedValue);
            HeroPrimaryOrbImg.Source = CurrencyIconService.GetOrbImage("exalted");
        }

        HeroExaltedText.Text = $"{MarketItem.FormatNumber(item.ExaltedValue)} ex";
        HeroDivineText.Text = item.DivineValue >= 0.01 ? $"{MarketItem.FormatNumber(item.DivineValue)} div" : "<0.01 div";
        HeroChaosText.Text = $"{MarketItem.FormatNumber(item.ChaosValue)} c";
        HeroPriceRow.Visibility = Visibility.Visible;

        string vol = item.Volume > 0 ? $"Vol: {MarketItem.FormatNumber(item.Volume)}" : $"Listings: {item.ListingCount}";
        string sign = item.ChangePercent7d >= 0 ? "+" : "";
        HeroMetaText.Text = $"{item.Source}  •  7d: {sign}{item.ChangePercent7d:0.#}%  •  {vol}  •  (กด ↑/↓ เลือกรายการ, กด Esc เพื่อซ่อน)";

        HeroStackPanel.Visibility = Visibility.Visible;
        UpdateHeroStackTotal();
        DrawHeroSparkline(item.Sparkline, item.ChangePercent7d);
    }

    private void UpdateHeroStackTotal()
    {
        if (_selectedMarketItem == null) return;
        double qty = double.TryParse(HeroQtyBox.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double q) && q > 0 ? q : 1;
        double totEx = _selectedMarketItem.ExaltedValue * qty;
        double totDiv = _selectedMarketItem.DivineValue * qty;
        HeroStackTotalText.Text = totDiv >= 0.95
            ? $"รวม: {MarketItem.FormatNumber(totDiv)} div ({MarketItem.FormatNumber(totEx)} ex)"
            : $"รวม: {MarketItem.FormatNumber(totEx)} ex ({MarketItem.FormatNumber(totDiv)} div)";
    }

    private void DrawHeroSparkline(List<double?> data, double change7d)
    {
        HeroSparklineCanvas.Children.Clear();
        var valid = data.Where(d => d.HasValue).Select(d => d!.Value).ToList();
        if (valid.Count < 2)
        {
            HeroSparklineCanvas.Visibility = Visibility.Collapsed;
            HeroTrendLabel.Visibility = Visibility.Collapsed;
            return;
        }

        HeroSparklineCanvas.Visibility = Visibility.Visible;
        HeroTrendLabel.Visibility = Visibility.Visible;

        bool positive = change7d >= 0;
        var strokeBrush = new SolidColorBrush(positive ? Color.FromRgb(0x34, 0xD3, 0x99) : Color.FromRgb(0xF8, 0x71, 0x71));
        HeroTrendLabel.Text = positive ? $"▲ +{change7d:0.#}% (7d)" : $"▼ {change7d:0.#}% (7d)";
        HeroTrendLabel.Foreground = strokeBrush;

        double min = valid.Min();
        double max = valid.Max();
        double range = Math.Max(0.0001, max - min);
        double w = HeroSparklineCanvas.Width;
        double h = HeroSparklineCanvas.Height - 6;

        var poly = new Polyline { Stroke = strokeBrush, StrokeThickness = 1.8 };
        for (int i = 0; i < valid.Count; i++)
        {
            double x = i * (w / (valid.Count - 1));
            double y = 3 + h - ((valid[i] - min) / range) * h;
            poly.Points.Add(new System.Windows.Point(x, y));
        }
        HeroSparklineCanvas.Children.Add(poly);
    }

    public void RefreshRumorsTable()
    {
        var list = _rumors.Search(RumorSearchBox.Text, _activeRumorTierFilter);
        RumorsGrid.ItemsSource = list.Select(r => new RumorRowVm(r)).ToList();
    }

    // --- Event Handlers ---

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Hide();
            e.Handled = true;
        }
    }

    private void MarketSearchBox_TextChanged(object sender, TextChangedEventArgs e) => RefreshMarketBrowser();

    private void MarketSearchBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (MarketGrid.Items.Count == 0) return;
        if (e.Key == Key.Down)
        {
            int next = Math.Min(MarketGrid.Items.Count - 1, MarketGrid.SelectedIndex + 1);
            MarketGrid.SelectedIndex = next;
            MarketGrid.ScrollIntoView(MarketGrid.SelectedItem);
            e.Handled = true;
        }
        else if (e.Key == Key.Up)
        {
            int prev = Math.Max(0, MarketGrid.SelectedIndex - 1);
            MarketGrid.SelectedIndex = prev;
            MarketGrid.ScrollIntoView(MarketGrid.SelectedItem);
            e.Handled = true;
        }
    }

    private void ClearSearchBtn_Click(object sender, RoutedEventArgs e)
    {
        MarketSearchBox.Text = string.Empty;
        MarketSearchBox.Focus();
    }

    private void CategoryFilterCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressCategoryEvent) return;
        RefreshMarketBrowser();
    }

    private void MarketGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (MarketGrid.SelectedItem is MarketRowVm vm)
            UpdateHeroPriceCard(vm.Model);
    }

    private void HeroQtyBox_TextChanged(object sender, TextChangedEventArgs e) => UpdateHeroStackTotal();

    private void RumorSearchBox_TextChanged(object sender, TextChangedEventArgs e) => RefreshRumorsTable();

    private void RumorTierFilter_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button btn || btn.Tag is not string tag) return;
        _activeRumorTierFilter = tag switch
        {
            "S" => RumorTier.S,
            "A" => RumorTier.A,
            "B" => RumorTier.B,
            "C" => RumorTier.C,
            _ => null
        };

        var goldStyle = TryFindResource("PoeGoldButton") as Style;
        var stdStyle = TryFindResource("PoeButton") as Style;
        TierAllBtn.Style = tag == "ALL" ? goldStyle : stdStyle;
        TierSBtn.Style = tag == "S" ? goldStyle : stdStyle;
        TierABtn.Style = tag == "A" ? goldStyle : stdStyle;
        TierBBtn.Style = tag == "B" ? goldStyle : stdStyle;
        TierCBtn.Style = tag == "C" ? goldStyle : stdStyle;

        RefreshRumorsTable();
    }

    private void SaveBtn_Click(object sender, RoutedEventArgs e)
    {
        var s = _settings.Current;
        string oldLeague = s.League;
        s.League = string.IsNullOrWhiteSpace(LeagueCombo.Text) ? "Conquerors of Wraeclast" : LeagueCombo.Text.Trim();
        if (CurrencyModeCombo.SelectedItem is DisplayCurrencyMode mode) s.DisplayCurrency = mode;
        s.OnlyWhenPoe2Focused = OnlyPoe2FocusedCb.IsChecked == true;
        StartupRegistrationService.SetEnabled(StartWithWindowsCb.IsChecked == true);
        s.OverlayOpacity = Math.Round(OpacitySlider.Value, 2);

        s.Hotkeys.QuickSearch = HkQuickSearchBox.Text.Trim();
        s.Hotkeys.ScanExpedition = HkScanExpBox.Text.Trim();
        s.Hotkeys.ToggleAutoScan = HkToggleAutoBox.Text.Trim();
        s.Hotkeys.CalibrateRegion = HkCalibrateBox.Text.Trim();
        s.Hotkeys.ClearOverlay = HkClearBox.Text.Trim();

        s.AutoScanExpedition = AutoScanCb.IsChecked == true;
        if (int.TryParse(AutoScanIntervalBox.Text, out int interval)) s.AutoScanIntervalMs = Math.Clamp(interval, 300, 5000);
        if (int.TryParse(OverlayTimeoutBox.Text, out int timeout)) s.ExpeditionOverlayTimeoutSeconds = Math.Clamp(timeout, 5, 120);
        if (double.TryParse(FuzzyThresholdBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double fuzzy))
            s.MinFuzzyMatchScore = Math.Clamp(fuzzy, 0.65, 0.96);

        s.OcrScaleFactor = Math.Round(OcrScaleSlider.Value, 2);
        s.OcrContrastBoost = Math.Round(OcrContrastSlider.Value, 2);

        _settings.Save();
        SettingsApplied?.Invoke();

        if (!oldLeague.Equals(s.League, StringComparison.OrdinalIgnoreCase))
            RefreshMarketRequested?.Invoke(s.League);

        SaveStatusText.Text = $"✓ บันทึกการตั้งค่าแล้ว ({DateTime.Now:HH:mm:ss})";
    }

    private void SyncMarketBtn_Click(object sender, RoutedEventArgs e) => TriggerMarketSync();
    private void HeaderRateChip_Click(object sender, MouseButtonEventArgs e) => TriggerMarketSync();

    private void TriggerMarketSync()
    {
        string league = string.IsNullOrWhiteSpace(LeagueCombo.Text) ? _settings.Current.League : LeagueCombo.Text.Trim();
        _settings.Current.League = league;
        _settings.Save();
        SaveStatusText.Text = $"กำลังซิงค์ราคาตลาด {league}...";
        RefreshMarketRequested?.Invoke(league);
    }

    private void CalibrateBtn_Click(object sender, RoutedEventArgs e) => CalibrateRegionRequested?.Invoke();

    private void ResetRegionBtn_Click(object sender, RoutedEventArgs e)
    {
        _settings.Current.ExpeditionRegion = new ScreenRegion();
        _settings.Save();
        UpdateRegionStatusText();
        SaveStatusText.Text = "รีเซ็ตกรอบสแกนเป็น Auto Window แล้ว";
    }

    private void TestScanNowBtn_Click(object sender, RoutedEventArgs e) => TestScanRequested?.Invoke();

    private void OpacitySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (OpacityLabel != null)
            OpacityLabel.Text = $"OCR Overlay Opacity: {(int)(e.NewValue * 100)}%";
    }

    private void OcrTuningSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (OcrScaleLabel != null && OcrScaleSlider != null)
            OcrScaleLabel.Text = $"OCR Upscale: {OcrScaleSlider.Value:0.00}x";
        if (OcrContrastLabel != null && OcrContrastSlider != null)
            OcrContrastLabel.Text = $"OCR Contrast Boost: {OcrContrastSlider.Value:0.00}";
    }

    private void LoadDemoRuneshapeSample()
    {
        DemoOcrTextBox.Text =
            "3x Exalted Orb\n" +
            "1x Divine Orb\n" +
            "2x Blazing Flux\n" +
            "1x Omen of Abyssal Echoes\n" +
            "4x Storm Rune\n" +
            "1x Uncut Skill Gem (Level 19)";
    }

    private void LoadDemoRumorsSample()
    {
        DemoOcrTextBox.Text =
            "ISLAND RUMORS\n" +
            "Fallen stars...\n" +
            "Crazed Chieftain...\n" +
            "It's dry at least...";
    }

    private void LoadDemoRuneshape_Click(object sender, RoutedEventArgs e) => LoadDemoRuneshapeSample();
    private void LoadDemoRumors_Click(object sender, RoutedEventArgs e) => LoadDemoRumorsSample();

    private void RunDemoRumorsOverlay_Click(object sender, RoutedEventArgs e)
    {
        LoadDemoRumorsSample();
        RunDemoOcrOverlay();
    }

    private void RunDemoOcr_Click(object sender, RoutedEventArgs e) => RunDemoOcrOverlay();

    private void RunDemoOcrOverlay()
    {
        var rawLines = DemoOcrTextBox.Text
            .Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim())
            .Where(l => !string.IsNullOrEmpty(l))
            .ToList();

        var region = new RectD(240, 220, 440, Math.Max(140, rawLines.Count * 36 + 30));
        var ocrBoxes = new List<OcrLineBox>();
        for (int i = 0; i < rawLines.Count; i++)
        {
            ocrBoxes.Add(new OcrLineBox
            {
                Text = rawLines[i],
                ScreenBounds = new RectD(region.X + 20, region.Y + 18 + i * 34, 240, 24)
            });
        }

        var result = _scanner.AnalyzeOcrLines(ocrBoxes, region);
        DemoOverlayRequested?.Invoke(result);
    }

    private void HideBtn_Click(object sender, RoutedEventArgs e) => Hide();
}
