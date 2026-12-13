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
/// Fetches free synchronized LRC lyrics from LRCLIB (no API key or account needed)
/// with in-memory caching per track.
/// </summary>
public sealed class LyricsService
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(6), MaxResponseContentBufferSize = 262_144 };
    private readonly Dictionary<string, LyricsResult> _cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Regex LrcRegex = new(@"\[(\d{1,2}):(\d{2})(?:\.(\d{1,3}))?\]\s*(.*)", RegexOptions.Compiled, TimeSpan.FromMilliseconds(200));

    static LyricsService()
    {
        Http.DefaultRequestHeaders.UserAgent.ParseAdd("ChillBar/1.0 (https://github.com)");
    }

    public async Task<LyricsResult> GetLyricsAsync(string title, string artist, CancellationToken ct = default)
    {
        string cleanTitle = CleanTrackText(title);
        string cleanArtist = CleanTrackText(artist);
        if (string.IsNullOrWhiteSpace(cleanTitle)) return new LyricsResult { Found = false };

        string key = $"{cleanArtist}|{cleanTitle}";
        if (_cache.TryGetValue(key, out var cached)) return cached;

        try
        {
            string query = string.IsNullOrWhiteSpace(cleanArtist) || cleanArtist.Contains("YouTube", StringComparison.OrdinalIgnoreCase) || cleanArtist.Contains("Opera", StringComparison.OrdinalIgnoreCase)
                ? cleanTitle
                : $"{cleanArtist} {cleanTitle}";

            if (query.Length > 150) query = query[..150];
            string url = $"https://lrclib.net/api/search?q={Uri.EscapeDataString(query)}";
            using var resp = await Http.GetAsync(url, ct);
            if (!resp.IsSuccessStatusCode) return CacheAndReturn(key, new LyricsResult { Found = false });

            string json = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array || doc.RootElement.GetArrayLength() == 0)
                return CacheAndReturn(key, new LyricsResult { Found = false });

            // Prefer first result that has syncedLyrics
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

            if (chosen == null) return CacheAndReturn(key, new LyricsResult { Found = false });

            var item = chosen.Value;
            if (item.TryGetProperty("syncedLyrics", out var syncedEl) && syncedEl.ValueKind == JsonValueKind.String)
            {
                var synced = ParseLrc(syncedEl.GetString() ?? string.Empty);
                if (synced.Count > 0)
                    return CacheAndReturn(key, new LyricsResult { Found = true, IsSynced = true, Lines = synced });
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
                    return CacheAndReturn(key, new LyricsResult { Found = true, IsSynced = false, Lines = plainLines });
            }
        }
        catch
        {
            // Network/timeout fallback
        }

        return CacheAndReturn(key, new LyricsResult { Found = false });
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

    private static string CleanTrackText(string input)
    {
        if (string.IsNullOrWhiteSpace(input)) return string.Empty;
        string s = Regex.Replace(input, @"\s*[\(\[](Official\s*(Music\s*)?Video|Audio|Lyrics|HD|4K|MV|Visualizer)[\)\]]", "", RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(200));
        return s.Trim();
    }
}
