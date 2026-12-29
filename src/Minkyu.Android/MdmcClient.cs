using System.Net;
using System.Net.Http;
using System.Text.Json;

namespace Minkyu.Manager;

internal sealed record MdmcChart(
    string Id,
    string Title,
    string TitleRomanized,
    string Artist,
    string Charter,
    string Bpm,
    string Difficulties,
    bool Ranked,
    int Likes,
    int Downloads);

internal sealed record MdmcPage(
    IReadOnlyList<MdmcChart> Charts,
    int Page,
    int TotalPages,
    int Total);

internal static class MdmcClient
{
    private const string ApiBase = "https://api.mdmc.moe/v3";
    private const string CdnBase = "https://cdn.mdmc.moe/charts";
    private const long MaxDownloadBytes = 512L * 1024 * 1024;
    private const int MaxCoverBytes = 4 * 1024 * 1024;
    private const int MaxSearchJsonBytes = 4 * 1024 * 1024;
    private const int MaxCacheEntries = 64;
    private const int MaxKnownCharts = 600;
    private static readonly TimeSpan CacheTtl = TimeSpan.FromMinutes(3);

    private static readonly HttpClient Http = CreateClient();
    private static readonly object CacheGate = new();
    private static readonly Dictionary<string, (DateTime FetchedAt, MdmcPage Page)> SearchCache = new(StringComparer.Ordinal);
    private static readonly LinkedList<string> CacheLru = new();
    private static readonly Dictionary<string, LinkedListNode<string>> CacheNodes = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, MdmcChart> KnownCharts = new(StringComparer.Ordinal);
    private static readonly Queue<string> KnownOrder = new();

    private static HttpClient CreateClient()
    {
        HttpMessageHandler handler;
        try
        {
            handler = new SocketsHttpHandler
            {
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli,
                PooledConnectionLifetime = TimeSpan.FromMinutes(5),
                MaxConnectionsPerServer = 8
            };
        }
        catch
        {
            handler = new HttpClientHandler
            {
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
            };
        }

        var client = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(5) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Minkyu/0.3.6");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        return client;
    }

    private static string MakeCacheKey(string query, string charterFilter, string sort, bool rankedOnly, int page)
        => string.Concat(
            (query ?? "").Trim().ToLowerInvariant(), "\0",
            (charterFilter ?? "").Trim().ToLowerInvariant(), "\0",
            (sort ?? "latest").Trim().ToLowerInvariant(), "\0",
            rankedOnly ? "1" : "0", "\0",
            Math.Max(1, page).ToString());

    internal static bool TryGetCachedSearch(
        string query,
        string charterFilter,
        string sort,
        bool rankedOnly,
        int page,
        out MdmcPage result)
    {
        var key = MakeCacheKey(query, charterFilter, sort, rankedOnly, page);
        lock (CacheGate)
        {
            if (SearchCache.TryGetValue(key, out var entry))
            {
                if (DateTime.UtcNow - entry.FetchedAt <= CacheTtl)
                {
                    if (CacheNodes.TryGetValue(key, out var node))
                    {
                        CacheLru.Remove(node);
                        CacheLru.AddLast(node);
                    }
                    result = entry.Page;
                    return true;
                }
                RemoveCacheKeyLocked(key);
            }
        }
        result = null!;
        return false;
    }

    private static void StoreCache(string key, MdmcPage page)
    {
        lock (CacheGate)
        {
            if (CacheNodes.TryGetValue(key, out var existing))
            {
                CacheLru.Remove(existing);
                CacheLru.AddLast(existing);
                SearchCache[key] = (DateTime.UtcNow, page);
            }
            else
            {
                while (SearchCache.Count >= MaxCacheEntries && CacheLru.First != null)
                    RemoveCacheKeyLocked(CacheLru.First.Value);
                var node = CacheLru.AddLast(key);
                CacheNodes[key] = node;
                SearchCache[key] = (DateTime.UtcNow, page);
            }

            foreach (var chart in page.Charts)
            {
                if (!KnownCharts.ContainsKey(chart.Id))
                {
                    while (KnownCharts.Count >= MaxKnownCharts && KnownOrder.Count > 0)
                        KnownCharts.Remove(KnownOrder.Dequeue());
                    KnownOrder.Enqueue(chart.Id);
                }
                KnownCharts[chart.Id] = chart;
            }
        }
    }

    private static void RemoveCacheKeyLocked(string key)
    {
        SearchCache.Remove(key);
        if (CacheNodes.TryGetValue(key, out var node))
        {
            CacheLru.Remove(node);
            CacheNodes.Remove(key);
        }
    }

    internal static List<MdmcChart> FilterLocal(string query, string charterFilter, string sort, bool rankedOnly, int maxResults = 30)
    {
        var q = (query ?? "").Trim();
        var charter = (charterFilter ?? "").Trim();
        var tokens = q.Length == 0
            ? Array.Empty<string>()
            : q.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        List<MdmcChart> snapshot;
        lock (CacheGate)
        {
            if (KnownCharts.Count == 0) return new List<MdmcChart>();
            snapshot = new List<MdmcChart>(KnownCharts.Values);
        }

        var scored = new List<(int Score, MdmcChart Chart)>();
        foreach (var chart in snapshot)
        {
            if (rankedOnly && !chart.Ranked) continue;
            if (charter.Length > 0 && !chart.Charter.Contains(charter, StringComparison.OrdinalIgnoreCase)) continue;

            var score = 0;
            if (tokens.Length > 0)
            {
                var allMatched = true;
                foreach (var token in tokens)
                {
                    var titlePrefix = chart.Title.StartsWith(token, StringComparison.OrdinalIgnoreCase)
                        || chart.TitleRomanized.StartsWith(token, StringComparison.OrdinalIgnoreCase);
                    if (titlePrefix)
                    {
                        score += 4;
                        continue;
                    }
                    if (chart.Title.Contains(token, StringComparison.OrdinalIgnoreCase)
                        || chart.TitleRomanized.Contains(token, StringComparison.OrdinalIgnoreCase))
                    {
                        score += 3;
                        continue;
                    }
                    if (chart.Artist.Contains(token, StringComparison.OrdinalIgnoreCase))
                    {
                        score += 2;
                        continue;
                    }
                    if (chart.Charter.Contains(token, StringComparison.OrdinalIgnoreCase))
                    {
                        score += 1;
                        continue;
                    }
                    allMatched = false;
                    break;
                }
                if (!allMatched) continue;
            }
            scored.Add((score, chart));
        }

        IEnumerable<(int Score, MdmcChart Chart)> ordered = (sort ?? "latest").ToLowerInvariant() switch
        {
            "likes" => scored.OrderByDescending(x => x.Score).ThenByDescending(x => x.Chart.Likes),
            "downloads" => scored.OrderByDescending(x => x.Score).ThenByDescending(x => x.Chart.Downloads),
            _ => scored.OrderByDescending(x => x.Score).ThenByDescending(x => x.Chart.Likes)
        };
        return ordered.Take(maxResults).Select(x => x.Chart).ToList();
    }

    private static void EnsureHttpsResponse(HttpResponseMessage response)
    {
        var finalUri = response.RequestMessage?.RequestUri;
        if (finalUri == null || !string.Equals(finalUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Refused insecure non-HTTPS redirect.");
    }

    internal static async Task<MdmcPage> SearchAsync(
        string query,
        string charterFilter,
        string sort,
        bool rankedOnly,
        int page,
        CancellationToken cancellation)
    {
        page = Math.Max(1, page);
        if (TryGetCachedSearch(query, charterFilter, sort, rankedOnly, page, out var cached))
            return cached;

        var url = $"{ApiBase}/charts?page={page}";
        if (!string.IsNullOrWhiteSpace(sort))
            url += "&sort=" + Uri.EscapeDataString(sort.Trim());
        if (rankedOnly)
            url += "&rankedOnly=true";
        if (!string.IsNullOrWhiteSpace(charterFilter))
            url += "&charter=" + Uri.EscapeDataString(charterFilter.Trim());
        if (!string.IsNullOrWhiteSpace(query))
            url += "&q=" + Uri.EscapeDataString(query.Trim());

        using var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellation).ConfigureAwait(false);
        EnsureHttpsResponse(response);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength is > MaxSearchJsonBytes)
            throw new IOException("MDMC search response exceeds size limit.");

        await using var stream = await response.Content.ReadAsStreamAsync(cancellation).ConfigureAwait(false);
        using var memory = new MemoryStream();
        var buf = new byte[32 * 1024];
        int n;
        while ((n = await stream.ReadAsync(buf, 0, buf.Length, cancellation).ConfigureAwait(false)) > 0)
        {
            if (memory.Length + n > MaxSearchJsonBytes)
                throw new IOException("MDMC search response exceeds size limit.");
            memory.Write(buf, 0, n);
        }
        memory.Position = 0;
        using var doc = await JsonDocument.ParseAsync(memory, new JsonDocumentOptions { MaxDepth = 16 }, cancellation).ConfigureAwait(false);
        var root = doc.RootElement;

        var currentPage = ReadInt(root, "page", page);
        var totalPages = Math.Max(1, ReadInt(root, "totalPages", 1));
        var total = ReadInt(root, "total", 0);
        var list = new List<MdmcChart>();

        if (root.TryGetProperty("charts", out var chartsEl) && chartsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in chartsEl.EnumerateArray())
            {
                var id = ReadString(item, "id");
                if (string.IsNullOrEmpty(id)) id = ReadString(item, "_id");
                if (!IsSafeId(id)) continue;

                var title = ReadString(item, "title");
                var romanized = ReadString(item, "titleRomanized");
                var artist = ReadString(item, "artist");
                var charter = ReadString(item, "charter");
                var bpm = ReadString(item, "bpm");
                var ranked = item.TryGetProperty("ranked", out var rEl) && rEl.ValueKind == JsonValueKind.True;
                var likes = ReadInt(item, "likesCount", 0);
                var downloads = 0;
                if (item.TryGetProperty("analytics", out var analyticsEl) && analyticsEl.ValueKind == JsonValueKind.Object)
                    downloads = ReadInt(analyticsEl, "downloads", 0);

                var diffs = new List<string>();
                if (item.TryGetProperty("sheets", out var sheetsEl) && sheetsEl.ValueKind == JsonValueKind.Array)
                {
                    var ordered = new List<(int Map, string Diff)>();
                    foreach (var sheet in sheetsEl.EnumerateArray())
                    {
                        var map = ReadInt(sheet, "map", 99);
                        var diff = ReadString(sheet, "difficulty");
                        if (!string.IsNullOrWhiteSpace(diff) && diff != "0")
                            ordered.Add((map, map == 4 ? diff + " (Hidden)" : diff));
                    }
                    foreach (var pair in ordered.OrderBy(x => x.Map))
                        diffs.Add(pair.Diff);
                }

                list.Add(new MdmcChart(
                    id,
                    string.IsNullOrWhiteSpace(title) ? romanized : title,
                    romanized,
                    artist,
                    charter,
                    bpm,
                    string.Join(" / ", diffs),
                    ranked,
                    likes,
                    downloads));
            }
        }

        var result = new MdmcPage(list, currentPage, totalPages, total);
        StoreCache(MakeCacheKey(query, charterFilter, sort, rankedOnly, page), result);
        return result;
    }

    internal static bool IsSafeId(string? id)
    {
        if (string.IsNullOrEmpty(id) || id.Length > 64) return false;
        foreach (var c in id)
            if (!(char.IsAsciiLetterOrDigit(c) || c == '-' || c == '_'))
                return false;
        return true;
    }

    internal static async Task<byte[]?> FetchCoverAsync(string id, CancellationToken cancellation)
    {
        if (!IsSafeId(id)) return null;
        using var response = await Http.GetAsync($"{CdnBase}/{Uri.EscapeDataString(id)}/cover.png", HttpCompletionOption.ResponseHeadersRead, cancellation).ConfigureAwait(false);
        EnsureHttpsResponse(response);
        if (!response.IsSuccessStatusCode) return null;
        if (response.Content.Headers.ContentLength is > MaxCoverBytes) return null;

        await using var input = await response.Content.ReadAsStreamAsync(cancellation).ConfigureAwait(false);
        using var memory = new MemoryStream();
        var buffer = new byte[32 * 1024];
        int read;
        while ((read = await input.ReadAsync(buffer, 0, buffer.Length, cancellation).ConfigureAwait(false)) > 0)
        {
            if (memory.Length + read > MaxCoverBytes) return null;
            memory.Write(buffer, 0, read);
        }
        return memory.ToArray();
    }

    internal static async Task DownloadToFileAsync(string id, string destinationPath, Action<long, long?>? progress, CancellationToken cancellation)
    {
        if (!IsSafeId(id))
            throw new InvalidDataException("Invalid MDMC chart ID.");
        using var response = await Http.GetAsync($"{ApiBase}/charts/{Uri.EscapeDataString(id)}/download", HttpCompletionOption.ResponseHeadersRead, cancellation).ConfigureAwait(false);
        EnsureHttpsResponse(response);
        response.EnsureSuccessStatusCode();
        var totalBytes = response.Content.Headers.ContentLength;
        if (totalBytes is > MaxDownloadBytes)
            throw new IOException("Chart download exceeds 512 MB limit.");

        await using var input = await response.Content.ReadAsStreamAsync(cancellation).ConfigureAwait(false);
        await using var output = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None);
        var buffer = new byte[128 * 1024];
        long downloaded = 0;
        long lastReport = 0;
        int read;
        while ((read = await input.ReadAsync(buffer, 0, buffer.Length, cancellation).ConfigureAwait(false)) > 0)
        {
            downloaded += read;
            if (downloaded > MaxDownloadBytes)
                throw new IOException("Chart download exceeds 512 MB limit.");
            await output.WriteAsync(buffer, 0, read, cancellation).ConfigureAwait(false);
            if (downloaded - lastReport >= 256 * 1024)
            {
                lastReport = downloaded;
                progress?.Invoke(downloaded, totalBytes);
            }
        }
        if (downloaded == 0)
            throw new IOException("Downloaded chart was empty.");
        await output.FlushAsync(cancellation).ConfigureAwait(false);
        progress?.Invoke(downloaded, totalBytes);
    }

    private static string ReadString(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out var el)) return "";
        return el.ValueKind switch
        {
            JsonValueKind.String => el.GetString() ?? "",
            JsonValueKind.Number => el.GetRawText(),
            _ => ""
        };
    }

    private static int ReadInt(JsonElement obj, string name, int fallback)
    {
        if (!obj.TryGetProperty(name, out var el)) return fallback;
        if (el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out var n)) return n;
        return fallback;
    }
}
