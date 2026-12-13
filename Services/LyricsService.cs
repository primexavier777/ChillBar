using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace WinIslandNative.Services;

public record LyricLine(double TimeSeconds, string Text);

public class LyricsResult
{
    public bool Found { get; set; }
    public bool IsSynced { get; set; }
    public List<LyricLine> Lines { get; set; } = new();
}

/// <summary>
/// Fetches free synchronized LRC lyrics from LRCLIB with smart YouTube title parsing
/// and multi-stage fallback queries (handles titles like "Maze runner -Run Boy Run-").
/// </summary>
public sealed class LyricsService
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(6), MaxResponseContentBufferSize = 262_144 };
    private readonly Dictionary<string, LyricsResult> _cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Regex LrcRegex = new(@"\[(\d{1,2}):(\d{2})(?:\.(\d{1,3}))?\]\s*(.*)", RegexOptions.Compiled, TimeSpan.FromMilliseconds(200));

    static LyricsService()
    {
        Http.DefaultRequestHeaders.UserAgent.ParseAdd("ChillBar/1.0 (https://github.com/primexavier777/ChillBar)");
    }

    public async Task<LyricsResult> GetLyricsAsync(string title, string artist, CancellationToken ct = default)
    {
        string cleanTitle = CleanTrackText(title);
        string cleanArtist = CleanArtistText(artist);
        if (string.IsNullOrWhiteSpace(cleanTitle)) return new LyricsResult { Found = false };

        string key = $"{cleanArtist}|{cleanTitle}";
        if (_cache.TryGetValue(key, out var cached)) return cached;

        // Build ordered fallback search queries
        var candidates = BuildSearchCandidates(cleanTitle, cleanArtist);

        foreach (string query in candidates)
        {
            var res = await QueryLrclibAsync(query, ct);
            if (res.Found)
                return CacheAndReturn(key, res);
        }

        return CacheAndReturn(key, new LyricsResult { Found = false });
    }

    private static List<string> BuildSearchCandidates(string cleanTitle, string cleanArtist)
    {
        var list = new List<string>();
        void AddUnique(string q)
        {
            q = Regex.Replace(q, @"\s+", " ", RegexOptions.None, TimeSpan.FromMilliseconds(200)).Trim(' ', '-', '–', '—', '|', '"', '\'');
            if (q.Length >= 2 && !list.Contains(q, StringComparer.OrdinalIgnoreCase))
                list.Add(q);
        }

        // 1. Artist + Title (if artist is real, not a browser name)
        if (!string.IsNullOrWhiteSpace(cleanArtist))
            AddUnique($"{cleanArtist} {cleanTitle}");

        // 2. Full cleaned title
        AddUnique(cleanTitle);

        // 3. Split by common YouTube separators (-, –, —, |, :) and try segments (right-to-left first since song name is often after the dash!)
        var parts = Regex.Split(cleanTitle, @"\s*[-–—|:]\s*", RegexOptions.None, TimeSpan.FromMilliseconds(200));
        if (parts.Length > 1)
        {
            for (int i = parts.Length - 1; i >= 0; i--)
            {
                string p = parts[i].Trim();
                if (p.Length >= 3) AddUnique(p);
            }
        }

        // 4. Title without punctuation
        string alphaNum = Regex.Replace(cleanTitle, @"[^\p{L}\p{N}\s]", " ", RegexOptions.None, TimeSpan.FromMilliseconds(200));
        AddUnique(alphaNum);

        return list;
    }

    private static async Task<LyricsResult> QueryLrclibAsync(string query, CancellationToken ct)
    {
        try
        {
            if (query.Length > 150) query = query[..150];
            string url = $"https://lrclib.net/api/search?q={Uri.EscapeDataString(query)}";
            using var resp = await Http.GetAsync(url, ct);
            if (!resp.IsSuccessStatusCode) return new LyricsResult { Found = false };

            string json = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array || doc.RootElement.GetArrayLength() == 0)
                return new LyricsResult { Found = false };

            JsonElement? chosen = null;
            foreach (var el in doc.RootElement.EnumerateArray())
            {
                if (el.TryGetProperty("syncedLyrics", out var sl) && sl.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(sl.GetString()))
                {
                    chosen = el;
                    break;
                }
                chosen ??= el;
            }

            if (chosen == null) return new LyricsResult { Found = false };

            var item = chosen.Value;
            if (item.TryGetProperty("syncedLyrics", out var syncedEl) && syncedEl.ValueKind == JsonValueKind.String)
            {
                var synced = ParseLrc(syncedEl.GetString() ?? string.Empty);
                if (synced.Count > 0)
                    return new LyricsResult { Found = true, IsSynced = true, Lines = synced };
            }

            if (item.TryGetProperty("plainLyrics", out var plainEl) && plainEl.ValueKind == JsonValueKind.String)
            {
                var plainLines = new List<LyricLine>();
                foreach (var raw in (plainEl.GetString() ?? string.Empty).Split('\n', StringSplitOptions.RemoveEmptyEntries))
                {
                    string t = raw.Trim();
                    if (!string.IsNullOrWhiteSpace(t)) plainLines.Add(new LyricLine(0, t));
                }
                if (plainLines.Count > 0)
                    return new LyricsResult { Found = true, IsSynced = false, Lines = plainLines };
            }
        }
        catch
        {
            // Network/timeout fallback
        }

        return new LyricsResult { Found = false };
    }

    private LyricsResult CacheAndReturn(string key, LyricsResult res)
    {
        if (_cache.Count > 50) _cache.Clear();
        _cache[key] = res;
        return res;
    }

    private static List<LyricLine> ParseLrc(string lrc)
    {
        var lines = new List<LyricLine>();
        foreach (var raw in lrc.Split('\n'))
        {
            var m = LrcRegex.Match(raw);
            if (!m.Success) continue;
            int min = int.Parse(m.Groups[1].Value);
            int sec = int.Parse(m.Groups[2].Value);
            double frac = 0;
            if (m.Groups[3].Success)
            {
                string f = m.Groups[3].Value;
                frac = int.Parse(f) / Math.Pow(10, f.Length);
            }
            string text = m.Groups[4].Value.Trim();
            if (!string.IsNullOrWhiteSpace(text))
                lines.Add(new LyricLine(min * 60 + sec + frac, text));
        }
        lines.Sort((a, b) => a.TimeSeconds.CompareTo(b.TimeSeconds));
        return lines;
    }

    private static string CleanArtistText(string artist)
    {
        if (string.IsNullOrWhiteSpace(artist)) return string.Empty;
        string lower = artist.ToLowerInvariant();
        if (lower.Contains("youtube") || lower.Contains("opera") || lower.Contains("chrome") ||
            lower.Contains("edge") || lower.Contains("firefox") || lower.Contains("brave") ||
            lower.Contains("media player") || lower.Contains("unknown"))
            return string.Empty;

        string s = Regex.Replace(artist, @"\s*-\s*Topic$", "", RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(200));
        s = Regex.Replace(s, @"VEVO$", "", RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(200));
        return s.Trim();
    }

    private static string CleanTrackText(string input)
    {
        if (string.IsNullOrWhiteSpace(input)) return string.Empty;
        string s = Regex.Replace(
            input,
            @"\s*[\(\[](Official\s*(Music\s*)?Video|Official\s*Audio|Lyrics?|HD|4K|MV|Visualizer|AMV|Edit|Slowed.*|Reverb.*|Audio|Remix|OST|Soundtrack)[\)\]]",
            "",
            RegexOptions.IgnoreCase,
            TimeSpan.FromMilliseconds(200));
        s = Regex.Replace(s, @"\s+(feat\.?|ft\.?)\s+.*$", "", RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(200));
        return s.Trim();
    }
}
