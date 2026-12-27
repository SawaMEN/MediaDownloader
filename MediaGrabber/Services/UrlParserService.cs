using System.Text.RegularExpressions;
using System.Web;
using MediaGrabber.Models;

namespace MediaGrabber.Services;

public sealed record ParsedVideoUrl(
    bool IsValid,
    string NormalizedUrl,
    VideoPlatform Platform,
    bool LooksLikePlaylist,
    string HintText);

public static partial class UrlParserService
{
    [GeneratedRegex(@"src\s*=\s*[""']([^""']+)[""']", RegexOptions.IgnoreCase)]
    private static partial Regex IframeSrcRegex();

    [GeneratedRegex(@"https?://[^\s<>""'\]\)]+", RegexOptions.IgnoreCase)]
    private static partial Regex HttpUrlRegex();

    [GeneratedRegex(@"(?:(?:www\.|m\.|music\.)?(?:youtube\.com|youtu\.be|vk\.com|vkvideo\.ru|vk\.cc|rutube\.ru)/[^\s<>""'\]\)]+)", RegexOptions.IgnoreCase)]
    private static partial Regex BareKnownDomainRegex();

    [GeneratedRegex(@"video(-?\d+_\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex VkVideoIdRegex();

    [GeneratedRegex(@"clip(-?\d+_\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex VkClipIdRegex();

    [GeneratedRegex(@"/play/embed/([a-zA-Z0-9]+)", RegexOptions.IgnoreCase)]
    private static partial Regex RutubeEmbedRegex();

    public static ParsedVideoUrl Parse(string? rawInput)
    {
        if (string.IsNullOrWhiteSpace(rawInput))
            return new ParsedVideoUrl(false, string.Empty, VideoPlatform.Unknown, false, string.Empty);

        var candidate = ExtractUrl(rawInput.Trim());
        if (string.IsNullOrWhiteSpace(candidate))
            return new ParsedVideoUrl(false, string.Empty, VideoPlatform.Unknown, false, "Вставьте корректную ссылку на видео");

        if (!candidate.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !candidate.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            if (candidate.StartsWith("//", StringComparison.Ordinal))
                candidate = "https:" + candidate;
            else
                candidate = "https://" + candidate;
        }

        // Remove trailing punctuation often copied along with URLs in chats
        candidate = candidate.TrimEnd('.', ',', ';', '!', '?');

        if (!Uri.TryCreate(candidate, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
            string.IsNullOrWhiteSpace(uri.Host) ||
            !uri.Host.Contains('.'))
        {
            return new ParsedVideoUrl(false, string.Empty, VideoPlatform.Unknown, false, "Некорректный формат URL");
        }

        var host = uri.Host.ToLowerInvariant();
        if (host.StartsWith("www."))
            host = host[4..];

        if (IsYouTubeHost(host))
            return NormalizeYouTube(uri);

        if (IsVkHost(host))
            return NormalizeVk(uri);

        if (IsRutubeHost(host))
            return NormalizeRutube(uri);

        return new ParsedVideoUrl(true, uri.AbsoluteUri, VideoPlatform.Other, false, "Другая поддерживаемая площадка");
    }

    public static bool ContainsSupportedUrl(string? text)
    {
        var parsed = Parse(text);
        return parsed.IsValid && parsed.Platform is VideoPlatform.YouTube or VideoPlatform.VKontakte or VideoPlatform.Rutube;
    }

    private static string ExtractUrl(string input)
    {
        // Support pasting full <iframe src="..."> embed codes from VK/YouTube/Rutube
        if (input.Contains("<iframe", StringComparison.OrdinalIgnoreCase))
        {
            var iframeMatch = IframeSrcRegex().Match(input);
            if (iframeMatch.Success)
                return iframeMatch.Groups[1].Value.Trim();
        }

        var httpMatch = HttpUrlRegex().Match(input);
        if (httpMatch.Success)
            return httpMatch.Value;

        var bareMatch = BareKnownDomainRegex().Match(input);
        if (bareMatch.Success)
            return bareMatch.Value;

        // If the user typed a bare domain without spaces (e.g. site.com/video)
        if (!input.Contains(' ') && input.Contains('.'))
            return input;

        return string.Empty;
    }

    private static bool IsYouTubeHost(string host) =>
        host is "youtube.com" or "youtu.be" or "m.youtube.com" or "music.youtube.com" or "youtube-nocookie.com"
        || host.EndsWith(".youtube.com", StringComparison.Ordinal);

    private static bool IsVkHost(string host) =>
        host is "vk.com" or "m.vk.com" or "vkvideo.ru" or "m.vkvideo.ru" or "vk.cc"
        || host.EndsWith(".vk.com", StringComparison.Ordinal)
        || host.EndsWith(".vkvideo.ru", StringComparison.Ordinal);

    private static bool IsRutubeHost(string host) =>
        host is "rutube.ru" or "m.rutube.ru"
        || host.EndsWith(".rutube.ru", StringComparison.Ordinal);

    private static ParsedVideoUrl NormalizeYouTube(Uri uri)
    {
        var host = uri.Host.ToLowerInvariant();
        var path = uri.AbsolutePath;
        var query = HttpUtility.ParseQueryString(uri.Query);

        var isPlaylistPage = path.StartsWith("/playlist", StringComparison.OrdinalIgnoreCase);
        var hasListParam = !string.IsNullOrWhiteSpace(query["list"]);

        string normalized = uri.AbsoluteUri;
        string hint = "YouTube видео";

        if (host.Equals("youtu.be", StringComparison.OrdinalIgnoreCase))
        {
            var videoId = path.Trim('/');
            if (!string.IsNullOrWhiteSpace(videoId))
            {
                normalized = $"https://www.youtube.com/watch?v={videoId}";
                if (hasListParam)
                    normalized += $"&list={query["list"]}";
            }
            hint = "YouTube (короткая ссылка)";
        }
        else if (path.StartsWith("/shorts/", StringComparison.OrdinalIgnoreCase))
        {
            hint = "YouTube Shorts";
            normalized = uri.AbsoluteUri.Replace("://m.youtube.com/", "://www.youtube.com/", StringComparison.OrdinalIgnoreCase);
        }
        else if (path.StartsWith("/live/", StringComparison.OrdinalIgnoreCase))
        {
            hint = "YouTube Live";
            normalized = uri.AbsoluteUri.Replace("://m.youtube.com/", "://www.youtube.com/", StringComparison.OrdinalIgnoreCase);
        }
        else if (path.StartsWith("/embed/", StringComparison.OrdinalIgnoreCase))
        {
            var videoId = path["/embed/".Length..].Trim('/');
            if (!string.IsNullOrWhiteSpace(videoId))
                normalized = $"https://www.youtube.com/watch?v={videoId}";
            hint = "YouTube (встроенное видео)";
        }
        else if (isPlaylistPage)
        {
            hint = "YouTube плейлист";
        }
        else if (host.StartsWith("m.youtube.com", StringComparison.OrdinalIgnoreCase))
        {
            normalized = uri.AbsoluteUri.Replace("://m.youtube.com/", "://www.youtube.com/", StringComparison.OrdinalIgnoreCase);
        }

        return new ParsedVideoUrl(true, normalized, VideoPlatform.YouTube, isPlaylistPage || hasListParam, hint);
    }

    private static ParsedVideoUrl NormalizeVk(Uri uri)
    {
        var host = uri.Host.ToLowerInvariant();
        var path = uri.AbsolutePath;
        var query = HttpUtility.ParseQueryString(uri.Query);

        // Short redirect links like vk.cc/xxxxx
        if (host is "vk.cc" or "www.vk.cc")
            return new ParsedVideoUrl(true, uri.AbsoluteUri, VideoPlatform.VKontakte, false, "ВКонтакте (короткая ссылка)");

        // Embedded player URLs: vk.com/video_ext.php?oid=-123&id=456&hash=...
        if (path.Contains("video_ext.php", StringComparison.OrdinalIgnoreCase))
            return new ParsedVideoUrl(true, uri.AbsoluteUri, VideoPlatform.VKontakte, false, "ВКонтакте (embed-ссылка)");

        // Links copied from feed/wall/messages: vk.com/feed?z=video-123_456%2F...
        var zParam = query["z"];
        if (!string.IsNullOrWhiteSpace(zParam))
        {
            var decodedZ = Uri.UnescapeDataString(zParam);
            var vidMatch = VkVideoIdRegex().Match(decodedZ);
            if (vidMatch.Success)
            {
                return new ParsedVideoUrl(
                    true,
                    $"https://vk.com/video{vidMatch.Groups[1].Value}",
                    VideoPlatform.VKontakte,
                    false,
                    "ВКонтакте (из ленты/поста)");
            }

            var clipMatch = VkClipIdRegex().Match(decodedZ);
            if (clipMatch.Success)
            {
                return new ParsedVideoUrl(
                    true,
                    $"https://vk.com/clip{clipMatch.Groups[1].Value}",
                    VideoPlatform.VKontakte,
                    false,
                    "VK Клип");
            }
        }

        // Normalize mobile subdomains
        var normalized = uri.AbsoluteUri
            .Replace("://m.vk.com/", "://vk.com/", StringComparison.OrdinalIgnoreCase)
            .Replace("://m.vkvideo.ru/", "://vkvideo.ru/", StringComparison.OrdinalIgnoreCase);

        bool looksLikePlaylist = path.Contains("/playlist/", StringComparison.OrdinalIgnoreCase);
        string hint = path.Contains("/clip", StringComparison.OrdinalIgnoreCase)
            ? "VK Клип"
            : looksLikePlaylist
                ? "VK Видео плейлист"
                : host.Contains("vkvideo", StringComparison.OrdinalIgnoreCase)
                    ? "VK Видео"
                    : "ВКонтакте видео";

        return new ParsedVideoUrl(true, normalized, VideoPlatform.VKontakte, looksLikePlaylist, hint);
    }

    private static ParsedVideoUrl NormalizeRutube(Uri uri)
    {
        var path = uri.AbsolutePath;
        var query = HttpUtility.ParseQueryString(uri.Query);

        var normalized = uri.AbsoluteUri
            .Replace("://m.rutube.ru/", "://rutube.ru/", StringComparison.OrdinalIgnoreCase);

        // Convert embed links /play/embed/<id>/ to /video/<id>/ while preserving private token ?p=...
        var embedMatch = RutubeEmbedRegex().Match(path);
        if (embedMatch.Success)
        {
            var id = embedMatch.Groups[1].Value;
            var pToken = query["p"];
            normalized = string.IsNullOrWhiteSpace(pToken)
                ? $"https://rutube.ru/video/{id}/"
                : $"https://rutube.ru/video/private/{id}/?p={Uri.EscapeDataString(pToken)}";
            return new ParsedVideoUrl(true, normalized, VideoPlatform.Rutube, false, "Rutube (embed-ссылка)");
        }

        bool looksLikePlaylist = path.StartsWith("/plst/", StringComparison.OrdinalIgnoreCase);
        string hint = path.StartsWith("/shorts/", StringComparison.OrdinalIgnoreCase)
            ? "Rutube Shorts"
            : path.StartsWith("/yappy/", StringComparison.OrdinalIgnoreCase)
                ? "Rutube Yappy"
                : path.Contains("/private/", StringComparison.OrdinalIgnoreCase)
                    ? "Rutube (приватное видео)"
                    : looksLikePlaylist
                        ? "Rutube плейлист"
                        : "Rutube видео";

        return new ParsedVideoUrl(true, normalized, VideoPlatform.Rutube, looksLikePlaylist, hint);
    }
}
