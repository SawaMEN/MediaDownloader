using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using MediaGrabber.Models;

namespace MediaGrabber.Services;

public sealed record CatalogSearchResult(
    List<CatalogItem> Items,
    List<string> Warnings);

public sealed partial class CatalogSearchService
{
    private readonly YtDlpService _ytDlpService;
    private readonly VetroffProxyService _vetroffProxy;

    [GeneratedRegex(@"<tr[^>]*class=""prow[12]""[^>]*>(.*?)</tr>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex NnmRowRegex();

    [GeneratedRegex(@"<a[^>]*href=""(viewtopic\.php\?t=\d+[^""]*)""[^>]*>(.*?)</a>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex NnmTopicLinkRegex();

    [GeneratedRegex(@"<a[^>]*href=""tracker\.php\?f=\d+[^""]*""[^>]*>(.*?)</a>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex NnmCategoryRegex();

    [GeneratedRegex(@"href=""(download\.php\?id=\d+[^""]*)""", RegexOptions.IgnoreCase)]
    private static partial Regex NnmDownloadLinkRegex();

    [GeneratedRegex(@"<u>\d+</u>\s*([^<]+)", RegexOptions.IgnoreCase)]
    private static partial Regex NnmSizeRegex();

    [GeneratedRegex(@"class=""seedmed""[^>]*>.*?(\d+)", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex NnmSeedersRegex();

    [GeneratedRegex(@"class=""leechmed""[^>]*>.*?(\d+)", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex NnmLeechersRegex();

    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex HtmlTagRegex();

    [GeneratedRegex(@"href=""([^""]*(?:vkvideo\.ru|vk\.com)/video-?\d+_\d+[^""]*)""[^>]*>(.*?)</a>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex VkHtmlLinkRegex();

    [GeneratedRegex(@"""owner_id""\s*:\s*(-?\d+)\s*,\s*""id""\s*:\s*(\d+)[^\}]{0,600}""title""\s*:\s*""([^""]{2,200})""", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex VkEmbeddedJsonRegex();

    [GeneratedRegex(@"<a[^>]*class=""result__a""[^>]*href=""([^""]+)""[^>]*>(.*?)</a>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex DdgResultRegex();

    public CatalogSearchService(YtDlpService ytDlpService, VetroffProxyService vetroffProxy)
    {
        _ytDlpService = ytDlpService;
        _vetroffProxy = vetroffProxy;
    }

    public async Task<CatalogSearchResult> SearchAsync(
        string query,
        CatalogSourceFilter source,
        AppSettings settings,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(query))
            return new CatalogSearchResult([], []);

        var trimmed = query.Trim();
        var tasks = new List<(string Label, Task<List<CatalogItem>> Task)>();

        int perSourceLimit = source == CatalogSourceFilter.All ? 8 : 20;

        if (source is CatalogSourceFilter.All or CatalogSourceFilter.YouTube)
            tasks.Add(("YouTube", _ytDlpService.SearchYouTubeAsync(trimmed, perSourceLimit, settings, ct)));

        if (source is CatalogSourceFilter.All or CatalogSourceFilter.Rutube)
            tasks.Add(("Rutube", SearchRutubeAsync(trimmed, perSourceLimit, settings, ct)));

        if (source is CatalogSourceFilter.All or CatalogSourceFilter.VKontakte)
            tasks.Add(("ВКонтакте", SearchVkAsync(trimmed, perSourceLimit, settings, ct)));

        if (source is CatalogSourceFilter.All or CatalogSourceFilter.NnmClub)
            tasks.Add(("NNM-Club", SearchNnmClubAsync(trimmed, perSourceLimit, settings, ct)));

        var allBuckets = new List<List<CatalogItem>>();
        var warnings = new List<string>();

        await Task.WhenAll(tasks.Select(async entry =>
        {
            try
            {
                var items = await entry.Task;
                lock (allBuckets)
                {
                    if (items.Count > 0)
                        allBuckets.Add(items);
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                lock (warnings)
                {
                    var needsVpnHint = entry.Label is "YouTube" or "NNM-Club" && !_vetroffProxy.IsConnected
                        ? " (подключите VetrOFF Proxy в Настройках)"
                        : string.Empty;
                    warnings.Add($"{entry.Label}: {ex.Message}{needsVpnHint}");
                }
            }
        }));

        // Interleave results nicely when searching "All" so every platform appears near the top
        var merged = new List<CatalogItem>();
        if (source == CatalogSourceFilter.All && allBuckets.Count > 1)
        {
            int maxLen = allBuckets.Max(b => b.Count);
            for (int i = 0; i < maxLen; i++)
            {
                foreach (var bucket in allBuckets)
                {
                    if (i < bucket.Count)
                        merged.Add(bucket[i]);
                }
            }
        }
        else
        {
            foreach (var bucket in allBuckets)
                merged.AddRange(bucket);
        }

        return new CatalogSearchResult(merged, warnings);
    }

    private async Task<List<CatalogItem>> SearchRutubeAsync(
        string query,
        int limit,
        AppSettings settings,
        CancellationToken ct)
    {
        using var http = _vetroffProxy.CreateHttpClient(VideoPlatform.Rutube, settings, TimeSpan.FromSeconds(15));
        var url = $"https://rutube.ru/api/search/video/?query={Uri.EscapeDataString(query)}&page=1&page_size={limit}&format=json";

        using var response = await http.GetAsync(url, ct);
        response.EnsureSuccessStatusCode();

        var json = await response.Content.ReadAsStringAsync(ct);
        using var doc = JsonDocument.Parse(json);

        var items = new List<CatalogItem>();
        if (!doc.RootElement.TryGetProperty("results", out var results) || results.ValueKind != JsonValueKind.Array)
            return items;

        foreach (var el in results.EnumerateArray())
        {
            var title = GetString(el, "title");
            var videoUrl = GetString(el, "video_url");
            var id = GetString(el, "id");

            if (string.IsNullOrWhiteSpace(videoUrl) && !string.IsNullOrWhiteSpace(id))
                videoUrl = $"https://rutube.ru/video/{id}/";

            if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(videoUrl))
                continue;

            var thumb = GetString(el, "thumbnail_url") ?? string.Empty;
            var author = "Rutube";
            if (el.TryGetProperty("author", out var authorProp) && authorProp.ValueKind == JsonValueKind.Object)
            {
                var name = GetString(authorProp, "name");
                if (!string.IsNullOrWhiteSpace(name))
                    author = name;
            }

            string durationText = string.Empty;
            if (el.TryGetProperty("duration", out var dProp) && dProp.ValueKind == JsonValueKind.Number)
            {
                var ts = TimeSpan.FromSeconds(dProp.GetDouble());
                durationText = ts.TotalHours >= 1 ? ts.ToString(@"hh\:mm\:ss") : ts.ToString(@"mm\:ss");
            }

            string viewsText = string.Empty;
            if (el.TryGetProperty("hits", out var hProp) && hProp.ValueKind == JsonValueKind.Number && hProp.TryGetInt64(out var hits))
                viewsText = FormatViews(hits);

            items.Add(new CatalogItem
            {
                Title = WebUtility.HtmlDecode(title),
                Url = videoUrl,
                Platform = VideoPlatform.Rutube,
                Kind = DownloadKind.Video,
                AuthorOrCategory = author,
                ThumbnailUrl = thumb,
                DurationText = durationText,
                ViewsText = viewsText
            });
        }

        return items;
    }

    private async Task<List<CatalogItem>> SearchVkAsync(
        string query,
        int limit,
        AppSettings settings,
        CancellationToken ct)
    {
        var results = new List<CatalogItem>();
        var seenUrls = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Strategy 1: Direct scrape of VK Video public search page
        try
        {
            using var http = _vetroffProxy.CreateHttpClient(VideoPlatform.VKontakte, settings, TimeSpan.FromSeconds(15));
            var vkUrl = $"https://vkvideo.ru/?q={Uri.EscapeDataString(query)}";
            using var response = await http.GetAsync(vkUrl, ct);
            if (response.IsSuccessStatusCode)
            {
                var html = await response.Content.ReadAsStringAsync(ct);

                foreach (Match m in VkEmbeddedJsonRegex().Matches(html))
                {
                    if (results.Count >= limit)
                        break;

                    var ownerId = m.Groups[1].Value;
                    var vidId = m.Groups[2].Value;
                    var rawTitle = UnescapeJsonString(m.Groups[3].Value);
                    var canonical = $"https://vkvideo.ru/video{ownerId}_{vidId}";

                    if (!string.IsNullOrWhiteSpace(rawTitle) && seenUrls.Add(canonical))
                    {
                        results.Add(new CatalogItem
                        {
                            Title = WebUtility.HtmlDecode(rawTitle),
                            Url = canonical,
                            Platform = VideoPlatform.VKontakte,
                            Kind = DownloadKind.Video,
                            AuthorOrCategory = "VK Видео"
                        });
                    }
                }

                if (results.Count < limit)
                {
                    foreach (Match m in VkHtmlLinkRegex().Matches(html))
                    {
                        if (results.Count >= limit)
                            break;

                        var href = WebUtility.HtmlDecode(m.Groups[1].Value);
                        if (href.StartsWith("//"))
                            href = "https:" + href;
                        else if (href.StartsWith('/'))
                            href = "https://vkvideo.ru" + href;

                        var title = CleanHtml(m.Groups[2].Value);
                        if (title.Length >= 3 && seenUrls.Add(href))
                        {
                            results.Add(new CatalogItem
                            {
                                Title = title,
                                Url = href,
                                Platform = VideoPlatform.VKontakte,
                                Kind = DownloadKind.Video,
                                AuthorOrCategory = "ВКонтакте"
                            });
                        }
                    }
                }
            }
        }
        catch
        {
            // Fall through to web search fallback
        }

        // Strategy 2: Web index fallback when VK search requires browser login/JS
        if (results.Count == 0)
        {
            var ddgItems = await SearchDuckDuckGoSiteAsync(
                $"site:vkvideo.ru/video OR site:vk.com/video {query}",
                VideoPlatform.VKontakte,
                DownloadKind.Video,
                "VK Видео",
                limit,
                settings,
                ct);

            foreach (var item in ddgItems)
            {
                if (seenUrls.Add(item.Url))
                    results.Add(item);
            }
        }

        return results;
    }

    private async Task<List<CatalogItem>> SearchNnmClubAsync(
        string query,
        int limit,
        AppSettings settings,
        CancellationToken ct)
    {
        var results = new List<CatalogItem>();

        using var http = _vetroffProxy.CreateHttpClient(VideoPlatform.NnmClub, settings, TimeSpan.FromSeconds(20));
        if (!string.IsNullOrWhiteSpace(settings.NnmClubCookie))
            http.DefaultRequestHeaders.TryAddWithoutValidation("Cookie", settings.NnmClubCookie.Trim());

        var cp1251 = Encoding.GetEncoding(1251);
        var encodedQuery = UrlEncodeWindows1251(query, cp1251);
        var trackerUrl = $"https://nnmclub.to/forum/tracker.php?nm={encodedQuery}&f=-1&o=10&s=2";

        using var response = await http.GetAsync(trackerUrl, ct);
        if (response.IsSuccessStatusCode)
        {
            var bytes = await response.Content.ReadAsByteArrayAsync(ct);
            var html = cp1251.GetString(bytes);

            foreach (Match rowMatch in NnmRowRegex().Matches(html))
            {
                if (results.Count >= limit)
                    break;

                var rowHtml = rowMatch.Groups[1].Value;
                var topicMatch = NnmTopicLinkRegex().Match(rowHtml);
                if (!topicMatch.Success)
                    continue;

                var relTopic = WebUtility.HtmlDecode(topicMatch.Groups[1].Value);
                var topicUrl = relTopic.StartsWith("http", StringComparison.OrdinalIgnoreCase)
                    ? relTopic
                    : $"https://nnmclub.to/forum/{relTopic.TrimStart('/')}";

                var title = CleanHtml(topicMatch.Groups[2].Value);
                if (string.IsNullOrWhiteSpace(title))
                    continue;

                var categoryMatch = NnmCategoryRegex().Match(rowHtml);
                var category = categoryMatch.Success ? CleanHtml(categoryMatch.Groups[1].Value) : "NNM-Club";

                var dlMatch = NnmDownloadLinkRegex().Match(rowHtml);
                var dlUrl = dlMatch.Success
                    ? $"https://nnmclub.to/forum/{WebUtility.HtmlDecode(dlMatch.Groups[1].Value).TrimStart('/')}"
                    : string.Empty;

                var sizeMatch = NnmSizeRegex().Match(rowHtml);
                var sizeText = sizeMatch.Success ? CleanHtml(sizeMatch.Groups[1].Value) : string.Empty;

                int seeders = 0;
                var seedMatch = NnmSeedersRegex().Match(rowHtml);
                if (seedMatch.Success)
                    int.TryParse(seedMatch.Groups[1].Value, out seeders);

                int leechers = 0;
                var leechMatch = NnmLeechersRegex().Match(rowHtml);
                if (leechMatch.Success)
                    int.TryParse(leechMatch.Groups[1].Value, out leechers);

                results.Add(new CatalogItem
                {
                    Title = title,
                    Url = topicUrl,
                    SecondaryUrl = dlUrl,
                    Platform = VideoPlatform.NnmClub,
                    Kind = DownloadKind.Torrent,
                    AuthorOrCategory = category,
                    SizeText = sizeText,
                    Seeders = seeders,
                    Leechers = leechers
                });
            }
        }

        // Fallback if tracker.php requires guest login or returned empty rows
        if (results.Count == 0)
        {
            var ddgItems = await SearchDuckDuckGoSiteAsync(
                $"site:nnmclub.to/forum/viewtopic.php {query}",
                VideoPlatform.NnmClub,
                DownloadKind.Torrent,
                "NNM-Club (индекс)",
                limit,
                settings,
                ct);

            results.AddRange(ddgItems);
        }

        return results;
    }

    private async Task<List<CatalogItem>> SearchDuckDuckGoSiteAsync(
        string searchQuery,
        VideoPlatform platform,
        DownloadKind kind,
        string defaultAuthor,
        int limit,
        AppSettings settings,
        CancellationToken ct)
    {
        var results = new List<CatalogItem>();
        using var http = _vetroffProxy.CreateHttpClient(VideoPlatform.Other, settings, TimeSpan.FromSeconds(15));
        var url = $"https://html.duckduckgo.com/html/?q={Uri.EscapeDataString(searchQuery)}";

        using var response = await http.GetAsync(url, ct);
        if (!response.IsSuccessStatusCode)
            return results;

        var html = await response.Content.ReadAsStringAsync(ct);
        foreach (Match m in DdgResultRegex().Matches(html))
        {
            if (results.Count >= limit)
                break;

            var rawHref = WebUtility.HtmlDecode(m.Groups[1].Value);
            var targetUrl = ExtractDuckDuckGoRedirectUrl(rawHref);
            var title = CleanHtml(m.Groups[2].Value)
                .Replace(":: NNM-Club", string.Empty, StringComparison.OrdinalIgnoreCase)
                .Trim();

            if (string.IsNullOrWhiteSpace(targetUrl) || string.IsNullOrWhiteSpace(title))
                continue;

            results.Add(new CatalogItem
            {
                Title = title,
                Url = targetUrl,
                Platform = platform,
                Kind = kind,
                AuthorOrCategory = defaultAuthor
            });
        }

        return results;
    }

    private static string ExtractDuckDuckGoRedirectUrl(string rawHref)
    {
        if (rawHref.StartsWith("//"))
            rawHref = "https:" + rawHref;

        if (Uri.TryCreate(rawHref, UriKind.Absolute, out var uri))
        {
            var query = System.Web.HttpUtility.ParseQueryString(uri.Query);
            var uddg = query["uddg"];
            if (!string.IsNullOrWhiteSpace(uddg))
                return uddg;
            return uri.AbsoluteUri;
        }

        return string.Empty;
    }

    private static string UrlEncodeWindows1251(string text, Encoding cp1251)
    {
        var bytes = cp1251.GetBytes(text);
        var sb = new StringBuilder(bytes.Length * 3);
        foreach (var b in bytes)
        {
            if ((b >= 'a' && b <= 'z') || (b >= 'A' && b <= 'Z') || (b >= '0' && b <= '9') || b is (byte)'-' or (byte)'_' or (byte)'.')
                sb.Append((char)b);
            else if (b == ' ')
                sb.Append('+');
            else
                sb.Append('%').Append(b.ToString("X2"));
        }
        return sb.ToString();
    }

    private static string CleanHtml(string raw)
    {
        var noTags = HtmlTagRegex().Replace(raw, " ");
        var decoded = WebUtility.HtmlDecode(noTags);
        return Regex.Replace(decoded, @"\s+", " ").Trim();
    }

    private static string UnescapeJsonString(string raw)
    {
        try
        {
            return JsonSerializer.Deserialize<string>($"\"{raw}\"") ?? raw;
        }
        catch
        {
            return raw;
        }
    }

    private static string? GetString(JsonElement element, string propertyName)
        => element.TryGetProperty(propertyName, out var prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString()
            : null;

    private static string FormatViews(long views) => views switch
    {
        >= 1_000_000 => $"{views / 1_000_000.0:0.#}M просм.",
        >= 1_000 => $"{views / 1_000.0:0.#}K просм.",
        _ => $"{views} просм."
    };
}
