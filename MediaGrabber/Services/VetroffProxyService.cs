using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using MediaGrabber.Models;

namespace MediaGrabber.Services;

public sealed class VetroffProxyService : IDisposable
{
    private readonly ToolManagerService _toolManager;
    private readonly string _linkFilePath;
    private readonly object _sync = new();

    private Process? _process;
    private CancellationTokenSource? _logCts;
    private string _activeListenAddress = string.Empty;
    private string _lastLogLine = string.Empty;

    public event Action? StateChanged;

    public VetroffProxyService(ToolManagerService toolManager)
    {
        _toolManager = toolManager;
        var appDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "MediaGrabber");
        Directory.CreateDirectory(appDir);
        _linkFilePath = Path.Combine(appDir, "vetroff.link");
    }

    public bool IsConnected
    {
        get
        {
            lock (_sync)
            {
                return _process is not null && !_process.HasExited && !string.IsNullOrWhiteSpace(_activeListenAddress);
            }
        }
    }

    public string ActiveListenAddress
    {
        get
        {
            lock (_sync)
            {
                return _activeListenAddress;
            }
        }
    }

    public string LastLogLine
    {
        get
        {
            lock (_sync)
            {
                return _lastLogLine;
            }
        }
    }

    public async Task StartAsync(AppSettings settings, CancellationToken ct = default)
    {
        Stop();

        var parsed = VetroffLinkParser.Parse(settings.VetroffLink);
        if (!parsed.IsValid)
            throw new InvalidOperationException(parsed.ErrorMessage);

        var exePath = _toolManager.FindVetroffPath(settings.CustomVetroffExePath)
            ?? throw new InvalidOperationException("Не найден vetroff.exe. Нажмите «Обновить / Установить» или укажите путь к vetroff.exe в настройках.");

        var cleanLink = VetroffLinkParser.ExtractLink(settings.VetroffLink);
        await File.WriteAllTextAsync(_linkFilePath, cleanLink + Environment.NewLine, new UTF8Encoding(false), ct);

        var port = Math.Clamp(settings.VetroffLocalPort, 1025, 65000);
        var listenArg = $"127.0.0.1:{port}";

        var psi = new ProcessStartInfo
        {
            FileName = exePath,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        psi.ArgumentList.Add("client");
        psi.ArgumentList.Add("--link-file");
        psi.ArgumentList.Add(_linkFilePath);
        psi.ArgumentList.Add("--listen");
        psi.ArgumentList.Add(listenArg);
        psi.ArgumentList.Add("--events-json");
        psi.ArgumentList.Add("--shutdown-on-stdin-eof");

        var process = Process.Start(psi)
            ?? throw new InvalidOperationException("Не удалось запустить процесс vetroff.exe.");

        var readyTcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var recentErrors = new List<string>();
        var logCts = new CancellationTokenSource();

        lock (_sync)
        {
            _process = process;
            _logCts = logCts;
            _activeListenAddress = string.Empty;
            _lastLogLine = "Запуск VetrOFF Proxy...";
        }

        process.EnableRaisingEvents = true;
        process.Exited += (_, _) =>
        {
            string errSummary;
            lock (recentErrors)
            {
                errSummary = recentErrors.Count > 0
                    ? string.Join(" | ", recentErrors.TakeLast(3))
                    : $"Процесс vetroff.exe завершился (код {process.ExitCode})";
            }

            lock (_sync)
            {
                _activeListenAddress = string.Empty;
                _lastLogLine = TranslateVetroffError(errSummary);
            }

            readyTcs.TrySetException(new InvalidOperationException(TranslateVetroffError(errSummary)));
            StateChanged?.Invoke();
        };

        // Read structured JSON lifecycle events from stdout
        _ = Task.Run(async () =>
        {
            try
            {
                string? line;
                while ((line = await process.StandardOutput.ReadLineAsync(logCts.Token)) is not null)
                {
                    if (string.IsNullOrWhiteSpace(line))
                        continue;

                    try
                    {
                        using var doc = JsonDocument.Parse(line);
                        var root = doc.RootElement;
                        if (root.TryGetProperty("type", out var tProp) &&
                            string.Equals(tProp.GetString(), "ready", StringComparison.OrdinalIgnoreCase))
                        {
                            var addr = root.TryGetProperty("tcp_listen", out var aProp) && aProp.ValueKind == JsonValueKind.String
                                ? aProp.GetString() ?? listenArg
                                : listenArg;

                            lock (_sync)
                            {
                                _activeListenAddress = addr;
                                _lastLogLine = $"Подключено (SOCKS5 {addr})";
                            }
                            readyTcs.TrySetResult(addr);
                            StateChanged?.Invoke();
                        }
                    }
                    catch
                    {
                        // Non-JSON informational line
                    }
                }
            }
            catch
            {
                // Process stopped
            }
        });

        // Read diagnostics from stderr
        _ = Task.Run(async () =>
        {
            try
            {
                string? line;
                while ((line = await process.StandardError.ReadLineAsync(logCts.Token)) is not null)
                {
                    if (string.IsNullOrWhiteSpace(line))
                        continue;

                    var trimmed = line.Trim();
                    lock (recentErrors)
                    {
                        recentErrors.Add(trimmed);
                        if (recentErrors.Count > 20)
                            recentErrors.RemoveAt(0);
                    }

                    lock (_sync)
                    {
                        _lastLogLine = trimmed;
                    }
                }
            }
            catch
            {
                // Process stopped
            }
        });

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(10));

        try
        {
            await readyTcs.Task.WaitAsync(timeoutCts.Token);
        }
        catch (OperationCanceledException)
        {
            Stop();
            throw new InvalidOperationException("Превышено время ожидания запуска VetrOFF Proxy (10 сек).");
        }
        catch
        {
            Stop();
            throw;
        }
    }

    public void Stop()
    {
        Process? proc;
        CancellationTokenSource? cts;

        lock (_sync)
        {
            proc = _process;
            cts = _logCts;
            _process = null;
            _logCts = null;
            _activeListenAddress = string.Empty;
            _lastLogLine = "Отключено";
        }

        cts?.Cancel();
        cts?.Dispose();

        if (proc is not null)
        {
            try
            {
                if (!proc.HasExited)
                {
                    try { proc.StandardInput.Close(); } catch { /* ignore */ }
                    if (!proc.WaitForExit(1200))
                        proc.Kill(entireProcessTree: true);
                }
            }
            catch
            {
                // Ignore cleanup errors
            }
            finally
            {
                proc.Dispose();
            }
        }

        StateChanged?.Invoke();
    }

    public string? GetEffectiveProxy(VideoPlatform platform, AppSettings settings, bool useSocks5hForCli = false)
    {
        if (IsConnected)
        {
            if (settings.VetroffRouteMode == VetroffRouteMode.SmartRfBypass &&
                platform is VideoPlatform.VKontakte or VideoPlatform.Rutube)
            {
                return null;
            }

            var scheme = useSocks5hForCli ? "socks5h" : "socks5";
            return $"{scheme}://{ActiveListenAddress}";
        }

        if (!string.IsNullOrWhiteSpace(settings.ProxyUrl))
            return settings.ProxyUrl.Trim();

        return null;
    }

    public HttpClient CreateHttpClient(VideoPlatform platform, AppSettings settings, TimeSpan? timeout = null)
    {
        var proxyUri = GetEffectiveProxy(platform, settings, useSocks5hForCli: false);
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            AllowAutoRedirect = true,
            PooledConnectionLifetime = TimeSpan.FromMinutes(3)
        };

        if (!string.IsNullOrWhiteSpace(proxyUri))
        {
            handler.Proxy = new WebProxy(proxyUri);
            handler.UseProxy = true;
        }
        else
        {
            handler.UseProxy = false;
        }

        var client = new HttpClient(handler, disposeHandler: true)
        {
            Timeout = timeout ?? TimeSpan.FromSeconds(20)
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/134.0.0.0 Safari/537.36");
        client.DefaultRequestHeaders.AcceptLanguage.ParseAdd("ru-RU,ru;q=0.9,en-US;q=0.8,en;q=0.7");
        return client;
    }

    public async Task<(bool Ok, string Message)> TestConnectionAsync(AppSettings settings, CancellationToken ct = default)
    {
        if (!IsConnected)
            return (false, "VetrOFF Proxy не запущен. Сначала нажмите «Подключить».");

        var sw = Stopwatch.StartNew();
        try
        {
            using var client = CreateHttpClient(VideoPlatform.YouTube, settings, TimeSpan.FromSeconds(12));
            using var response = await client.GetAsync("https://www.youtube.com/generate_204", ct);
            sw.Stop();

            if (response.IsSuccessStatusCode || response.StatusCode == HttpStatusCode.NoContent)
                return (true, $"YouTube доступен через VetrOFF ({sw.ElapsedMilliseconds} мс)");

            return (false, $"Ответ сервера: {(int)response.StatusCode} ({sw.ElapsedMilliseconds} мс)");
        }
        catch (Exception ex)
        {
            sw.Stop();
            return (false, $"Нет ответа через прокси: {ex.Message}");
        }
    }

    private static string TranslateVetroffError(string raw)
    {
        var lower = raw.ToLowerInvariant();
        if (lower.Contains("reality") && (lower.Contains("unavailable") || lower.Contains("not supported") || lower.Contains("nss")))
            return "Эта ссылка использует режим REALITY (требуется сборка vetroff.exe с Mozilla NSS). Укажите путь к NSS-сборке или используйте обычную TLS-ссылку.";

        if (lower.Contains("address already in use") || lower.Contains("bind"))
            return "Локальный порт уже занят. Измените порт SOCKS5 в настройках VetrOFF.";

        if (lower.Contains("invalid vetroff"))
            return "Некорректная ссылка vetroff://. Проверьте, что ссылка скопирована целиком.";

        return raw;
    }

    public void Dispose() => Stop();
}
