namespace MediaGrabber.Models;

public enum NavigationTab
{
    Downloader,
    History,
    Settings
}

public enum VideoPlatform
{
    Unknown,
    YouTube,
    VKontakte,
    Rutube,
    Other
}

public enum SaveFolderMode
{
    AlwaysUseDefaultFolder,
    AskEveryTime
}

public enum VideoQuality
{
    Best,
    Uhd2160p,
    FullHd1080p,
    Hd720p,
    Sd480p,
    Low360p,
    AudioOnly
}

public enum OutputFormat
{
    Mp4,
    Mkv,
    WebM,
    Mp3
}

public enum DownloadStatus
{
    Queued,
    FetchingInfo,
    Downloading,
    Merging,
    Completed,
    Failed,
    Cancelled
}

public enum BrowserCookieSource
{
    None,
    Chrome,
    Edge,
    Firefox,
    Opera,
    Brave
}

public sealed record NamedOption<T>(T Value, string Label)
{
    public override string ToString() => Label;
}
