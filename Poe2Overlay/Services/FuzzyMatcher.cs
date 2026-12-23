using System.Text;
using System.Text.RegularExpressions;

namespace Poe2Overlay.Services;

public static partial class FuzzyMatcher
{
    [GeneratedRegex(@"[^a-z0-9\s]", RegexOptions.Compiled)]
    private static partial Regex NonAlphaNumRegex();

    [GeneratedRegex(@"\s+", RegexOptions.Compiled)]
    private static partial Regex MultiSpaceRegex();

    public static string Normalize(string input)
    {
        if (string.IsNullOrWhiteSpace(input)) return string.Empty;
        string lower = input.ToLowerInvariant()
            .Replace('\u2019', '\'')
            .Replace('\u2018', '\'')
            .Replace('\u2013', '-')
            .Replace('\u2014', '-')
            .Replace("'", "")
            .Replace("-", " ");
        string cleaned = NonAlphaNumRegex().Replace(lower, " ");
        return MultiSpaceRegex().Replace(cleaned, " ").Trim();
    }

    public static double Similarity(string aNorm, string bNorm)
    {
        if (string.IsNullOrEmpty(aNorm) || string.IsNullOrEmpty(bNorm)) return 0;
        if (aNorm == bNorm) return 1.0;

        int maxLen = Math.Max(aNorm.Length, bNorm.Length);
        if (maxLen == 0) return 1.0;

        int dist = LevenshteinDistance(aNorm, bNorm);
        double charScore = 1.0 - (double)dist / maxLen;

        // Also compute token overlap for multi-word items with minor OCR artifacts
        var tokensA = aNorm.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var tokensB = bNorm.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (tokensA.Length >= 2 && tokensB.Length >= 2)
        {
            double tokenScore = TokenSimilarity(tokensA, tokensB);
            return Math.Max(charScore, (charScore * 0.55) + (tokenScore * 0.45));
        }

        return charScore;
    }

    private static double TokenSimilarity(string[] a, string[] b)
    {
        int matched = 0;
        var usedB = new bool[b.Length];
        foreach (string ta in a)
        {
            double best = 0;
            int bestIdx = -1;
            for (int j = 0; j < b.Length; j++)
            {
                if (usedB[j]) continue;
                int max = Math.Max(ta.Length, b[j].Length);
                double sim = max == 0 ? 1.0 : 1.0 - (double)LevenshteinDistance(ta, b[j]) / max;
                if (sim > best)
                {
                    best = sim;
                    bestIdx = j;
                }
            }
            if (best >= 0.78 && bestIdx >= 0)
            {
                usedB[bestIdx] = true;
                matched++;
            }
        }
        return (2.0 * matched) / (a.Length + b.Length);
    }

    public static int LevenshteinDistance(string s, string t)
    {
        int n = s.Length;
        int m = t.Length;
        if (n == 0) return m;
        if (m == 0) return n;

        // Single-row DP allocation-light implementation
        Span<int> prev = m <= 256 ? stackalloc int[m + 1] : new int[m + 1];
        Span<int> curr = m <= 256 ? stackalloc int[m + 1] : new int[m + 1];

        for (int j = 0; j <= m; j++) prev[j] = j;

        for (int i = 1; i <= n; i++)
        {
            curr[0] = i;
            char sc = s[i - 1];
            for (int j = 1; j <= m; j++)
            {
                int cost = sc == t[j - 1] ? 0 : 1;
                int del = prev[j] + 1;
                int ins = curr[j - 1] + 1;
                int sub = prev[j - 1] + cost;
                int min = del < ins ? del : ins;
                curr[j] = min < sub ? min : sub;
            }
            curr.CopyTo(prev);
        }

        return prev[m];
    }
}
