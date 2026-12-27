using System.IO;
using System.Text.RegularExpressions;
using System.Web;
using MediaGrabber.Models;

namespace MediaGrabber.Services;

public sealed record ParsedVideoUrl(
    bool IsValid,
    string NormalizedUrl,
    VideoPlatform Platform,
    DownloadKind Kind,
    bool LooksLikePlaylist,
    string HintText,
    string SuggestedTitle = "");

public static partial class UrlParserService
{
    private static readonly HashSet<string> DirectFileExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".mkv", ".avi", ".mov", ".webm", ".wmv", ".flv", ".m4v",
        ".mp3", ".flac", ".wav", ".ogg", ".m4a", ".aac",
        ".zip", ".rar", ".7z", ".tar", ".gz", ".xz",
        ".iso", ".exe", ".msi", ".apk", ".pdf", ".epub", ".djvu",
        ".png", ".jpg", ".jpeg", ".webp", ".gif"
    };

    [GeneratedRegex(@"src\s*=\s*[""']([^""']+)[""']", RegexOptions.IgnoreCase)]
    private static partial Regex IframeSrcRegex();

    [GeneratedRegex(@"magnet:\?[^\s<>""'\]]+", RegexOptions.IgnoreCase)]
    private static partial Regex MagnetRegex();

    [GeneratedRegex(@"https?://[^\s<>""'\]\)]+", RegexOptions.IgnoreCase)]
    private static partial Regex HttpUrlRegex();

    [GeneratedRegex(@"(?:(?:www\.|m\.|music\.)?(?:youtube\.com|youtu\.be|vk\.com|vk\.ru|vkvideo\.ru|vk\.cc|rutube\.ru|nnmclub\.to|nnm-club\.me)/[^\s<>""'\]\)]+)", RegexOptions.IgnoreCase)]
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
            return new ParsedVideoUrl(false, string.Empty, VideoPlatform.Unknown, DownloadKind.Video, false, string.Empty);

        var trimmed = rawInput.Trim().Trim('"');

        // 1. Local .torrent file path
        if (trimmed.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase) &&
            !trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            var fileName = Path.GetFileNameWithoutExtension(trimmed);
            return new ParsedVideoUrl(true, trimmed, VideoPlatform.Torrent, DownloadKind.Torrent, false, "Локальный .torrent файл", fileName);
        }

        // 2. Magnet link
        var magnetMatch = MagnetRegex().Match(trimmed);
        if (magnetMatch.Success)
        {
            var magnet = magnetMatch.Value;
            var suggestedTitle = ExtractMagnetDisplayName(magnet);
            return new ParsedVideoUrl(
                true,
                magnet,
                VideoPlatform.Torrent,
                DownloadKind.Torrent,
                false,
                "Magnet-ссылка (торрент)",
                suggestedTitle);
        }

        var candidate = ExtractUrl(trimmed);
        if (string.IsNullOrWhiteSpace(candidate))
            return new ParsedVideoUrl(false, string.Empty, VideoPlatform.Unknown, DownloadKind.Video, false, "Вставьте ссылку на видео, magnet, .torrent или файл");

        if (!candidate.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !candidate.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            if (candidate.StartsWith("//", StringComparison.Ordinal))
                candidate = "https:" + candidate;
            else
                candidate = "https://" + candidate;
        }

        candidate = candidate.TrimEnd('.', ',', ';', '!', '?');

        if (!Uri.TryCreate(candidate, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
            string.IsNullOrWhiteSpace(uri.Host) ||
            !uri.Host.Contains('.'))
        {
            return new ParsedVideoUrl(false, string.Empty, VideoPlatform.Unknown, DownloadKind.Video, false, "Некорректный формат URL");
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

        if (IsNnmClubHost(host))
        {
            return new ParsedVideoUrl(
                true,
                uri.AbsoluteUri,
                VideoPlatform.NnmClub,
                DownloadKind.Torrent,
                false,
                "NNM-Club (торрент-раздача)");
        }

        // Remote .torrent link
        if (uri.AbsolutePath.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase))
        {
            var name = Path.GetFileNameWithoutExtension(Uri.UnescapeDataString(uri.AbsolutePath));
            return new ParsedVideoUrl(true, uri.AbsoluteUri, VideoPlatform.Torrent, DownloadKind.Torrent, false, "Торрент-файл (.torrent)", name);
        }

        // Direct downloadable file by extension
        var ext = Path.GetExtension(uri.AbsolutePath);
        if (!string.IsNullOrWhiteSpace(ext) && DirectFileExtensions.Contains(ext))
        {
            var fileName = Path.GetFileName(Uri.UnescapeDataString(uri.AbsolutePath));
            return new ParsedVideoUrl(true, uri.AbsoluteUri, VideoPlatform.DirectFile, DownloadKind.DirectFile, false, $"Прямая загрузка файла ({ext.ToUpperInvariant()})", fileName);
        }

        return new ParsedVideoUrl(true, uri.AbsoluteUri, VideoPlatform.Other, DownloadKind.Video, false, "Видео / медиа-ссылка");
    }

    public static bool ContainsSupportedUrl(string? text)
    {
        var parsed = Parse(text);
        return parsed.IsValid && parsed.Platform is
            VideoPlatform.YouTube or
            VideoPlatform.VKontakte or
            VideoPlatform.Rutube or
            VideoPlatform.NnmClub or
            VideoPlatform.Torrent;
    }

    private static string ExtractMagnetDisplayName(string magnet)
    {
        try
        {
            var qIndex = magnet.IndexOf('?');
            if (qIndex < 0)
                return string.Empty;
            var query = HttpUtility.ParseQueryString(magnet[(qIndex + 1)..]);
            return query["dn"]?.Trim() ?? string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    private static string ExtractUrl(string input)
    {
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

        if (!input.Contains(' ') && input.Contains('.'))
            return input;

        return string.Empty;
    }

    private static bool IsYouTubeHost(string host) =>
        host is "youtube.com" or "youtu.be" or "m.youtube.com" or "music.youtube.com" or "youtube-nocookie.com"
        || host.EndsWith(".youtube.com", StringComparison.Ordinal);

    private static bool IsVkHost(string host) =>
        host is "vk.com" or "m.vk.com" or "vk.ru" or "m.vk.ru" or "vkvideo.ru" or "m.vkvideo.ru" or "vk.cc"
        || host.EndsWith(".vk.com", StringComparison.Ordinal)
        || host.EndsWith(".vk.ru", StringComparison.Ordinal)
        || host.EndsWith(".vkvideo.ru", StringComparison.Ordinal);

    private static bool IsRutubeHost(string host) =>
        host is "rutube.ru" or "m.rutube.ru"
        || host.EndsWith(".rutube.ru", StringComparison.Ordinal);

    private static bool IsNnmClubHost(string host) =>
        host is "nnmclub.to" or "nnm-club.me" or "nnm-club.name" or "nnmclub.ch"
        || host.EndsWith(".nnmclub.to", StringComparison.Ordinal);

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

        return new ParsedVideoUrl(true, normalized, VideoPlatform.YouTube, DownloadKind.Video, isPlaylistPage || hasListParam, hint);
    }

    private static ParsedVideoUrl NormalizeVk(Uri uri)
    {
        var host = uri.Host.ToLowerInvariant();
        var path = uri.AbsolutePath;
        var query = HttpUtility.ParseQueryString(uri.Query);

        if (host is "vk.cc" or "www.vk.cc")
            return new ParsedVideoUrl(true, uri.AbsoluteUri, VideoPlatform.VKontakte, DownloadKind.Video, false, "ВКонтакте (короткая ссылка)");

        if (path.Contains("video_ext.php", StringComparison.OrdinalIgnoreCase))
            return new ParsedVideoUrl(true, host is "vk.ru" or "m.vk.ru" or "www.vk.ru" ? new UriBuilder(uri) { Host = "vk.com" }.Uri.AbsoluteUri : uri.AbsoluteUri, VideoPlatform.VKontakte, DownloadKind.Video, false, "ВКонтакте (embed-ссылка)");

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
                    DownloadKind.Video,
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
                    DownloadKind.Video,
                    false,
                    "VK Клип");
            }
        }

        var normalized = uri.AbsoluteUri
            .Replace("://vk.ru/", "://vk.com/", StringComparison.OrdinalIgnoreCase)
            .Replace("://www.vk.ru/", "://vk.com/", StringComparison.OrdinalIgnoreCase)
            .Replace("://m.vk.ru/", "://vk.com/", StringComparison.OrdinalIgnoreCase)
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

        return new ParsedVideoUrl(true, normalized, VideoPlatform.VKontakte, DownloadKind.Video, looksLikePlaylist, hint);
    }

    private static ParsedVideoUrl NormalizeRutube(Uri uri)
    {
        var path = uri.AbsolutePath;
        var query = HttpUtility.ParseQueryString(uri.Query);

        var normalized = uri.AbsoluteUri
            .Replace("://m.rutube.ru/", "://rutube.ru/", StringComparison.OrdinalIgnoreCase);

        var embedMatch = RutubeEmbedRegex().Match(path);
        if (embedMatch.Success)
        {
            var id = embedMatch.Groups[1].Value;
            var pToken = query["p"];
            normalized = string.IsNullOrWhiteSpace(pToken)
                ? $"https://rutube.ru/video/{id}/"
                : $"https://rutube.ru/video/private/{id}/?p={Uri.EscapeDataString(pToken)}";
            return new ParsedVideoUrl(true, normalized, VideoPlatform.Rutube, DownloadKind.Video, false, "Rutube (embed-ссылка)");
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

        return new ParsedVideoUrl(true, normalized, VideoPlatform.Rutube, DownloadKind.Video, looksLikePlaylist, hint);
    }
}
