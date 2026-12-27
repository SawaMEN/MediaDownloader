namespace MediaGrabber.Models;

public sealed class HistoryEntry
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Title { get; set; } = string.Empty;
    public string Url { get; set; } = string.Empty;
    public VideoPlatform Platform { get; set; }
    public string QualityLabel { get; set; } = string.Empty;
    public string FormatLabel { get; set; } = string.Empty;
    public string FilePath { get; set; } = string.Empty;
    public string FolderPath { get; set; } = string.Empty;
    public string ThumbnailUrl { get; set; } = string.Empty;
    public DateTime DownloadedAt { get; set; } = DateTime.Now;

    public string DownloadedAtText => DownloadedAt.ToString("dd.MM.yyyy HH:mm");
}
