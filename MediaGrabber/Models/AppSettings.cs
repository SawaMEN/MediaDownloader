using System.IO;
using MediaGrabber.ViewModels;

namespace MediaGrabber.Models;

public sealed class VetroffServerProfile : ObservableObject
{
    private string _name = string.Empty;
    private string _link = string.Empty;
    private string _serverHost = string.Empty;
    private string _transport = string.Empty;
    private string _pingText = "—";

    public Guid Id { get; set; } = Guid.NewGuid();

    public string Name
    {
        get => _name;
        set => SetProperty(ref _name, value);
    }

    public string Link
    {
        get => _link;
        set => SetProperty(ref _link, value);
    }

    public string ServerHost
    {
        get => _serverHost;
        set => SetProperty(ref _serverHost, value);
    }

    public string Transport
    {
        get => _transport;
        set => SetProperty(ref _transport, value);
    }

    public string PingText
    {
        get => _pingText;
        set => SetProperty(ref _pingText, value);
    }

    public override string ToString() => string.IsNullOrWhiteSpace(Name) ? ServerHost : $"{Name} ({ServerHost})";
}

public sealed class AppSettings
{
    public SaveFolderMode SaveFolderMode { get; set; } = SaveFolderMode.AlwaysUseDefaultFolder;

    public string DefaultDownloadFolder { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
        "MediaGrabber");

    public string LastUsedFolder { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
        "MediaGrabber");

    public VideoQuality DefaultQuality { get; set; } = VideoQuality.FullHd1080p;

    public OutputFormat DefaultFormat { get; set; } = OutputFormat.Mp4;

    public string FilenameTemplate { get; set; } = "%(title)s.%(ext)s";

    public int MaxConcurrentDownloads { get; set; } = 2;

    // 0 = unlimited; otherwise MB/s
    public int SpeedLimitMBps { get; set; } = 0;

    public bool AutoPasteFromClipboard { get; set; } = false;

    public bool OpenFolderAfterDownload { get; set; } = false;

    public bool MinimizeToTrayOnClose { get; set; } = true;

    public bool ShowTorrentFilePicker { get; set; } = true;

    public bool DownloadSubtitles { get; set; } = false;

    public bool EmbedThumbnail { get; set; } = true;

    public BrowserCookieSource CookieSource { get; set; } = BrowserCookieSource.None;

    public string ProxyUrl { get; set; } = string.Empty;

    // ==================== VetrOFF Proxy (Embedded VPN) ====================
    public bool VetroffEnabled { get; set; } = false;

    public bool VetroffAutoConnect { get; set; } = true;

    public string VetroffLink { get; set; } = string.Empty;

    public List<VetroffServerProfile> VetroffProfiles { get; set; } = new();

    public Guid? SelectedVetroffProfileId { get; set; }

    public int VetroffLocalPort { get; set; } = 10808;

    public VetroffRouteMode VetroffRouteMode { get; set; } = VetroffRouteMode.OnlyYouTubeAndNnm;

    // ==================== NNM-Club Auth ====================
    public string NnmClubCookie { get; set; } = string.Empty;

    public string NnmClubUsername { get; set; } = string.Empty;
}
