using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;

namespace MediaGrabber.Services;

public sealed class ToolManagerService
{
    private const string YtDlpDownloadUrl = "https://github.com/yt-dlp/yt-dlp/releases/latest/download/yt-dlp.exe";
    private const string FfmpegZipUrl = "https://www.gyan.dev/ffmpeg/builds/ffmpeg-release-essentials.zip";

    private static readonly HttpClient Http = new()
    {
        Timeout = TimeSpan.FromMinutes(15)
    };

    static ToolManagerService()
    {
        Http.DefaultRequestHeaders.UserAgent.ParseAdd("MediaGrabber/1.0 (+https://github.com)");
    }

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

    public bool IsYtDlpAvailable => FindYtDlpPath() is not null;

    public bool IsFfmpegAvailable => FindFfmpegPath() is not null;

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
        IProgress<(double Percent, string Message)>? progress = null,
        CancellationToken ct = default)
    {
        Directory.CreateDirectory(ToolsDirectory);

        bool needYtDlp = forceUpdateYtDlp || !IsYtDlpAvailable;
        bool needFfmpeg = !IsFfmpegAvailable;

        if (!needYtDlp && !needFfmpeg)
        {
            progress?.Report((100, "Все компоненты уже установлены"));
            return;
        }

        if (needYtDlp)
        {
            progress?.Report((5, "Скачивание актуального yt-dlp.exe..."));
            var targetPath = Path.Combine(ToolsDirectory, "yt-dlp.exe");
            var tempPath = targetPath + ".tmp";

            await DownloadFileWithProgressAsync(
                YtDlpDownloadUrl,
                tempPath,
                p =>
                {
                    var scaled = needFfmpeg ? p * 0.25 : p;
                    progress?.Report((scaled, $"Скачивание yt-dlp.exe... {p:0}%"));
                },
                ct);

            File.Move(tempPath, targetPath, overwrite: true);
        }

        if (needFfmpeg)
        {
            var baseOffset = needYtDlp ? 25.0 : 0.0;
            var downloadShare = needYtDlp ? 60.0 : 80.0;

            progress?.Report((baseOffset, "Скачивание FFmpeg (для 1080p/4K и MP3)..."));
            var zipPath = Path.Combine(ToolsDirectory, "ffmpeg_download.zip");

            try
            {
                await DownloadFileWithProgressAsync(
                    FfmpegZipUrl,
                    zipPath,
                    p =>
                    {
                        var scaled = baseOffset + (p / 100.0 * downloadShare);
                        progress?.Report((scaled, $"Скачивание FFmpeg... {p:0}%"));
                    },
                    ct);

                progress?.Report((90, "Распаковка ffmpeg.exe и ffprobe.exe..."));
                await Task.Run(() => ExtractFfmpegBinaries(zipPath, ToolsDirectory), ct);
            }
            finally
            {
                if (File.Exists(zipPath))
                {
                    try { File.Delete(zipPath); } catch { /* ignore */ }
                }
            }
        }

        progress?.Report((100, "Компоненты готовы к работе!"));
    }

    private static void ExtractFfmpegBinaries(string zipPath, string destinationDir)
    {
        using var archive = ZipFile.OpenRead(zipPath);
        foreach (var entry in archive.Entries)
        {
            var fileName = Path.GetFileName(entry.FullName);
            if (fileName.Equals("ffmpeg.exe", StringComparison.OrdinalIgnoreCase) ||
                fileName.Equals("ffprobe.exe", StringComparison.OrdinalIgnoreCase))
            {
                var target = Path.Combine(destinationDir, fileName);
                var temp = target + ".tmp";
                entry.ExtractToFile(temp, overwrite: true);
                File.Move(temp, target, overwrite: true);
            }
        }
    }

    private static async Task DownloadFileWithProgressAsync(
        string url,
        string destinationPath,
        Action<double> onPercent,
        CancellationToken ct)
    {
        using var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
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
