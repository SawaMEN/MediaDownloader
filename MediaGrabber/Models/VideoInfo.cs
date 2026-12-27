namespace MediaGrabber.Models;

public sealed record VideoFormatOption(
    VideoQuality Quality,
    int Height,
    long EstimatedBytes,
    string Label)
{
    public override string ToString() => Label;
}

public sealed class VideoInfo
{
    public string OriginalUrl { get; init; } = string.Empty;
    public string NormalizedUrl { get; init; } = string.Empty;
    public VideoPlatform Platform { get; init; }
    public string Title { get; init; } = string.Empty;
    public string Uploader { get; init; } = string.Empty;
    public string ThumbnailUrl { get; init; } = string.Empty;
    public TimeSpan? Duration { get; init; }
    public long? ViewCount { get; init; }
    public int? MaxHeight { get; init; }
    public bool IsPlaylist { get; init; }
    public int PlaylistCount { get; init; }
    public List<VideoFormatOption> AvailableFormats { get; init; } = new();

    public string DurationDisplay => Duration.HasValue
        ? Duration.Value.TotalHours >= 1
            ? Duration.Value.ToString(@"hh\:mm\:ss")
            : Duration.Value.ToString(@"mm\:ss")
        : "—";

    public string ResolutionDisplay => MaxHeight.HasValue && MaxHeight.Value > 0
        ? $"До {MaxHeight.Value}p"
        : "Авто";

    public string MetaSummary
    {
        get
        {
            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(Uploader))
                parts.Add(Uploader);
            if (Duration.HasValue)
                parts.Add(DurationDisplay);
            if (MaxHeight.HasValue && MaxHeight.Value > 0)
                parts.Add($"до {MaxHeight.Value}p");
            if (IsPlaylist && PlaylistCount > 1)
                parts.Add($"Плейлист ({PlaylistCount} видео)");
            return string.Join("  •  ", parts);
        }
    }
}
