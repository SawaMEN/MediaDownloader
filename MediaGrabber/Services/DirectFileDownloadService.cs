using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Windows;
using MediaGrabber.Models;

namespace MediaGrabber.Services;

public sealed class DirectFileDownloadService
{
    private readonly VetroffProxyService _vetroffProxy;

    public DirectFileDownloadService(VetroffProxyService vetroffProxy)
    {
        _vetroffProxy = vetroffProxy;
    }

    public async Task DownloadFileAsync(DownloadItem item, AppSettings settings, CancellationToken ct)
    {
        Directory.CreateDirectory(item.DestinationFolder);

        RunOnUi(() =>
        {
            item.Status = DownloadStatus.FetchingInfo;
            item.StatusDetail = "Подключение к серверу...";
            item.ErrorMessage = string.Empty;
        });

        using var http = _vetroffProxy.CreateHttpClient(item.Platform, settings, TimeSpan.FromHours(6));
        using var response = await http.GetAsync(item.Url, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();

        var fileName = ResolveFileName(response, item.Url);
        var finalPath = GetUniqueFilePath(item.DestinationFolder, fileName);
        var tempPath = finalPath + ".part";

        var totalBytes = response.Content.Headers.ContentLength;

        RunOnUi(() =>
        {
            item.Title = fileName;
            item.Status = DownloadStatus.Downloading;
            item.StatusDetail = "Скачивание файла...";
        });

        try
        {
            await using (var source = await response.Content.ReadAsStreamAsync(ct))
            await using (var destination = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true))
            {
                var buffer = new byte[81920];
                long downloaded = 0;
                int read;
                var sw = Stopwatch.StartNew();
                var lastReport = TimeSpan.Zero;
                long lastBytes = 0;

                while ((read = await source.ReadAsync(buffer, ct)) > 0)
                {
                    await destination.WriteAsync(buffer.AsMemory(0, read), ct);
                    downloaded += read;

                    var now = sw.Elapsed;
                    if ((now - lastReport).TotalMilliseconds >= 250)
                    {
                        var dt = (now - lastReport).TotalSeconds;
                        var bytesPerSec = dt > 0 ? (downloaded - lastBytes) / dt : 0;
                        lastReport = now;
                        lastBytes = downloaded;

                        var pct = totalBytes.HasValue && totalBytes.Value > 0
                            ? downloaded * 100.0 / totalBytes.Value
                            : 0;

                        var sizeText = totalBytes.HasValue
                            ? $"{FormatBytes(downloaded)} / {FormatBytes(totalBytes.Value)}"
                            : FormatBytes(downloaded);

                        var speedText = $"{FormatBytes((long)bytesPerSec)}/с";
                        var etaText = totalBytes.HasValue && bytesPerSec > 0
                            ? $"Осталось {FormatEta((totalBytes.Value - downloaded) / bytesPerSec)}"
                            : string.Empty;

                        RunOnUi(() =>
                        {
                            item.Progress = pct;
                            item.SizeText = sizeText;
                            item.Speed = speedText;
                            item.Eta = etaText;
                        });
                    }
                }
            }

            File.Move(tempPath, finalPath, overwrite: true);

            RunOnUi(() =>
            {
                item.Progress = 100;
                item.Status = DownloadStatus.Completed;
                item.StatusDetail = "Файл загружен";
                item.Speed = string.Empty;
                item.Eta = string.Empty;
                item.OutputFilePath = finalPath;
            });
        }
        catch (OperationCanceledException)
        {
            TryDelete(tempPath);
            RunOnUi(() =>
            {
                item.Status = DownloadStatus.Cancelled;
                item.StatusDetail = "Загрузка отменена";
                item.Speed = string.Empty;
                item.Eta = string.Empty;
            });
            throw;
        }
        catch (Exception ex)
        {
            TryDelete(tempPath);
            RunOnUi(() =>
            {
                item.Status = DownloadStatus.Failed;
                item.StatusDetail = ex.Message;
                item.ErrorMessage = ex.Message;
                item.Speed = string.Empty;
                item.Eta = string.Empty;
            });
            throw;
        }
    }

    private static string ResolveFileName(HttpResponseMessage response, string url)
    {
        var cdName = response.Content.Headers.ContentDisposition?.FileNameStar
                     ?? response.Content.Headers.ContentDisposition?.FileName;
        if (!string.IsNullOrWhiteSpace(cdName))
            return SanitizeFileName(cdName.Trim('"'));

        if (Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            var segment = Path.GetFileName(Uri.UnescapeDataString(uri.AbsolutePath));
            if (!string.IsNullOrWhiteSpace(segment))
                return SanitizeFileName(segment);
        }

        return $"download_{DateTime.Now:yyyyMMdd_HHmmss}.bin";
    }

    private static string SanitizeFileName(string name)
    {
        foreach (var ch in Path.GetInvalidFileNameChars())
            name = name.Replace(ch, '_');
        return string.IsNullOrWhiteSpace(name) ? "download.bin" : name;
    }

    private static string GetUniqueFilePath(string folder, string fileName)
    {
        var path = Path.Combine(folder, fileName);
        if (!File.Exists(path))
            return path;

        var baseName = Path.GetFileNameWithoutExtension(fileName);
        var ext = Path.GetExtension(fileName);
        for (int i = 1; i < 1000; i++)
        {
            var candidate = Path.Combine(folder, $"{baseName} ({i}){ext}");
            if (!File.Exists(candidate))
                return candidate;
        }
        return path;
    }

    private static string FormatBytes(long bytes) => bytes switch
    {
        >= 1L << 30 => $"{bytes / (double)(1L << 30):0.##} ГБ",
        >= 1L << 20 => $"{bytes / (double)(1L << 20):0.#} МБ",
        >= 1L << 10 => $"{bytes / (double)(1L << 10):0.#} КБ",
        _ => $"{bytes} Б"
    };

    private static string FormatEta(double seconds)
    {
        if (seconds < 0 || double.IsInfinity(seconds) || double.IsNaN(seconds))
            return string.Empty;
        var ts = TimeSpan.FromSeconds(Math.Min(seconds, 86400));
        return ts.TotalHours >= 1 ? ts.ToString(@"hh\:mm\:ss") : ts.ToString(@"mm\:ss");
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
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
