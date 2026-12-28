using System.Collections.Concurrent;
using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using MediaGrabber.Models;

namespace MediaGrabber.Converters;

public static class ProxiedImage
{
    private static readonly ConcurrentDictionary<string, BitmapImage> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly SemaphoreSlim Concurrency = new(6, 6);
    private static readonly HttpClient FallbackClient = new() { Timeout = TimeSpan.FromSeconds(10) };

    private static Func<VideoPlatform, HttpClient>? _sharedClientProvider;

    public static void Configure(Func<VideoPlatform, HttpClient> sharedClientProvider)
    {
        _sharedClientProvider = sharedClientProvider;
    }

    public static void ClearCache() => Cache.Clear();

    public static readonly DependencyProperty SourceUrlProperty =
        DependencyProperty.RegisterAttached(
            "SourceUrl",
            typeof(string),
            typeof(ProxiedImage),
            new PropertyMetadata(null, OnSourceUrlChanged));

    public static string? GetSourceUrl(DependencyObject obj) => (string?)obj.GetValue(SourceUrlProperty);

    public static void SetSourceUrl(DependencyObject obj, string? value) => obj.SetValue(SourceUrlProperty, value);

    private static async void OnSourceUrlChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not Image image)
            return;

        var url = e.NewValue as string;
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out _))
        {
            image.Source = null;
            return;
        }

        if (Cache.TryGetValue(url, out var cached))
        {
            image.Source = cached;
            return;
        }

        image.Source = null;

        try
        {
            var platform = DetectImagePlatform(url);
            var bitmap = await FetchAndDecodeBitmapAsync(url, platform);
            if (bitmap is null)
                return;

            if (Cache.Count > 240)
                Cache.Clear();
            Cache[url] = bitmap;

            if (string.Equals(GetSourceUrl(image), url, StringComparison.Ordinal))
                image.Source = bitmap;
        }
        catch
        {
            // Ignore failed thumbnail fetches silently
        }
    }

    private static VideoPlatform DetectImagePlatform(string url)
    {
        var lower = url.ToLowerInvariant();
        if (lower.Contains("ytimg.com") || lower.Contains("ggpht.com") || lower.Contains("googleusercontent.com") || lower.Contains("youtube.com"))
            return VideoPlatform.YouTube;
        if (lower.Contains("nnmclub") || lower.Contains("nnm-club"))
            return VideoPlatform.NnmClub;
        if (lower.Contains("rutube.ru") || lower.Contains("rtbcdn.ru"))
            return VideoPlatform.Rutube;
        if (lower.Contains("vk.com") || lower.Contains("vkvideo") || lower.Contains("userapi.com") || lower.Contains("mycdn.me"))
            return VideoPlatform.VKontakte;
        return VideoPlatform.Other;
    }

    private static async Task<BitmapImage?> FetchAndDecodeBitmapAsync(string url, VideoPlatform platform)
    {
        await Concurrency.WaitAsync();
        try
        {
            var client = _sharedClientProvider is not null
                ? _sharedClientProvider(platform)
                : FallbackClient;

            using var response = await client.GetAsync(url, HttpCompletionOption.ResponseContentRead);
            if (!response.IsSuccessStatusCode)
                return null;

            var bytes = await response.Content.ReadAsByteArrayAsync();
            if (bytes.Length < 32)
                return null;

            return await Task.Run(() => DecodeFrozenBitmap(bytes));
        }
        finally
        {
            Concurrency.Release();
        }
    }

    private static BitmapImage? DecodeFrozenBitmap(byte[] bytes)
    {
        try
        {
            using var ms = new MemoryStream(bytes);
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.DecodePixelWidth = 280;
            bitmap.StreamSource = ms;
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        catch
        {
            return null;
        }
    }
}
