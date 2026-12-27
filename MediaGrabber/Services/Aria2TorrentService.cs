using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using MediaGrabber.Models;

namespace MediaGrabber.Services;

public sealed record ResolvedTorrentInfo(
    string SourceType, // "torrent_bytes" or "magnet"
    byte[]? TorrentBytes,
    string MagnetUri,
    string PageTitle,
    ParsedTorrentMetadata? Metadata);

public sealed partial class Aria2TorrentService : IDisposable
{
    private const int RpcPort = 16819;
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
    private readonly string _rpcSecret = Guid.NewGuid().ToString("N")[..16];
    private readonly HttpClient _rpcHttp = new() { Timeout = TimeSpan.FromSeconds(10) };
    private readonly SemaphoreSlim _daemonLock = new(1, 1);

    private Process? _rpcDaemon;

    [GeneratedRegex(@"magnet:\?xt=urn:btih:[^""'\s<>]+", RegexOptions.IgnoreCase)]
    private static partial Regex MagnetLinkRegex();

    [GeneratedRegex(@"<title>(.*?)</title>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex HtmlTitleRegex();

    [GeneratedRegex(@"href=""(download\.php\?id=\d+[^""]*)""", RegexOptions.IgnoreCase)]
    private static partial Regex NnmDownloadPhpRegex();

    public Aria2TorrentService(ToolManagerService toolManager, VetroffProxyService vetroffProxy)
    {
        _toolManager = toolManager;
        _vetroffProxy = vetroffProxy;
    }

    public async Task<ResolvedTorrentInfo?> InspectTorrentBeforeDownloadAsync(
        string urlOrPath,
        AppSettings settings,
        CancellationToken ct = default)
    {
        // Local .torrent file
        if (File.Exists(urlOrPath) && urlOrPath.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase))
        {
            var bytes = await File.ReadAllBytesAsync(urlOrPath, ct);
            var meta = BencodeParser.TryParseTorrent(bytes);
            return new ResolvedTorrentInfo("torrent_bytes", bytes, string.Empty, meta?.Name ?? Path.GetFileNameWithoutExtension(urlOrPath), meta);
        }

        // Magnet link (metadata requires DHT; return magnet directly)
        if (urlOrPath.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase))
            return new ResolvedTorrentInfo("magnet", null, urlOrPath, string.Empty, null);

        // Remote .torrent or NNM-Club page (resolved via VetrOFF Proxy!)
        if (urlOrPath.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            urlOrPath.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return await ResolveRemoteTorrentSourceAsync(urlOrPath, settings, ct);
        }

        return null;
    }

    public async Task ApplySpeedLimitAsync(int speedLimitMBps)
    {
        if (_rpcDaemon is null || _rpcDaemon.HasExited)
            return;

        try
        {
            var limitValue = speedLimitMBps > 0 ? $"{speedLimitMBps}M" : "0";
            await CallRpcAsync("aria2.changeGlobalOption", [new Dictionary<string, string>
            {
                ["max-overall-download-limit"] = limitValue
            }], CancellationToken.None);
        }
        catch
        {
            // Daemon not started yet
        }
    }

    public async Task PauseAsync(DownloadItem item)
    {
        if (string.IsNullOrWhiteSpace(item.Aria2Gid))
            return;

        try
        {
            await CallRpcAsync("aria2.pause", [item.Aria2Gid], CancellationToken.None);
            RunOnUi(() =>
            {
                item.Status = DownloadStatus.Paused;
                item.StatusDetail = "На паузе";
                item.Speed = string.Empty;
                item.Eta = string.Empty;
            });
        }
        catch
        {
            // Ignore if already finished
        }
    }

    public async Task ResumeAsync(DownloadItem item)
    {
        if (string.IsNullOrWhiteSpace(item.Aria2Gid))
            return;

        try
        {
            await CallRpcAsync("aria2.unpause", [item.Aria2Gid], CancellationToken.None);
            RunOnUi(() =>
            {
                item.Status = DownloadStatus.Downloading;
                item.StatusDetail = "Возобновление торрента...";
            });
        }
        catch
        {
            // Ignore
        }
    }

    public async Task DownloadTorrentAsync(
        DownloadItem item,
        AppSettings settings,
        ResolvedTorrentInfo? preResolved,
        CancellationToken ct)
    {
        await EnsureDaemonRunningAsync(settings, ct);
        Directory.CreateDirectory(item.DestinationFolder);

        RunOnUi(() =>
        {
            item.Status = DownloadStatus.FetchingInfo;
            item.StatusDetail = "Получение метаданных торрента...";
            item.ErrorMessage = string.Empty;
        });

        var resolved = preResolved ?? await InspectTorrentBeforeDownloadAsync(item.Url, settings, ct)
            ?? throw new InvalidOperationException("Не удалось распознать источник торрента.");

        if (!string.IsNullOrWhiteSpace(resolved.PageTitle) &&
            (item.Title.StartsWith("http", StringComparison.OrdinalIgnoreCase) || item.Title.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase)))
        {
            RunOnUi(() => item.Title = resolved.PageTitle);
        }

        var options = new Dictionary<string, string>
        {
            ["dir"] = item.DestinationFolder,
            ["seed-time"] = "0",
            ["bt-tracker"] = PublicTrackers,
            ["follow-torrent"] = "true",
            ["file-allocation"] = "none"
        };

        if (!string.IsNullOrWhiteSpace(item.SelectedTorrentFiles))
            options["select-file"] = item.SelectedTorrentFiles;

        if (settings.SpeedLimitMBps > 0)
            options["max-download-limit"] = $"{settings.SpeedLimitMBps}M";

        string gid;
        if (resolved.TorrentBytes is not null)
        {
            var b64 = Convert.ToBase64String(resolved.TorrentBytes);
            var addResult = await CallRpcAsync("aria2.addTorrent", [b64, Array.Empty<string>(), options], ct);
            gid = addResult.GetString() ?? throw new InvalidOperationException("aria2 не вернул GID торрента.");
        }
        else if (!string.IsNullOrWhiteSpace(resolved.MagnetUri))
        {
            var addResult = await CallRpcAsync("aria2.addUri", [new[] { resolved.MagnetUri }, options], ct);
            gid = addResult.GetString() ?? throw new InvalidOperationException("aria2 не вернул GID magnet-загрузки.");
        }
        else
        {
            throw new InvalidOperationException("Не найдена magnet-ссылка или .torrent файл.");
        }

        item.Aria2Gid = gid;

        try
        {
            while (true)
            {
                ct.ThrowIfCancellationRequested();

                var status = await CallRpcAsync("aria2.tellStatus", [gid], ct);
                var state = GetStr(status, "status");

                // When magnet metadata completes, aria2 spawns a new GID in followedBy for the actual files
                if (status.TryGetProperty("followedBy", out var followed) &&
                    followed.ValueKind == JsonValueKind.Array &&
                    followed.GetArrayLength() > 0)
                {
                    var nextGid = followed[0].GetString();
                    if (!string.IsNullOrWhiteSpace(nextGid))
                    {
                        gid = nextGid;
                        item.Aria2Gid = gid;
                        continue;
                    }
                }

                long completed = ParseLong(GetStr(status, "completedLength"));
                long total = ParseLong(GetStr(status, "totalLength"));
                long speed = ParseLong(GetStr(status, "downloadSpeed"));
                string peers = GetStr(status, "connections");
                string seeders = GetStr(status, "numSeeders");

                // Update real title from bittorrent info once metadata resolves
                if (status.TryGetProperty("bittorrent", out var bt) &&
                    bt.ValueKind == JsonValueKind.Object &&
                    bt.TryGetProperty("info", out var btInfo) &&
                    btInfo.ValueKind == JsonValueKind.Object)
                {
                    var btName = GetStr(btInfo, "name");
                    if (!string.IsNullOrWhiteSpace(btName) &&
                        (item.Title.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase) || item.Title.StartsWith("http", StringComparison.OrdinalIgnoreCase)))
                    {
                        RunOnUi(() => item.Title = btName);
                    }
                }

                if (state == "complete")
                {
                    var outPath = ExtractFirstDownloadedPath(status) ?? item.DestinationFolder;
                    RunOnUi(() =>
                    {
                        item.Progress = 100;
                        item.Status = DownloadStatus.Completed;
                        item.StatusDetail = "Торрент загружен";
                        item.SizeText = total > 0 ? TorrentFileEntry.FormatBytes(total) : item.SizeText;
                        item.Speed = string.Empty;
                        item.Eta = string.Empty;
                        item.OutputFilePath = outPath;
                    });
                    return;
                }

                if (state == "error")
                {
                    var errMsg = GetStr(status, "errorMessage");
                    if (string.IsNullOrWhiteSpace(errMsg))
                        errMsg = "Ошибка загрузки торрента";

                    RunOnUi(() =>
                    {
                        item.Status = DownloadStatus.Failed;
                        item.StatusDetail = errMsg;
                        item.ErrorMessage = errMsg;
                        item.Speed = string.Empty;
                        item.Eta = string.Empty;
                    });
                    throw new InvalidOperationException(errMsg);
                }

                if (state == "removed")
                {
                    RunOnUi(() =>
                    {
                        item.Status = DownloadStatus.Cancelled;
                        item.StatusDetail = "Загрузка отменена";
                        item.Speed = string.Empty;
                        item.Eta = string.Empty;
                    });
                    throw new OperationCanceledException();
                }

                if (state == "paused")
                {
                    RunOnUi(() =>
                    {
                        item.Status = DownloadStatus.Paused;
                        item.StatusDetail = "На паузе";
                        item.Speed = string.Empty;
                        item.Eta = string.Empty;
                    });
                }
                else
                {
                    double pct = total > 0 ? Math.Clamp(completed * 100.0 / total, 0, 100) : 0;
                    string sizeText = total > 0
                        ? $"{TorrentFileEntry.FormatBytes(completed)} / {TorrentFileEntry.FormatBytes(total)}"
                        : "Поиск метаданных (DHT)...";
                    string speedText = speed > 0 ? $"{TorrentFileEntry.FormatBytes(speed)}/с" : string.Empty;
                    string etaText = total > completed && speed > 0
                        ? $"Осталось {FormatEta((total - completed) / (double)speed)}"
                        : string.Empty;

                    RunOnUi(() =>
                    {
                        item.Status = total > 0 ? DownloadStatus.Downloading : DownloadStatus.FetchingInfo;
                        item.Progress = pct;
                        item.SizeText = sizeText;
                        item.Speed = speedText;
                        item.Eta = etaText;
                        item.StatusDetail = total > 0
                            ? $"Торрент • Пиры: {peers} • Сиды: {seeders}"
                            : $"Поиск пиров (DHT) • Пиры: {peers}";
                    });
                }

                await Task.Delay(700, ct);
            }
        }
        catch (OperationCanceledException)
        {
            try { await CallRpcAsync("aria2.forceRemove", [gid], CancellationToken.None); } catch { /* ignore */ }
            RunOnUi(() =>
            {
                item.Status = DownloadStatus.Cancelled;
                item.StatusDetail = "Загрузка торрента отменена";
                item.Speed = string.Empty;
                item.Eta = string.Empty;
            });
            throw;
        }
    }

    private async Task EnsureDaemonRunningAsync(AppSettings settings, CancellationToken ct)
    {
        await _daemonLock.WaitAsync(ct);
        try
        {
            if (_rpcDaemon is not null && !_rpcDaemon.HasExited)
                return;

            var aria2Path = _toolManager.FindAria2Path()
                ?? throw new InvalidOperationException("Не найден aria2c.exe для торрентов. Нажмите «Обновить / Установить» слева внизу.");

            var psi = new ProcessStartInfo
            {
                FileName = aria2Path,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };

            psi.ArgumentList.Add("--enable-rpc=true");
            psi.ArgumentList.Add("--rpc-listen-all=false");
            psi.ArgumentList.Add($"--rpc-listen-port={RpcPort}");
            psi.ArgumentList.Add($"--rpc-secret={_rpcSecret}");
            psi.ArgumentList.Add("--enable-dht=true");
            psi.ArgumentList.Add("--enable-peer-exchange=true");
            psi.ArgumentList.Add("--bt-enable-lpd=true");
            psi.ArgumentList.Add("--seed-time=0");
            psi.ArgumentList.Add("--file-allocation=none");
            psi.ArgumentList.Add("--max-concurrent-downloads=4");
            if (settings.SpeedLimitMBps > 0)
                psi.ArgumentList.Add($"--max-overall-download-limit={settings.SpeedLimitMBps}M");

            _rpcDaemon = Process.Start(psi)
                ?? throw new InvalidOperationException("Не удалось запустить движок aria2c.");

            // Wait for RPC server to respond
            for (int i = 0; i < 20; i++)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    await CallRpcAsync("aria2.getVersion", [], ct);
                    return;
                }
                catch
                {
                    await Task.Delay(150, ct);
                }
            }

            throw new InvalidOperationException("Движок aria2c RPC не ответил вовремя.");
        }
        finally
        {
            _daemonLock.Release();
        }
    }

    private async Task<JsonElement> CallRpcAsync(string method, object[] parameters, CancellationToken ct)
    {
        var allParams = new object[parameters.Length + 1];
        allParams[0] = $"token:{_rpcSecret}";
        Array.Copy(parameters, 0, allParams, 1, parameters.Length);

        var payload = new
        {
            jsonrpc = "2.0",
            id = "mg",
            method,
            @params = allParams
        };

        var json = JsonSerializer.Serialize(payload);
        using var content = new StringContent(json, Encoding.UTF8, "application/json");
        using var response = await _rpcHttp.PostAsync($"http://127.0.0.1:{RpcPort}/jsonrpc", content, ct);
        var respJson = await response.Content.ReadAsStringAsync(ct);

        using var doc = JsonDocument.Parse(respJson);
        if (doc.RootElement.TryGetProperty("error", out var err))
            throw new InvalidOperationException(GetStr(err, "message"));

        return doc.RootElement.GetProperty("result").Clone();
    }

    private async Task<ResolvedTorrentInfo> ResolveRemoteTorrentSourceAsync(
        string url,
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

        if (mediaType.Contains("bittorrent", StringComparison.OrdinalIgnoreCase) ||
            url.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase) ||
            (bytes.Length > 20 && bytes[0] == (byte)'d'))
        {
            var meta = BencodeParser.TryParseTorrent(bytes);
            return new ResolvedTorrentInfo("torrent_bytes", bytes, string.Empty, meta?.Name ?? string.Empty, meta);
        }

        var encoding = url.Contains("nnmclub", StringComparison.OrdinalIgnoreCase)
            ? Encoding.GetEncoding(1251)
            : Encoding.UTF8;
        var html = encoding.GetString(bytes);

        string pageTitle = string.Empty;
        var titleMatch = HtmlTitleRegex().Match(html);
        if (titleMatch.Success)
        {
            pageTitle = System.Net.WebUtility.HtmlDecode(titleMatch.Groups[1].Value)
                .Replace(":: NNM-Club", string.Empty, StringComparison.OrdinalIgnoreCase)
                .Trim();
        }

        // Try downloading .torrent via download.php first if logged in (gives instant full file list for file picker!)
        var dlMatch = NnmDownloadPhpRegex().Match(html);
        if (dlMatch.Success && !string.IsNullOrWhiteSpace(settings.NnmClubCookie))
        {
            try
            {
                var dlUrl = $"https://nnmclub.to/forum/{System.Net.WebUtility.HtmlDecode(dlMatch.Groups[1].Value).TrimStart('/')}";
                using var dlResp = await http.GetAsync(dlUrl, ct);
                if (dlResp.IsSuccessStatusCode)
                {
                    var dlBytes = await dlResp.Content.ReadAsByteArrayAsync(ct);
                    if (dlBytes.Length > 20 && dlBytes[0] == (byte)'d')
                    {
                        var meta = BencodeParser.TryParseTorrent(dlBytes);
                        return new ResolvedTorrentInfo("torrent_bytes", dlBytes, string.Empty, pageTitle, meta);
                    }
                }
            }
            catch
            {
                // Fall back to magnet link
            }
        }

        var magnetMatch = MagnetLinkRegex().Match(html);
        if (magnetMatch.Success)
        {
            var magnet = System.Net.WebUtility.HtmlDecode(magnetMatch.Value);
            return new ResolvedTorrentInfo("magnet", null, magnet, pageTitle, null);
        }

        throw new InvalidOperationException("На странице NNM-Club не найдена magnet-ссылка. Включите VetrOFF Proxy или войдите в NNM-Club в Настройках.");
    }

    private static string? ExtractFirstDownloadedPath(JsonElement status)
    {
        if (status.TryGetProperty("files", out var files) && files.ValueKind == JsonValueKind.Array)
        {
            foreach (var f in files.EnumerateArray())
            {
                var p = GetStr(f, "path");
                if (!string.IsNullOrWhiteSpace(p) && !p.StartsWith("[METADATA]", StringComparison.OrdinalIgnoreCase))
                    return p;
            }
        }
        return null;
    }

    private static string GetStr(JsonElement el, string prop)
        => el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? string.Empty : string.Empty;

    private static long ParseLong(string raw)
        => long.TryParse(raw, out var val) ? val : 0;

    private static string FormatEta(double seconds)
    {
        if (seconds < 0 || double.IsInfinity(seconds) || double.IsNaN(seconds))
            return string.Empty;
        var ts = TimeSpan.FromSeconds(Math.Min(seconds, 86400 * 7));
        return ts.TotalHours >= 1 ? ts.ToString(@"hh\:mm\:ss") : ts.ToString(@"mm\:ss");
    }

    private static void RunOnUi(Action action)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
            action();
        else
            dispatcher.InvokeAsync(action);
    }

    public void Dispose()
    {
        try
        {
            if (_rpcDaemon is not null && !_rpcDaemon.HasExited)
            {
                try { CallRpcAsync("aria2.forceShutdown", [], CancellationToken.None).Wait(800); } catch { /* ignore */ }
                if (!_rpcDaemon.HasExited)
                    _rpcDaemon.Kill(entireProcessTree: true);
            }
        }
        catch
        {
            // ignore
        }
        finally
        {
            _rpcDaemon?.Dispose();
            _rpcHttp.Dispose();
            _daemonLock.Dispose();
        }
    }
}
