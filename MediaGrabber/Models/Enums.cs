namespace MediaGrabber.Models;

public enum NavigationTab
{
    Downloader,
    Catalog,
    History,
    Settings
}

public enum VideoPlatform
{
    Unknown,
    YouTube,
    VKontakte,
    Rutube,
    NnmClub,
    Torrent,
    DirectFile,
    Other
}

public enum DownloadKind
{
    Video,
    Torrent,
    DirectFile
}

public enum CatalogSourceFilter
{
    All,
    YouTube,
    VKontakte,
    Rutube,
    NnmClub
}

public enum CatalogSortOrder
{
    Relevance,
    Seeders,
    Size,
    Date
}

public enum NnmCategoryFilter
{
    All,
    Movies,
    Series,
    Games,
    Software,
    Music,
    Books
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
    Paused,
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

public enum VetroffRouteMode
{
    OnlyYouTubeAndNnm,
    SmartRfBypass,
    AllTraffic
}

public sealed record NamedOption<T>(T Value, string Label)
{
    public override string ToString() => Label;
}
