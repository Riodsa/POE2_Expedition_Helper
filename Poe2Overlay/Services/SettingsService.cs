using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using Poe2Overlay.Models;

namespace Poe2Overlay.Services;

public class SettingsService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public string SettingsDirectory { get; }
    public string SettingsPath { get; }
    public AppSettings Current { get; private set; }

    public event Action<AppSettings>? SettingsChanged;

    public SettingsService(string? customDirectory = null)
    {
        SettingsDirectory = customDirectory ??
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Poe2Overlay");
        SettingsPath = Path.Combine(SettingsDirectory, "settings.json");
        Current = Load();
    }

    public AppSettings Load()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                string json = File.ReadAllText(SettingsPath);
                var loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
                if (loaded != null)
                {
                    loaded.Hotkeys ??= new HotkeyConfig();
                    loaded.ExpeditionRegion ??= new ScreenRegion();
                    Current = loaded;
                    return Current;
                }
            }
        }
        catch
        {
            // Fall back to defaults if file is corrupted
        }

        Current = CreateDefaultSettings();
        Save(Current);
        return Current;
    }

    public void Save(AppSettings? settings = null)
    {
        if (settings != null) Current = settings;
        try
        {
            Directory.CreateDirectory(SettingsDirectory);
            string json = JsonSerializer.Serialize(Current, JsonOptions);
            File.WriteAllText(SettingsPath, json);
            SettingsChanged?.Invoke(Current);
        }
        catch
        {
            // Ignore disk write failures gracefully
        }
    }

    public static AppSettings CreateDefaultSettings() => new()
    {
        League = "Conquerors of Wraeclast",
        DisplayCurrency = DisplayCurrencyMode.Auto,
        OnlyWhenPoe2Focused = true,
        AutoScanExpedition = false,
        AutoScanIntervalMs = 750,
        ExpeditionOverlayTimeoutSeconds = 25,
        MarketRefreshMinutes = 15,
        OcrScaleFactor = 2.0,
        OcrContrastBoost = 1.35,
        MinFuzzyMatchScore = 0.78
    };
}
