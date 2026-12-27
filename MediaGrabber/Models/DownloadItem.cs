using MediaGrabber.ViewModels;

namespace MediaGrabber.Models;

public sealed class DownloadItem : ObservableObject
{
    private string _title = "Подготовка загрузки...";
    private string _uploader = string.Empty;
    private string _thumbnailUrl = string.Empty;
    private DownloadStatus _status = DownloadStatus.Queued;
    private double _progress;
    private string _speed = string.Empty;
    private string _eta = string.Empty;
    private string _sizeText = string.Empty;
    private string _statusDetail = "В очереди";
    private string _outputFilePath = string.Empty;
    private string _errorMessage = string.Empty;

    public Guid Id { get; init; } = Guid.NewGuid();
    public string Url { get; init; } = string.Empty;
    public VideoPlatform Platform { get; init; }
    public DownloadKind Kind { get; init; } = DownloadKind.Video;
    public VideoQuality Quality { get; init; }
    public OutputFormat Format { get; init; }
    public string DestinationFolder { get; init; } = string.Empty;
    public bool DownloadPlaylist { get; init; }
    public DateTime CreatedAt { get; init; } = DateTime.Now;

    public CancellationTokenSource? CancellationTokenSource { get; set; }

    public string QualityBadge => Kind switch
    {
        DownloadKind.Torrent => "Торрент",
        DownloadKind.DirectFile => "Файл",
        _ => Quality switch
        {
            VideoQuality.Best => "Макс.",
            VideoQuality.Uhd2160p => "4K",
            VideoQuality.FullHd1080p => "1080p",
            VideoQuality.Hd720p => "720p",
            VideoQuality.Sd480p => "480p",
            VideoQuality.Low360p => "360p",
            VideoQuality.AudioOnly => "Аудио",
            _ => "Авто"
        }
    };

    public string FormatBadge => Kind switch
    {
        DownloadKind.Torrent => "P2P",
        DownloadKind.DirectFile => "HTTP",
        _ => Format.ToString().ToUpperInvariant()
    };

    public string Title
    {
        get => _title;
        set => SetProperty(ref _title, value);
    }

    public string Uploader
    {
        get => _uploader;
        set => SetProperty(ref _uploader, value);
    }

    public string ThumbnailUrl
    {
        get => _thumbnailUrl;
        set => SetProperty(ref _thumbnailUrl, value);
    }

    public DownloadStatus Status
    {
        get => _status;
        set
        {
            if (SetProperty(ref _status, value))
            {
                OnPropertyChanged(nameof(IsActive));
                OnPropertyChanged(nameof(IsCompleted));
                OnPropertyChanged(nameof(CanRetry));
                OnPropertyChanged(nameof(IsIndeterminate));
            }
        }
    }

    public double Progress
    {
        get => _progress;
        set
        {
            if (SetProperty(ref _progress, Math.Clamp(value, 0, 100)))
                OnPropertyChanged(nameof(ProgressText));
        }
    }

    public string ProgressText => $"{Progress:0.#}%";

    public string Speed
    {
        get => _speed;
        set => SetProperty(ref _speed, value);
    }

    public string Eta
    {
        get => _eta;
        set => SetProperty(ref _eta, value);
    }

    public string SizeText
    {
        get => _sizeText;
        set => SetProperty(ref _sizeText, value);
    }

    public string StatusDetail
    {
        get => _statusDetail;
        set => SetProperty(ref _statusDetail, value);
    }

    public string OutputFilePath
    {
        get => _outputFilePath;
        set => SetProperty(ref _outputFilePath, value);
    }

    public string ErrorMessage
    {
        get => _errorMessage;
        set => SetProperty(ref _errorMessage, value);
    }

    public bool IsActive => Status is DownloadStatus.Queued
        or DownloadStatus.FetchingInfo
        or DownloadStatus.Downloading
        or DownloadStatus.Merging;

    public bool IsCompleted => Status == DownloadStatus.Completed;

    public bool CanRetry => Status is DownloadStatus.Failed or DownloadStatus.Cancelled;

    public bool IsIndeterminate => Status is DownloadStatus.FetchingInfo or DownloadStatus.Merging;
}
