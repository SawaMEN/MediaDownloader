using System.IO;

namespace MediaGrabber.Models;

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

    public bool AutoPasteFromClipboard { get; set; } = false;

    public bool OpenFolderAfterDownload { get; set; } = false;

    public BrowserCookieSource CookieSource { get; set; } = BrowserCookieSource.None;

    public string ProxyUrl { get; set; } = string.Empty;

    // ==================== VetrOFF Proxy (VPN) ====================
    public bool VetroffEnabled { get; set; } = false;

    public bool VetroffAutoConnect { get; set; } = true;

    public string VetroffLink { get; set; } = string.Empty;

    public int VetroffLocalPort { get; set; } = 10808;

    public VetroffRouteMode VetroffRouteMode { get; set; } = VetroffRouteMode.SmartRfBypass;

    public string CustomVetroffExePath { get; set; } = string.Empty;

    // Optional NNM-Club session cookie (if guest tracker search requires login)
    public string NnmClubCookie { get; set; } = string.Empty;
}
