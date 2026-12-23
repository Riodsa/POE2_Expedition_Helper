using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using Poe2Overlay.Models;
using Poe2Overlay.Native;

namespace Poe2Overlay.Services;

public partial class RuneshapeScannerService
{
    private readonly SettingsService _settings;
    private readonly MarketDataService _market;
    private readonly LogbookRumorService _rumors;
    private readonly ScreenCaptureService _capture;
    private readonly WindowsOcrService _ocr;

    private ulong _lastAutoScanHash;
    private ulong _lastCursorAutoHash;
    private bool _lastPrimaryHadFindings;
    private bool _lastCursorHadFindings;

    private sealed record MergedOcrLine(OcrLineBox Merged, List<OcrLineBox> Parts);

    // Leading quantity like "3x Divine Orb", "3xDivine Orb", "10 x Chaos Orb", "x3 Divine Orb", or OCR glitches "Ix ", "lx ", "|x "
    [GeneratedRegex(@"^(?:(?<qty>\d{1,4})\s*[xX×]\s*(?=[A-Za-z])|(?<one>[Il|])\s*[xX×]\s+|[xX×]\s*(?<qty2>\d{1,4})\s+)(?<name>.+)$", RegexOptions.Compiled)]
    private static partial Regex LeadingQtyRx();

    // Leading plain integer like "3 Divine Orb" (guard against "20% ..." or "Level 19 ...")
    [GeneratedRegex(@"^(?<qty>\d{1,3})\s+(?<name>[A-Za-z][A-Za-z'\-\s\(\)0-9]+)$", RegexOptions.Compiled)]
    private static partial Regex LeadingBareQtyRx();

    // Trailing quantity like "Divine Orb x3", "Chaos Orb (5)", "Exalted Orb × 2"
    [GeneratedRegex(@"^(?<name>.+?)\s*(?:[xX×]\s*(?<qty>\d{1,4})|\(\s*(?<qty2>\d{1,4})\s*\))$", RegexOptions.Compiled)]
    private static partial Regex TrailingQtyRx();

    // Trailing Runeshape metadata suffix like "(5 Runes)", "(4 Runeshapes)", "[3 Slots]"
    [GeneratedRegex(@"\s*[\(\[]\s*\d+\s*(?:runes?|runeshapes?|slots?|waves?)\s*[\)\]]\s*$", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex TrailingRuneMetaRx();

    // Uncut gem level extraction: "Uncut Skill Gem (Level 19)", "Uncut Spirit Gem Lv 20", "Level 19 Uncut Support Gem"
    [GeneratedRegex(@"(?:level|lvl|lv\.?)\s*(?<lvl>\d{1,2})", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex GemLevelRx();

    // Non-reward UI headers to ignore quickly
    private static readonly string[] IgnoredPhrases =
    {
        "runeshape combinations", "verisium remnant", "select a runeshape", "activate remnant",
        "reward", "rewards", "confirm", "cancel", "inventory", "expedition", "close",
        "monsters", "chests", "explosives", "detonate", "waves", "remaining",
        "uncharted waters", "island rumours", "island rumors", "expedition logbook"
    };

    public RuneshapeScannerService(
        SettingsService settings,
        MarketDataService market,
        LogbookRumorService rumors,
        ScreenCaptureService capture,
        WindowsOcrService ocr)
    {
        _settings = settings;
        _market = market;
        _rumors = rumors;
        _capture = capture;
        _ocr = ocr;
    }

    public RectD ResolveScanRegion()
    {
        var configured = _settings.Current.ExpeditionRegion;
        if (configured.IsValid)
            return new RectD(configured.X, configured.Y, configured.Width, configured.Height);

        // Smart default: capture the active PoE2 window (or primary screen)
        IntPtr poe = Win32Api.FindPoe2Window();
        var win = Win32Api.GetWindowClientScreenRect(poe);

        // Default to central 84% of game screen (avoids chat/minimap noise while catching Runeshape & Atlas Rumors)
        return new RectD(
            win.X + win.Width * 0.08,
            win.Y + win.Height * 0.08,
            win.Width * 0.84,
            win.Height * 0.80);
    }

    public static RectD BuildCursorTooltipRegion()
    {
        Win32Api.GetCursorPos(out var pt);
        var screen = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point(pt.X, pt.Y));
        var bounds = screen.Bounds;

        // Generous box around cursor so tall island tooltips appearing above or below the cursor are never clipped,
        // while staying within Windows OCR's optimal 2800x2200 envelope at 2.0x-2.4x upscale.
        const double boxW = 1120;
        const double boxH = 860;
        double x = Math.Clamp(pt.X - boxW * 0.5, bounds.Left, Math.Max(bounds.Left, bounds.Right - boxW));
        double y = Math.Clamp(pt.Y - boxH * 0.5, bounds.Top, Math.Max(bounds.Top, bounds.Bottom - boxH));
        double w = Math.Min(boxW, bounds.Width);
        double h = Math.Min(boxH, bounds.Height);
        return new RectD(x, y, w, h);
    }

    public void ResetAutoScanCache()
    {
        _lastAutoScanHash = 0;
        _lastCursorAutoHash = 0;
        _lastPrimaryHadFindings = false;
        _lastCursorHadFindings = false;
    }

    public async Task<ExpeditionScanResult?> ScanScreenAsync(bool isAutoScan = false)
    {
        var sw = Stopwatch.StartNew();
        var region = ResolveScanRegion();

        if (!_ocr.IsAvailable)
        {
            return new ExpeditionScanResult
            {
                ScannedRegion = region,
                Error = "ไม่พบ Windows OCR Engine ภาษาอังกฤษในเครื่อง (ติดตั้ง English Language Pack ใน Windows Settings)"
            };
        }

        var frame = _capture.CaptureRegion(region);
        if (frame == null)
        {
            return new ExpeditionScanResult
            {
                ScannedRegion = region,
                Error = "ไม่สามารถจับภาพหน้าจอได้ (ตรวจให้แน่ใจว่าตั้งค่าเกมเป็น Windowed Fullscreen)"
            };
        }

        // Also capture the cursor tooltip region (<2ms BitBlt) so both Auto-Scan and Alt+Q
        // get razor-sharp 2.2x+ inverted OCR around the mouse for both ISLAND RUMORS and Runeshape rewards.
        var cursorRegion = BuildCursorTooltipRegion();
        var cursorFrame = _capture.CaptureRegion(cursorRegion);

        bool primaryChanged = !isAutoScan || frame.ContentHash != _lastAutoScanHash;
        bool cursorChanged = cursorFrame != null && (!isAutoScan || cursorFrame.ContentHash != _lastCursorAutoHash);

        if (isAutoScan && !primaryChanged && !cursorChanged)
            return null; // Unchanged screen & cursor — zero OCR cost!

        // If calibrated Runeshape panel hasn't changed and is actively showing rewards,
        // keep it steady while the user moves the mouse around to click runes.
        if (isAutoScan && !primaryChanged && _lastPrimaryHadFindings && _settings.Current.ExpeditionRegion.IsValid)
        {
            if (cursorFrame != null) _lastCursorAutoHash = cursorFrame.ContentHash;
            return null;
        }

        ExpeditionScanResult? result = null;
        bool hasCalibratedRegion = _settings.Current.ExpeditionRegion.IsValid;

        if (primaryChanged)
        {
            _lastAutoScanHash = frame.ContentHash;
            double primaryScale = _settings.Current.OcrScaleFactor;
            double primaryContrast = _settings.Current.OcrContrastBoost;

            // 1. Run dark-ink-on-white Inverted OCR first (dramatically higher Windows OCR accuracy on
            //    PoE2's dark translucent Verisium Remnant / Runeshape panels and colored item text).
            var invLines = await _ocr.RecognizeFrameInvertedAsync(frame, primaryScale, primaryContrast);
            result = AnalyzeOcrLines(invLines, region, requireRumorHeader: true, rumorsOnly: false);

            if (result.RumorHeaderBounds.HasValue)
                await EnhanceRumorsWithZoomPassAsync(frame, result);

            // 2. Fallback to standard contrast OCR if inverted missed anything, OR merge on manual scan /
            //    compact calibrated region so bright highlighted/hovered rows are also captured cleanly.
            if (!result.HasFindings || !isAutoScan || hasCalibratedRegion)
            {
                var stdLines = await _ocr.RecognizeFrameAsync(frame, primaryScale, primaryContrast);
                var stdResult = AnalyzeOcrLines(stdLines, region, requireRumorHeader: true, rumorsOnly: false);

                if (stdResult.RumorHeaderBounds.HasValue && !result.RumorHeaderBounds.HasValue)
                    await EnhanceRumorsWithZoomPassAsync(frame, stdResult);

                result = MergeScanResults(result, stdResult);
            }

            _lastPrimaryHadFindings = result.HasFindings;

            if (result.HasFindings)
            {
                _lastCursorHadFindings = false;
                if (cursorFrame != null) _lastCursorAutoHash = cursorFrame.ContentHash;
                sw.Stop();
                result.ElapsedMs = sw.ElapsedMilliseconds;
                return result;
            }
        }

        // If an active cursor overlay (e.g., Island Rumors or hovered Runeshape) hasn't changed at all,
        // keep it steady instead of clearing due to unrelated background motion in the primary region.
        if (isAutoScan && !cursorChanged && _lastCursorHadFindings)
            return null;

        // Cursor tooltip OCR pass:
        // Phase 1 checks ISLAND RUMORS first (100% priority & zero interference with Logbook Rumors).
        // Phase 2 only runs if NO rumors/header were found, reusing the exact same OCR lines (<2ms, zero extra OCR)
        // to evaluate Runeshape / Rune prices around the cursor (crucial when uncalibrated on 1440p/4K).
        if (cursorFrame != null && (cursorChanged || !isAutoScan))
        {
            _lastCursorAutoHash = cursorFrame.ContentHash;
            double cursorScale = Math.Max(2.2, _settings.Current.OcrScaleFactor);
            double cursorContrast = Math.Max(1.4, _settings.Current.OcrContrastBoost);

            var invLines = await _ocr.RecognizeFrameInvertedAsync(cursorFrame, cursorScale, cursorContrast);
            var cursorResult = AnalyzeOcrLines(
                invLines,
                cursorRegion,
                requireRumorHeader: true,
                rumorsOnly: true,
                allowHighConfidencePhraseFallback: true);

            if (cursorResult.RumorHeaderBounds.HasValue)
                await EnhanceRumorsWithZoomPassAsync(cursorFrame, cursorResult);

            List<OcrLineBox>? stdLines = null;

            // Fallback to normal contrast pass if inverted pass didn't detect any rumors
            if (!cursorResult.HasFindings)
            {
                stdLines = await _ocr.RecognizeFrameAsync(cursorFrame, cursorScale, cursorContrast);
                var stdRumorResult = AnalyzeOcrLines(
                    stdLines,
                    cursorRegion,
                    requireRumorHeader: true,
                    rumorsOnly: true,
                    allowHighConfidencePhraseFallback: true);

                if (stdRumorResult.RumorHeaderBounds.HasValue)
                    await EnhanceRumorsWithZoomPassAsync(cursorFrame, stdRumorResult);

                if (stdRumorResult.HasFindings || (!cursorResult.RumorHeaderBounds.HasValue && stdRumorResult.RumorHeaderBounds.HasValue))
                {
                    cursorResult = stdRumorResult;
                }
                else if (stdLines.Count > cursorResult.RawLines.Count)
                {
                    cursorResult.RawLines.AddRange(stdLines);
                }
            }

            // Phase 2: No Island Rumors detected around cursor -> reuse already-computed OCR lines for Runeshape / Rune prices
            if (!cursorResult.HasFindings && !cursorResult.RumorHeaderBounds.HasValue)
            {
                double cursorRewardMinScore = isAutoScan
                    ? Math.Max(_settings.Current.MinFuzzyMatchScore, 0.82)
                    : _settings.Current.MinFuzzyMatchScore;

                var invRewards = AnalyzeOcrLines(
                    invLines,
                    cursorRegion,
                    requireRumorHeader: true,
                    rumorsOnly: false,
                    allowHighConfidencePhraseFallback: false,
                    rewardMinScoreOverride: cursorRewardMinScore);

                if (stdLines != null)
                {
                    var stdRewards = AnalyzeOcrLines(
                        stdLines,
                        cursorRegion,
                        requireRumorHeader: true,
                        rumorsOnly: false,
                        allowHighConfidencePhraseFallback: false,
                        rewardMinScoreOverride: cursorRewardMinScore);
                    invRewards = MergeScanResults(invRewards, stdRewards);
                }

                if (invRewards.Rewards.Count > 0)
                    cursorResult = invRewards;
            }

            _lastCursorHadFindings = cursorResult.HasFindings;

            if (cursorResult.HasFindings || result == null)
                result = cursorResult;
            else if (cursorResult.RawLines.Count > result.RawLines.Count)
                result.RawLines = cursorResult.RawLines;
        }

        result ??= new ExpeditionScanResult { ScannedRegion = region };
        sw.Stop();
        result.ElapsedMs = sw.ElapsedMilliseconds;

        if (!isAutoScan && !result.HasFindings)
            WriteLastOcrDebugLog(result);

        return result;
    }

    /// <summary>
    /// Crops the compact tooltip area directly below the detected "ISLAND RUMORS" header from the already-captured
    /// frame and runs a razor-sharp 3.0x inverted OCR pass so small/italic PoE2 rumor lines are read reliably.
    /// </summary>
    private async Task EnhanceRumorsWithZoomPassAsync(CapturedFrame sourceFrame, ExpeditionScanResult target)
    {
        if (!target.RumorHeaderBounds.HasValue) return;
        var hb = target.RumorHeaderBounds.Value;

        var zoomRegion = new RectD(
            hb.X - Math.Max(260, hb.Width * 1.4),
            hb.Y - 16,
            hb.Width + Math.Max(520, hb.Width * 2.8),
            Math.Max(380, hb.Height * 16));

        var crop = ScreenCaptureService.CropFrame(sourceFrame, zoomRegion);
        if (crop == null) return;

        var zoomLines = await _ocr.RecognizeFrameInvertedAsync(crop, scaleFactor: 3.0, contrast: 1.5);
        var zoomResult = AnalyzeOcrLines(zoomLines, crop.ScreenRegion, requireRumorHeader: false, rumorsOnly: true);

        var seenIds = new HashSet<string>(target.Rumors.Select(r => r.Rumor.Id), StringComparer.OrdinalIgnoreCase);
        foreach (var rumor in zoomResult.Rumors)
        {
            if (IsBelowRumorHeader(rumor.ScreenBounds, hb) && seenIds.Add(rumor.Rumor.Id))
                target.Rumors.Add(rumor);
        }

        if (target.Rumors.Count > 1)
            target.Rumors.Sort((a, b) => a.ScreenBounds.Y.CompareTo(b.ScreenBounds.Y));
    }

    /// <summary>
    /// Merges findings from two OCR passes (e.g., inverted + standard contrast) on the same frame,
    /// deduplicating overlapping items and recalculating the single #1 Best Pick.
    /// </summary>
    public static ExpeditionScanResult MergeScanResults(ExpeditionScanResult primary, ExpeditionScanResult secondary)
    {
        var merged = new ExpeditionScanResult
        {
            ScannedAtUtc = primary.ScannedAtUtc,
            ScannedRegion = primary.ScannedRegion,
            RumorHeaderBounds = primary.RumorHeaderBounds ?? secondary.RumorHeaderBounds,
            RawLines = primary.RawLines.Count >= secondary.RawLines.Count ? primary.RawLines : secondary.RawLines,
            Error = primary.Error ?? secondary.Error
        };

        var seenRumorIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rumor in primary.Rumors.Concat(secondary.Rumors))
        {
            if (seenRumorIds.Add(rumor.Rumor.Id))
                merged.Rumors.Add(rumor);
        }
        if (merged.Rumors.Count > 1)
            merged.Rumors.Sort((a, b) => a.ScreenBounds.Y.CompareTo(b.ScreenBounds.Y));

        foreach (var reward in primary.Rewards.Concat(secondary.Rewards))
        {
            int existingIdx = merged.Rewards.FindIndex(r =>
                r.Item.Id.Equals(reward.Item.Id, StringComparison.OrdinalIgnoreCase) &&
                Math.Abs(r.ScreenBounds.Y - reward.ScreenBounds.Y) < 18);

            if (existingIdx < 0)
            {
                merged.Rewards.Add(new DetectedReward
                {
                    RawOcrText = reward.RawOcrText,
                    Item = reward.Item,
                    Quantity = reward.Quantity,
                    MatchScore = reward.MatchScore,
                    ScreenBounds = reward.ScreenBounds,
                    IsBestPick = false
                });
            }
            else if (reward.MatchScore > merged.Rewards[existingIdx].MatchScore ||
                     (Math.Abs(reward.MatchScore - merged.Rewards[existingIdx].MatchScore) < 0.01 &&
                      reward.Quantity > merged.Rewards[existingIdx].Quantity))
            {
                merged.Rewards[existingIdx] = new DetectedReward
                {
                    RawOcrText = reward.RawOcrText,
                    Item = reward.Item,
                    Quantity = reward.Quantity,
                    MatchScore = reward.MatchScore,
                    ScreenBounds = reward.ScreenBounds,
                    IsBestPick = false
                };
            }
        }

        merged.Rewards.Sort((a, b) => a.ScreenBounds.Y.CompareTo(b.ScreenBounds.Y));
        var best = merged.Rewards.OrderByDescending(r => r.TotalExalted).FirstOrDefault();
        if (best != null && best.TotalExalted > 0)
            best.IsBestPick = true;

        return merged;
    }

    /// <summary>
    /// Core dual-mode analyzer: detects both Expedition Logbook Island Rumors (anchored strictly
    /// underneath the "ISLAND RUMORS" header) AND Runeshape Rewards.
    /// Exposed directly so live OCR, Auto-Scan, Demo Console, and unit tests share the exact same engine.
    /// </summary>
    public ExpeditionScanResult AnalyzeOcrLines(
        List<OcrLineBox> lines,
        RectD region,
        bool requireRumorHeader = true,
        bool rumorsOnly = false,
        bool allowHighConfidencePhraseFallback = false,
        double? rewardMinScoreOverride = null)
    {
        var result = new ExpeditionScanResult
        {
            ScannedAtUtc = DateTime.UtcNow,
            ScannedRegion = region,
            RawLines = lines
        };

        var mergedEntries = MergeSameRowLinesWithParts(lines);

        // Locate the in-game "ISLAND RUMORS" (or "ISLAND RUMOURS") header first
        OcrLineBox? rumorHeader = mergedEntries
            .Select(e => e.Merged)
            .FirstOrDefault(l => LogbookRumorService.IsIslandRumorsHeader(l.Text));
        if (rumorHeader != null)
            result.RumorHeaderBounds = rumorHeader.ScreenBounds;

        double minScore = rewardMinScoreOverride ?? _settings.Current.MinFuzzyMatchScore;
        var seenRewardY = new List<(double y, string itemId)>();
        var seenRumorIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        bool TryMatchRewardBox(OcrLineBox box)
        {
            string boxRaw = box.Text.Trim();
            if (boxRaw.Length < 4) return false;

            foreach (string candidateSegment in ExpandCandidateSegments(boxRaw))
            {
                if (IsIgnoredUiLine(candidateSegment)) continue;

                var (cleanName, qty, gemLevel) = ParseRewardLine(candidateSegment);
                if (cleanName.Length < 4) continue;

                var (matchedItem, score) = _market.FindBestMatch(cleanName, minScore, gemLevel);
                if (matchedItem == null) continue;

                bool duplicate = seenRewardY.Any(s =>
                    s.itemId.Equals(matchedItem.Id, StringComparison.OrdinalIgnoreCase) &&
                    Math.Abs(s.y - box.ScreenBounds.Y) < 16);
                if (duplicate) return true;

                seenRewardY.Add((box.ScreenBounds.Y, matchedItem.Id));

                result.Rewards.Add(new DetectedReward
                {
                    RawOcrText = boxRaw,
                    Item = matchedItem,
                    Quantity = Math.Max(1, qty),
                    MatchScore = Math.Round(score, 3),
                    ScreenBounds = box.ScreenBounds
                });
                return true; // One best item match per OCR box
            }

            return false;
        }

        foreach (var entry in mergedEntries)
        {
            var line = entry.Merged;
            if (ReferenceEquals(line, rumorHeader))
                continue;

            string raw = line.Text.Trim();
            if (raw.Length < 4) continue;

            // 1. Check Expedition Logbook Island Rumors strictly below the "ISLAND RUMORS" header
            bool hasHeaderContext = rumorHeader != null && IsBelowRumorHeader(line.ScreenBounds, rumorHeader.ScreenBounds);
            if (hasHeaderContext || !requireRumorHeader)
            {
                // Under a verified ISLAND RUMORS header, relax fuzzy threshold slightly for italic PoE2 fonts
                double rumorThreshold = hasHeaderContext ? 0.74 : 0.80;
                var (matchedRumor, rumorScore) = _rumors.MatchOcrLine(raw, minFuzzyScore: rumorThreshold, phrasesOnly: false);
                if (matchedRumor != null)
                {
                    if (seenRumorIds.Add(matchedRumor.Id))
                    {
                        result.Rumors.Add(new DetectedRumor
                        {
                            RawOcrText = raw,
                            Rumor = matchedRumor,
                            MatchScore = rumorScore,
                            ScreenBounds = line.ScreenBounds
                        });
                    }
                    continue;
                }
            }
            else if (allowHighConfidencePhraseFallback && rumorHeader == null)
            {
                // Safety net if ocean glare obscures "ISLAND RUMORS" header itself:
                // only match unmistakable multi-word verbatim rumor phrases (never Island names or single-word terms)
                var (matchedRumor, rumorScore) = _rumors.MatchOcrLine(raw, minFuzzyScore: 0.92, phrasesOnly: true);
                if (matchedRumor != null && seenRumorIds.Add(matchedRumor.Id))
                {
                    result.Rumors.Add(new DetectedRumor
                    {
                        RawOcrText = raw,
                        Rumor = matchedRumor,
                        MatchScore = rumorScore,
                        ScreenBounds = line.ScreenBounds
                    });
                    continue;
                }
            }

            if (rumorsOnly)
                continue;

            // 2. Match against live poe.ninja market catalog for Runeshape / Rune rewards.
            //    Try the merged row first (joins split "3x" + "Divine Orb"); if adjacent UI columns got
            //    glued onto the same row (e.g. "3x Exalted Orb" + "Tier 2"), fall back to adjacent pairs & individual parts.
            if (!TryMatchRewardBox(line) && entry.Parts.Count > 1)
            {
                bool matchedSubPart = false;
                if (entry.Parts.Count > 2)
                {
                    for (int i = 0; i < entry.Parts.Count - 1; i++)
                    {
                        var a = entry.Parts[i];
                        var b = entry.Parts[i + 1];
                        double x = Math.Min(a.ScreenBounds.X, b.ScreenBounds.X);
                        double y = Math.Min(a.ScreenBounds.Y, b.ScreenBounds.Y);
                        double r = Math.Max(a.ScreenBounds.Right, b.ScreenBounds.Right);
                        double bot = Math.Max(a.ScreenBounds.Bottom, b.ScreenBounds.Bottom);
                        var pairBox = new OcrLineBox
                        {
                            Text = $"{a.Text.Trim()} {b.Text.Trim()}",
                            ScreenBounds = new RectD(x, y, r - x, bot - y)
                        };
                        if (TryMatchRewardBox(pairBox))
                            matchedSubPart = true;
                    }
                }

                if (!matchedSubPart)
                {
                    foreach (var part in entry.Parts)
                        TryMatchRewardBox(part);
                }
            }
        }

        // Highlight the #1 highest-value Runeshape pick
        var best = result.Rewards.OrderByDescending(r => r.TotalExalted).FirstOrDefault();
        if (best != null && best.TotalExalted > 0)
            best.IsBestPick = true;

        return result;
    }

    /// <summary>
    /// Merges adjacent OCR boxes that sit on the same horizontal row with a small gap
    /// (e.g., wide-tracked PoE2 SmallCaps "ISLAND" + "RUMORS" or split rumor phrases).
    /// </summary>
    public static List<OcrLineBox> MergeSameRowLines(List<OcrLineBox> lines)
        => MergeSameRowLinesWithParts(lines).Select(e => e.Merged).ToList();

    private static List<MergedOcrLine> MergeSameRowLinesWithParts(List<OcrLineBox> lines)
    {
        if (lines.Count <= 1)
        {
            return lines
                .OrderBy(l => l.ScreenBounds.Y)
                .Select(l => new MergedOcrLine(
                    new OcrLineBox
                    {
                        Text = l.Text,
                        ScreenBounds = l.ScreenBounds,
                        Words = new List<OcrWordBox>(l.Words)
                    },
                    new List<OcrLineBox> { l }))
                .ToList();
        }

        var sorted = lines
            .OrderBy(l => l.ScreenBounds.Y)
            .ThenBy(l => l.ScreenBounds.X)
            .ToList();

        var merged = new List<MergedOcrLine>(sorted.Count);
        foreach (var cur in sorted)
        {
            double curCenterY = cur.ScreenBounds.Y + cur.ScreenBounds.Height * 0.5;
            MergedOcrLine? match = null;

            for (int i = merged.Count - 1; i >= 0; i--)
            {
                var prev = merged[i].Merged;
                double prevCenterY = prev.ScreenBounds.Y + prev.ScreenBounds.Height * 0.5;
                double minH = Math.Max(8, Math.Min(prev.ScreenBounds.Height, cur.ScreenBounds.Height));

                if (Math.Abs(curCenterY - prevCenterY) > Math.Max(10, minH * 0.65))
                    continue;

                double gap = cur.ScreenBounds.X - prev.ScreenBounds.Right;
                double maxGap = Math.Max(42, minH * 2.8);
                if (gap >= -8 && gap <= maxGap)
                {
                    match = merged[i];
                    break;
                }
            }

            if (match != null)
            {
                double x = Math.Min(match.Merged.ScreenBounds.X, cur.ScreenBounds.X);
                double y = Math.Min(match.Merged.ScreenBounds.Y, cur.ScreenBounds.Y);
                double r = Math.Max(match.Merged.ScreenBounds.Right, cur.ScreenBounds.Right);
                double b = Math.Max(match.Merged.ScreenBounds.Bottom, cur.ScreenBounds.Bottom);
                match.Merged.Text = $"{match.Merged.Text.Trim()} {cur.Text.Trim()}";
                match.Merged.ScreenBounds = new RectD(x, y, r - x, b - y);
                match.Merged.Words.AddRange(cur.Words);
                match.Parts.Add(cur);
            }
            else
            {
                var copy = new OcrLineBox
                {
                    Text = cur.Text,
                    ScreenBounds = cur.ScreenBounds,
                    Words = new List<OcrWordBox>(cur.Words)
                };
                merged.Add(new MergedOcrLine(copy, new List<OcrLineBox> { cur }));
            }
        }

        return merged.OrderBy(e => e.Merged.ScreenBounds.Y).ToList();
    }

    private void WriteLastOcrDebugLog(ExpeditionScanResult scan)
    {
        try
        {
            Directory.CreateDirectory(_settings.SettingsDirectory);
            string path = Path.Combine(_settings.SettingsDirectory, "last_ocr_debug.txt");
            var lines = new List<string>
            {
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] Region=({scan.ScannedRegion.X:0},{scan.ScannedRegion.Y:0},{scan.ScannedRegion.Width:0}x{scan.ScannedRegion.Height:0}) HeaderFound={scan.RumorHeaderBounds.HasValue} RawLines={scan.RawLines.Count}"
            };
            foreach (var l in scan.RawLines.OrderBy(x => x.ScreenBounds.Y))
                lines.Add($"  ({l.ScreenBounds.X:0},{l.ScreenBounds.Y:0},{l.ScreenBounds.Width:0}x{l.ScreenBounds.Height:0}) {l.Text}");
            File.WriteAllLines(path, lines);
        }
        catch { }
    }

    private static bool IsBelowRumorHeader(RectD lineBounds, RectD headerBounds)
    {
        double minY = headerBounds.Y + Math.Max(4, headerBounds.Height * 0.45);
        double maxY = headerBounds.Bottom + Math.Max(360, headerBounds.Height * 16);
        if (lineBounds.Y < minY || lineBounds.Y > maxY)
            return false;

        double headerCenterX = headerBounds.X + headerBounds.Width * 0.5;
        double lineCenterX = lineBounds.X + lineBounds.Width * 0.5;
        double maxHorizontalDelta = Math.Max(380, headerBounds.Width * 3.0);
        return Math.Abs(lineCenterX - headerCenterX) <= maxHorizontalDelta;
    }

    public static (string CleanName, int Quantity, int? GemLevel) ParseRewardLine(string raw)
    {
        string text = raw.Trim().TrimStart('•', '-', '*', '>', '·', '|', '[', ']').Trim();
        text = TrailingRuneMetaRx().Replace(text, string.Empty).Trim();
        int qty = 1;
        int? gemLevel = null;

        var mLead = LeadingQtyRx().Match(text);
        if (mLead.Success)
        {
            if (mLead.Groups["qty"].Success && int.TryParse(mLead.Groups["qty"].Value, out int q) && q >= 1)
                qty = q;
            else if (mLead.Groups["qty2"].Success && int.TryParse(mLead.Groups["qty2"].Value, out int q2) && q2 >= 1)
                qty = q2;
            else if (mLead.Groups["one"].Success)
                qty = 1;
            text = mLead.Groups["name"].Value.Trim();
        }
        else
        {
            var mTrail = TrailingQtyRx().Match(text);
            if (mTrail.Success && !text.Contains("Level", StringComparison.OrdinalIgnoreCase))
            {
                string qStr = mTrail.Groups["qty"].Success ? mTrail.Groups["qty"].Value : mTrail.Groups["qty2"].Value;
                if (int.TryParse(qStr, out int q) && q >= 1 && q <= 999)
                {
                    qty = q;
                    text = mTrail.Groups["name"].Value.Trim();
                }
            }
            else
            {
                var mBare = LeadingBareQtyRx().Match(text);
                if (mBare.Success &&
                    !mBare.Groups["name"].Value.StartsWith("Level", StringComparison.OrdinalIgnoreCase) &&
                    int.TryParse(mBare.Groups["qty"].Value, out int q) && q >= 1 && q <= 200)
                {
                    qty = q;
                    text = mBare.Groups["name"].Value.Trim();
                }
            }
        }

        if (text.Contains("Uncut", StringComparison.OrdinalIgnoreCase))
        {
            var lm = GemLevelRx().Match(text);
            if (lm.Success && int.TryParse(lm.Groups["lvl"].Value, out int lvl) && lvl is >= 1 and <= 20)
            {
                gemLevel = lvl;
                string gemBase = Regex.Replace(text, @"\(?\s*(?:level|lvl|lv\.?)\s*\d{1,2}\s*\)?", "", RegexOptions.IgnoreCase).Trim();
                text = $"{gemBase} (Level {lvl})";
            }
        }

        text = text.TrimEnd(':', '.', ',', '-', ' ');
        return (text, qty, gemLevel);
    }

    private static IEnumerable<string> ExpandCandidateSegments(string raw)
    {
        yield return raw;

        if (raw.Contains('|') || raw.Contains(" - ") || raw.Contains(" : "))
        {
            var parts = raw.Split(new[] { '|', ':' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (string part in parts)
            {
                string trimmed = part.Trim();
                if (trimmed.Length >= 4) yield return trimmed;
            }
        }
    }

    private static bool IsIgnoredUiLine(string text)
    {
        string lower = text.Trim().ToLowerInvariant();
        if (lower.Length < 4 || lower.Length > 75) return true;
        foreach (string p in IgnoredPhrases)
            if (lower == p) return true;
        return false;
    }
}
