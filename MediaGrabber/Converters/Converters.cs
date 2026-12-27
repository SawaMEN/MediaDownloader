using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MediaGrabber.Models;

namespace MediaGrabber.Converters;

public sealed class BoolToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is true ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is Visibility.Visible;
}

public sealed class InverseBoolToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is true ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is not Visibility.Visible;
}

public sealed class NullOrEmptyToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value switch
        {
            null => Visibility.Collapsed,
            string s => string.IsNullOrWhiteSpace(s) ? Visibility.Collapsed : Visibility.Visible,
            _ => Visibility.Visible
        };

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

public sealed class EmptyToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is string s && !string.IsNullOrWhiteSpace(s) ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

public sealed class CountToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is int count && count > 0 ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

public sealed class ZeroCountToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is int count && count == 0 ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

public sealed class EnumToBoolConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is not null && parameter is not null && value.ToString() == parameter.ToString();

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is true && parameter is not null ? Enum.Parse(targetType, parameter.ToString()!) : Binding.DoNothing;
}

public sealed class EnumToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is not null && parameter is not null && value.ToString() == parameter.ToString()
            ? Visibility.Visible
            : Visibility.Collapsed;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

public sealed class PlatformToBrushConverter : IValueConverter
{
    private static readonly SolidColorBrush YouTubeBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xFF, 0x1E, 0x42)));
    private static readonly SolidColorBrush VkBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x00, 0x77, 0xFF)));
    private static readonly SolidColorBrush RutubeBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x00, 0xA1, 0xE7)));
    private static readonly SolidColorBrush NnmClubBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x10, 0xB9, 0x81)));
    private static readonly SolidColorBrush TorrentBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x05, 0x96, 0x69)));
    private static readonly SolidColorBrush DirectBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xF5, 0x9E, 0x0B)));
    private static readonly SolidColorBrush OtherBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x8B, 0x5C, 0xF6)));
    private static readonly SolidColorBrush UnknownBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x47, 0x55, 0x69)));

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is VideoPlatform p ? p switch
        {
            VideoPlatform.YouTube => YouTubeBrush,
            VideoPlatform.VKontakte => VkBrush,
            VideoPlatform.Rutube => RutubeBrush,
            VideoPlatform.NnmClub => NnmClubBrush,
            VideoPlatform.Torrent => TorrentBrush,
            VideoPlatform.DirectFile => DirectBrush,
            VideoPlatform.Other => OtherBrush,
            _ => UnknownBrush
        } : UnknownBrush;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();

    private static SolidColorBrush Freeze(SolidColorBrush brush)
    {
        brush.Freeze();
        return brush;
    }
}

public sealed class PlatformToNameConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is VideoPlatform p ? p switch
        {
            VideoPlatform.YouTube => "YouTube",
            VideoPlatform.VKontakte => "ВКонтакте",
            VideoPlatform.Rutube => "Rutube",
            VideoPlatform.NnmClub => "NNM-Club",
            VideoPlatform.Torrent => "Торрент",
            VideoPlatform.DirectFile => "Файл",
            VideoPlatform.Other => "Видео",
            _ => "Ссылка"
        } : string.Empty;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

public sealed class StatusToBrushConverter : IValueConverter
{
    private static readonly SolidColorBrush QueuedBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x94, 0xA3, 0xB8)));
    private static readonly SolidColorBrush ActiveBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x63, 0x66, 0xF1)));
    private static readonly SolidColorBrush MergingBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x38, 0xBD, 0xF8)));
    private static readonly SolidColorBrush SuccessBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x10, 0xB9, 0x81)));
    private static readonly SolidColorBrush DangerBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xEF, 0x44, 0x44)));
    private static readonly SolidColorBrush WarningBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xF5, 0x9E, 0x0B)));

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is DownloadStatus s ? s switch
        {
            DownloadStatus.Queued => QueuedBrush,
            DownloadStatus.FetchingInfo => ActiveBrush,
            DownloadStatus.Downloading => ActiveBrush,
            DownloadStatus.Paused => WarningBrush,
            DownloadStatus.Merging => MergingBrush,
            DownloadStatus.Completed => SuccessBrush,
            DownloadStatus.Failed => DangerBrush,
            DownloadStatus.Cancelled => WarningBrush,
            _ => QueuedBrush
        } : QueuedBrush;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();

    private static SolidColorBrush Freeze(SolidColorBrush brush)
    {
        brush.Freeze();
        return brush;
    }
}

public sealed class StatusToTextConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is DownloadStatus s ? s switch
        {
            DownloadStatus.Queued => "В очереди",
            DownloadStatus.FetchingInfo => "Анализ...",
            DownloadStatus.Downloading => "Загрузка",
            DownloadStatus.Paused => "На паузе",
            DownloadStatus.Merging => "Сборка файла...",
            DownloadStatus.Completed => "Готово",
            DownloadStatus.Failed => "Ошибка",
            DownloadStatus.Cancelled => "Отменено",
            _ => string.Empty
        } : string.Empty;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

public sealed class BoolToStatusBrushConverter : IValueConverter
{
    private static readonly SolidColorBrush OkBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x10, 0xB9, 0x81)));
    private static readonly SolidColorBrush MissingBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xF5, 0x9E, 0x0B)));

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is true ? OkBrush : MissingBrush;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();

    private static SolidColorBrush Freeze(SolidColorBrush brush)
    {
        brush.Freeze();
        return brush;
    }
}

public sealed class UrlToImageSourceConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not string url || string.IsNullOrWhiteSpace(url))
            return null;

        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return null;

        try
        {
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.UriSource = uri;
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.DecodePixelWidth = 320;
            bitmap.EndInit();
            return bitmap;
        }
        catch
        {
            return null;
        }
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
