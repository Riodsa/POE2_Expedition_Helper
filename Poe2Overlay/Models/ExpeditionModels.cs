namespace Poe2Overlay.Models;

public struct RectD
{
    public double X { get; set; }
    public double Y { get; set; }
    public double Width { get; set; }
    public double Height { get; set; }

    public double Right => X + Width;
    public double Bottom => Y + Height;

    public RectD(double x, double y, double width, double height)
    {
        X = x;
        Y = y;
        Width = width;
        Height = height;
    }
}

public class OcrWordBox
{
    public string Text { get; set; } = string.Empty;
    public RectD ScreenBounds { get; set; }
}

public class OcrLineBox
{
    public string Text { get; set; } = string.Empty;
    public RectD ScreenBounds { get; set; }
    public List<OcrWordBox> Words { get; set; } = new();
}

public class DetectedReward
{
    public string RawOcrText { get; set; } = string.Empty;
    public MarketItem Item { get; set; } = new();
    public int Quantity { get; set; } = 1;
    public double MatchScore { get; set; }
    public RectD ScreenBounds { get; set; }
    public double TotalExalted => Item.ExaltedValue * Quantity;
    public double TotalDivine => Item.DivineValue * Quantity;
    public PriceTier Tier => Item.GetTier(Quantity);
    public bool IsBestPick { get; set; }
}

public enum RumorTier
{
    C = 1,
    B = 2,
    A = 3,
    S = 4
}

public class LogbookRumorInfo
{
    public string Id { get; set; } = string.Empty;
    public string RumorPhrase { get; set; } = string.Empty;
    public List<string> Aliases { get; set; } = new();
    public string IslandName { get; set; } = string.Empty;
    public string Category { get; set; } = string.Empty;
    public RumorTier Tier { get; set; } = RumorTier.B;
    public string ShortHighlight { get; set; } = string.Empty;
    public string DetailNote { get; set; } = string.Empty;

    public string TierLabel => Tier.ToString();
}

public class DetectedRumor
{
    public string RawOcrText { get; set; } = string.Empty;
    public LogbookRumorInfo Rumor { get; set; } = new();
    public double MatchScore { get; set; }
    public RectD ScreenBounds { get; set; }
}

public class ExpeditionScanResult
{
    public DateTime ScannedAtUtc { get; set; } = DateTime.UtcNow;
    public RectD ScannedRegion { get; set; }
    public RectD? RumorHeaderBounds { get; set; }
    public List<OcrLineBox> RawLines { get; set; } = new();
    public List<DetectedReward> Rewards { get; set; } = new();
    public List<DetectedRumor> Rumors { get; set; } = new();
    public long ElapsedMs { get; set; }
    public string? Error { get; set; }

    public DetectedReward? BestReward => Rewards.OrderByDescending(r => r.TotalExalted).FirstOrDefault();
    public DetectedRumor? BestRumor => Rumors.OrderByDescending(r => r.Rumor.Tier).ThenByDescending(r => r.MatchScore).FirstOrDefault();
    public bool HasFindings => Rewards.Count > 0 || Rumors.Count > 0;
}
