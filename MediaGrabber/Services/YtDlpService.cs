using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using MediaGrabber.Models;

namespace MediaGrabber.Services;

public sealed partial class YtDlpService
{
    private readonly ToolManagerService _toolManager;
    private readonly VetroffProxyService _vetroffProxy;

    [GeneratedRegex(@"\[download\]\s+(\d+(?:\.\d+)?)%", RegexOptions.IgnoreCase)]
    private static partial Regex FallbackProgressRegex();

    [GeneratedRegex(@"(\d+(?:\.\d+)?)")]
    private static partial Regex NumberRegex();

    public YtDlpService(ToolManagerService toolManager, VetroffProxyService vetroffProxy)
    {
        _toolManager = toolManager;
        _vetroffProxy = vetroffProxy;
    }

    public async Task<VideoInfo> FetchVideoInfoAsync(
        ParsedVideoUrl parsedUrl,
        AppSettings settings,
        CancellationToken ct = default)
    {
        var ytDlpPath = _toolManager.FindYtDlpPath()
            ?? throw new InvalidOperationException("Не найден yt-dlp.exe. Нажмите «Обновить / Установить» в левом нижнем углу.");

        var psi = CreateProcessStartInfo(ytDlpPath);
        psi.ArgumentList.Add("--dump-single-json");
        psi.ArgumentList.Add("--no-warnings");
        psi.ArgumentList.Add("--no-playlist");
        psi.ArgumentList.Add("--encoding");
        psi.ArgumentList.Add("utf-8");

        AddCommonNetworkArgs(psi, parsedUrl.Platform, settings);
        psi.ArgumentList.Add(parsedUrl.NormalizedUrl);

        using var process = Process.Start(psi)
            ?? throw new InvalidOperationException("Не удалось запустить yt-dlp.exe.");

        using var reg = ct.Register(() => TryKillProcess(process));

        var stdoutTask = process.StandardOutput.ReadToEndAsync(ct);
        var stderrTask = process.StandardError.ReadToEndAsync(ct);

        await process.WaitForExitAsync(ct);
        var stdout = await stdoutTask;
        var stderr = await stderrTask;

        if (process.ExitCode != 0 || string.IsNullOrWhiteSpace(stdout))
            throw new InvalidOperationException(TranslateError(stderr));

        return ParseVideoInfoJson(stdout, parsedUrl);
    }

    public async Task<List<CatalogItem>> SearchYouTubeAsync(
        string query,
        int page,
        int pageSize,
        AppSettings settings,
        CancellationToken ct = default)
    {
        var ytDlpPath = _toolManager.FindYtDlpPath()
            ?? throw new InvalidOperationException("Для поиска по YouTube установите движок yt-dlp (кнопка слева внизу).");

        int totalToFetch = Math.Clamp(page * pageSize, pageSize, 45);
        int skipCount = Math.Max(0, (page - 1) * pageSize);

        var psi = CreateProcessStartInfo(ytDlpPath);
        psi.ArgumentList.Add("--dump-single-json");
        psi.ArgumentList.Add("--flat-playlist");
        psi.ArgumentList.Add("--no-warnings");
        psi.ArgumentList.Add("--encoding");
        psi.ArgumentList.Add("utf-8");

        AddCommonNetworkArgs(psi, VideoPlatform.YouTube, settings);
        psi.ArgumentList.Add($"ytsearch{totalToFetch}:{query}");

        using var process = Process.Start(psi)
            ?? throw new InvalidOperationException("Не удалось запустить yt-dlp.exe.");

        using var reg = ct.Register(() => TryKillProcess(process));

        var stdoutTask = process.StandardOutput.ReadToEndAsync(ct);
        var stderrTask = process.StandardError.ReadToEndAsync(ct);

        await process.WaitForExitAsync(ct);
        var stdout = await stdoutTask;
        var stderr = await stderrTask;

        if (process.ExitCode != 0 || string.IsNullOrWhiteSpace(stdout))
            throw new InvalidOperationException(TranslateError(stderr));

        var results = new List<CatalogItem>();
        using var doc = JsonDocument.Parse(stdout);
        if (!doc.RootElement.TryGetProperty("entries", out var entries) || entries.ValueKind != JsonValueKind.Array)
            return results;

        int index = 0;
        foreach (var entry in entries.EnumerateArray())
        {
            if (index++ < skipCount)
                continue;

            var id = GetString(entry, "id");
            var title = GetString(entry, "title");
            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(title))
                continue;

            var url = GetString(entry, "url");
            if (string.IsNullOrWhiteSpace(url) || !url.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                url = $"https://www.youtube.com/watch?v={id}";

            var channel = GetString(entry, "channel") ?? GetString(entry, "uploader") ?? "YouTube";
            var thumb = $"https://i.ytimg.com/vi/{id}/hqdefault.jpg";

            string durationText = string.Empty;
            if (entry.TryGetProperty("duration", out var dProp) && dProp.ValueKind == JsonValueKind.Number)
            {
                var ts = TimeSpan.FromSeconds(dProp.GetDouble());
                durationText = ts.TotalHours >= 1 ? ts.ToString(@"hh\:mm\:ss") : ts.ToString(@"mm\:ss");
            }

            string viewsText = string.Empty;
            if (entry.TryGetProperty("view_count", out var vProp) && vProp.ValueKind == JsonValueKind.Number && vProp.TryGetInt64(out var vc))
                viewsText = FormatViews(vc);

            results.Add(new CatalogItem
            {
                Title = title,
                Url = url,
                Platform = VideoPlatform.YouTube,
                Kind = DownloadKind.Video,
                AuthorOrCategory = channel,
                ThumbnailUrl = thumb,
                DurationText = durationText,
                ViewsText = viewsText
            });
        }

        return results;
    }

    public async Task DownloadAsync(
        DownloadItem item,
        AppSettings settings,
        CancellationToken ct)
    {
        var ytDlpPath = _toolManager.FindYtDlpPath()
            ?? throw new InvalidOperationException("Не найден yt-dlp.exe. Установите компоненты в настройках.");

        var ffmpegPath = _toolManager.FindFfmpegPath();
        var hasFfmpeg = ffmpegPath is not null;

        Directory.CreateDirectory(item.DestinationFolder);

        var psi = CreateProcessStartInfo(ytDlpPath);
        psi.ArgumentList.Add("--encoding");
        psi.ArgumentList.Add("utf-8");
        psi.ArgumentList.Add("--newline");
        psi.ArgumentList.Add("--progress");
        psi.ArgumentList.Add("--no-simulate");
        psi.ArgumentList.Add("--windows-filenames");
        psi.ArgumentList.Add("--no-warnings");
        psi.ArgumentList.Add("--continue");

        if (!item.DownloadPlaylist)
            psi.ArgumentList.Add("--no-playlist");

        if (settings.SpeedLimitMBps > 0)
        {
            psi.ArgumentList.Add("--limit-rate");
            psi.ArgumentList.Add($"{settings.SpeedLimitMBps}M");
        }

        if (hasFfmpeg)
        {
            psi.ArgumentList.Add("--ffmpeg-location");
            psi.ArgumentList.Add(Path.GetDirectoryName(ffmpegPath)!);
        }

        // Timecode clip section (e.g. *01:20-03:45)
        var startClip = item.ClipStart?.Trim() ?? string.Empty;
        var endClip = item.ClipEnd?.Trim() ?? string.Empty;
        if (!string.IsNullOrEmpty(startClip) || !string.IsNullOrEmpty(endClip))
        {
            var from = string.IsNullOrEmpty(startClip) ? "00:00" : startClip;
            var to = string.IsNullOrEmpty(endClip) ? "inf" : endClip;
            psi.ArgumentList.Add("--download-sections");
            psi.ArgumentList.Add($"*{from}-{to}");
            if (hasFfmpeg)
                psi.ArgumentList.Add("--force-keyframes-at-cuts");
        }

        // Subtitles
        if (item.DownloadSubtitles)
        {
            psi.ArgumentList.Add("--write-subs");
            psi.ArgumentList.Add("--write-auto-subs");
            psi.ArgumentList.Add("--sub-langs");
            psi.ArgumentList.Add("ru.*,ru,en.*,en");
            if (hasFfmpeg && item.Quality != VideoQuality.AudioOnly && item.Format != OutputFormat.Mp3)
                psi.ArgumentList.Add("--embed-subs");
        }

        // Thumbnail & metadata embedding
        if (item.EmbedThumbnail && hasFfmpeg && item.Format is OutputFormat.Mp4 or OutputFormat.Mkv or OutputFormat.Mp3)
        {
            psi.ArgumentList.Add("--embed-thumbnail");
            psi.ArgumentList.Add("--add-metadata");
        }

        psi.ArgumentList.Add("--progress-template");
        psi.ArgumentList.Add("download:MG_PROG|%(progress._percent_str)s|%(progress._speed_str)s|%(progress._eta_str)s|%(progress._downloaded_bytes_str)s|%(progress._total_bytes_str)s|%(progress._total_bytes_estimate_str)s");

        psi.ArgumentList.Add("--print");
        psi.ArgumentList.Add("before_dl:MG_TITLE:%(title)s");

        psi.ArgumentList.Add("--print");
        psi.ArgumentList.Add("after_move:MG_FILE:%(filepath)s");

        var template = string.IsNullOrWhiteSpace(settings.FilenameTemplate)
            ? "%(title)s.%(ext)s"
            : settings.FilenameTemplate.Trim();
        psi.ArgumentList.Add("-o");
        psi.ArgumentList.Add(Path.Combine(item.DestinationFolder, template));

        AddFormatArguments(psi, item.Quality, item.Format, hasFfmpeg);
        AddCommonNetworkArgs(psi, item.Platform, settings);

        psi.ArgumentList.Add(item.Url);

        RunOnUi(() =>
        {
            item.Status = DownloadStatus.FetchingInfo;
            item.StatusDetail = "Подключение к серверу...";
            item.ErrorMessage = string.Empty;
        });

        using var process = Process.Start(psi)
            ?? throw new InvalidOperationException("Не удалось запустить процесс yt-dlp.");

        using var reg = ct.Register(() => TryKillProcess(process));

        var errorLines = new List<string>();
        var lastKnownFile = string.Empty;

        var stdoutTask = Task.Run(async () =>
        {
            string? line;
            while ((line = await process.StandardOutput.ReadLineAsync(ct)) is not null)
            {
                HandleOutputLine(line, item, ref lastKnownFile);
            }
        }, ct);

        var stderrTask = Task.Run(async () =>
        {
            string? line;
            while ((line = await process.StandardError.ReadLineAsync(ct)) is not null)
            {
                if (!string.IsNullOrWhiteSpace(line))
                {
                    lock (errorLines)
                        errorLines.Add(line.Trim());
                }
            }
        }, ct);

        try
        {
            await process.WaitForExitAsync(ct);
            await Task.WhenAll(stdoutTask, stderrTask);
        }
        catch (OperationCanceledException)
        {
            TryKillProcess(process);
            RunOnUi(() =>
            {
                if (item.Status != DownloadStatus.Paused)
                {
                    item.Status = DownloadStatus.Cancelled;
                    item.StatusDetail = "Загрузка отменена";
                }
                item.Speed = string.Empty;
                item.Eta = string.Empty;
            });
            throw;
        }

        if (process.ExitCode != 0)
        {
            string combinedError;
            lock (errorLines)
                combinedError = string.Join(Environment.NewLine, errorLines.TakeLast(6));

            var friendly = TranslateError(combinedError);
            RunOnUi(() =>
            {
                item.Status = DownloadStatus.Failed;
                item.StatusDetail = friendly;
                item.ErrorMessage = friendly;
                item.Speed = string.Empty;
                item.Eta = string.Empty;
            });
            throw new InvalidOperationException(friendly);
        }

        RunOnUi(() =>
        {
            item.Progress = 100;
            item.Status = DownloadStatus.Completed;
            item.StatusDetail = "Загрузка завершена";
            item.Speed = string.Empty;
            item.Eta = string.Empty;
            if (!string.IsNullOrWhiteSpace(lastKnownFile))
                item.OutputFilePath = lastKnownFile;
        });
    }

    private void AddCommonNetworkArgs(ProcessStartInfo psi, VideoPlatform platform, AppSettings settings)
    {
        if (settings.CookieSource != BrowserCookieSource.None)
        {
            var browser = settings.CookieSource switch
            {
                BrowserCookieSource.Chrome => "chrome",
                BrowserCookieSource.Edge => "edge",
                BrowserCookieSource.Firefox => "firefox",
                BrowserCookieSource.Opera => "opera",
                BrowserCookieSource.Brave => "brave",
                _ => string.Empty
            };

            if (!string.IsNullOrEmpty(browser))
            {
                psi.ArgumentList.Add("--cookies-from-browser");
                psi.ArgumentList.Add(browser);
            }
        }

        var effectiveProxy = _vetroffProxy.GetEffectiveProxy(platform, settings, useSocks5hForCli: true);
        if (!string.IsNullOrWhiteSpace(effectiveProxy))
        {
            psi.ArgumentList.Add("--proxy");
            psi.ArgumentList.Add(effectiveProxy);
        }
    }

    private static void HandleOutputLine(string line, DownloadItem item, ref string lastKnownFile)
    {
        if (string.IsNullOrWhiteSpace(line))
            return;

        if (line.StartsWith("MG_TITLE:", StringComparison.Ordinal))
        {
            var title = line["MG_TITLE:".Length..].Trim();
            if (!string.IsNullOrWhiteSpace(title) && title != "NA")
                RunOnUi(() => item.Title = title);
            return;
        }

        if (line.StartsWith("MG_FILE:", StringComparison.Ordinal))
        {
            var filePath = line["MG_FILE:".Length..].Trim();
            if (!string.IsNullOrWhiteSpace(filePath) && filePath != "NA")
            {
                lastKnownFile = filePath;
                RunOnUi(() => item.OutputFilePath = filePath);
            }
            return;
        }

        if (line.StartsWith("MG_PROG|", StringComparison.Ordinal))
        {
            var parts = line.Split('|');
            if (parts.Length >= 7)
            {
                var percent = ParsePercent(parts[1]);
                var speed = CleanField(parts[2]);
                var eta = CleanField(parts[3]);
                var downloaded = CleanField(parts[4]);
                var total = CleanField(parts[5]);
                if (string.IsNullOrEmpty(total))
                    total = CleanField(parts[6]);

                var sizeText = !string.IsNullOrEmpty(downloaded) && !string.IsNullOrEmpty(total)
                    ? $"{downloaded} / {total}"
                    : downloaded;

                RunOnUi(() =>
                {
                    item.Status = DownloadStatus.Downloading;
                    if (percent.HasValue)
                        item.Progress = percent.Value;
                    item.Speed = speed;
                    item.Eta = string.IsNullOrEmpty(eta) ? string.Empty : $"Осталось {eta}";
                    item.SizeText = sizeText;
                    item.StatusDetail = "Скачивание видео...";
                });
            }
            return;
        }

        if (line.Contains("[Merger]", StringComparison.OrdinalIgnoreCase) ||
            line.Contains("[ExtractAudio]", StringComparison.OrdinalIgnoreCase) ||
            line.Contains("[VideoRemuxer]", StringComparison.OrdinalIgnoreCase) ||
            line.Contains("[EmbedThumbnail]", StringComparison.OrdinalIgnoreCase) ||
            line.Contains("[EmbedSubtitle]", StringComparison.OrdinalIgnoreCase))
        {
            RunOnUi(() =>
            {
                item.Status = DownloadStatus.Merging;
                item.StatusDetail = "Обработка и сборка файла (FFmpeg)...";
                item.Speed = string.Empty;
                item.Eta = string.Empty;
            });
            return;
        }

        var fallbackMatch = FallbackProgressRegex().Match(line);
        if (fallbackMatch.Success &&
            double.TryParse(fallbackMatch.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var pct))
        {
            RunOnUi(() =>
            {
                item.Status = DownloadStatus.Downloading;
                item.Progress = pct;
                item.StatusDetail = "Скачивание...";
            });
        }
    }

    private static void AddFormatArguments(ProcessStartInfo psi, VideoQuality quality, OutputFormat format, bool hasFfmpeg)
    {
        if (quality == VideoQuality.AudioOnly || format == OutputFormat.Mp3)
        {
            psi.ArgumentList.Add("-f");
            psi.ArgumentList.Add("bestaudio/best");
            psi.ArgumentList.Add("-x");
            psi.ArgumentList.Add("--audio-format");
            psi.ArgumentList.Add("mp3");
            psi.ArgumentList.Add("--audio-quality");
            psi.ArgumentList.Add("0");
            return;
        }

        int? maxHeight = quality switch
        {
            VideoQuality.Uhd2160p => 2160,
            VideoQuality.FullHd1080p => 1080,
            VideoQuality.Hd720p => 720,
            VideoQuality.Sd480p => 480,
            VideoQuality.Low360p => 360,
            _ => null
        };

        var heightFilter = maxHeight.HasValue ? $"[height<={maxHeight.Value}]" : string.Empty;

        string formatSelector = hasFfmpeg
            ? format switch
            {
                OutputFormat.Mp4 => $"bv*{heightFilter}[ext=mp4]+ba[ext=m4a]/bv*{heightFilter}+ba/b{heightFilter}[ext=mp4]/b{heightFilter}/best",
                OutputFormat.WebM => $"bv*{heightFilter}[ext=webm]+ba[ext=webm]/bv*{heightFilter}+ba/b{heightFilter}/best",
                _ => $"bv*{heightFilter}+ba/b{heightFilter}/best"
            }
            : $"b{heightFilter}[ext=mp4]/b{heightFilter}/best";

        psi.ArgumentList.Add("-f");
        psi.ArgumentList.Add(formatSelector);

        if (hasFfmpeg)
        {
            var container = format switch
            {
                OutputFormat.Mkv => "mkv",
                OutputFormat.WebM => "webm",
                _ => "mp4"
            };
            psi.ArgumentList.Add("--merge-output-format");
            psi.ArgumentList.Add(container);
        }
    }

    private static ProcessStartInfo CreateProcessStartInfo(string fileName)
    {
        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        psi.Environment["PYTHONIOENCODING"] = "utf-8";
        psi.Environment["PYTHONUTF8"] = "1";
        return psi;
    }

    private static VideoInfo ParseVideoInfoJson(string json, ParsedVideoUrl parsedUrl)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        var title = GetString(root, "title") ?? "Без названия";
        var uploader = GetString(root, "uploader") ?? GetString(root, "channel") ?? GetString(root, "creator") ?? string.Empty;
        var thumbnail = GetString(root, "thumbnail") ?? string.Empty;

        TimeSpan? duration = null;
        double durationSec = 0;
        if (root.TryGetProperty("duration", out var durProp) && durProp.ValueKind == JsonValueKind.Number)
        {
            durationSec = durProp.GetDouble();
            if (durationSec >= 0)
                duration = TimeSpan.FromSeconds(durationSec);
        }

        long? viewCount = null;
        if (root.TryGetProperty("view_count", out var viewsProp) && viewsProp.ValueKind == JsonValueKind.Number && viewsProp.TryGetInt64(out var vc))
            viewCount = vc;

        int? maxHeight = null;
        if (root.TryGetProperty("height", out var heightProp) && heightProp.ValueKind == JsonValueKind.Number && heightProp.TryGetInt32(out var h))
            maxHeight = h;

        var formatOptions = BuildAvailableFormats(root, durationSec, ref maxHeight);

        bool isPlaylist = parsedUrl.LooksLikePlaylist ||
                          string.Equals(GetString(root, "_type"), "playlist", StringComparison.OrdinalIgnoreCase);

        int playlistCount = 0;
        if (root.TryGetProperty("playlist_count", out var plc) && plc.ValueKind == JsonValueKind.Number)
            plc.TryGetInt32(out playlistCount);

        return new VideoInfo
        {
            OriginalUrl = parsedUrl.NormalizedUrl,
            NormalizedUrl = parsedUrl.NormalizedUrl,
            Platform = parsedUrl.Platform,
            Title = title,
            Uploader = uploader,
            ThumbnailUrl = thumbnail,
            Duration = duration,
            ViewCount = viewCount,
            MaxHeight = maxHeight,
            IsPlaylist = isPlaylist,
            PlaylistCount = playlistCount,
            AvailableFormats = formatOptions
        };
    }

    private static List<VideoFormatOption> BuildAvailableFormats(JsonElement root, double durationSec, ref int? maxHeight)
    {
        var list = new List<VideoFormatOption>();
        if (!root.TryGetProperty("formats", out var formatsProp) || formatsProp.ValueKind != JsonValueKind.Array)
            return list;

        long bestAudioBytes = 0;
        var bestVideoByTier = new Dictionary<int, long>(); // tier height -> estimated video bytes
        int bestH = maxHeight ?? 0;

        foreach (var fmt in formatsProp.EnumerateArray())
        {
            var vcodec = GetString(fmt, "vcodec") ?? string.Empty;
            var acodec = GetString(fmt, "acodec") ?? string.Empty;
            long size = ExtractFormatBytes(fmt, durationSec);

            bool hasVideo = !string.IsNullOrEmpty(vcodec) && vcodec != "none";
            bool hasAudio = !string.IsNullOrEmpty(acodec) && acodec != "none";

            if (!hasVideo && hasAudio)
            {
                if (size > bestAudioBytes)
                    bestAudioBytes = size;
                continue;
            }

            if (fmt.TryGetProperty("height", out var fh) && fh.ValueKind == JsonValueKind.Number && fh.TryGetInt32(out var hVal) && hVal > 0)
            {
                if (hVal > bestH)
                    bestH = hVal;

                int tier = hVal >= 2000 ? 2160
                    : hVal >= 1000 ? 1080
                    : hVal >= 680 ? 720
                    : hVal >= 440 ? 480
                    : 360;

                long totalEst = hasAudio ? size : (size > 0 ? size + bestAudioBytes : 0);
                if (!bestVideoByTier.TryGetValue(tier, out var prev) || totalEst > prev)
                    bestVideoByTier[tier] = totalEst;
            }
        }

        if (bestH > 0)
            maxHeight = bestH;

        var tiers = new (int Height, VideoQuality Quality, string Name)[]
        {
            (2160, VideoQuality.Uhd2160p, "4K (2160p)"),
            (1080, VideoQuality.FullHd1080p, "Full HD (1080p)"),
            (720, VideoQuality.Hd720p, "HD (720p)"),
            (480, VideoQuality.Sd480p, "SD (480p)"),
            (360, VideoQuality.Low360p, "360p")
        };

        foreach (var t in tiers)
        {
            if (bestVideoByTier.TryGetValue(t.Height, out var bytes))
            {
                var sizePart = bytes > 0 ? $" — ~{TorrentFileEntry.FormatBytes(bytes)}" : string.Empty;
                list.Add(new VideoFormatOption(t.Quality, t.Height, bytes, $"{t.Name}{sizePart}"));
            }
        }

        if (bestAudioBytes > 0)
            list.Add(new VideoFormatOption(VideoQuality.AudioOnly, 0, bestAudioBytes, $"Только аудио MP3 — ~{TorrentFileEntry.FormatBytes(bestAudioBytes)}"));
        else
            list.Add(new VideoFormatOption(VideoQuality.AudioOnly, 0, 0, "Только аудио MP3"));

        return list;
    }

    private static long ExtractFormatBytes(JsonElement fmt, double durationSec)
    {
        if (fmt.TryGetProperty("filesize", out var fs) && fs.ValueKind == JsonValueKind.Number && fs.TryGetInt64(out var exact) && exact > 0)
            return exact;
        if (fmt.TryGetProperty("filesize_approx", out var fsa) && fsa.ValueKind == JsonValueKind.Number && fsa.TryGetInt64(out var approx) && approx > 0)
            return approx;
        if (durationSec > 0 && fmt.TryGetProperty("tbr", out var tbr) && tbr.ValueKind == JsonValueKind.Number)
        {
            var kbps = tbr.GetDouble();
            if (kbps > 0)
                return (long)(kbps * 1000.0 / 8.0 * durationSec);
        }
        return 0;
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

    private static double? ParsePercent(string raw)
    {
        var match = NumberRegex().Match(raw);
        if (match.Success && double.TryParse(match.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var val))
            return Math.Clamp(val, 0, 100);
        return null;
    }

    private static string CleanField(string raw)
    {
        var trimmed = raw.Trim();
        return string.IsNullOrEmpty(trimmed) ||
               trimmed.Equals("NA", StringComparison.OrdinalIgnoreCase) ||
               trimmed.Equals("N/A", StringComparison.OrdinalIgnoreCase) ||
               trimmed.Equals("Unknown", StringComparison.OrdinalIgnoreCase)
            ? string.Empty
            : trimmed;
    }

    private static string TranslateError(string stderr)
    {
        if (string.IsNullOrWhiteSpace(stderr))
            return "Не удалось загрузить видео. Проверьте ссылку и подключение (для YouTube включите VetrOFF Proxy).";

        var lower = stderr.ToLowerInvariant();
        if (lower.Contains("sign in") || lower.Contains("cookies") || lower.Contains("confirm your age") || lower.Contains("private video") || lower.Contains("access denied"))
            return "Требуется авторизация или видео приватное. Выберите браузер для Cookies в Настройках.";

        if (lower.Contains("ffmpeg") && lower.Contains("not found"))
            return "Требуется FFmpeg для объединения видео и звука. Установите компоненты в Настройках.";

        if (lower.Contains("unable to download webpage") || lower.Contains("timed out") || lower.Contains("connection") || lower.Contains("getaddrinfo"))
            return "Сервис недоступен напрямую. Включите VetrOFF Proxy в Настройках (для YouTube из РФ).";

        if (lower.Contains("unsupported url"))
            return "Эта ссылка не поддерживается или не содержит видео.";

        if (lower.Contains("video unavailable") || lower.Contains("404") || lower.Contains("removed"))
            return "Видео удалено или недоступно.";

        var lines = stderr.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var errorLine = lines.LastOrDefault(l => l.Contains("ERROR:", StringComparison.OrdinalIgnoreCase))
                        ?? lines.LastOrDefault()
                        ?? "Ошибка загрузки";

        return errorLine.Replace("ERROR:", string.Empty, StringComparison.OrdinalIgnoreCase).Trim();
    }

    private static void TryKillProcess(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch
        {
            // ignore
        }
    }

    private static void RunOnUi(Action action)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
            action();
        else
            dispatcher.InvokeAsync(action);
    }
}
