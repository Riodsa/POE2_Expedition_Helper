using System.IO;
using System.Net.Http;
using System.Text.Json;
using Poe2Overlay.Models;

namespace Poe2Overlay.Services;

public class MarketDataService : IDisposable
{
    private const string NinjaBase = "https://poe.ninja/poe2/api/economy";
    private const string TradeLeaguesUrl = "https://www.pathofexile.com/api/trade2/data/leagues";

    private static readonly string[] ExchangeCategories =
    {
        "Currency", "Fragments", "Essences", "Runes", "SoulCores", "Expedition",
        "Delirium", "Ritual", "Breach", "Abyss", "UncutGems", "LineageSupportGems",
        "Idols", "Verisium"
    };

    private static readonly string[] StashCategories =
    {
        "UniqueWeapons", "UniqueArmours", "UniqueAccessories", "UniqueFlasks",
        "UniqueCharms", "UniqueJewels", "UniqueTablets", "PrecursorTablets",
        "UniqueSanctumRelics"
    };

    private readonly HttpClient _http;
    private readonly SettingsService _settings;
    private readonly object _lock = new();
    private MarketSnapshot _snapshot = new();
    private Dictionary<string, List<MarketItem>> _exactIndex = new(StringComparer.OrdinalIgnoreCase);
    private List<MarketItem> _allItems = new();
    private bool _isRefreshing;

    public MarketSnapshot Snapshot
    {
        get { lock (_lock) return _snapshot; }
    }

    public bool IsLoaded => Snapshot.Items.Count > 0;
    public bool IsRefreshing => _isRefreshing;

    public event Action<MarketSnapshot>? SnapshotUpdated;

    public MarketDataService(SettingsService settings, HttpClient? httpClient = null)
    {
        _settings = settings;
        _http = httpClient ?? CreateHttpClient();
    }

    private static HttpClient CreateHttpClient()
    {
        var handler = new HttpClientHandler
        {
            AutomaticDecompression = System.Net.DecompressionMethods.GZip | System.Net.DecompressionMethods.Deflate | System.Net.DecompressionMethods.Brotli
        };
        var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(15) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Poe2Overlay/1.0 (+https://github.com/local/poe2overlay)");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        return client;
    }

    public async Task<List<LeagueInfo>> FetchLeaguesAsync(CancellationToken ct = default)
    {
        var leagues = new List<LeagueInfo>();
        try
        {
            string json = await _http.GetStringAsync($"{NinjaBase}/leagues", ct);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var el in doc.RootElement.EnumerateArray())
                {
                    string id = GetString(el, "id");
                    string name = GetString(el, "name");
                    if (!string.IsNullOrWhiteSpace(id))
                    {
                        leagues.Add(new LeagueInfo
                        {
                            Id = id,
                            Name = string.IsNullOrWhiteSpace(name) ? id : name,
                            Hardcore = id.Contains("HC", StringComparison.OrdinalIgnoreCase) ||
                                       id.Contains("Hardcore", StringComparison.OrdinalIgnoreCase)
                        });
                    }
                }
            }
        }
        catch
        {
            // Fallback to official PoE2 trade leagues endpoint
            try
            {
                string json = await _http.GetStringAsync(TradeLeaguesUrl, ct);
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty("result", out var result) && result.ValueKind == JsonValueKind.Array)
                {
                    foreach (var el in result.EnumerateArray())
                    {
                        string id = GetString(el, "id");
                        string text = GetString(el, "text");
                        if (!string.IsNullOrWhiteSpace(id))
                        {
                            leagues.Add(new LeagueInfo
                            {
                                Id = id,
                                Name = string.IsNullOrWhiteSpace(text) ? id : text,
                                Hardcore = id.Contains("Hardcore", StringComparison.OrdinalIgnoreCase) || id.StartsWith("HC ", StringComparison.OrdinalIgnoreCase)
                            });
                        }
                    }
                }
            }
            catch
            {
                // Return defaults below
            }
        }

        if (leagues.Count == 0)
        {
            leagues.Add(new LeagueInfo { Id = _settings.Current.League, Name = _settings.Current.League });
            if (!_settings.Current.League.Equals("Standard", StringComparison.OrdinalIgnoreCase))
                leagues.Add(new LeagueInfo { Id = "Standard", Name = "Standard" });
        }

        return leagues;
    }

    public bool TryLoadFromDiskCache(string league)
    {
        try
        {
            string path = GetCachePath(league);
            if (!File.Exists(path)) return false;
            string json = File.ReadAllText(path);
            var cached = JsonSerializer.Deserialize<MarketSnapshot>(json);
            if (cached == null || cached.Items.Count == 0) return false;
            ApplySnapshot(cached);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public async Task<MarketSnapshot> RefreshAsync(string? leagueOverride = null, CancellationToken ct = default)
    {
        if (_isRefreshing) return Snapshot;
        _isRefreshing = true;

        string league = string.IsNullOrWhiteSpace(leagueOverride) ? _settings.Current.League : leagueOverride;
        string encodedLeague = Uri.EscapeDataString(league);

        var items = new List<MarketItem>();
        var sources = new List<string>();
        var errors = new List<string>();
        double exPerDiv = 100.0;
        double chaosPerDiv = 25.0;
        var itemsLock = new object();

        using var sem = new SemaphoreSlim(5, 5);

        try
        {
            // Fetch Currency first so ExaltedPerDivine / ChaosPerDivine exchange ratios are exact for all other categories
            try
            {
                string curUrl = $"{NinjaBase}/exchange/current/overview?league={encodedLeague}&type=Currency";
                string curJson = await _http.GetStringAsync(curUrl, ct);
                var (curItems, rates) = ParseExchangeOverviewJson(curJson, "Currency");
                items.AddRange(curItems);
                if (curItems.Count > 0) sources.Add("poe.ninja:Currency");
                if (rates.exPerDiv > 0) exPerDiv = rates.exPerDiv;
                if (rates.chaosPerDiv > 0) chaosPerDiv = rates.chaosPerDiv;
            }
            catch (Exception ex)
            {
                errors.Add($"Currency: {ex.Message}");
            }

            var tasks = new List<Task>();

            foreach (string category in ExchangeCategories.Where(c => c != "Currency"))
            {
                tasks.Add(Task.Run(async () =>
                {
                    await sem.WaitAsync(ct);
                    try
                    {
                        string url = $"{NinjaBase}/exchange/current/overview?league={encodedLeague}&type={category}";
                        string json = await _http.GetStringAsync(url, ct);
                        var (parsed, _) = ParseExchangeOverviewJson(json, category);
                        lock (itemsLock)
                        {
                            items.AddRange(parsed);
                            if (parsed.Count > 0) sources.Add($"poe.ninja:{category}");
                        }
                    }
                    catch (Exception ex)
                    {
                        lock (itemsLock) errors.Add($"{category}: {ex.Message}");
                    }
                    finally
                    {
                        sem.Release();
                    }
                }, ct));
            }

            foreach (string category in StashCategories)
            {
                tasks.Add(Task.Run(async () =>
                {
                    await sem.WaitAsync(ct);
                    try
                    {
                        string url = $"{NinjaBase}/stash/current/item/overview?league={encodedLeague}&type={category}";
                        string json = await _http.GetStringAsync(url, ct);
                        var parsed = ParseStashItemOverviewJson(json, category, exPerDiv, chaosPerDiv);
                        lock (itemsLock)
                        {
                            items.AddRange(parsed);
                            if (parsed.Count > 0) sources.Add($"poe.ninja:{category}");
                        }
                    }
                    catch (Exception ex)
                    {
                        lock (itemsLock) errors.Add($"{category}: {ex.Message}");
                    }
                    finally
                    {
                        sem.Release();
                    }
                }, ct));
            }

            await Task.WhenAll(tasks);

            // Re-normalize any stash items that ran before Currency finished if exPerDiv updated
            var snap = new MarketSnapshot
            {
                League = league,
                UpdatedAtUtc = DateTime.UtcNow,
                ExaltedPerDivine = exPerDiv,
                ChaosPerDivine = chaosPerDiv,
                Items = DeduplicateItems(items),
                LoadedSources = sources.OrderBy(s => s).ToList(),
                Errors = errors
            };

            if (snap.Items.Count > 0)
            {
                ApplySnapshot(snap);
                SaveToDiskCache(snap);
            }

            return snap;
        }
        finally
        {
            _isRefreshing = false;
        }
    }

    /// <summary>
    /// Parses poe.ninja PoE2 exchange/current/overview JSON response.
    /// Exposed as public static for thorough unit testing.
    /// </summary>
    public static (List<MarketItem> items, (double exPerDiv, double chaosPerDiv) rates) ParseExchangeOverviewJson(string json, string category)
    {
        var result = new List<MarketItem>();
        double exPerDiv = 0;
        double chaosPerDiv = 0;

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        string primaryCurrency = "divine";
        var rateMap = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);

        if (root.TryGetProperty("core", out var core) && core.ValueKind == JsonValueKind.Object)
        {
            string p = GetString(core, "primary");
            if (!string.IsNullOrWhiteSpace(p)) primaryCurrency = p.ToLowerInvariant();

            if (core.TryGetProperty("rates", out var ratesEl) && ratesEl.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in ratesEl.EnumerateObject())
                {
                    if (prop.Value.TryGetDouble(out double r))
                        rateMap[prop.Name] = r;
                }
            }
        }

        // Compute exchange ratios cleanly whether primary is "divine" or "exalted"
        if (primaryCurrency == "divine")
        {
            exPerDiv = rateMap.GetValueOrDefault("exalted", 100.0);
            chaosPerDiv = rateMap.GetValueOrDefault("chaos", 25.0);
        }
        else if (primaryCurrency == "exalted")
        {
            double divRate = rateMap.GetValueOrDefault("divine", 0);
            exPerDiv = divRate > 0 ? 1.0 / divRate : 100.0;
            double chaosRate = rateMap.GetValueOrDefault("chaos", 0);
            chaosPerDiv = (divRate > 0 && chaosRate > 0) ? chaosRate / divRate : 25.0;
        }

        // Build metadata lookup from top-level "items" array (and core.items as backup)
        var itemMeta = new Dictionary<string, (string name, string image, string cat, string detailsId)>(StringComparer.OrdinalIgnoreCase);
        void ReadMetaArray(JsonElement arr)
        {
            if (arr.ValueKind != JsonValueKind.Array) return;
            foreach (var it in arr.EnumerateArray())
            {
                string id = GetString(it, "id");
                if (string.IsNullOrWhiteSpace(id)) continue;
                itemMeta[id] = (
                    GetString(it, "name"),
                    GetString(it, "image"),
                    GetString(it, "category"),
                    GetString(it, "detailsId")
                );
            }
        }
        if (root.TryGetProperty("core", out var core2) && core2.TryGetProperty("items", out var coreItems))
            ReadMetaArray(coreItems);
        if (root.TryGetProperty("items", out var topItems))
            ReadMetaArray(topItems);

        if (!root.TryGetProperty("lines", out var linesEl) || linesEl.ValueKind != JsonValueKind.Array)
            return (result, (exPerDiv, chaosPerDiv));

        // First pass: if primary is exalted and rates didn't have divine, read divine line directly
        if (primaryCurrency == "exalted" && !rateMap.ContainsKey("divine"))
        {
            foreach (var line in linesEl.EnumerateArray())
            {
                if (GetString(line, "id").Equals("divine", StringComparison.OrdinalIgnoreCase))
                {
                    double dv = GetDouble(line, "primaryValue");
                    if (dv > 0) exPerDiv = dv;
                }
            }
        }

        foreach (var line in linesEl.EnumerateArray())
        {
            string id = GetString(line, "id");
            double primaryVal = GetDouble(line, "primaryValue");
            if (primaryVal <= 0) continue;

            string name = GetString(line, "name");
            string image = GetString(line, "icon");
            string detailsId = GetString(line, "detailsId");
            string itemCat = category;

            if (itemMeta.TryGetValue(id, out var meta))
            {
                if (string.IsNullOrWhiteSpace(name)) name = meta.name;
                if (string.IsNullOrWhiteSpace(image)) image = meta.image;
                if (string.IsNullOrWhiteSpace(detailsId)) detailsId = meta.detailsId;
                if (!string.IsNullOrWhiteSpace(meta.cat)) itemCat = meta.cat;
            }
            if (string.IsNullOrWhiteSpace(name)) name = id;

            ConvertPrimaryValue(primaryVal, primaryCurrency, exPerDiv, chaosPerDiv, rateMap,
                out double exVal, out double divVal, out double chaosVal);

            var (change7d, spark) = ReadSparkline(line);
            int? gemLevel = ExtractGemLevel(name);

            result.Add(new MarketItem
            {
                Id = id,
                Name = name,
                Category = itemCat,
                Source = "poe.ninja",
                DetailsId = detailsId,
                IconUrl = image,
                ExaltedValue = exVal,
                DivineValue = divVal,
                ChaosValue = chaosVal,
                Volume = GetDouble(line, "volumePrimaryValue"),
                ChangePercent7d = change7d,
                Sparkline = spark,
                GemLevel = gemLevel,
                NormalizedName = FuzzyMatcher.Normalize(name)
            });
        }

        return (result, (exPerDiv, chaosPerDiv));
    }

    /// <summary>
    /// Parses poe.ninja PoE2 stash/current/item/overview JSON response (Uniques, Precursor Tablets).
    /// </summary>
    public static List<MarketItem> ParseStashItemOverviewJson(string json, string category, double fallbackExPerDiv = 100.0, double fallbackChaosPerDiv = 25.0)
    {
        var result = new List<MarketItem>();
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        string primaryCurrency = "divine";
        var rateMap = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        if (root.TryGetProperty("core", out var core) && core.ValueKind == JsonValueKind.Object)
        {
            string p = GetString(core, "primary");
            if (!string.IsNullOrWhiteSpace(p)) primaryCurrency = p.ToLowerInvariant();
            if (core.TryGetProperty("rates", out var ratesEl) && ratesEl.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in ratesEl.EnumerateObject())
                    if (prop.Value.TryGetDouble(out double r)) rateMap[prop.Name] = r;
            }
        }

        double exPerDiv = primaryCurrency == "divine"
            ? rateMap.GetValueOrDefault("exalted", fallbackExPerDiv)
            : (rateMap.TryGetValue("divine", out double dr) && dr > 0 ? 1.0 / dr : fallbackExPerDiv);
        double chaosPerDiv = primaryCurrency == "divine"
            ? rateMap.GetValueOrDefault("chaos", fallbackChaosPerDiv)
            : fallbackChaosPerDiv;

        if (!root.TryGetProperty("lines", out var linesEl) || linesEl.ValueKind != JsonValueKind.Array)
            return result;

        foreach (var line in linesEl.EnumerateArray())
        {
            string name = GetString(line, "name");
            string baseType = GetString(line, "baseType");
            double primaryVal = GetDouble(line, "primaryValue");
            if (string.IsNullOrWhiteSpace(name) || primaryVal <= 0) continue;

            ConvertPrimaryValue(primaryVal, primaryCurrency, exPerDiv, chaosPerDiv, rateMap,
                out double exVal, out double divVal, out double chaosVal);

            var (change7d, spark) = ReadSparkline(line);

            result.Add(new MarketItem
            {
                Id = GetString(line, "detailsId", name),
                Name = name,
                BaseType = baseType,
                Category = category,
                Source = "poe.ninja",
                DetailsId = GetString(line, "detailsId"),
                IconUrl = GetString(line, "icon"),
                ExaltedValue = exVal,
                DivineValue = divVal,
                ChaosValue = chaosVal,
                ListingCount = GetInt(line, "listingCount"),
                ChangePercent7d = change7d,
                Sparkline = spark,
                Variant = GetString(line, "variant"),
                Corrupted = GetBool(line, "corrupted"),
                NormalizedName = FuzzyMatcher.Normalize(name)
            });
        }

        return result;
    }

    public void LoadSnapshotDirectly(MarketSnapshot snapshot) => ApplySnapshot(snapshot);

    private void ApplySnapshot(MarketSnapshot snapshot)
    {
        var index = new Dictionary<string, List<MarketItem>>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in snapshot.Items)
        {
            if (string.IsNullOrWhiteSpace(item.NormalizedName))
                item.NormalizedName = FuzzyMatcher.Normalize(item.Name);

            if (!index.TryGetValue(item.NormalizedName, out var list))
            {
                list = new List<MarketItem>();
                index[item.NormalizedName] = list;
            }
            list.Add(item);
        }

        lock (_lock)
        {
            _snapshot = snapshot;
            _exactIndex = index;
            _allItems = snapshot.Items;
        }

        SnapshotUpdated?.Invoke(snapshot);
    }

    public MarketItem? FindExact(string name, string? baseType = null, bool preferNonCorrupted = true)
    {
        string norm = FuzzyMatcher.Normalize(name);
        if (string.IsNullOrEmpty(norm)) return null;

        List<MarketItem>? candidates;
        lock (_lock)
        {
            if (!_exactIndex.TryGetValue(norm, out candidates) || candidates.Count == 0)
                return null;
            candidates = candidates.ToList();
        }

        if (!string.IsNullOrWhiteSpace(baseType))
        {
            var baseMatches = candidates.Where(c =>
                c.BaseType.Equals(baseType, StringComparison.OrdinalIgnoreCase)).ToList();
            if (baseMatches.Count > 0) candidates = baseMatches;
        }

        if (preferNonCorrupted)
        {
            var clean = candidates.Where(c => !c.Corrupted).ToList();
            if (clean.Count > 0) candidates = clean;
        }

        return candidates.OrderByDescending(c => c.Volume).ThenByDescending(c => c.ListingCount).FirstOrDefault();
    }

    public (MarketItem? Item, double Score) FindBestMatch(string query, double minScore = 0.78, int? requiredGemLevel = null)
    {
        string norm = FuzzyMatcher.Normalize(query);
        if (norm.Length < 3) return (null, 0);

        List<MarketItem> pool;
        lock (_lock)
        {
            if (_exactIndex.TryGetValue(norm, out var exact) && exact.Count > 0)
            {
                var bestExact = exact
                    .Where(i => !requiredGemLevel.HasValue || i.GemLevel == requiredGemLevel)
                    .OrderByDescending(i => i.Volume)
                    .FirstOrDefault();
                if (bestExact != null) return (bestExact, 1.0);
            }
            pool = _allItems;
        }

        MarketItem? bestItem = null;
        double bestScore = 0;

        foreach (var item in pool)
        {
            if (requiredGemLevel.HasValue && item.GemLevel.HasValue && item.GemLevel != requiredGemLevel)
                continue;
            // Skip corrupted duplicate variants during OCR matching
            if (item.Corrupted) continue;
            // Fast length pre-filter to keep matching under 2ms
            if (Math.Abs(item.NormalizedName.Length - norm.Length) > Math.Max(6, norm.Length / 2))
                continue;

            double score = FuzzyMatcher.Similarity(norm, item.NormalizedName);
            if (score > bestScore || (Math.Abs(score - bestScore) < 0.001 && bestItem != null && item.Volume > bestItem.Volume))
            {
                bestScore = score;
                bestItem = item;
            }
        }

        return bestScore >= minScore ? (bestItem, bestScore) : (null, bestScore);
    }

    public List<string> GetCategories()
    {
        List<MarketItem> pool;
        lock (_lock) pool = _allItems.ToList();

        return pool
            .Where(i => !i.Corrupted && !string.IsNullOrWhiteSpace(i.Category))
            .Select(i => i.Category)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(c => c, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public List<MarketItem> SearchItems(string query, string? categoryFilter = null, int limit = 100)
    {
        string norm = FuzzyMatcher.Normalize(query);
        List<MarketItem> pool;
        lock (_lock) pool = _allItems.ToList();

        IEnumerable<MarketItem> filtered = pool.Where(i => !i.Corrupted);
        if (!string.IsNullOrWhiteSpace(categoryFilter) &&
            !categoryFilter.Equals("All", StringComparison.OrdinalIgnoreCase))
        {
            filtered = filtered.Where(i => i.Category.Equals(categoryFilter, StringComparison.OrdinalIgnoreCase));
        }

        var items = filtered.ToList();
        if (string.IsNullOrWhiteSpace(norm))
            return items.OrderByDescending(i => i.ExaltedValue).Take(limit).ToList();

        string[] queryTokens = norm.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var matches = new List<(MarketItem item, double rank)>();

        foreach (var item in items)
        {
            string nameNorm = item.NormalizedName;
            string baseNorm = string.IsNullOrWhiteSpace(item.BaseType) ? string.Empty : FuzzyMatcher.Normalize(item.BaseType);

            if (nameNorm == norm)
            {
                matches.Add((item, 5.0));
                continue;
            }
            if (nameNorm.StartsWith(norm, StringComparison.Ordinal))
            {
                matches.Add((item, 4.0));
                continue;
            }
            if (nameNorm.Contains(norm, StringComparison.Ordinal) ||
                (!string.IsNullOrEmpty(baseNorm) && baseNorm.Contains(norm, StringComparison.Ordinal)))
            {
                matches.Add((item, 3.0));
                continue;
            }
            if (queryTokens.Length > 1 && queryTokens.All(t => nameNorm.Contains(t, StringComparison.Ordinal)))
            {
                matches.Add((item, 2.5));
                continue;
            }
            if (item.Category.Contains(norm, StringComparison.OrdinalIgnoreCase))
            {
                matches.Add((item, 1.5));
                continue;
            }

            // Fuzzy typo tolerance (e.g. "divne orb", "blazng flux")
            if (norm.Length >= 4)
            {
                double sim = FuzzyMatcher.Similarity(norm, nameNorm);
                if (sim >= 0.68)
                    matches.Add((item, sim));
            }
        }

        return matches
            .OrderByDescending(m => m.rank)
            .ThenByDescending(m => m.item.Volume > 0 ? 1 : 0)
            .ThenByDescending(m => m.item.ExaltedValue)
            .Select(m => m.item)
            .Take(limit)
            .ToList();
    }

    private static void ConvertPrimaryValue(
        double primaryVal,
        string primaryCurrency,
        double exPerDiv,
        double chaosPerDiv,
        Dictionary<string, double> rates,
        out double exVal,
        out double divVal,
        out double chaosVal)
    {
        if (primaryCurrency == "divine")
        {
            divVal = primaryVal;
            exVal = primaryVal * (exPerDiv > 0 ? exPerDiv : 100.0);
            chaosVal = primaryVal * (chaosPerDiv > 0 ? chaosPerDiv : 25.0);
        }
        else if (primaryCurrency == "exalted")
        {
            exVal = primaryVal;
            divVal = exPerDiv > 0 ? primaryVal / exPerDiv : 0;
            chaosVal = rates.TryGetValue("chaos", out double cr) && cr > 0
                ? primaryVal * cr
                : (chaosPerDiv > 0 ? divVal * chaosPerDiv : 0);
        }
        else
        {
            chaosVal = primaryVal;
            divVal = chaosPerDiv > 0 ? primaryVal / chaosPerDiv : 0;
            exVal = divVal * (exPerDiv > 0 ? exPerDiv : 100.0);
        }
    }

    private static (double totalChange, List<double?> points) ReadSparkline(JsonElement line)
    {
        var points = new List<double?>();
        double change = 0;

        JsonElement sl;
        if (!line.TryGetProperty("sparkline", out sl) && !line.TryGetProperty("sparkLine", out sl))
            return (0, points);

        if (sl.ValueKind != JsonValueKind.Object) return (0, points);
        change = GetDouble(sl, "totalChange");
        if (sl.TryGetProperty("data", out var dataEl) && dataEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var p in dataEl.EnumerateArray())
                points.Add(p.ValueKind == JsonValueKind.Number && p.TryGetDouble(out double d) ? d : null);
        }
        return (change, points);
    }

    private static int? ExtractGemLevel(string name)
    {
        var m = System.Text.RegularExpressions.Regex.Match(name, @"\(Level\s+(\d+)\)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return m.Success && int.TryParse(m.Groups[1].Value, out int lvl) ? lvl : null;
    }

    private static List<MarketItem> DeduplicateItems(List<MarketItem> items)
    {
        return items
            .GroupBy(i => $"{i.NormalizedName}|{i.BaseType.ToLowerInvariant()}|{i.Corrupted}|{i.Variant?.ToLowerInvariant()}")
            .Select(g => g.OrderByDescending(x => x.Volume).ThenByDescending(x => x.ListingCount).First())
            .ToList();
    }

    private string GetCachePath(string league)
    {
        string safe = string.Concat(league.Select(c => char.IsLetterOrDigit(c) ? c : '_'));
        return Path.Combine(_settings.SettingsDirectory, "cache", $"market_{safe}.json");
    }

    private void SaveToDiskCache(MarketSnapshot snapshot)
    {
        try
        {
            string path = GetCachePath(snapshot.League);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, JsonSerializer.Serialize(snapshot));
        }
        catch { }
    }

    private static string GetString(JsonElement el, string prop, string fallback = "")
    {
        if (el.TryGetProperty(prop, out var v))
        {
            return v.ValueKind switch
            {
                JsonValueKind.String => v.GetString() ?? fallback,
                JsonValueKind.Number => v.GetRawText(),
                _ => fallback
            };
        }
        return fallback;
    }

    private static double GetDouble(JsonElement el, string prop)
        => el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out double d) ? d : 0;

    private static int GetInt(JsonElement el, string prop)
        => el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int i) ? i : 0;

    private static bool GetBool(JsonElement el, string prop)
        => el.TryGetProperty(prop, out var v) && (v.ValueKind == JsonValueKind.True);

    public void Dispose() => _http.Dispose();
}
