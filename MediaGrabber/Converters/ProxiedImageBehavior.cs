using System.Collections.Concurrent;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using MediaGrabber.Models;
using MediaGrabber.Services;

namespace MediaGrabber.Converters;

public static class ProxiedImage
{
    private static readonly ConcurrentDictionary<string, BitmapImage> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly SemaphoreSlim Concurrency = new(6, 6);

    private static Func<VideoPlatform, System.Net.Http.HttpClient>? _clientFactory;

    public static void Configure(Func<VideoPlatform, System.Net.Http.HttpClient> clientFactory)
    {
        _clientFactory = clientFactory;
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
            var bytes = await FetchImageBytesAsync(url, platform);
            if (bytes is null || bytes.Length < 32)
                return;

            // Ensure the Image control still wants this exact URL (handles virtualization / quick changes)
            if (!string.Equals(GetSourceUrl(image), url, StringComparison.Ordinal))
                return;

            var bitmap = DecodeFrozenBitmap(bytes);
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

    private static async Task<byte[]?> FetchImageBytesAsync(string url, VideoPlatform platform)
    {
        await Concurrency.WaitAsync();
        try
        {
            using var client = _clientFactory is not null
                ? _clientFactory(platform)
                : new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(10) };

            using var response = await client.GetAsync(url);
            if (!response.IsSuccessStatusCode)
                return null;

            return await response.Content.ReadAsByteArrayAsync();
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
            bitmap.DecodePixelWidth = 320;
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
