using System.Collections.Concurrent;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Poe2Overlay.Services;

/// <summary>
/// Loads official embedded Path of Exile 2 currency artwork PNGs (Exalted / Divine / Chaos)
/// as frozen, zero-latency WPF BitmapImages.
/// </summary>
public static class CurrencyIconService
{
    private static readonly ConcurrentDictionary<string, ImageSource?> Cache = new(StringComparer.OrdinalIgnoreCase);

    private static readonly Dictionary<string, string> CurrencyFileMap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["exalted"] = "exalted.png",
        ["ex"] = "exalted.png",
        ["exalted orb"] = "exalted.png",

        ["divine"] = "divine.png",
        ["div"] = "divine.png",
        ["divine orb"] = "divine.png",

        ["chaos"] = "chaos.png",
        ["c"] = "chaos.png",
        ["chaos orb"] = "chaos.png",
    };

    public static ImageSource? GetOrbImage(string? currencyId)
    {
        if (string.IsNullOrWhiteSpace(currencyId))
            return null;

        string key = currencyId.Trim();
        if (!CurrencyFileMap.TryGetValue(key, out string? fileName))
            return null;

        return Cache.GetOrAdd(fileName, LoadEmbeddedPng);
    }

    private static ImageSource? LoadEmbeddedPng(string fileName)
    {
        try
        {
            var uri = new Uri($"pack://application:,,,/Poe2Overlay;component/Assets/Currency/{fileName}", UriKind.Absolute);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.UriSource = uri;
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
    }
}
