using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using Poe2Overlay.Models;
using Poe2Overlay.Native;
using Poe2Overlay.Services;
using Poe2Overlay.Views;
using Forms = System.Windows.Forms;

namespace Poe2Overlay;

public partial class App : System.Windows.Application
{
    public const string AppUserModelId = "Poe2Overlay.DesktopApp";
    private const string SingleInstanceMutexName = "Poe2Overlay_Standalone_Mutex_v1";
    private const string ActivateEventName = "Poe2Overlay_Standalone_ActivateEvent_v1";

    public static bool IsShuttingDown { get; private set; }

    private Mutex? _singleInstanceMutex;
    private EventWaitHandle? _activateEvent;
    private ManualResetEvent? _shutdownWaitEvent;
    private SettingsService _settings = null!;
    private MarketDataService _market = null!;
    private LogbookRumorService _rumors = null!;
    private ScreenCaptureService _capture = null!;
    private WindowsOcrService _ocr = null!;
    private RuneshapeScannerService _scanner = null!;
    private HotkeyService _hotkeys = null!;

    private ExpeditionOverlayWindow _expOverlay = null!;
    private AutoStatusOverlayWindow _autoStatusOverlay = null!;
    private SettingsWindow _mainWindow = null!;
    private Forms.NotifyIcon? _trayIcon;
    private Forms.ToolStripMenuItem? _autoScanMenuItem;

    private DispatcherTimer _marketRefreshTimer = null!;
    private DispatcherTimer _autoScanTimer = null!;
    private bool _scanInFlight;
    private bool _overlayShowingFromAutoScan;

    protected override void OnStartup(StartupEventArgs e)
    {
        Win32Api.TrySetAppUserModelId(AppUserModelId);
        base.OnStartup(e);
        InstallGlobalExceptionHandlers();

        _singleInstanceMutex = new Mutex(true, SingleInstanceMutexName, out bool createdNew);
        if (!createdNew)
        {
            if (TrySignalExistingInstance())
            {
                Shutdown();
                return;
            }

            System.Windows.MessageBox.Show(
                "PoE2 Expedition OCR & Price Search กำลังทำงานอยู่ใน System Tray มุมขวาล่างแล้วครับ",
                "PoE2 Expedition OCR",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            Shutdown();
            return;
        }

        StartSingleInstanceActivationListener();

        bool startMinimized = e.Args.Any(a =>
            a.Equals("--minimized", StringComparison.OrdinalIgnoreCase) ||
            a.Equals("--tray", StringComparison.OrdinalIgnoreCase));

        // Core services
        _settings = new SettingsService();
        _market = new MarketDataService(_settings);
        _rumors = new LogbookRumorService(_settings);
        _capture = new ScreenCaptureService();
        _ocr = new WindowsOcrService();
        _scanner = new RuneshapeScannerService(_settings, _market, _rumors, _capture, _ocr);
        _hotkeys = new HotkeyService(_settings);

        // Windows (Minimal bottom-right Auto-Scan status badge + borderless OCR overlay)
        _expOverlay = new ExpeditionOverlayWindow(_settings);
        _autoStatusOverlay = new AutoStatusOverlayWindow();
        _mainWindow = new SettingsWindow(_settings, _market, _rumors, _ocr, _scanner);

        WireEvents();
        SetupTrayIcon();
        _autoStatusOverlay.UpdateStatus(_settings.Current.AutoScanExpedition, _settings.Current.Hotkeys.ToggleAutoScan);

        // Load cached market prices instantly for 0ms startup, then sync live in background
        if (_market.TryLoadFromDiskCache(_settings.Current.League))
            UpdateTrayTooltip();

        // Timers
        _marketRefreshTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMinutes(Math.Max(5, _settings.Current.MarketRefreshMinutes))
        };
        _marketRefreshTimer.Tick += async (_, _) => await RefreshMarketAsync();
        _marketRefreshTimer.Start();

        _autoScanTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(Math.Clamp(_settings.Current.AutoScanIntervalMs, 300, 5000))
        };
        _autoScanTimer.Tick += async (_, _) => await RunAutoScanTickAsync();
        if (_settings.Current.AutoScanExpedition)
            _autoScanTimer.Start();

        _hotkeys.Start();

        // Show Quick Price Search / Companion window on normal launch; stay quiet in Tray when auto-started with Windows
        if (!startMinimized)
            _mainWindow.FocusQuickSearch();

        // Sync live leagues & poe.ninja PoE2 market data in background
        _ = Task.Run(async () =>
        {
            await _mainWindow.LoadLeaguesAsync();
            await RefreshMarketAsync();
        });
    }

    private void WireEvents()
    {
        _market.SnapshotUpdated += _ => Dispatcher.Invoke(UpdateTrayTooltip);

        _hotkeys.QuickSearchTriggered += OpenQuickSearch;
        _hotkeys.ScanExpeditionTriggered += async () => await TriggerExpeditionScanAsync();
        _hotkeys.ToggleAutoScanTriggered += ToggleAutoScan;
        _hotkeys.CalibrateRegionTriggered += OpenRegionCalibrator;
        _hotkeys.ClearOverlayTriggered += ClearAllOverlays;

        _mainWindow.RefreshMarketRequested += async league => await RefreshMarketAsync(league);
        _mainWindow.CalibrateRegionRequested += OpenRegionCalibrator;
        _mainWindow.TestScanRequested += async () => await TriggerExpeditionScanAsync();
        _mainWindow.DemoOverlayRequested += res => _expOverlay.RenderScanResult(res);
        _mainWindow.SettingsApplied += ApplySettingsChanges;
    }

    private void ApplySettingsChanges()
    {
        var s = _settings.Current;
        if (_autoScanMenuItem != null) _autoScanMenuItem.Checked = s.AutoScanExpedition;

        _autoScanTimer.Interval = TimeSpan.FromMilliseconds(Math.Clamp(s.AutoScanIntervalMs, 300, 5000));
        if (s.AutoScanExpedition && !_autoScanTimer.IsEnabled)
        {
            _scanner.ResetAutoScanCache();
            _autoScanTimer.Start();
        }
        else if (!s.AutoScanExpedition && _autoScanTimer.IsEnabled)
        {
            _autoScanTimer.Stop();
            if (_overlayShowingFromAutoScan)
            {
                _expOverlay.ClearOverlay();
                _overlayShowingFromAutoScan = false;
            }
        }

        _autoStatusOverlay.UpdateStatus(s.AutoScanExpedition, s.Hotkeys.ToggleAutoScan);
        UpdateTrayTooltip();
    }

    private async Task RefreshMarketAsync(string? leagueOverride = null)
    {
        Dispatcher.Invoke(() => _mainWindow.UpdateMarketSummary(_market.Snapshot, isRefreshing: true));
        var snap = await _market.RefreshAsync(leagueOverride);
        Dispatcher.Invoke(() =>
        {
            _mainWindow.UpdateMarketSummary(snap, isRefreshing: false);
            UpdateTrayTooltip();
        });
    }

    private async Task TriggerExpeditionScanAsync()
    {
        if (_scanInFlight) return;
        _scanInFlight = true;
        try
        {
            var result = await _scanner.ScanScreenAsync(isAutoScan: false);
            if (result != null)
            {
                _overlayShowingFromAutoScan = false;
                _expOverlay.RenderScanResult(result);
            }
        }
        catch (Exception ex)
        {
            LogError("TriggerExpeditionScanAsync", ex);
        }
        finally
        {
            _scanInFlight = false;
        }
    }

    private void InstallGlobalExceptionHandlers()
    {
        DispatcherUnhandledException += (_, args) =>
        {
            LogError("DispatcherUnhandledException", args.Exception);
            args.Handled = true;
        };

        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception ex)
                LogError("AppDomain.UnhandledException", ex);
        };

        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            LogError("TaskScheduler.UnobservedTaskException", args.Exception);
            args.SetObserved();
        };
    }

    private void LogError(string context, Exception ex)
    {
        try
        {
            string dir = _settings?.SettingsDirectory ??
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Poe2Overlay");
            Directory.CreateDirectory(dir);
            string logPath = Path.Combine(dir, "error.log");
            File.AppendAllText(logPath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {context}\n{ex}\n\n");
        }
        catch { }
    }

    private async Task RunAutoScanTickAsync()
    {
        if (_scanInFlight || !_settings.Current.AutoScanExpedition) return;
        if (_settings.Current.OnlyWhenPoe2Focused && !Win32Api.IsPathOfExile2Focused(out _))
        {
            if (_overlayShowingFromAutoScan)
            {
                _expOverlay.ClearOverlay();
                _overlayShowingFromAutoScan = false;
            }
            return;
        }

        _scanInFlight = true;
        try
        {
            var result = await _scanner.ScanScreenAsync(isAutoScan: true);
            if (result == null) return; // Screen unchanged — skipped OCR cleanly!

            if (result.HasFindings)
            {
                _overlayShowingFromAutoScan = true;
                _expOverlay.RenderScanResult(result, keepOpenUntilCleared: true);
            }
            else if (_overlayShowingFromAutoScan)
            {
                _expOverlay.ClearOverlay();
                _overlayShowingFromAutoScan = false;
            }
        }
        finally
        {
            _scanInFlight = false;
        }
    }

    private void ToggleAutoScan()
    {
        _settings.Current.AutoScanExpedition = !_settings.Current.AutoScanExpedition;
        _settings.Save();
        ApplySettingsChanges();
        _mainWindow.BindFromSettings();
    }

    private void OpenRegionCalibrator()
    {
        _expOverlay.ClearOverlay();
        var selector = new RegionSelectorWindow();
        if (selector.ShowDialog() == true && selector.SelectedRegion != null)
        {
            _settings.Current.ExpeditionRegion = selector.SelectedRegion;
            _settings.Save();
            _scanner.ResetAutoScanCache();
            _mainWindow.UpdateRegionStatusText();
            _ = TriggerExpeditionScanAsync();
        }
    }

    private void ClearAllOverlays()
    {
        if (_expOverlay.IsVisible) _expOverlay.ClearOverlay();
        _overlayShowingFromAutoScan = false;
    }

    private void OpenQuickSearch()
    {
        _mainWindow.BindFromSettings();
        _mainWindow.FocusQuickSearch();
    }

    private void UpdateTrayTooltip()
    {
        if (_trayIcon == null) return;
        var snap = _market.Snapshot;
        string rate = snap.Items.Count > 0 ? $"1d={MarketItem.FormatNumber(snap.ExaltedPerDivine)}ex" : "Syncing";
        string auto = _settings.Current.AutoScanExpedition ? "Auto:ON" : "Auto:OFF";
        string tip = $"PoE2 OCR & Search | {rate} | {auto}";
        _trayIcon.Text = tip.Length <= 63 ? tip : tip[..63];
    }

    private void SetupTrayIcon()
    {
        _trayIcon = new Forms.NotifyIcon
        {
            Icon = CreateTrayIcon(),
            Text = "PoE2 Expedition OCR & Price Search",
            Visible = true
        };

        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add($"Quick Price Search & Rumors ({_settings.Current.Hotkeys.QuickSearch})", null, (_, _) => Dispatcher.Invoke(OpenQuickSearch));
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add($"Scan Runeshape / Rumors ({_settings.Current.Hotkeys.ScanExpedition})", null, (_, _) => Dispatcher.Invoke(() => _ = TriggerExpeditionScanAsync()));

        _autoScanMenuItem = new Forms.ToolStripMenuItem($"Auto-Scan Expedition ({_settings.Current.Hotkeys.ToggleAutoScan})")
        {
            CheckOnClick = false,
            Checked = _settings.Current.AutoScanExpedition
        };
        _autoScanMenuItem.Click += (_, _) => Dispatcher.Invoke(ToggleAutoScan);
        menu.Items.Add(_autoScanMenuItem);

        menu.Items.Add($"Calibrate Scan Region ({_settings.Current.Hotkeys.CalibrateRegion})", null, (_, _) => Dispatcher.Invoke(OpenRegionCalibrator));
        menu.Items.Add("Refresh Market Prices", null, (_, _) => Dispatcher.Invoke(() => _ = RefreshMarketAsync()));
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) => Dispatcher.Invoke(ExitApp));

        _trayIcon.ContextMenuStrip = menu;
        _trayIcon.DoubleClick += (_, _) => Dispatcher.Invoke(OpenQuickSearch);
        UpdateTrayTooltip();
    }

    private static bool TrySignalExistingInstance()
    {
        try
        {
            using var existing = EventWaitHandle.OpenExisting(ActivateEventName);
            existing.Set();
            return true;
        }
        catch
        {
            return false;
        }
    }

    private void StartSingleInstanceActivationListener()
    {
        try
        {
            _activateEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ActivateEventName);
            _shutdownWaitEvent = new ManualResetEvent(false);

            var waitHandles = new WaitHandle[] { _activateEvent, _shutdownWaitEvent };
            var listener = new Thread(() =>
            {
                try
                {
                    while (!IsShuttingDown)
                    {
                        int signaled = WaitHandle.WaitAny(waitHandles);
                        if (signaled != 0 || IsShuttingDown) break;
                        Dispatcher.BeginInvoke(OpenQuickSearch);
                    }
                }
                catch { }
            })
            {
                IsBackground = true,
                Name = "SingleInstanceActivationListener"
            };
            listener.Start();
        }
        catch { }
    }

    private static Icon CreateTrayIcon()
    {
        try
        {
            var uri = new Uri("pack://application:,,,/Poe2Overlay;component/Assets/app.ico", UriKind.Absolute);
            var streamInfo = GetResourceStream(uri);
            if (streamInfo?.Stream != null)
            {
                using var stream = streamInfo.Stream;
                return new Icon(stream);
            }
        }
        catch { }

        using var bmp = new Bitmap(32, 32);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Color.FromArgb(255, 16, 19, 25));

        using var goldPen = new Pen(Color.FromArgb(255, 216, 174, 99), 2.5f);
        using var goldBrush = new SolidBrush(Color.FromArgb(255, 216, 174, 99));
        var pts = new[] { new System.Drawing.Point(16, 3), new System.Drawing.Point(29, 16), new System.Drawing.Point(16, 29), new System.Drawing.Point(3, 16) };
        g.DrawPolygon(goldPen, pts);

        var inner = new[] { new System.Drawing.Point(16, 9), new System.Drawing.Point(23, 16), new System.Drawing.Point(16, 23), new System.Drawing.Point(9, 16) };
        g.FillPolygon(goldBrush, inner);

        IntPtr hIcon = bmp.GetHicon();
        return Icon.FromHandle(hIcon);
    }

    private void ExitApp()
    {
        IsShuttingDown = true;
        _shutdownWaitEvent?.Set();
        _autoScanTimer?.Stop();
        _marketRefreshTimer?.Stop();
        _hotkeys?.Dispose();
        _market?.Dispose();
        _autoStatusOverlay?.Close();
        if (_trayIcon != null)
        {
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
        }
        _activateEvent?.Dispose();
        _shutdownWaitEvent?.Dispose();
        _singleInstanceMutex?.Dispose();
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        IsShuttingDown = true;
        _shutdownWaitEvent?.Set();
        _hotkeys?.Dispose();
        _trayIcon?.Dispose();
        _activateEvent?.Dispose();
        _shutdownWaitEvent?.Dispose();
        base.OnExit(e);
    }
}
