using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using MediaGrabber.Models;

namespace MediaGrabber.Services;

public sealed record AppUpdateInfo(
    bool IsUpdateAvailable,
    string CurrentVersion,
    string LatestTitle,
    string DownloadUrl,
    string ReleasePageUrl);

public sealed partial class AppUpdaterService
{
    private const string DevReleaseApiUrl = "https://api.github.com/repos/SawaMEN/MediaDownloader/releases/tags/dev";
    private const string DevReleasePageUrl = "https://github.com/SawaMEN/MediaDownloader/releases/tag/dev";

    private readonly VetroffProxyService _vetroffProxy;

    [GeneratedRegex(@"#(\d+)")]
    private static partial Regex BuildNumberRegex();

    public AppUpdaterService(VetroffProxyService vetroffProxy)
    {
        _vetroffProxy = vetroffProxy;
    }

    public static Version CurrentVersion => Assembly.GetExecutingAssembly().GetName().Version ?? new Version(1, 0, 0);

    public async Task<AppUpdateInfo> CheckForUpdateAsync(AppSettings settings, CancellationToken ct = default)
    {
        var current = CurrentVersion;
        var currentStr = $"{current.Major}.{current.Minor}.{current.Build}";

        using var http = _vetroffProxy.CreateHttpClient(VideoPlatform.Other, settings, TimeSpan.FromSeconds(15));
        http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");

        using var response = await http.GetAsync(DevReleaseApiUrl, ct);
        response.EnsureSuccessStatusCode();

        var json = await response.Content.ReadAsStringAsync(ct);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        var title = root.TryGetProperty("name", out var nProp) ? nProp.GetString() ?? "Dev Build" : "Dev Build";
        var htmlUrl = root.TryGetProperty("html_url", out var uProp) ? uProp.GetString() ?? DevReleasePageUrl : DevReleasePageUrl;

        string downloadUrl = string.Empty;
        if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
        {
            foreach (var asset in assets.EnumerateArray())
            {
                var name = asset.TryGetProperty("name", out var an) ? an.GetString() : null;
                if (string.Equals(name, "MediaGrabber.exe", StringComparison.OrdinalIgnoreCase) &&
                    asset.TryGetProperty("browser_download_url", out var dl))
                {
                    downloadUrl = dl.GetString() ?? string.Empty;
                    break;
                }
            }
        }

        int remoteBuild = 0;
        var m = BuildNumberRegex().Match(title);
        if (m.Success)
            int.TryParse(m.Groups[1].Value, out remoteBuild);

        // Published CI builds use Version 0.x.<run_number>
        bool hasUpdate = !string.IsNullOrWhiteSpace(downloadUrl) &&
                         (current.Major == 0 ? remoteBuild > current.Build : remoteBuild > 0);

        return new AppUpdateInfo(hasUpdate, currentStr, title, downloadUrl, htmlUrl);
    }

    public async Task DownloadAndApplyUpdateAsync(
        string downloadUrl,
        AppSettings settings,
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        var currentExe = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(currentExe) || !currentExe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Автообновление доступно только для собранного MediaGrabber.exe.");

        var tempDir = Path.Combine(Path.GetTempPath(), "MediaGrabberUpdate");
        Directory.CreateDirectory(tempDir);
        var newExePath = Path.Combine(tempDir, "MediaGrabber.new.exe");

        using var http = _vetroffProxy.CreateHttpClient(VideoPlatform.Other, settings, TimeSpan.FromMinutes(10));
        using var response = await http.GetAsync(downloadUrl, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();

        var totalBytes = response.Content.Headers.ContentLength;
        await using (var src = await response.Content.ReadAsStreamAsync(ct))
        await using (var dst = new FileStream(newExePath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true))
        {
            var buf = new byte[81920];
            long readTotal = 0;
            int read;
            while ((read = await src.ReadAsync(buf, ct)) > 0)
            {
                await dst.WriteAsync(buf.AsMemory(0, read), ct);
                readTotal += read;
                if (totalBytes.HasValue && totalBytes.Value > 0)
                    progress?.Report(Math.Clamp(readTotal * 100.0 / totalBytes.Value, 0, 100));
            }
        }

        progress?.Report(100);

        var scriptPath = Path.Combine(tempDir, "apply_update.cmd");
        var pid = Environment.ProcessId;
        var script = $"""
            @echo off
            :waitloop
            tasklist /FI "PID eq {pid}" 2>NUL | find /I "{pid}" >NUL
            if not errorlevel 1 (
                timeout /t 1 /nobreak >NUL
                goto waitloop
            )
            copy /Y "{newExePath}" "{currentExe}" >NUL
            start "" "{currentExe}"
            del /Q "{newExePath}" >NUL 2>&1
            del /Q "%~f0" >NUL 2>&1
            """;

        await File.WriteAllTextAsync(scriptPath, script, ct);

        Process.Start(new ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = $"/C \"{scriptPath}\"",
            UseShellExecute = false,
            CreateNoWindow = true
        });
    }
}
