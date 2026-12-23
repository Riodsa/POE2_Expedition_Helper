namespace Poe2Overlay.Models;

public enum PriceTier
{
    Trash,      // < 1 ex
    Low,        // 1 - 4.9 ex
    Medium,     // 5 - 19.9 ex
    High,       // 20 - 99.9 ex
    Divine      // >= 1 div or >= 100 ex
}

public class LeagueInfo
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public bool Hardcore { get; set; }

    public override string ToString() => Name;
}

public class MarketItem
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string BaseType { get; set; } = string.Empty;
    public string Category { get; set; } = string.Empty;
    public string Source { get; set; } = "poe.ninja";
    public string DetailsId { get; set; } = string.Empty;
    public string IconUrl { get; set; } = string.Empty;
    public double ExaltedValue { get; set; }
    public double DivineValue { get; set; }
    public double ChaosValue { get; set; }
    public double Volume { get; set; }
    public int ListingCount { get; set; }
    public double ChangePercent7d { get; set; }
    public List<double?> Sparkline { get; set; } = new();
    public int? GemLevel { get; set; }
    public string? Variant { get; set; }
    public bool Corrupted { get; set; }

    public string NormalizedName { get; set; } = string.Empty;

    public PriceTier GetTier(double quantity = 1)
    {
        double totalDiv = DivineValue * quantity;
        double totalEx = ExaltedValue * quantity;
        if (totalDiv >= 1.0 || totalEx >= 100.0) return PriceTier.Divine;
        if (totalEx >= 20.0) return PriceTier.High;
        if (totalEx >= 5.0) return PriceTier.Medium;
        if (totalEx >= 1.0) return PriceTier.Low;
        return PriceTier.Trash;
    }

    public string FormatPrice(DisplayCurrencyMode mode = DisplayCurrencyMode.Auto, double quantity = 1)
    {
        double ex = ExaltedValue * quantity;
        double div = DivineValue * quantity;
        double chaos = ChaosValue * quantity;

        return mode switch
        {
            DisplayCurrencyMode.Divine => $"{FormatNumber(div)} div",
            DisplayCurrencyMode.Exalted => $"{FormatNumber(ex)} ex",
            DisplayCurrencyMode.Chaos => $"{FormatNumber(chaos)} c",
            _ => div >= 0.95
                ? $"{FormatNumber(div)} div"
                : ex >= 0.5
                    ? $"{FormatNumber(ex)} ex"
                    : chaos >= 0.5
                        ? $"{FormatNumber(chaos)} c"
                        : $"{FormatNumber(ex)} ex"
        };
    }

    public static string FormatNumber(double value)
    {
        if (value >= 1000) return value.ToString("N0");
        if (value >= 100) return value.ToString("0");
        if (value >= 10) return value.ToString("0.#");
        if (value >= 1) return value.ToString("0.##");
        if (value >= 0.01) return value.ToString("0.##");
        return value > 0 ? "<0.01" : "0";
    }
}

public class MarketSnapshot
{
    public string League { get; set; } = string.Empty;
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
    public double ExaltedPerDivine { get; set; } = 100.0;
    public double ChaosPerDivine { get; set; } = 25.0;
    public List<MarketItem> Items { get; set; } = new();
    public List<string> LoadedSources { get; set; } = new();
    public List<string> Errors { get; set; } = new();
}
