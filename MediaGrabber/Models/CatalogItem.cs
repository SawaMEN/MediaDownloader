namespace MediaGrabber.Models;

public sealed class CatalogItem
{
    public string Title { get; init; } = string.Empty;
    public string Url { get; init; } = string.Empty;
    public string SecondaryUrl { get; init; } = string.Empty; // e.g., direct .torrent or magnet link
    public VideoPlatform Platform { get; init; }
    public DownloadKind Kind { get; init; } = DownloadKind.Video;
    public string AuthorOrCategory { get; init; } = string.Empty;
    public string ThumbnailUrl { get; init; } = string.Empty;
    public string DurationText { get; init; } = string.Empty;
    public string SizeText { get; init; } = string.Empty;
    public int Seeders { get; init; }
    public int Leechers { get; init; }
    public string ViewsText { get; init; } = string.Empty;

    public bool IsTorrent => Kind == DownloadKind.Torrent;

    public string BadgeText => IsTorrent
        ? (!string.IsNullOrWhiteSpace(SizeText) ? SizeText : "Торрент")
        : (!string.IsNullOrWhiteSpace(DurationText) ? DurationText : string.Empty);

    public string SeedersText => IsTorrent ? $"▲ {Seeders}" : string.Empty;
    public string LeechersText => IsTorrent ? $"▼ {Leechers}" : string.Empty;

    public string MetaLine
    {
        get
        {
            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(AuthorOrCategory))
                parts.Add(AuthorOrCategory);
            if (!string.IsNullOrWhiteSpace(ViewsText))
                parts.Add(ViewsText);
            if (!IsTorrent && !string.IsNullOrWhiteSpace(DurationText))
                parts.Add(DurationText);
            if (IsTorrent && !string.IsNullOrWhiteSpace(SizeText))
                parts.Add(SizeText);
            return string.Join("  •  ", parts);
        }
    }
}
