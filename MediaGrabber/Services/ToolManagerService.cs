using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using MediaGrabber.Models;

namespace MediaGrabber.Services;

public sealed class ToolManagerService
{
    private const string YtDlpDownloadUrl = "https://github.com/yt-dlp/yt-dlp/releases/latest/download/yt-dlp.exe";
    private const string FfmpegZipUrl = "https://www.gyan.dev/ffmpeg/builds/ffmpeg-release-essentials.zip";
    private const string Aria2ZipUrl = "https://github.com/aria2/aria2/releases/download/release-1.37.0/aria2-1.37.0-win-64bit-build1.zip";

    public string ToolsDirectory { get; }

    public ToolManagerService()
    {
        ToolsDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "MediaGrabber",
            "bin");
        Directory.CreateDirectory(ToolsDirectory);
    }

    public string? FindYtDlpPath() => FindExecutable("yt-dlp.exe");
    public string? FindFfmpegPath() => FindExecutable("ffmpeg.exe");
    public string? FindAria2Path() => FindExecutable("aria2c.exe");

    public bool IsYtDlpAvailable => FindYtDlpPath() is not null;
    public bool IsFfmpegAvailable => FindFfmpegPath() is not null;
    public bool IsAria2Available => FindAria2Path() is not null;

    public async Task<string?> GetYtDlpVersionAsync(CancellationToken ct = default)
    {
        var path = FindYtDlpPath();
        if (path is null)
            return null;

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = path,
                Arguments = "--version",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };

            using var process = Process.Start(psi);
            if (process is null)
                return null;

            var output = await process.StandardOutput.ReadToEndAsync(ct);
            await process.WaitForExitAsync(ct);
            return process.ExitCode == 0 ? output.Trim() : null;
        }
        catch
        {
            return null;
        }
    }

    public async Task InstallOrUpdateToolsAsync(
        bool forceUpdateYtDlp,
        VetroffProxyService? vetroffProxy = null,
        AppSettings? settings = null,
        IProgress<(double Percent, string Message)>? progress = null,
        CancellationToken ct = default)
    {
        Directory.CreateDirectory(ToolsDirectory);

        bool needYtDlp = forceUpdateYtDlp || !IsYtDlpAvailable;
        bool needFfmpeg = !IsFfmpegAvailable;
        bool needAria2 = !IsAria2Available;

        if (!needYtDlp && !needFfmpeg && !needAria2)
        {
            progress?.Report((100, "Все компоненты уже установлены"));
            return;
        }

        // Use VetrOFF Proxy if connected (useful when GitHub/gyan.dev is throttled), otherwise direct
        using var http = vetroffProxy is not null && settings is not null && vetroffProxy.IsConnected
            ? vetroffProxy.CreateHttpClient(VideoPlatform.YouTube, settings, TimeSpan.FromMinutes(15))
            : CreateDirectHttpClient();

        var steps = new List<Func<double, double, Task>>();

        if (needYtDlp)
        {
            steps.Add(async (startPct, share) =>
            {
                progress?.Report((startPct, "Скачивание yt-dlp.exe..."));
                var target = Path.Combine(ToolsDirectory, "yt-dlp.exe");
                var temp = target + ".tmp";
                await DownloadFileWithProgressAsync(http, YtDlpDownloadUrl, temp,
                    p => progress?.Report((startPct + p / 100.0 * share, $"Скачивание yt-dlp.exe... {p:0}%")), ct);
                File.Move(temp, target, overwrite: true);
            });
        }

        if (needAria2)
        {
            steps.Add(async (startPct, share) =>
            {
                progress?.Report((startPct, "Скачивание aria2c (движок торрентов)..."));
                var zipPath = Path.Combine(ToolsDirectory, "aria2_download.zip");
                try
                {
                    await DownloadFileWithProgressAsync(http, Aria2ZipUrl, zipPath,
                        p => progress?.Report((startPct + p / 100.0 * share * 0.85, $"Скачивание aria2c... {p:0}%")), ct);
                    progress?.Report((startPct + share * 0.9, "Распаковка aria2c.exe..."));
                    await Task.Run(() => ExtractMatchingBinaries(zipPath, ToolsDirectory, "aria2c.exe"), ct);
                }
                finally
                {
                    TryDelete(zipPath);
                }
            });
        }

        if (needFfmpeg)
        {
            steps.Add(async (startPct, share) =>
            {
                progress?.Report((startPct, "Скачивание FFmpeg (для 1080p/4K и MP3)..."));
                var zipPath = Path.Combine(ToolsDirectory, "ffmpeg_download.zip");
                try
                {
                    await DownloadFileWithProgressAsync(http, FfmpegZipUrl, zipPath,
                        p => progress?.Report((startPct + p / 100.0 * share * 0.85, $"Скачивание FFmpeg... {p:0}%")), ct);
                    progress?.Report((startPct + share * 0.9, "Распаковка ffmpeg.exe и ffprobe.exe..."));
                    await Task.Run(() => ExtractMatchingBinaries(zipPath, ToolsDirectory, "ffmpeg.exe", "ffprobe.exe"), ct);
                }
                finally
                {
                    TryDelete(zipPath);
                }
            });
        }

        double stepShare = 100.0 / steps.Count;
        for (int i = 0; i < steps.Count; i++)
        {
            await steps[i](i * stepShare, stepShare);
        }

        progress?.Report((100, "Все компоненты готовы к работе!"));
    }

    private static HttpClient CreateDirectHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(15) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("MediaGrabber/1.2 (+https://github.com/SawaMEN/MediaDownloader)");
        return client;
    }

    private static void ExtractMatchingBinaries(string zipPath, string destinationDir, params string[] names)
    {
        var set = new HashSet<string>(names, StringComparer.OrdinalIgnoreCase);
        using var archive = ZipFile.OpenRead(zipPath);
        foreach (var entry in archive.Entries)
        {
            var fileName = Path.GetFileName(entry.FullName);
            if (set.Contains(fileName))
            {
                var target = Path.Combine(destinationDir, fileName);
                var temp = target + ".tmp";
                entry.ExtractToFile(temp, overwrite: true);
                File.Move(temp, target, overwrite: true);
            }
        }
    }

    private static async Task DownloadFileWithProgressAsync(
        HttpClient http,
        string url,
        string destinationPath,
        Action<double> onPercent,
        CancellationToken ct)
    {
        using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();

        var totalBytes = response.Content.Headers.ContentLength;
        await using var contentStream = await response.Content.ReadAsStreamAsync(ct);
        await using var fileStream = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true);

        var buffer = new byte[81920];
        long totalRead = 0;
        int read;
        var lastReported = -1;

        while ((read = await contentStream.ReadAsync(buffer, ct)) > 0)
        {
            await fileStream.WriteAsync(buffer.AsMemory(0, read), ct);
            totalRead += read;

            if (totalBytes.HasValue && totalBytes.Value > 0)
            {
                var percent = (int)Math.Clamp(totalRead * 100.0 / totalBytes.Value, 0, 100);
                if (percent != lastReported)
                {
                    lastReported = percent;
                    onPercent(percent);
                }
            }
        }

        onPercent(100);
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

    private string? FindExecutable(string executableName)
    {
        var candidates = new[]
        {
            Path.Combine(AppContext.BaseDirectory, executableName),
            Path.Combine(AppContext.BaseDirectory, "bin", executableName),
            Path.Combine(ToolsDirectory, executableName)
        };

        foreach (var path in candidates)
        {
            if (File.Exists(path))
                return path;
        }

        var pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrWhiteSpace(pathEnv))
        {
            foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                try
                {
                    var candidate = Path.Combine(dir.Trim(), executableName);
                    if (File.Exists(candidate))
                        return candidate;
                }
                catch
                {
                    // Skip malformed PATH entries
                }
            }
        }

        return null;
    }
}
