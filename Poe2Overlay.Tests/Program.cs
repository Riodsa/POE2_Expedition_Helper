using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Runtime.InteropServices;
using Poe2Overlay.Models;
using Poe2Overlay.Services;

namespace Poe2Overlay.Tests;

internal static class Program
{
    private static int _passed;
    private static int _failed;

    private static async Task<int> Main(string[] args)
    {
        bool runLiveApi = args.Contains("--live", StringComparer.OrdinalIgnoreCase);
        int previewIdx = Array.FindIndex(args, a => a.Equals("--render-preview", StringComparison.OrdinalIgnoreCase));
        string? previewOutPath = previewIdx >= 0 && previewIdx + 1 < args.Length ? args[previewIdx + 1] : null;

        Console.WriteLine("=== Poe2Overlay Expedition OCR & Search Test Suite ===\n");

        Run("MarketDataService: poe.ninja Exchange JSON (primary=divine)", TestNinjaExchangeDivinePrimary);
        Run("MarketDataService: poe.ninja Exchange JSON (primary=exalted)", TestNinjaExchangeExaltedPrimary);
        Run("MarketDataService: poe.ninja Stash Uniques JSON", TestNinjaStashUniques);
        Run("MarketDataService: Quick Price Search (Exact, Partial, Category & Fuzzy Typos)", TestQuickPriceSearch);
        Run("FuzzyMatcher: OCR Typo Tolerance", TestFuzzyMatcher);
        Run("LogbookRumorService: All 20 PoE2 Rumors, ISLAND RUMORS Header, OCR Matching & Verdict", TestLogbookRumorMatching);
        Run("RuneshapeScanner: Dual-Mode Rewards + ISLAND RUMORS Header-Gated Detection", TestRuneshapeAndRumorScannerLogic);
        Run("WPF UI Binding: SettingsWindow (Price Search + Rumors) & ExpeditionOverlay Render", () => TestWpfUiRender(previewOutPath));
        await RunAsync("WindowsOcrService: End-to-End Real Windows OCR on Synthetic Runeshape Panel", TestRealWindowsOcrRuneshapeEndToEnd);
        await RunAsync("WindowsOcrService: Hard PoE2 Dim/Colored Runeshape Panel (Inverted + Standard Merge)", TestRealWindowsOcrHardDimRuneshape);
        await RunAsync("WindowsOcrService: End-to-End Real Windows OCR on Synthetic Logbook Rumors Tooltip", TestRealWindowsOcrRumorsEndToEnd);
        await RunAsync("WindowsOcrService: Hard PoE2 Dim Bronze + Small Italic Blue Rumors Tooltip (Inverted OCR)", TestRealWindowsOcrHardDimItalicRumors);

        if (runLiveApi)
        {
            await RunAsync("LIVE API: poe.ninja PoE2 Market Sync", TestLiveMarketSyncAsync);
        }

        Console.WriteLine($"\n=== Results: {_passed} passed, {_failed} failed ===");
        return _failed == 0 ? 0 : 1;
    }

    private static void Run(string name, Action test)
    {
        try
        {
            test();
            _passed++;
            Console.WriteLine($"[PASS] {name}");
        }
        catch (Exception ex)
        {
            _failed++;
            Console.WriteLine($"[FAIL] {name}: {ex.Message}");
        }
    }

    private static async Task RunAsync(string name, Func<Task> test)
    {
        try
        {
            await test();
            _passed++;
            Console.WriteLine($"[PASS] {name}");
        }
        catch (Exception ex)
        {
            _failed++;
            Console.WriteLine($"[FAIL] {name}: {ex.Message}");
        }
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private static void TestNinjaExchangeDivinePrimary()
    {
        const string json = """
{
  "core": {
    "primary": "divine",
    "secondary": "exalted",
    "rates": { "exalted": 300.0, "chaos": 30.0 }
  },
  "lines": [
    { "id": "blazing-flux", "primaryValue": 0.1, "volumePrimaryValue": 50.0, "sparkline": { "totalChange": 15.5, "data": [1, 2, 3] } }
  ],
  "items": [
    { "id": "blazing-flux", "name": "Blazing Flux", "category": "Expedition", "detailsId": "blazing-flux" }
  ]
}
""";
        var (items, rates) = MarketDataService.ParseExchangeOverviewJson(json, "Expedition");
        Assert(items.Count == 1, "Should parse 1 item");
        Assert(items[0].Name == "Blazing Flux", "Should join name from items array");
        Assert(Math.Abs(items[0].DivineValue - 0.1) < 0.0001, "Divine value mismatch");
        Assert(Math.Abs(items[0].ExaltedValue - 30.0) < 0.01, $"Expected 30 ex, got {items[0].ExaltedValue}");
        Assert(Math.Abs(items[0].ChaosValue - 3.0) < 0.01, $"Expected 3 chaos, got {items[0].ChaosValue}");
        Assert(Math.Abs(rates.exPerDiv - 300.0) < 0.01, "exPerDiv mismatch");
    }

    private static void TestNinjaExchangeExaltedPrimary()
    {
        const string json = """
{
  "core": {
    "primary": "exalted",
    "secondary": "divine",
    "rates": { "divine": 0.04, "chaos": 0.25 }
  },
  "lines": [
    { "id": "storm-rune", "primaryValue": 5.0, "volumePrimaryValue": 10.0 }
  ],
  "items": [
    { "id": "storm-rune", "name": "Storm Rune", "category": "Runes" }
  ]
}
""";
        var (items, rates) = MarketDataService.ParseExchangeOverviewJson(json, "Runes");
        Assert(items.Count == 1, "Should parse 1 rune");
        Assert(Math.Abs(items[0].ExaltedValue - 5.0) < 0.01, "Expected 5 ex");
        Assert(Math.Abs(items[0].DivineValue - 0.2) < 0.01, $"Expected 0.2 div, got {items[0].DivineValue}");
        Assert(Math.Abs(rates.exPerDiv - 25.0) < 0.01, $"Expected 25 ex/div, got {rates.exPerDiv}");
    }

    private static void TestNinjaStashUniques()
    {
        const string json = """
{
  "core": { "primary": "divine", "rates": { "exalted": 298.0, "chaos": 27.5 } },
  "lines": [
    {
      "id": 730,
      "detailsId": "runeseekers-call-runic-fork",
      "name": "Runeseeker's Call",
      "baseType": "Runic Fork",
      "primaryValue": 3.5,
      "listingCount": 42,
      "corrupted": false,
      "sparkLine": { "totalChange": 25.0, "data": [10, 20, 25] }
    }
  ]
}
""";
        var items = MarketDataService.ParseStashItemOverviewJson(json, "UniqueWeapons");
        Assert(items.Count == 1 && items[0].Name == "Runeseeker's Call", "Unique parse failed");
        Assert(Math.Abs(items[0].DivineValue - 3.5) < 0.01, "Unique divine value mismatch");
        Assert(Math.Abs(items[0].ExaltedValue - 1043.0) < 0.1, "Unique exalted value mismatch");
        Assert(Math.Abs(items[0].ChangePercent7d - 25.0) < 0.1, "sparkLine (capital L) should parse");
    }

    private static void TestQuickPriceSearch()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "Poe2OverlaySearch_" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var settings = new SettingsService(tempDir);
            var market = new MarketDataService(settings);
            market.LoadSnapshotDirectly(BuildMockSnapshot());

            var cats = market.GetCategories();
            Assert(cats.Contains("Currency") && cats.Contains("Expedition") && cats.Contains("Runes"), "Categories missing");

            var exact = market.SearchItems("divine");
            Assert(exact.Count > 0 && exact[0].Name == "Divine Orb", "Prefix search should rank Divine Orb #1");

            var fuzzy = market.SearchItems("Blazng Flx");
            Assert(fuzzy.Count > 0 && fuzzy[0].Name == "Blazing Flux", "Fuzzy typo search should find Blazing Flux");

            var byCat = market.SearchItems("", "Runes");
            Assert(byCat.Count == 1 && byCat[0].Name == "Storm Rune", "Category filter failed");
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    private static void TestFuzzyMatcher()
    {
        double s1 = FuzzyMatcher.Similarity(FuzzyMatcher.Normalize("Divlne Orb"), FuzzyMatcher.Normalize("Divine Orb"));
        Assert(s1 >= 0.85, $"Expected >= 0.85 for minor OCR typo, got {s1}");

        double s2 = FuzzyMatcher.Similarity(FuzzyMatcher.Normalize("Omen of Abyssal Echces"), FuzzyMatcher.Normalize("Omen of Abyssal Echoes"));
        Assert(s2 >= 0.90, $"Expected >= 0.90, got {s2}");
    }

    private static void TestLogbookRumorMatching()
    {
        var svc = new LogbookRumorService();
        Assert(svc.AllRumors.Count == 20, $"Expected 20 official PoE2 rumors, got {svc.AllRumors.Count}");

        var (r1, s1) = svc.MatchOcrLine("Fallen stars...");
        Assert(r1 != null && r1.Tier == RumorTier.S && r1.IslandName == "Moor of Fallen Skies" && s1 >= 0.95, "Failed S-tier Fallen stars");

        var (r2, _) = svc.MatchOcrLine("Unknown ruins... You will find what they did not.");
        Assert(r2 != null && r2.Tier == RumorTier.S && r2.IslandName == "Exhumed Ruins", "Failed flavor-suffixed Unknown ruins");

        var (r3, _) = svc.MatchOcrLine("Origin of the fall...");
        Assert(r3 != null && r3.Tier == RumorTier.S && r3.IslandName == "Obscure Island", "Failed Olroth rumor");

        var (r4, _) = svc.MatchOcrLine("Nothing to drlnk...");
        Assert(r4 != null && r4.IslandName == "Stagnant Basin", "Failed fuzzy OCR typo on Nothin' to drink");

        var (r5, _) = svc.MatchOcrLine("It's dry at least...");
        Assert(r5 != null && r5.Tier == RumorTier.C && r5.IslandName == "Sloughed Gully", "Failed C-tier rumor");

        var (verdict, topTier) = LogbookRumorService.GetVerdict(new[]
        {
            new DetectedRumor { Rumor = r5!, MatchScore = 1.0 },
            new DetectedRumor { Rumor = r1!, MatchScore = 1.0 }
        });
        Assert(topTier == RumorTier.S && verdict.Contains("MUST USE LOGBOOK"), $"Unexpected verdict: {verdict}");

        var searchOlroth = svc.Search("Olroth");
        Assert(searchOlroth.Count == 1 && searchOlroth[0].IslandName == "Obscure Island", "Rumor guide search for boss failed");

        // Verify ISLAND RUMORS header detection (exact, UK spelling, OCR typos, negatives)
        Assert(LogbookRumorService.IsIslandRumorsHeader("ISLAND RUMORS"), "Should detect exact ISLAND RUMORS");
        Assert(LogbookRumorService.IsIslandRumorsHeader("Island Rumours"), "Should detect Island Rumours");
        Assert(LogbookRumorService.IsIslandRumorsHeader("ISLAND RUM0RS"), "Should tolerate OCR 0->O");
        Assert(LogbookRumorService.IsIslandRumorsHeader("1SLAND RUMORS"), "Should tolerate OCR 1->I");
        Assert(LogbookRumorService.IsIslandRumorsHeader("ISLANO RUMORS"), "Should tolerate OCR D->O");
        Assert(LogbookRumorService.IsIslandRumorsHeader("ISLANDRUMORS"), "Should tolerate missing space");
        Assert(LogbookRumorService.IsIslandRumorsHeader("I S L A N D  R U M O R S"), "Should tolerate wide tracking");
        Assert(LogbookRumorService.IsIslandRumorsHeader("ISLAND RUMOR5"), "Should tolerate OCR 5->S");
        Assert(!LogbookRumorService.IsIslandRumorsHeader("Runeshape Combinations"), "Should reject Runeshape header");
        Assert(!LogbookRumorService.IsIslandRumorsHeader("Fallen stars..."), "Should reject rumor body as header");

        var (rCompact, _) = svc.MatchOcrLine("Star drinker...");
        Assert(rCompact != null && rCompact.IslandName == "Secluded Temple", "Should match OCR split 'Star drinker...'");

        var (rGlitch, _) = svc.MatchOcrLine("• Suiphite!", minFuzzyScore: 0.74);
        Assert(rGlitch != null && rGlitch.IslandName == "Scorched Cay", "Should match glitched '• Suiphite!' under header");

        var (shortVerdict, shortTier) = LogbookRumorService.GetShortVerdict(new[]
        {
            new DetectedRumor { Rumor = r1!, MatchScore = 1.0 }
        });
        Assert(shortTier == RumorTier.S && shortVerdict.Contains("MUST USE LOGBOOK"), $"Unexpected short verdict: {shortVerdict}");
    }

    private static void TestRuneshapeAndRumorScannerLogic()
    {
        var (name1, qty1, _) = RuneshapeScannerService.ParseRewardLine("3x Divine Orb");
        Assert(name1 == "Divine Orb" && qty1 == 3, $"Got {name1} x{qty1}");

        var (name2, qty2, _) = RuneshapeScannerService.ParseRewardLine("Ix Exalted Orb");
        Assert(name2 == "Exalted Orb" && qty2 == 1, $"OCR Ix glitch should parse as 1: got {name2} x{qty2}");

        var (name3, qty3, lvl3) = RuneshapeScannerService.ParseRewardLine("2x Uncut Skill Gem Lv 19");
        Assert(name3 == "Uncut Skill Gem (Level 19)" && qty3 == 2 && lvl3 == 19, $"Got {name3} x{qty3} lv{lvl3}");

        var (name4, qty4, _) = RuneshapeScannerService.ParseRewardLine("3xDivine Orb (5 Runes)");
        Assert(name4 == "Divine Orb" && qty4 == 3, $"Compact qty + rune suffix failed: got {name4} x{qty4}");

        var (name5, qty5, _) = RuneshapeScannerService.ParseRewardLine("x4 Storm Rune [3 Slots]");
        Assert(name5 == "Storm Rune" && qty5 == 4, $"Prefix x-qty + slot suffix failed: got {name5} x{qty5}");

        var (name6, qty6, _) = RuneshapeScannerService.ParseRewardLine("Ixchel's Torment");
        Assert(name6 == "Ixchel's Torment" && qty6 == 1, $"Should not strip 'Ix' from real item name: got {name6} x{qty6}");

        var tempDir = Path.Combine(Path.GetTempPath(), "Poe2OverlayTest_" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var settings = new SettingsService(tempDir);
            var market = new MarketDataService(settings);
            market.LoadSnapshotDirectly(BuildMockSnapshot());
            var rumors = new LogbookRumorService();
            var scanner = new RuneshapeScannerService(settings, market, rumors, new ScreenCaptureService(), new WindowsOcrService());

            var lines = new List<OcrLineBox>
            {
                new() { Text = "Runeshape Combinations", ScreenBounds = new RectD(100, 100, 220, 22) },
                new() { Text = "5x Exalted Orb", ScreenBounds = new RectD(100, 140, 180, 20) },
                new() { Text = "2x Omen of Abyssal Echoes", ScreenBounds = new RectD(100, 175, 240, 20) },
                new() { Text = "3x Blazing Flux", ScreenBounds = new RectD(100, 210, 180, 20) },
            };

            var res = scanner.AnalyzeOcrLines(lines, new RectD(80, 80, 400, 240));
            Assert(res.Rewards.Count == 3, $"Expected 3 matched rewards, got {res.Rewards.Count}");
            Assert(res.BestReward?.Item.Name == "Omen of Abyssal Echoes", $"Expected Omen as best pick, got {res.BestReward?.Item.Name}");
            Assert(res.BestReward!.Quantity == 2 && Math.Abs(res.BestReward.TotalDivine - 3.4) < 0.01, "Stack total mismatch");

            // 1. Without ISLAND RUMORS header, rumors must NOT false-trigger in live/auto OCR
            var noHeaderLines = new List<OcrLineBox>
            {
                new() { Text = "Fallen stars...", ScreenBounds = new RectD(300, 250, 150, 20) }
            };
            var noHeaderRes = scanner.AnalyzeOcrLines(noHeaderLines, new RectD(200, 200, 400, 200));
            Assert(noHeaderRes.Rumors.Count == 0 && !noHeaderRes.RumorHeaderBounds.HasValue,
                "Rumors should not trigger without ISLAND RUMORS header");

            // 2. With ISLAND RUMORS header, only rumors BELOW the header & horizontally aligned match
            var withHeaderLines = new List<OcrLineBox>
            {
                new() { Text = "Origin of the fall...", ScreenBounds = new RectD(400, 140, 180, 20) }, // ABOVE header -> ignore
                new() { Text = "ISLAND RUMORS", ScreenBounds = new RectD(400, 200, 160, 22) },
                new() { Text = "Fallen stars...", ScreenBounds = new RectD(390, 236, 150, 20) },         // BELOW header -> match
                new() { Text = "Crazed Chieftain...", ScreenBounds = new RectD(380, 266, 175, 20) },     // BELOW header -> match
                new() { Text = "Sulphite!", ScreenBounds = new RectD(1200, 240, 90, 20) },               // Far away horizontally -> ignore
                new() { Text = "1x Divine Orb", ScreenBounds = new RectD(400, 310, 130, 20) }
            };
            var rumorRes = scanner.AnalyzeOcrLines(withHeaderLines, new RectD(300, 100, 1000, 300), requireRumorHeader: true, rumorsOnly: true);
            Assert(rumorRes.RumorHeaderBounds.HasValue, "RumorHeaderBounds should be recorded");
            Assert(rumorRes.Rumors.Count == 2, $"Expected 2 rumors strictly below ISLAND RUMORS, got {rumorRes.Rumors.Count}");
            Assert(rumorRes.Rumors[0].Rumor.IslandName == "Moor of Fallen Skies", "Top rumor should be Moor of Fallen Skies");
            Assert(rumorRes.Rumors[1].Rumor.IslandName == "The Jade Isles", "Second rumor should be The Jade Isles");
            Assert(rumorRes.Rewards.Count == 0, "rumorsOnly: true should ignore currency/stash items");

            // 3. Same-row horizontal split merge ("ISLAND" + "RUMORS" and "Fallen" + "stars...")
            var splitLines = new List<OcrLineBox>
            {
                new() { Text = "ISLAND", ScreenBounds = new RectD(400, 200, 70, 20) },
                new() { Text = "RUMORS", ScreenBounds = new RectD(492, 201, 78, 20) },
                new() { Text = "Fallen", ScreenBounds = new RectD(400, 236, 55, 18) },
                new() { Text = "stars...", ScreenBounds = new RectD(468, 237, 60, 18) }
            };
            var splitRes = scanner.AnalyzeOcrLines(splitLines, new RectD(350, 180, 300, 140), requireRumorHeader: true, rumorsOnly: true);
            Assert(splitRes.RumorHeaderBounds.HasValue && splitRes.Rumors.Count == 1 && splitRes.Rumors[0].Rumor.IslandName == "Moor of Fallen Skies",
                "Split same-row ISLAND + RUMORS and Fallen + stars... should merge and match");

            // 4. High-confidence phrase-only fallback rescues verbatim multi-word rumor if header was obscured,
            //    while NEVER matching revealed Atlas IslandNames or single-word terms
            var fallbackLines = new List<OcrLineBox>
            {
                new() { Text = "Moor of Fallen Skies", ScreenBounds = new RectD(300, 200, 200, 20) }, // IslandName -> ignore
                new() { Text = "Sulphite!", ScreenBounds = new RectD(300, 230, 90, 20) },             // Single-word -> ignore without header
                new() { Text = "Unknown ruins...", ScreenBounds = new RectD(300, 260, 160, 20) }      // Multi-word verbatim rumor -> rescue!
            };
            var fbRes = scanner.AnalyzeOcrLines(fallbackLines, new RectD(250, 180, 350, 150),
                requireRumorHeader: true, rumorsOnly: true, allowHighConfidencePhraseFallback: true);
            Assert(fbRes.Rumors.Count == 1 && fbRes.Rumors[0].Rumor.IslandName == "Exhumed Ruins",
                $"High-confidence fallback should rescue only 'Unknown ruins...', got {fbRes.Rumors.Count}");

            // 5. Same-row adjacent UI columns glued by MergeSameRowLines must still rescue Runeshape rewards
            var gluedRewardLines = new List<OcrLineBox>
            {
                new() { Text = "3x Exalted Orb", ScreenBounds = new RectD(100, 140, 140, 20) },
                new() { Text = "Tier 2", ScreenBounds = new RectD(270, 140, 60, 20) },
                new() { Text = "2x", ScreenBounds = new RectD(100, 180, 28, 20) },
                new() { Text = "Divine Orb", ScreenBounds = new RectD(142, 180, 105, 20) },
                new() { Text = "Active", ScreenBounds = new RectD(275, 180, 58, 20) }
            };
            var gluedRes = scanner.AnalyzeOcrLines(gluedRewardLines, new RectD(80, 120, 320, 140));
            Assert(gluedRes.Rewards.Count == 2, $"Expected 2 rescued rewards despite adjacent columns, got {gluedRes.Rewards.Count}");
            Assert(gluedRes.Rewards.Any(r => r.Item.Name == "Exalted Orb" && r.Quantity == 3), "Should rescue 3x Exalted Orb");
            Assert(gluedRes.Rewards.Any(r => r.Item.Name == "Divine Orb" && r.Quantity == 2 && r.IsBestPick), "Should rescue 2x Divine Orb as Best Pick");

            // 6. MergeScanResults combines inverted + standard passes without duplicating items and recalculates Best Pick
            var passInv = new ExpeditionScanResult
            {
                ScannedRegion = new RectD(80, 120, 320, 160),
                Rewards = new List<DetectedReward>
                {
                    new() { Item = market.FindExact("Storm Rune")!, Quantity = 4, MatchScore = 0.95, ScreenBounds = new RectD(100, 140, 120, 20), IsBestPick = true },
                    new() { Item = market.FindExact("Blazing Flux")!, Quantity = 2, MatchScore = 0.88, ScreenBounds = new RectD(100, 180, 130, 20) }
                }
            };
            var passStd = new ExpeditionScanResult
            {
                ScannedRegion = new RectD(80, 120, 320, 160),
                Rewards = new List<DetectedReward>
                {
                    new() { Item = market.FindExact("Blazing Flux")!, Quantity = 2, MatchScore = 0.96, ScreenBounds = new RectD(100, 182, 130, 20) },
                    new() { Item = market.FindExact("Divine Orb")!, Quantity = 1, MatchScore = 0.99, ScreenBounds = new RectD(100, 220, 120, 20), IsBestPick = true }
                }
            };
            var mergedRes = RuneshapeScannerService.MergeScanResults(passInv, passStd);
            Assert(mergedRes.Rewards.Count == 3, $"Merged pass should deduplicate to 3 rewards, got {mergedRes.Rewards.Count}");
            Assert(mergedRes.Rewards.Count(r => r.IsBestPick) == 1 && mergedRes.BestReward?.Item.Name == "Divine Orb",
                "Merged pass should mark only Divine Orb as Best Pick");
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    private static void TestWpfUiRender(string? previewOutPath = null)
    {
        Exception? staError = null;
        var thread = new Thread(() =>
        {
            try
            {
                var tempDir = Path.Combine(Path.GetTempPath(), "Poe2OverlayWpf_" + Guid.NewGuid().ToString("N")[..8]);
                try
                {
                    if (System.Windows.Application.Current == null)
                    {
                        var app = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
                        app.Resources.MergedDictionaries.Add(new System.Windows.ResourceDictionary
                        {
                            Source = new Uri("pack://application:,,,/Poe2Overlay;component/Views/Styles/Poe2Theme.xaml", UriKind.Absolute)
                        });
                    }

                    foreach (string cid in new[] { "exalted", "divine", "chaos" })
                        Assert(CurrencyIconService.GetOrbImage(cid) != null, $"Missing embedded PoE2 PNG for '{cid}'");

                    var settings = new SettingsService(tempDir);
                    var market = new MarketDataService(settings);
                    market.LoadSnapshotDirectly(BuildMockSnapshot());
                    var rumors = new LogbookRumorService();
                    var ocr = new WindowsOcrService();
                    var scanner = new RuneshapeScannerService(settings, market, rumors, new ScreenCaptureService(), ocr);

                    var win = new Poe2Overlay.Views.SettingsWindow(settings, market, rumors, ocr, scanner);
                    win.RefreshMarketBrowser();

                    var root = (System.Windows.FrameworkElement)win.Content;
                    root.Measure(new System.Windows.Size(880, 670));
                    root.Arrange(new System.Windows.Rect(0, 0, 880, 670));
                    root.UpdateLayout();

                    if (!string.IsNullOrWhiteSpace(previewOutPath))
                    {
                        static void SavePreview(System.Windows.FrameworkElement el, string path)
                        {
                            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                            var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(880, 670, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                            var dv = new System.Windows.Media.DrawingVisual();
                            using (var dc = dv.RenderOpen())
                            {
                                dc.DrawRectangle(new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x0B, 0x0C, 0x10)), null, new System.Windows.Rect(0, 0, 880, 670));
                                dc.DrawRectangle(new System.Windows.Media.VisualBrush(el), null, new System.Windows.Rect(0, 0, 880, 670));
                            }
                            rtb.Render(dv);
                            var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
                            enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rtb));
                            using var fs = File.Create(path);
                            enc.Save(fs);
                        }

                        SavePreview(root, previewOutPath);

                        // Also render Tab 2 (Logbook Rumors) preview next to it
                        var tabs = (System.Windows.Controls.TabControl)win.FindName("MainTabs");
                        tabs.SelectedIndex = 1;
                        root.Measure(new System.Windows.Size(880, 670));
                        root.Arrange(new System.Windows.Rect(0, 0, 880, 670));
                        root.UpdateLayout();
                        string rumorsPath = Path.Combine(Path.GetDirectoryName(previewOutPath)!, "rumors_preview.png");
                        SavePreview(root, rumorsPath);
                    }

                    // Also ensure ExpeditionOverlayWindow & AutoStatusOverlayWindow instantiate and update cleanly
                    var overlay = new Poe2Overlay.Views.ExpeditionOverlayWindow(settings);
                    Assert(overlay != null, "ExpeditionOverlayWindow failed to instantiate");

                    var autoBadge = new Poe2Overlay.Views.AutoStatusOverlayWindow();
                    autoBadge.ApplyVisualState(true, "Alt+A");
                    Assert(((System.Windows.Controls.TextBlock)autoBadge.FindName("StatusText")).Text == "AUTO: ON", "AutoStatusOverlayWindow ON text mismatch");
                    autoBadge.ApplyVisualState(false, "Alt+A");
                    Assert(((System.Windows.Controls.TextBlock)autoBadge.FindName("StatusText")).Text == "AUTO: OFF", "AutoStatusOverlayWindow OFF text mismatch");
                }
                finally
                {
                    if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
                }
            }
            catch (Exception ex)
            {
                staError = ex;
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (staError != null) throw staError;
    }

    private static async Task TestRealWindowsOcrRuneshapeEndToEnd()
    {
        var ocr = new WindowsOcrService();
        Assert(ocr.IsAvailable, "Windows.Media.Ocr engine should be available on Windows 10/11");

        var frame = RenderSyntheticPanel(520, 210, "Runeshape Combinations", new[]
        {
            "2x Divine Orb",
            "4x Blazing Flux",
            "1x Storm Rune"
        });

        var ocrLines = await ocr.RecognizeFrameAsync(frame, scaleFactor: 2.0, contrast: 1.35);
        Assert(ocrLines.Count >= 4, $"Real Windows OCR expected >= 4 lines, got {ocrLines.Count}");

        var tempDir = Path.Combine(Path.GetTempPath(), "Poe2OverlayOcr1_" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var settings = new SettingsService(tempDir);
            var market = new MarketDataService(settings);
            market.LoadSnapshotDirectly(BuildMockSnapshot());
            var scanner = new RuneshapeScannerService(settings, market, new LogbookRumorService(), new ScreenCaptureService(), ocr);

            var scan = scanner.AnalyzeOcrLines(ocrLines, frame.ScreenRegion);
            Console.WriteLine($"       -> OCR read {ocrLines.Count} lines, matched {scan.Rewards.Count} rewards");
            Assert(scan.Rewards.Count == 3, $"Expected 3 OCR-matched rewards, got {scan.Rewards.Count}");
            Assert(scan.BestReward?.Item.Name == "Divine Orb" && scan.BestReward.Quantity == 2, "Best pick should be 2x Divine Orb");
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    private static async Task TestRealWindowsOcrHardDimRuneshape()
    {
        var ocr = new WindowsOcrService();
        Assert(ocr.IsAvailable, "Windows.Media.Ocr engine should be available on Windows 10/11");

        // Realistic PoE2 dark translucent Verisium Remnant / Runeshape Combinations panel:
        // dim bronze/gold currency text, teal gem text, pale-blue rune text, plus a brighter hovered row.
        const int w = 520, h = 250;
        using var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            using var bgBrush = new LinearGradientBrush(
                new Rectangle(0, 0, w, h),
                Color.FromArgb(255, 10, 12, 18),
                Color.FromArgb(255, 20, 22, 30),
                90f);
            g.FillRectangle(bgBrush, 0, 0, w, h);

            // Highlighted/hovered third row (lighter translucent fill)
            using var hoverBrush = new SolidBrush(Color.FromArgb(255, 58, 52, 42));
            g.FillRectangle(hoverBrush, 20, 134, w - 40, 34);

            using var fontTitle = new Font("Georgia", 13f, FontStyle.Bold);
            using var fontRow = new Font("Georgia", 12f, FontStyle.Regular);
            using var dimGold = new SolidBrush(Color.FromArgb(255, 168, 146, 106));
            using var currencyTan = new SolidBrush(Color.FromArgb(255, 170, 158, 130));
            using var paleBlue = new SolidBrush(Color.FromArgb(255, 142, 170, 224));
            using var brightWhite = new SolidBrush(Color.FromArgb(255, 240, 242, 248));
            using var gemTeal = new SolidBrush(Color.FromArgb(255, 62, 178, 168));

            g.DrawString("RUNESHAPE COMBINATIONS", fontTitle, dimGold, 30, 18);
            g.DrawString("2x Divine Orb (5 Runes)", fontRow, currencyTan, 34, 64);
            g.DrawString("4x Storm Rune", fontRow, paleBlue, 34, 102);
            g.DrawString("3x Blazing Flux", fontRow, brightWhite, 34, 142);
            g.DrawString("1x Uncut Skill Gem (Level 19)", fontRow, gemTeal, 34, 182);
        }

        var rect = new Rectangle(0, 0, w, h);
        var data = bmp.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        byte[] bytes = new byte[w * h * 4];
        Marshal.Copy(data.Scan0, bytes, 0, bytes.Length);
        bmp.UnlockBits(data);

        var frame = new CapturedFrame
        {
            BgraPixels = bytes,
            Width = w,
            Height = h,
            ScreenRegion = new RectD(300, 200, w, h)
        };

        var tempDir = Path.Combine(Path.GetTempPath(), "Poe2OverlayOcrHardRune_" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var settings = new SettingsService(tempDir);
            var market = new MarketDataService(settings);
            market.LoadSnapshotDirectly(BuildMockSnapshot());
            var scanner = new RuneshapeScannerService(settings, market, new LogbookRumorService(), new ScreenCaptureService(), ocr);

            var invLines = await ocr.RecognizeFrameInvertedAsync(frame, scaleFactor: 2.2, contrast: 1.4);
            var stdLines = await ocr.RecognizeFrameAsync(frame, scaleFactor: 2.2, contrast: 1.4);
            var invRes = scanner.AnalyzeOcrLines(invLines, frame.ScreenRegion);
            var stdRes = scanner.AnalyzeOcrLines(stdLines, frame.ScreenRegion);
            var merged = RuneshapeScannerService.MergeScanResults(invRes, stdRes);

            Console.WriteLine($"       -> Hard dim/colored Runeshape OCR: inv={invRes.Rewards.Count}, std={stdRes.Rewards.Count}, merged={merged.Rewards.Count}/4 (Best: {merged.BestReward?.Item.Name})");
            Assert(merged.Rewards.Count == 4, $"Expected all 4 hard Runeshape rewards after merged OCR, got {merged.Rewards.Count}");
            Assert(merged.BestReward?.Item.Name == "Divine Orb" && merged.BestReward.Quantity == 2, "Best pick should be 2x Divine Orb");
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    private static async Task TestRealWindowsOcrRumorsEndToEnd()
    {
        var ocr = new WindowsOcrService();
        Assert(ocr.IsAvailable, "Windows.Media.Ocr engine should be available on Windows 10/11");

        var frame = RenderSyntheticPanel(560, 220, "ISLAND RUMORS", new[]
        {
            "Fallen stars...",
            "Crazed Chieftain...",
            "It's dry at least..."
        });

        var ocrLines = await ocr.RecognizeFrameAsync(frame, scaleFactor: 2.0, contrast: 1.35);
        var tempDir = Path.Combine(Path.GetTempPath(), "Poe2OverlayOcr2_" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var settings = new SettingsService(tempDir);
            var market = new MarketDataService(settings);
            market.LoadSnapshotDirectly(BuildMockSnapshot());
            var scanner = new RuneshapeScannerService(settings, market, new LogbookRumorService(), new ScreenCaptureService(), ocr);

            var scan = scanner.AnalyzeOcrLines(ocrLines, frame.ScreenRegion);
            Console.WriteLine($"       -> OCR read {ocrLines.Count} lines, header={scan.RumorHeaderBounds.HasValue}, matched {scan.Rumors.Count} Logbook Rumors (Best: {scan.BestRumor?.Rumor.IslandName})");
            Assert(scan.RumorHeaderBounds.HasValue, "Real Windows OCR should detect ISLAND RUMORS header bounds");
            Assert(scan.Rumors.Count == 3, $"Expected 3 OCR-matched rumors, got {scan.Rumors.Count}");
            Assert(scan.BestRumor?.Rumor.Tier == RumorTier.S && scan.BestRumor.Rumor.IslandName == "Moor of Fallen Skies", "Best rumor should be S-Tier Moor of Fallen Skies");
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    private static async Task TestRealWindowsOcrHardDimItalicRumors()
    {
        var ocr = new WindowsOcrService();
        Assert(ocr.IsAvailable, "Windows.Media.Ocr engine should be available on Windows 10/11");

        // Simulate realistic hard PoE2 Uncharted Waters tooltip:
        // dark translucent ocean background + small dim bronze header + small dim pale-blue italic rumors
        const int w = 480, h = 210;
        using var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            using var bgBrush = new LinearGradientBrush(
                new Rectangle(0, 0, w, h),
                Color.FromArgb(255, 12, 20, 30),
                Color.FromArgb(255, 22, 34, 48),
                45f);
            g.FillRectangle(bgBrush, 0, 0, w, h);

            // Subtle dark tooltip inner frame
            using var panelBrush = new SolidBrush(Color.FromArgb(215, 10, 12, 16));
            g.FillRectangle(panelBrush, 16, 12, w - 32, h - 24);

            using var fontHeader = new Font("Georgia", 11.5f, FontStyle.Bold);
            using var fontItalic = new Font("Georgia", 11.5f, FontStyle.Italic);
            using var dimBronze = new SolidBrush(Color.FromArgb(255, 132, 114, 84));
            using var dimBlue = new SolidBrush(Color.FromArgb(255, 132, 158, 212));

            g.DrawString("ISLAND RUMORS", fontHeader, dimBronze, 150, 28);
            g.DrawString("Fallen stars...", fontItalic, dimBlue, 165, 68);
            g.DrawString("Nothin' to drink...", fontItalic, dimBlue, 155, 102);
            g.DrawString("Sulphite!", fontItalic, dimBlue, 185, 136);
        }

        var rect = new Rectangle(0, 0, w, h);
        var data = bmp.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        byte[] bytes = new byte[w * h * 4];
        Marshal.Copy(data.Scan0, bytes, 0, bytes.Length);
        bmp.UnlockBits(data);

        var frame = new CapturedFrame
        {
            BgraPixels = bytes,
            Width = w,
            Height = h,
            ScreenRegion = new RectD(420, 260, w, h)
        };

        var invLines = await ocr.RecognizeFrameInvertedAsync(frame, scaleFactor: 2.4, contrast: 1.45);
        var tempDir = Path.Combine(Path.GetTempPath(), "Poe2OverlayOcrHard_" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var settings = new SettingsService(tempDir);
            var market = new MarketDataService(settings);
            market.LoadSnapshotDirectly(BuildMockSnapshot());
            var scanner = new RuneshapeScannerService(settings, market, new LogbookRumorService(), new ScreenCaptureService(), ocr);

            var scan = scanner.AnalyzeOcrLines(invLines, frame.ScreenRegion, requireRumorHeader: true, rumorsOnly: true);
            Console.WriteLine($"       -> Hard dim/italic inverted OCR: {invLines.Count} lines, header={scan.RumorHeaderBounds.HasValue}, matched {scan.Rumors.Count}/3 rumors");
            Assert(scan.RumorHeaderBounds.HasValue, "Inverted OCR should detect dim bronze ISLAND RUMORS header");
            Assert(scan.Rumors.Count == 3, $"Inverted OCR should match all 3 dim italic rumors, got {scan.Rumors.Count}");
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    private static CapturedFrame RenderSyntheticPanel(int w, int h, string title, string[] rows)
    {
        using var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.Clear(Color.FromArgb(255, 18, 20, 26));

            using var fontHeader = new Font("Segoe UI", 16, FontStyle.Bold);
            using var fontItem = new Font("Segoe UI", 15, FontStyle.Regular);
            using var goldBrush = new SolidBrush(Color.FromArgb(255, 224, 192, 130));
            using var whiteBrush = new SolidBrush(Color.FromArgb(255, 235, 238, 245));

            g.DrawString(title, fontHeader, goldBrush, 24, 18);
            for (int i = 0; i < rows.Length; i++)
                g.DrawString(rows[i], fontItem, whiteBrush, 24, 64 + i * 44);
        }

        var rect = new Rectangle(0, 0, w, h);
        var data = bmp.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        byte[] bytes = new byte[w * h * 4];
        Marshal.Copy(data.Scan0, bytes, 0, bytes.Length);
        bmp.UnlockBits(data);

        return new CapturedFrame
        {
            BgraPixels = bytes,
            Width = w,
            Height = h,
            ScreenRegion = new RectD(300, 200, w, h)
        };
    }

    private static async Task TestLiveMarketSyncAsync()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "Poe2OverlayLive_" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var settings = new SettingsService(tempDir);
            using var market = new MarketDataService(settings);
            var leagues = await market.FetchLeaguesAsync();
            Assert(leagues.Count > 0, "Should fetch active PoE2 leagues");
            var snap = await market.RefreshAsync(leagues[0].Id);
            Console.WriteLine($"       -> Live synced {snap.Items.Count} items in '{snap.League}' (1 div = {snap.ExaltedPerDivine:0.#} ex, {snap.LoadedSources.Count} categories)");
            Assert(snap.Items.Count >= 500, $"Expected >= 500 live items, got {snap.Items.Count}");
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    private static MarketSnapshot BuildMockSnapshot() => new()
    {
        League = "Conquerors of Wraeclast",
        ExaltedPerDivine = 300,
        ChaosPerDivine = 28,
        Items = new List<MarketItem>
        {
            new() { Id = "divine", Name = "Divine Orb", Category = "Currency", ExaltedValue = 300, DivineValue = 1.0, ChaosValue = 28, Volume = 5000, ChangePercent7d = 4.2, Sparkline = new() { 285, 290, 292, 298, 300 }, NormalizedName = "divine orb" },
            new() { Id = "exalted", Name = "Exalted Orb", Category = "Currency", ExaltedValue = 1, DivineValue = 1.0 / 300, ChaosValue = 0.09, Volume = 9000, NormalizedName = "exalted orb" },
            new() { Id = "blazing-flux", Name = "Blazing Flux", Category = "Expedition", ExaltedValue = 18.5, DivineValue = 0.061, ChaosValue = 1.7, Volume = 80, ChangePercent7d = 12.5, Sparkline = new() { 15, 16, 17, 18.5 }, NormalizedName = "blazing flux" },
            new() { Id = "storm-rune", Name = "Storm Rune", Category = "Runes", ExaltedValue = 4.2, DivineValue = 0.014, ChaosValue = 0.4, Volume = 40, NormalizedName = "storm rune" },
            new() { Id = "omen-of-abyssal-echoes", Name = "Omen of Abyssal Echoes", Category = "Ritual", ExaltedValue = 510, DivineValue = 1.7, ChaosValue = 47.6, Volume = 12000, ChangePercent7d = 18.4, Sparkline = new() { 410, 440, 465, 495, 510 }, NormalizedName = "omen of abyssal echoes" },
            new() { Id = "uncut-skill-gem-19", Name = "Uncut Skill Gem (Level 19)", Category = "UncutGems", ExaltedValue = 12, DivineValue = 0.04, ChaosValue = 1.1, GemLevel = 19, Volume = 200, NormalizedName = "uncut skill gem level 19" },
        }
    };
}
