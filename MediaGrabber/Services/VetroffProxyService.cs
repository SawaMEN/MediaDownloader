using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MediaGrabber.Models;

namespace MediaGrabber.Services;

internal static class VetroffNativeBridge
{
    public const string DllName = "vetroff_bridge.dll";
    public const string EmbeddedResourceName = "MediaGrabber.Native.vetroff_bridge.dll";

    private static readonly object LoadLock = new();
    private static IntPtr _nativeHandle;
    private static bool _resolverRegistered;

    public static bool EnsureNativeLoaded()
    {
        lock (LoadLock)
        {
            if (_nativeHandle != IntPtr.Zero)
                return true;

            try
            {
                if (!_resolverRegistered)
                {
                    NativeLibrary.SetDllImportResolver(typeof(VetroffNativeBridge).Assembly, ResolveNativeLibrary);
                    _resolverRegistered = true;
                }

                var path = EnsureExtractedBridgePath();
                return !string.IsNullOrWhiteSpace(path) &&
                       NativeLibrary.TryLoad(path, out _nativeHandle);
            }
            catch
            {
                return false;
            }
        }
    }

    private static IntPtr ResolveNativeLibrary(string libraryName, Assembly assembly, DllImportSearchPath? searchPath)
    {
        if (!string.Equals(libraryName, DllName, StringComparison.OrdinalIgnoreCase))
            return IntPtr.Zero;

        return EnsureNativeLoaded() ? _nativeHandle : IntPtr.Zero;
    }

    private static string? EnsureExtractedBridgePath()
    {
        try
        {
            var asm = typeof(VetroffNativeBridge).Assembly;
            using var stream = asm.GetManifestResourceStream(EmbeddedResourceName);
            if (stream is null)
                return null;

            using var ms = new MemoryStream();
            stream.CopyTo(ms);
            var bytes = ms.ToArray();
            var hash = Convert.ToHexString(SHA256.HashData(bytes))[..16].ToLowerInvariant();

            var targetDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "MediaGrabber",
                "native",
                hash);
            Directory.CreateDirectory(targetDir);

            var dllPath = Path.Combine(targetDir, DllName);
            if (!File.Exists(dllPath) || new FileInfo(dllPath).Length != bytes.Length)
            {
                var tmp = dllPath + ".tmp";
                File.WriteAllBytes(tmp, bytes);
                File.Move(tmp, dllPath, overwrite: true);
            }

            return dllPath;
        }
        catch
        {
            return null;
        }
    }

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern int VetroffStart(
        byte[] linkUtf8,
        byte[] listenAddrUtf8,
        byte[] outAddrBuf,
        int outAddrLen,
        byte[] errBuf,
        int errBufLen);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void VetroffStop();

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern int VetroffIsRunning();

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern int VetroffValidateLink(
        byte[] linkUtf8,
        byte[] errBuf,
        int errBufLen);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern int VetroffGetSnapshot(
        byte[] outBuf,
        int outBufLen);
}

public sealed class VetroffProxyService : IDisposable
{
    private readonly object _sync = new();
    private readonly ConcurrentDictionary<string, HttpClient> _sharedClients = new(StringComparer.OrdinalIgnoreCase);
    private string _activeListenAddress = string.Empty;
    private string _lastLogLine = "Встроенный модуль готов";
    private bool _nativeLoaded;

    public event Action? StateChanged;

    public bool IsEmbeddedModuleAvailable =>
        _nativeLoaded || typeof(VetroffNativeBridge).Assembly.GetManifestResourceInfo(
            VetroffNativeBridge.EmbeddedResourceName) is not null;

    public bool IsConnected
    {
        get
        {
            lock (_sync)
            {
                if (!_nativeLoaded || string.IsNullOrWhiteSpace(_activeListenAddress))
                    return false;

                try
                {
                    return VetroffNativeBridge.VetroffIsRunning() == 1;
                }
                catch
                {
                    return false;
                }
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

    public Task StartAsync(AppSettings settings, CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();

            var parsed = VetroffLinkParser.Parse(settings.VetroffLink);
            if (!parsed.IsValid)
                throw new InvalidOperationException(parsed.ErrorMessage);

            if (!_nativeLoaded)
            {
                _nativeLoaded = VetroffNativeBridge.EnsureNativeLoaded();
                if (!_nativeLoaded)
                    throw new InvalidOperationException("Встроенный модуль VetrOFF недоступен в этой сборке. Скачайте официальный Dev-билд.");
            }

            var cleanLink = VetroffLinkParser.ExtractLink(settings.VetroffLink);
            var port = Math.Clamp(settings.VetroffLocalPort, 1025, 65000);
            var listenArg = $"127.0.0.1:{port}";

            var linkBytes = ToNullTerminatedUtf8(cleanLink);
            var listenBytes = ToNullTerminatedUtf8(listenArg);
            var outAddrBuf = new byte[256];
            var errBuf = new byte[1024];

            lock (_sync)
            {
                int rc = VetroffNativeBridge.VetroffStart(
                    linkBytes,
                    listenBytes,
                    outAddrBuf,
                    outAddrBuf.Length,
                    errBuf,
                    errBuf.Length);

                if (rc != 0)
                {
                    var rawErr = ReadNullTerminatedUtf8(errBuf);
                    var friendly = TranslateVetroffError(rawErr);
                    _activeListenAddress = string.Empty;
                    _lastLogLine = friendly;
                    throw new InvalidOperationException(friendly);
                }

                _activeListenAddress = ReadNullTerminatedUtf8(outAddrBuf);
                if (string.IsNullOrWhiteSpace(_activeListenAddress))
                    _activeListenAddress = listenArg;

                _lastLogLine = $"Подключено внутри клиента (SOCKS5 {_activeListenAddress})";
            }

            StateChanged?.Invoke();
        }, ct);
    }

    public void Stop()
    {
        lock (_sync)
        {
            if (_nativeLoaded)
            {
                try
                {
                    VetroffNativeBridge.VetroffStop();
                }
                catch
                {
                    // Ignore
                }
            }

            _activeListenAddress = string.Empty;
            _lastLogLine = "Отключено";
        }

        StateChanged?.Invoke();
    }

    public int GetActiveConnectionsCount()
    {
        if (!IsConnected)
            return 0;

        try
        {
            var buf = new byte[4096];
            if (VetroffNativeBridge.VetroffGetSnapshot(buf, buf.Length) != 0)
                return 0;

            var json = ReadNullTerminatedUtf8(buf);
            if (string.IsNullOrWhiteSpace(json))
                return 0;

            using var doc = JsonDocument.Parse(json);
            int tcp = doc.RootElement.TryGetProperty("tcp_connections", out var t) && t.TryGetInt32(out var tv) ? tv : 0;
            int udp = doc.RootElement.TryGetProperty("udp_connections", out var u) && u.TryGetInt32(out var uv) ? uv : 0;
            return tcp + udp;
        }
        catch
        {
            return 0;
        }
    }

    public string? GetEffectiveProxy(VideoPlatform platform, AppSettings settings, bool useSocks5hForCli = false)
    {
        if (IsConnected)
        {
            bool shouldProxy = settings.VetroffRouteMode switch
            {
                VetroffRouteMode.OnlyYouTubeAndNnm => platform is VideoPlatform.YouTube or VideoPlatform.NnmClub,
                VetroffRouteMode.SmartRfBypass => platform is not (VideoPlatform.VKontakte or VideoPlatform.Rutube),
                VetroffRouteMode.AllTraffic => true,
                _ => platform is VideoPlatform.YouTube or VideoPlatform.NnmClub
            };

            if (!shouldProxy)
                return null;

            var scheme = useSocks5hForCli ? "socks5h" : "socks5";
            return $"{scheme}://{ActiveListenAddress}";
        }

        if (!string.IsNullOrWhiteSpace(settings.ProxyUrl))
            return settings.ProxyUrl.Trim();

        return null;
    }

    public HttpClient CreateHttpClient(VideoPlatform platform, AppSettings settings, TimeSpan? timeout = null, CookieContainer? cookies = null)
    {
        var proxyUri = GetEffectiveProxy(platform, settings, useSocks5hForCli: false);
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            AllowAutoRedirect = true,
            PooledConnectionLifetime = TimeSpan.FromMinutes(3)
        };

        if (cookies is not null)
        {
            handler.CookieContainer = cookies;
            handler.UseCookies = true;
        }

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

    /// <summary>
    /// Returns a pooled, reusable HttpClient keyed by effective proxy URI (do NOT dispose).
    /// Eliminates TCP/TLS handshake churn when loading many thumbnails in the Catalog.
    /// </summary>
    public HttpClient GetSharedHttpClient(VideoPlatform platform, AppSettings settings)
    {
        var proxyUri = GetEffectiveProxy(platform, settings, useSocks5hForCli: false) ?? "__direct__";
        return _sharedClients.GetOrAdd(proxyUri, key =>
        {
            var handler = new SocketsHttpHandler
            {
                AutomaticDecompression = DecompressionMethods.All,
                AllowAutoRedirect = true,
                PooledConnectionLifetime = TimeSpan.FromMinutes(3),
                MaxConnectionsPerServer = 8
            };

            if (key != "__direct__")
            {
                handler.Proxy = new WebProxy(key);
                handler.UseProxy = true;
            }
            else
            {
                handler.UseProxy = false;
            }

            var client = new HttpClient(handler, disposeHandler: true)
            {
                Timeout = TimeSpan.FromSeconds(12)
            };
            client.DefaultRequestHeaders.UserAgent.ParseAdd(
                "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/134.0.0.0 Safari/537.36");
            client.DefaultRequestHeaders.AcceptLanguage.ParseAdd("ru-RU,ru;q=0.9,en-US;q=0.8,en;q=0.7");
            return client;
        });
    }

    public async Task<(bool Ok, long LatencyMs, string Message)> TestConnectionAsync(AppSettings settings, CancellationToken ct = default)
    {
        if (!IsConnected)
            return (false, -1, "VetrOFF Proxy не запущен. Сначала нажмите «Подключить VPN».");

        var sw = Stopwatch.StartNew();
        try
        {
            using var client = CreateHttpClient(VideoPlatform.YouTube, settings, TimeSpan.FromSeconds(12));
            using var response = await client.GetAsync("https://www.youtube.com/generate_204", ct);
            sw.Stop();

            if (response.IsSuccessStatusCode || response.StatusCode == HttpStatusCode.NoContent)
                return (true, sw.ElapsedMilliseconds, $"YouTube доступен ({sw.ElapsedMilliseconds} мс)");

            return (false, sw.ElapsedMilliseconds, $"Ответ сервера: {(int)response.StatusCode} ({sw.ElapsedMilliseconds} мс)");
        }
        catch (Exception ex)
        {
            sw.Stop();
            return (false, -1, $"Нет ответа через прокси: {ex.Message}");
        }
    }

    private static byte[] ToNullTerminatedUtf8(string value)
    {
        var utf8 = Encoding.UTF8.GetBytes(value);
        var result = new byte[utf8.Length + 1];
        Buffer.BlockCopy(utf8, 0, result, 0, utf8.Length);
        return result;
    }

    private static string ReadNullTerminatedUtf8(byte[] buffer)
    {
        int len = Array.IndexOf(buffer, (byte)0);
        if (len < 0)
            len = buffer.Length;
        return Encoding.UTF8.GetString(buffer, 0, len).Trim();
    }

    private static string TranslateVetroffError(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return "Не удалось запустить встроенный VetrOFF Proxy.";

        var lower = raw.ToLowerInvariant();
        if (lower.Contains("reality") && (lower.Contains("unavailable") || lower.Contains("not supported") || lower.Contains("nss")))
            return "Эта ссылка использует режим REALITY (требуется сборка с Mozilla NSS). Используйте стандартную TLS-ссылку vetroff://.";

        if (lower.Contains("address already in use") || lower.Contains("bind") || lower.Contains("only one usage"))
            return "Локальный порт уже занят. Измените порт SOCKS5 в настройках VetrOFF.";

        if (lower.Contains("invalid vetroff"))
            return "Некорректная ссылка vetroff://. Проверьте, что ссылка скопирована целиком.";

        return raw;
    }

    public void Dispose()
    {
        Stop();
        foreach (var client in _sharedClients.Values)
        {
            try { client.Dispose(); } catch { /* ignore */ }
        }
        _sharedClients.Clear();
    }
}
