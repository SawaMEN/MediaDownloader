using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using MediaGrabber.Models;

namespace MediaGrabber.Services;

public sealed partial class Aria2TorrentService
{
    private const string PublicTrackers =
        "udp://tracker.opentrackr.org:1337/announce," +
        "udp://open.stealth.si:80/announce," +
        "udp://tracker.torrent.eu.org:451/announce," +
        "udp://tracker.openbittorrent.com:6969/announce," +
        "udp://exodus.desync.com:6969/announce," +
        "http://bt.nnm-club.info:2710/announce," +
        "http://bt02.nnm-club.info:2710/announce";

    private readonly ToolManagerService _toolManager;
    private readonly VetroffProxyService _vetroffProxy;

    [GeneratedRegex(@"\[#\w+\s+([0-9.]+\w*)/([0-9.]+\w*)\((\d+)%\)\s+CN:(\d+)(?:\s+SD:(\d+))?\s+DL:([0-9.]+\w*)(?:.*?ETA:([^\]]+))?\]", RegexOptions.IgnoreCase)]
    private static partial Regex AriaProgressRegex();

    [GeneratedRegex(@"Download complete:\s*(.+)$", RegexOptions.IgnoreCase)]
    private static partial Regex DownloadCompleteRegex();

    [GeneratedRegex(@"magnet:\?xt=urn:btih:[^""'\s<>]+", RegexOptions.IgnoreCase)]
    private static partial Regex MagnetLinkRegex();

    [GeneratedRegex(@"<title>(.*?)</title>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex HtmlTitleRegex();

    public Aria2TorrentService(ToolManagerService toolManager, VetroffProxyService vetroffProxy)
    {
        _toolManager = toolManager;
        _vetroffProxy = vetroffProxy;
    }

    public async Task DownloadTorrentAsync(
        DownloadItem item,
        AppSettings settings,
        CancellationToken ct)
    {
        var aria2Path = _toolManager.FindAria2Path()
            ?? throw new InvalidOperationException("Не найден aria2c.exe для загрузки торрентов. Нажмите «Обновить / Установить» слева внизу.");

        Directory.CreateDirectory(item.DestinationFolder);

        string targetInput = item.Url;
        string? tempTorrentFile = null;

        try
        {
            // If this is an NNM-Club topic page or remote .torrent URL, resolve via VetrOFF Proxy first
            if (targetInput.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                targetInput.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                RunOnUi(() =>
                {
                    item.Status = DownloadStatus.FetchingInfo;
                    item.StatusDetail = "Получение magnet / .torrent через прокси...";
                });

                var resolved = await ResolveRemoteTorrentSourceAsync(targetInput, item, settings, ct);
                targetInput = resolved.Target;
                tempTorrentFile = resolved.TempFilePath;
            }

            RunOnUi(() =>
            {
                item.Status = DownloadStatus.FetchingInfo;
                item.StatusDetail = "Поиск пиров и метаданных (DHT)...";
                item.ErrorMessage = string.Empty;
            });

            var psi = new ProcessStartInfo
            {
                FileName = aria2Path,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };

            psi.ArgumentList.Add($"--dir={item.DestinationFolder}");
            psi.ArgumentList.Add("--seed-time=0");
            psi.ArgumentList.Add("--enable-dht=true");
            psi.ArgumentList.Add("--enable-peer-exchange=true");
            psi.ArgumentList.Add("--bt-enable-lpd=true");
            psi.ArgumentList.Add("--follow-torrent=true");
            psi.ArgumentList.Add("--file-allocation=none");
            psi.ArgumentList.Add("--summary-interval=1");
            psi.ArgumentList.Add("--show-console-readout=true");
            psi.ArgumentList.Add("--console-log-level=notice");
            psi.ArgumentList.Add("--bt-stop-timeout=180");
            psi.ArgumentList.Add($"--bt-tracker={PublicTrackers}");
            psi.ArgumentList.Add(targetInput);

            using var process = Process.Start(psi)
                ?? throw new InvalidOperationException("Не удалось запустить aria2c.exe.");

            using var reg = ct.Register(() => TryKillProcess(process));

            var errorLines = new List<string>();
            var completedPaths = new List<string>();

            var stdoutTask = Task.Run(async () =>
            {
                string? line;
                while ((line = await process.StandardOutput.ReadLineAsync(ct)) is not null)
                {
                    ParseAriaLine(line, item, completedPaths);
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
                    item.Status = DownloadStatus.Cancelled;
                    item.StatusDetail = "Загрузка торрента отменена";
                    item.Speed = string.Empty;
                    item.Eta = string.Empty;
                });
                throw;
            }

            if (process.ExitCode != 0)
            {
                string err;
                lock (errorLines)
                {
                    err = errorLines.LastOrDefault() ?? $"aria2c завершился с кодом {process.ExitCode}";
                }

                RunOnUi(() =>
                {
                    item.Status = DownloadStatus.Failed;
                    item.StatusDetail = err;
                    item.ErrorMessage = err;
                    item.Speed = string.Empty;
                    item.Eta = string.Empty;
                });
                throw new InvalidOperationException(err);
            }

            var finalPath = completedPaths.LastOrDefault(p => !p.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase))
                            ?? item.DestinationFolder;

            RunOnUi(() =>
            {
                item.Progress = 100;
                item.Status = DownloadStatus.Completed;
                item.StatusDetail = "Торрент загружен";
                item.Speed = string.Empty;
                item.Eta = string.Empty;
                item.OutputFilePath = finalPath;
            });
        }
        finally
        {
            if (!string.IsNullOrWhiteSpace(tempTorrentFile) && File.Exists(tempTorrentFile))
            {
                try { File.Delete(tempTorrentFile); } catch { /* ignore */ }
            }
        }
    }

    private async Task<(string Target, string? TempFilePath)> ResolveRemoteTorrentSourceAsync(
        string url,
        DownloadItem item,
        AppSettings settings,
        CancellationToken ct)
    {
        using var http = _vetroffProxy.CreateHttpClient(VideoPlatform.NnmClub, settings, TimeSpan.FromSeconds(25));
        if (!string.IsNullOrWhiteSpace(settings.NnmClubCookie))
            http.DefaultRequestHeaders.TryAddWithoutValidation("Cookie", settings.NnmClubCookie.Trim());

        using var response = await http.GetAsync(url, ct);
        response.EnsureSuccessStatusCode();

        var mediaType = response.Content.Headers.ContentType?.MediaType ?? string.Empty;
        var bytes = await response.Content.ReadAsByteArrayAsync(ct);

        // Direct .torrent binary response (bencoded starts with 'd')
        if (mediaType.Contains("bittorrent", StringComparison.OrdinalIgnoreCase) ||
            url.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase) ||
            (bytes.Length > 20 && bytes[0] == (byte)'d'))
        {
            var tempFile = Path.Combine(Path.GetTempPath(), $"mg_{Guid.NewGuid():N}.torrent");
            await File.WriteAllBytesAsync(tempFile, bytes, ct);
            return (tempFile, tempFile);
        }

        // Otherwise HTML page (e.g. nnmclub.to/forum/viewtopic.php?t=...)
        var charset = response.Content.Headers.ContentType?.CharSet;
        var encoding = !string.IsNullOrWhiteSpace(charset) && charset.Contains("1251", StringComparison.OrdinalIgnoreCase)
            ? Encoding.GetEncoding(1251)
            : url.Contains("nnmclub", StringComparison.OrdinalIgnoreCase)
                ? Encoding.GetEncoding(1251)
                : Encoding.UTF8;

        var html = encoding.GetString(bytes);

        var titleMatch = HtmlTitleRegex().Match(html);
        if (titleMatch.Success)
        {
            var pageTitle = System.Net.WebUtility.HtmlDecode(titleMatch.Groups[1].Value)
                .Replace(":: NNM-Club", string.Empty, StringComparison.OrdinalIgnoreCase)
                .Trim();
            if (!string.IsNullOrWhiteSpace(pageTitle) && item.Title.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                RunOnUi(() => item.Title = pageTitle);
        }

        var magnetMatch = MagnetLinkRegex().Match(html);
        if (magnetMatch.Success)
        {
            var magnet = System.Net.WebUtility.HtmlDecode(magnetMatch.Value);
            return (magnet, null);
        }

        throw new InvalidOperationException("На странице NNM-Club не найдена magnet-ссылка. Проверьте VetrOFF Proxy или укажите Cookie в Настройках.");
    }

    private static void ParseAriaLine(string line, DownloadItem item, List<string> completedPaths)
    {
        if (string.IsNullOrWhiteSpace(line))
            return;

        var completeMatch = DownloadCompleteRegex().Match(line);
        if (completeMatch.Success)
        {
            var path = completeMatch.Groups[1].Value.Trim();
            if (!string.IsNullOrWhiteSpace(path))
            {
                completedPaths.Add(path);
                if (!path.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase))
                {
                    var name = Path.GetFileName(path);
                    if (!string.IsNullOrWhiteSpace(name) && item.Title.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase))
                        RunOnUi(() => item.Title = name);
                }
            }
            return;
        }

        var m = AriaProgressRegex().Match(line);
        if (m.Success)
        {
            var downloaded = m.Groups[1].Value;
            var total = m.Groups[2].Value;
            var pctStr = m.Groups[3].Value;
            var connections = m.Groups[4].Value;
            var seeds = m.Groups[5].Success ? m.Groups[5].Value : "0";
            var speed = m.Groups[6].Value;
            var eta = m.Groups[7].Success ? m.Groups[7].Value.Trim() : string.Empty;

            double.TryParse(pctStr, NumberStyles.Float, CultureInfo.InvariantCulture, out var pct);

            RunOnUi(() =>
            {
                item.Status = DownloadStatus.Downloading;
                item.Progress = pct;
                item.SizeText = $"{downloaded} / {total}";
                item.Speed = $"{speed}/s";
                item.Eta = string.IsNullOrEmpty(eta) ? string.Empty : $"Осталось {eta}";
                item.StatusDetail = $"Торрент • Пиры: {connections} • Сиды: {seeds}";
            });
        }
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
