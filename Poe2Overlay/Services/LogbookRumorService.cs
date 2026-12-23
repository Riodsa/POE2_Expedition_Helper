using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using Poe2Overlay.Models;

namespace Poe2Overlay.Services;

/// <summary>
/// Database and OCR matcher for Path of Exile 2 Expedition Logbook Island Rumors (Uncharted Waters).
/// Covers all 20 official PoE2 ocean island rumors with S/A/B/C tier ratings and Thai/English highlights.
/// </summary>
public class LogbookRumorService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private sealed record IndexedTerm(
        LogbookRumorInfo Rumor,
        string NormalizedTerm,
        string CompactTerm,
        int WordCount,
        bool IsPrimaryPhrase);

    private readonly List<LogbookRumorInfo> _rumors;
    private readonly List<IndexedTerm> _index;

    public IReadOnlyList<LogbookRumorInfo> AllRumors => _rumors;

    public LogbookRumorService(SettingsService? settings = null)
    {
        _rumors = LoadRumors(settings);
        _index = BuildIndex(_rumors);
    }

    private static List<LogbookRumorInfo> LoadRumors(SettingsService? settings)
    {
        var defaults = CreateDefaultRumors();
        if (settings == null) return defaults;

        try
        {
            string path = Path.Combine(settings.SettingsDirectory, "rumors.json");
            if (File.Exists(path))
            {
                string json = File.ReadAllText(path);
                var loaded = JsonSerializer.Deserialize<List<LogbookRumorInfo>>(json, JsonOptions);
                if (loaded != null && loaded.Count > 0)
                    return loaded;
            }
            else
            {
                Directory.CreateDirectory(settings.SettingsDirectory);
                File.WriteAllText(path, JsonSerializer.Serialize(defaults, JsonOptions));
            }
        }
        catch
        {
            // Fall back cleanly to built-in defaults
        }

        return defaults;
    }

    private static List<IndexedTerm> BuildIndex(List<LogbookRumorInfo> rumors)
    {
        var terms = new List<IndexedTerm>();
        foreach (var r in rumors)
        {
            string normIsland = FuzzyMatcher.Normalize(r.IslandName);

            void AddTerm(string raw, bool isPrimaryPhrase)
            {
                string norm = FuzzyMatcher.Normalize(raw);
                if (norm.Length < 5) return;
                string compact = norm.Replace(" ", "", StringComparison.Ordinal);
                int wc = norm.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
                terms.Add(new IndexedTerm(r, norm, compact, wc, isPrimaryPhrase));
            }

            AddTerm(r.RumorPhrase, isPrimaryPhrase: true);
            AddTerm(r.IslandName, isPrimaryPhrase: false);
            foreach (string alias in r.Aliases)
            {
                string normAlias = FuzzyMatcher.Normalize(alias);
                bool looksLikeIslandOrBoss =
                    normAlias == normIsland ||
                    normIsland.Contains(normAlias, StringComparison.Ordinal) ||
                    normAlias.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length == 1;
                AddTerm(alias, isPrimaryPhrase: !looksLikeIslandOrBoss);
            }
        }

        // Longest normalized terms first so specific phrases always win cleanly
        return terms.OrderByDescending(t => t.NormalizedTerm.Length).ToList();
    }

    private static string PreNormalizeOcrText(string raw) => raw
        .Replace('0', 'o')
        .Replace('5', 's')
        .Replace('$', 's')
        .Replace('|', 'l');

    /// <summary>
    /// Matches a single OCR line against known PoE2 Expedition Logbook Island Rumors.
    /// Tolerates trailing flavor sentences, wide tracking / missing spaces, and PoE2 italic font OCR glitches.
    /// </summary>
    public (LogbookRumorInfo? Rumor, double Score) MatchOcrLine(
        string rawLine,
        double minFuzzyScore = 0.80,
        bool phrasesOnly = false)
    {
        string normLine = FuzzyMatcher.Normalize(PreNormalizeOcrText(rawLine));
        if (normLine.Length < 5) return (null, 0);
        string compactLine = normLine.Replace(" ", "", StringComparison.Ordinal);

        // Pass 1: Direct exact / prefix / whole-phrase contains match
        foreach (var entry in _index)
        {
            if (phrasesOnly && (!entry.IsPrimaryPhrase || entry.WordCount < 2)) continue;

            if (normLine == entry.NormalizedTerm)
                return (entry.Rumor, 1.0);

            if (normLine.StartsWith(entry.NormalizedTerm + " ", StringComparison.Ordinal) ||
                normLine.Contains(" " + entry.NormalizedTerm + " ", StringComparison.Ordinal) ||
                normLine.EndsWith(" " + entry.NormalizedTerm, StringComparison.Ordinal))
            {
                return (entry.Rumor, 0.98);
            }
        }

        // Pass 1b: Space-collapsed contains match (handles OCR merged/split words like "Fallenstars", "Star drinker", "oSulphite")
        foreach (var entry in _index)
        {
            if (phrasesOnly && (!entry.IsPrimaryPhrase || entry.WordCount < 2)) continue;
            if (entry.CompactTerm.Length >= 7 && compactLine.Contains(entry.CompactTerm, StringComparison.Ordinal))
                return (entry.Rumor, 0.96);
        }

        // Pass 2: Sliding-window fuzzy match across word n-grams (and compact match) so OCR typos + trailing text still match
        string[] words = normLine.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return (null, 0);

        LogbookRumorInfo? bestRumor = null;
        double bestScore = 0;

        foreach (var entry in _index)
        {
            if (phrasesOnly && (!entry.IsPrimaryPhrase || entry.WordCount < 2)) continue;

            int k = entry.WordCount;
            double effectiveMin = k == 1 ? Math.Max(minFuzzyScore, 0.75) : minFuzzyScore;

            if (words.Length < k)
            {
                double wholeScore = Math.Max(
                    FuzzyMatcher.Similarity(normLine, entry.NormalizedTerm),
                    FuzzyMatcher.Similarity(compactLine, entry.CompactTerm));
                if (wholeScore >= effectiveMin && wholeScore > bestScore)
                {
                    bestScore = wholeScore;
                    bestRumor = entry.Rumor;
                }
                continue;
            }

            // Compare word n-grams of length k (and k+1 in case OCR split a single word with a stray space)
            int maxSpan = Math.Min(words.Length, k + 1);
            for (int span = k; span <= maxSpan; span++)
            {
                for (int start = 0; start <= words.Length - span; start++)
                {
                    string window = span == 1
                        ? words[start]
                        : string.Join(' ', words, start, span);

                    string compactWindow = window.Replace(" ", "", StringComparison.Ordinal);
                    if (Math.Abs(compactWindow.Length - entry.CompactTerm.Length) > Math.Max(4, entry.CompactTerm.Length / 3))
                        continue;

                    double score = span == k
                        ? Math.Max(
                            FuzzyMatcher.Similarity(window, entry.NormalizedTerm),
                            FuzzyMatcher.Similarity(compactWindow, entry.CompactTerm))
                        : FuzzyMatcher.Similarity(compactWindow, entry.CompactTerm);

                    if (score >= effectiveMin && score > bestScore)
                    {
                        bestScore = score;
                        bestRumor = entry.Rumor;
                    }
                }
            }
        }

        return bestRumor != null ? (bestRumor, Math.Round(bestScore, 3)) : (null, bestScore);
    }

    public List<LogbookRumorInfo> Search(string? query, RumorTier? tierFilter = null)
    {
        IEnumerable<LogbookRumorInfo> pool = _rumors;
        if (tierFilter.HasValue)
            pool = pool.Where(r => r.Tier == tierFilter.Value);

        string norm = FuzzyMatcher.Normalize(query ?? string.Empty);
        if (string.IsNullOrWhiteSpace(norm))
        {
            return pool
                .OrderByDescending(r => r.Tier)
                .ThenBy(r => r.RumorPhrase, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        string rawLower = (query ?? string.Empty).Trim().ToLowerInvariant();
        var scored = new List<(LogbookRumorInfo rumor, double score)>();

        foreach (var r in pool)
        {
            string haystack = $"{r.RumorPhrase} {r.IslandName} {r.Category} {r.ShortHighlight} {r.DetailNote} {string.Join(' ', r.Aliases)}";
            string haystackLower = haystack.ToLowerInvariant();
            string haystackNorm = FuzzyMatcher.Normalize(haystack);

            if (haystackLower.Contains(rawLower) || haystackNorm.Contains(norm))
            {
                double bonus = FuzzyMatcher.Normalize(r.RumorPhrase).StartsWith(norm) ? 1.5
                    : FuzzyMatcher.Normalize(r.IslandName).Contains(norm) ? 1.3 : 1.0;
                scored.Add((r, bonus));
            }
            else
            {
                double sim = Math.Max(
                    FuzzyMatcher.Similarity(norm, FuzzyMatcher.Normalize(r.RumorPhrase)),
                    FuzzyMatcher.Similarity(norm, FuzzyMatcher.Normalize(r.IslandName)));
                if (sim >= 0.62)
                    scored.Add((r, sim));
            }
        }

        return scored
            .OrderByDescending(x => x.score)
            .ThenByDescending(x => x.rumor.Tier)
            .Select(x => x.rumor)
            .ToList();
    }

    /// <summary>
    /// Detects the in-game PoE2 "ISLAND RUMORS" (or "ISLAND RUMOURS") tooltip header line,
    /// tolerating wide letter-spacing ("I S L A N D  R U M O R S"), missing spaces, and OCR glitches.
    /// Island rumors always appear directly underneath this header.
    /// </summary>
    public static bool IsIslandRumorsHeader(string? rawLine)
    {
        if (string.IsNullOrWhiteSpace(rawLine)) return false;

        string pre = rawLine
            .Replace('0', 'o')
            .Replace('1', 'i')
            .Replace('|', 'i')
            .Replace('!', 'i')
            .Replace('5', 's')
            .Replace('$', 's');
        string norm = FuzzyMatcher.Normalize(pre);
        string compact = norm.Replace(" ", "", StringComparison.Ordinal);
        if (compact.Length < 9) return false;

        if (compact.Contains("islandrumor", StringComparison.Ordinal) ||
            compact.Contains("islandrumour", StringComparison.Ordinal))
        {
            return true;
        }

        if (compact.Length <= 22)
        {
            if (FuzzyMatcher.Similarity(compact, "islandrumors") >= 0.74 ||
                FuzzyMatcher.Similarity(compact, "islandrumours") >= 0.74)
            {
                return true;
            }
        }

        // Sliding 2-word and 3-word windows in case OCR attached adjacent words/symbols
        string[] words = norm.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        for (int span = 2; span <= Math.Min(3, words.Length); span++)
        {
            for (int i = 0; i <= words.Length - span; i++)
            {
                string joined = string.Concat(words.Skip(i).Take(span));
                if (joined.Length is >= 9 and <= 18 &&
                    (FuzzyMatcher.Similarity(joined, "islandrumors") >= 0.78 ||
                     FuzzyMatcher.Similarity(joined, "islandrumours") >= 0.78))
                {
                    return true;
                }
            }
        }

        return false;
    }

    public static (string VerdictText, RumorTier TopTier) GetVerdict(IEnumerable<DetectedRumor> rumors)
    {
        var ordered = rumors
            .OrderByDescending(r => r.Rumor.Tier)
            .ThenByDescending(r => r.MatchScore)
            .ToList();

        if (ordered.Count == 0)
            return (string.Empty, RumorTier.C);

        var best = ordered[0].Rumor;
        string text = best.Tier switch
        {
            RumorTier.S => $"★ MUST USE LOGBOOK! [S] {best.IslandName} — {best.ShortHighlight}",
            RumorTier.A => $"✓ GOOD ISLAND [A] {best.IslandName} — {best.ShortHighlight}",
            RumorTier.B => $"◆ SITUATIONAL [B] {best.IslandName} — {best.ShortHighlight}",
            _ => $"• SKIP / LOW [C] {best.IslandName} — {best.ShortHighlight}"
        };
        return (text, best.Tier);
    }

    /// <summary>
    /// Compact verdict header anchored directly beside the "ISLAND RUMORS" line.
    /// </summary>
    public static (string ShortText, RumorTier TopTier) GetShortVerdict(IEnumerable<DetectedRumor> rumors)
    {
        var ordered = rumors
            .OrderByDescending(r => r.Rumor.Tier)
            .ThenByDescending(r => r.MatchScore)
            .ToList();

        if (ordered.Count == 0)
            return (string.Empty, RumorTier.C);

        var topTier = ordered[0].Rumor.Tier;
        string text = topTier switch
        {
            RumorTier.S => "★ MUST USE LOGBOOK! (S-Tier)",
            RumorTier.A => "✓ GOOD ISLAND (A-Tier)",
            RumorTier.B => "◆ SITUATIONAL (B-Tier)",
            _ => "• SKIP / LOW (C-Tier)"
        };
        return (text, topTier);
    }

    public static List<LogbookRumorInfo> CreateDefaultRumors() => new()
    {
        // --- S-TIER (Must-Run / Meta Defining) ---
        new()
        {
            Id = "fallen-stars",
            RumorPhrase = "Fallen stars...",
            Aliases = new() { "Fallen stars", "Moor of Fallen Skies" },
            IslandName = "Moor of Fallen Skies",
            Category = "Grand Expedition",
            Tier = RumorTier.S,
            ShortHighlight = "เสา 10-Rune + Aldur's Saga",
            DetailNote = "Top ฟาร์ม! Grand Expedition บัฟ Remnant โหดมาก มีเสา 10-Rune และโอกาสได้ Aldur's Saga / Perfect Flux"
        },
        new()
        {
            Id = "unknown-ruins",
            RumorPhrase = "Unknown ruins...",
            Aliases = new() { "Unknown ruins", "You will find what they did not", "Exhumed Ruins" },
            IslandName = "Exhumed Ruins",
            Category = "Free Reveal",
            Tier = RumorTier.S,
            ShortHighlight = "ระเบิด 3 Leylines เปิดเกาะฟรี!",
            DetailNote = "Top คืนทุน! ระเบิดจุด X Leyline ครบ 3 จุดจะเปิด Precursor Tower เผยพื้นที่เกาะเพิ่มฟรี เท่ากับ Logbook คืนทุนตัวเอง"
        },
        new()
        {
            Id = "origin-of-the-fall",
            RumorPhrase = "Origin of the fall...",
            Aliases = new() { "Origin of the fall", "Obscure Island", "Olroth" },
            IslandName = "Obscure Island",
            Category = "Pinnacle Boss",
            Tier = RumorTier.S,
            ShortHighlight = "บอส Olroth (Shattered Triskelion)",
            DetailNote = "บอสใหญ่ Olroth, Origin of the Fall การันตี Shattered Triskelion + ลุ้น Olroth's Resolve / Svalinn / Heroic Tragedy"
        },

        // --- A-TIER (High Value Bosses & Top Biomes) ---
        new()
        {
            Id = "crazed-chieftain",
            RumorPhrase = "Crazed Chieftain...",
            Aliases = new() { "Crazed Chieftain", "The Jade Isles", "Jade Isles" },
            IslandName = "The Jade Isles",
            Category = "Unique / Boss",
            Tier = RumorTier.A,
            ShortHighlight = "บอสเกาะ Anomaly (ลุ้น Rakiata's Flow)",
            DetailNote = "บอสเกาะพิเศษ มีโอกาสตก Lineage Support Gem แพงอย่าง Rakiata's Flow"
        },
        new()
        {
            Id = "stardrinker",
            RumorPhrase = "Stardrinker...",
            Aliases = new() { "Stardrinker", "Secluded Temple", "Uhtred" },
            IslandName = "Secluded Temple",
            Category = "Boss",
            Tier = RumorTier.A,
            ShortHighlight = "บอส Uhtred (Drained Mana Rune)",
            DetailNote = "บอส Uhtred, the Stardrinker ลุ้น Drained Mana Rune และ Unique ประจำบอส"
        },
        new()
        {
            Id = "end-of-the-circle",
            RumorPhrase = "End of the circle...",
            Aliases = new() { "End of the circle", "Sprawling Jungle", "Medved" },
            IslandName = "Sprawling Jungle",
            Category = "Boss",
            Tier = RumorTier.A,
            ShortHighlight = "บอส Medved, the Fallen Seer",
            DetailNote = "บอส Medved ฟาร์มของบอสและ Unique เฉพาะทางของ Expedition"
        },
        new()
        {
            Id = "the-last-to-fall",
            RumorPhrase = "The last to fall...",
            Aliases = new() { "The last to fall", "Last to fall", "Mournful Cliffside", "Vorana" },
            IslandName = "Mournful Cliffside",
            Category = "Boss",
            Tier = RumorTier.A,
            ShortHighlight = "บอส Vorana, Last to Fall",
            DetailNote = "บอส Vorana คุ้มสำหรับสายฟาร์มบอสและปลดล็อก Atlas Expedition"
        },
        new()
        {
            Id = "endless-cliffs",
            RumorPhrase = "Endless cliffs...",
            Aliases = new() { "Endless cliffs", "Craggy Peninsula" },
            IslandName = "Craggy Peninsula",
            Category = "Biome",
            Tier = RumorTier.A,
            ShortHighlight = "แมพเปิด Rarity สูง + Rogue Exiles",
            DetailNote = "แมพเปิดโล่งเดินง่าย Remnant บัฟ Item Rarity สูง มี Kin Totem และ Rogue Exiles เพิ่ม"
        },
        new()
        {
            Id = "sulphite",
            RumorPhrase = "Sulphite!",
            Aliases = new() { "Sulphite", "Scorched Cay" },
            IslandName = "Scorched Cay",
            Category = "Biome",
            Tier = RumorTier.A,
            ShortHighlight = "Rarity สูง + บอสลับกิน Sulphite",
            DetailNote = "แมพเปิดโล่ง บัฟ Item Rarity หนักมาก และมีบอสลับให้ปลดปล่อยมากินกอง Sulphite เพิ่มดรอป"
        },
        new()
        {
            Id = "wild-roaming-free",
            RumorPhrase = "Wild roaming free...",
            Aliases = new() { "Wild roaming free", "Lush Isle" },
            IslandName = "Lush Isle",
            Category = "Biome",
            Tier = RumorTier.A,
            ShortHighlight = "Azmeri Spirits + หีบ Arohangui's Hoard",
            DetailNote = "ได้ EXP สูง มี Azmeri Spirits และหีบ Arohangui's Hoards ดรอป Currency ดี"
        },

        // --- B-TIER (Solid / Situational / Utility Unique Maps) ---
        new()
        {
            Id = "cold-as-ice",
            RumorPhrase = "Cold as ice...",
            Aliases = new() { "Cold as ice", "Frigid Bluffs" },
            IslandName = "Frigid Bluffs",
            Category = "Grand Expedition",
            Tier = RumorTier.B,
            ShortHighlight = "Grand Expedition + Revive ไม่จำกัด",
            DetailNote = "Layout มาตรฐานแบบคลาสสิก Remnant บัฟมอนสเตอร์ดีและมี Revive ไม่จำกัด"
        },
        new()
        {
            Id = "bleak-and-awful",
            RumorPhrase = "Bleak and awful...",
            Aliases = new() { "Bleak and awful", "Barren Atoll" },
            IslandName = "Barren Atoll",
            Category = "Biome",
            Tier = RumorTier.B,
            ShortHighlight = "Strongboxes เยอะ + Smuggler's Den",
            DetailNote = "มี Strongboxes ฝังอยู่หลายจุดพร้อม Smuggler's Den"
        },
        new()
        {
            Id = "nothin-to-drink",
            RumorPhrase = "Nothin' to drink...",
            Aliases = new() { "Nothin to drink", "Nothing to drink", "Stagnant Basin" },
            IslandName = "Stagnant Basin",
            Category = "Biome",
            Tier = RumorTier.B,
            ShortHighlight = "Oil Derrick ระเบิดวงกว้าง + ดรอป Oil",
            DetailNote = "มี Remnant หอขุดน้ำมันช่วยระเบิดลูกโซ่วงกว้างและเพิ่มอัตราดรอป Oil"
        },
        new()
        {
            Id = "somethin-fishy",
            RumorPhrase = "Somethin' fishy...",
            Aliases = new() { "Somethin fishy", "Something fishy", "Bleached Shoals" },
            IslandName = "Bleached Shoals",
            Category = "Biome",
            Tier = RumorTier.B,
            ShortHighlight = "หีบหอย Clam Chest (Pearlescent Amulet)",
            DetailNote = "มีหีบหอย Clam Chests ลุ้นดรอป Pearlescent Amulet (+All Elemental Resistances)"
        },
        new()
        {
            Id = "warm-but-risky",
            RumorPhrase = "Warm but risky...",
            Aliases = new() { "Warm but risky", "Grazed Prairie" },
            IslandName = "Grazed Prairie",
            Category = "Biome",
            Tier = RumorTier.B,
            ShortHighlight = "บูสต์ EXP + Beyond + หีบ Hoard",
            DetailNote = "ได้โบนัส EXP พร้อมมอนสเตอร์ Beyond และหีบ Hoard"
        },
        new()
        {
            Id = "reflective-waters",
            RumorPhrase = "Reflective waters...",
            Aliases = new() { "Reflective waters", "The Fractured Lake", "Fractured Lake" },
            IslandName = "The Fractured Lake",
            Category = "Unique Map",
            Tier = RumorTier.B,
            ShortHighlight = "Unique Map — Mirrored Rares + ฐานแหวนพิเศษ",
            DetailNote = "Unique Map ที่มี Rare Monster แบบ Mirrored จำนวนมาก พร้อมรางวัลฐานแหวนพิเศษตอนจบ"
        },
        new()
        {
            Id = "a-good-fellow",
            RumorPhrase = "A good fellow...",
            Aliases = new() { "A good fellow", "Moment of Zen" },
            IslandName = "Moment of Zen",
            Category = "Unique Map",
            Tier = RumorTier.B,
            ShortHighlight = "Unique Map — Nameless Seer (Unique ฟรี)",
            DetailNote = "เจอพ่อค้า Nameless Seer เลือกรับ Unique Item ฟรี 1 ชิ้น"
        },
        new()
        {
            Id = "almost-paradise",
            RumorPhrase = "Almost paradise...",
            Aliases = new() { "Almost paradise", "Untainted Paradise" },
            IslandName = "Untainted Paradise",
            Category = "Unique Map",
            Tier = RumorTier.B,
            ShortHighlight = "ฟาร์มเลเวล EXP +200–400% (ไม่ดรอปของ)",
            DetailNote = "Unique Map ปั๊มเลเวลได้ EXP เพิ่ม 200–400% แต่มอนสเตอร์ไม่ดรอปไอเทม"
        },
        new()
        {
            Id = "all-that-glitters",
            RumorPhrase = "All that glitters...",
            Aliases = new() { "All that glitters", "Castaway" },
            IslandName = "Castaway",
            Category = "Unique Map",
            Tier = RumorTier.B,
            ShortHighlight = "ฟาร์มทอง Gold +500–1000%",
            DetailNote = "Unique Map เปลี่ยนดรอปเป็น Gold จำนวนมหาศาล เหมาะมากเวลาขาดทอง"
        },

        // --- C-TIER (Low Priority / Skip if better islands exist) ---
        new()
        {
            Id = "its-dry-at-least",
            RumorPhrase = "It's dry at least...",
            Aliases = new() { "Its dry at least", "It is dry at least", "Sloughed Gully" },
            IslandName = "Sloughed Gully",
            Category = "Biome",
            Tier = RumorTier.C,
            ShortHighlight = "Layout ล่าง — ข้ามได้ถ้ามีเกาะอื่นดีกว่า",
            DetailNote = "มีหีบ Woodman's Locker และ Remnant ทั่วไป ความคุ้มค่าต่ำกว่าเกาะอื่น แนะนำข้ามหากมีเกาะ S/A"
        }
    };
}
