using System.Text.Json.Serialization;

namespace Poe2Overlay.Models;

public enum DisplayCurrencyMode
{
    Auto,     // Shows Divine if >= 1 div, else Exalted
    Exalted,
    Divine,
    Chaos
}

public class ScreenRegion
{
    public string Name { get; set; } = "Runeshape Panel";
    public int X { get; set; }
    public int Y { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }

    [JsonIgnore]
    public bool IsValid => Width >= 80 && Height >= 60;
}

public class HotkeyConfig
{
    public string QuickSearch { get; set; } = "Alt+F";
    public string ScanExpedition { get; set; } = "Alt+Q";
    public string ToggleAutoScan { get; set; } = "Alt+A";
    public string CalibrateRegion { get; set; } = "Alt+Shift+Q";
    public string ClearOverlay { get; set; } = "Escape";
}

public class AppSettings
{
    public string League { get; set; } = "Conquerors of Wraeclast";
    public DisplayCurrencyMode DisplayCurrency { get; set; } = DisplayCurrencyMode.Auto;
    public bool OnlyWhenPoe2Focused { get; set; } = true;
    public double OverlayOpacity { get; set; } = 0.94;
    public bool AutoScanExpedition { get; set; } = false;
    public int AutoScanIntervalMs { get; set; } = 750;
    public int ExpeditionOverlayTimeoutSeconds { get; set; } = 25;
    public int MarketRefreshMinutes { get; set; } = 15;
    public double OcrScaleFactor { get; set; } = 2.0;
    public double OcrContrastBoost { get; set; } = 1.35;
    public double MinFuzzyMatchScore { get; set; } = 0.78;
    public HotkeyConfig Hotkeys { get; set; } = new();
    public ScreenRegion ExpeditionRegion { get; set; } = new() { Name = "Runeshape Panel", X = 0, Y = 0, Width = 0, Height = 0 };
}
