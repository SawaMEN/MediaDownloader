using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using MediaGrabber.Models;
using MediaGrabber.Services;
using Microsoft.Win32;

namespace MediaGrabber.ViewModels;

public sealed class MainViewModel : ObservableObject
{
    private readonly SettingsService _settingsService;
    private readonly ToolManagerService _toolManager;
    private readonly YtDlpService _ytDlpService;
    private readonly AppSettings _settings;

    private CancellationTokenSource? _analyzeCts;
    private CancellationTokenSource? _toastCts;
    private string _lastAutoPastedClipboard = string.Empty;

    private NavigationTab _activeTab = NavigationTab.Downloader;
    private string _urlInput = string.Empty;
    private VideoPlatform _detectedPlatform = VideoPlatform.Unknown;
    private string _parsedHint = string.Empty;
    private bool _isUrlValid;
    private bool _looksLikePlaylist;
    private bool _downloadEntirePlaylist;

    private VideoInfo? _previewInfo;
    private bool _isAnalyzing;
    private string _analyzeError = string.Empty;

    private VideoQuality _selectedQuality;
    private OutputFormat _selectedFormat;

    private bool _isYtDlpInstalled;
    private bool _isFfmpegInstalled;
    private string _ytDlpVersion = "Не установлен";
    private bool _isInstallingTools;
    private double _toolsInstallProgress;
    private string _toolsInstallStatus = string.Empty;

    private string _historySearchQuery = string.Empty;
    private string _toastMessage = string.Empty;
    private bool _isToastVisible;
    private bool _isToastError;

    public MainViewModel()
    {
        _settingsService = new SettingsService();
        _toolManager = new ToolManagerService();
        _ytDlpService = new YtDlpService(_toolManager);
        _settings = _settingsService.LoadSettings();

        _selectedQuality = _settings.DefaultQuality;
        _selectedFormat = _settings.DefaultFormat;

        Downloads = new ObservableCollection<DownloadItem>();
        Downloads.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(DownloadsCount));
            OnPropertyChanged(nameof(ActiveDownloadsCount));
        };

        History = new ObservableCollection<HistoryEntry>(_settingsService.LoadHistory());
        History.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HistoryCount));

        FilteredHistory = CollectionViewSource.GetDefaultView(History);
        FilteredHistory.Filter = FilterHistoryEntry;

        QualityOptions =
        [
            new(VideoQuality.Best, "Максимальное доступное"),
            new(VideoQuality.Uhd2160p, "4K Ultra HD (2160p)"),
            new(VideoQuality.FullHd1080p, "Full HD (1080p)"),
            new(VideoQuality.Hd720p, "HD (720p)"),
            new(VideoQuality.Sd480p, "SD (480p)"),
            new(VideoQuality.Low360p, "Компактное (360p)"),
            new(VideoQuality.AudioOnly, "Только аудио (MP3)")
        ];

        FormatOptions =
        [
            new(OutputFormat.Mp4, "MP4 (универсальный)"),
            new(OutputFormat.Mkv, "MKV (без потерь)"),
            new(OutputFormat.WebM, "WebM"),
            new(OutputFormat.Mp3, "MP3 (аудио)")
        ];

        CookieOptions =
        [
            new(BrowserCookieSource.None, "Не использовать"),
            new(BrowserCookieSource.Chrome, "Google Chrome"),
            new(BrowserCookieSource.Edge, "Microsoft Edge"),
            new(BrowserCookieSource.Firefox, "Mozilla Firefox"),
            new(BrowserCookieSource.Opera, "Opera"),
            new(BrowserCookieSource.Brave, "Brave")
        ];

        FilenameTemplateOptions =
        [
            new("%(title)s.%(ext)s", "Название видео.mp4"),
            new("%(uploader)s - %(title)s.%(ext)s", "Автор - Название видео.mp4"),
            new("%(title)s [%(height)sp].%(ext)s", "Название видео [1080p].mp4"),
            new("%(upload_date)s - %(title)s.%(ext)s", "Дата - Название видео.mp4")
        ];

        ConcurrentOptions = [1, 2, 3, 4];

        // Commands
        PasteUrlCommand = new RelayCommand(PasteFromClipboard);
        ClearUrlCommand = new RelayCommand(ClearUrlInput);
        AnalyzeUrlCommand = new AsyncRelayCommand(AnalyzeCurrentUrlAsync, () => IsUrlValid && !IsAnalyzing);
        StartDownloadCommand = new AsyncRelayCommand(StartDownloadAsync, () => IsUrlValid);

        CancelDownloadCommand = new RelayCommand(p => { if (p is DownloadItem item) CancelDownload(item); });
        RetryDownloadCommand = new RelayCommand(p => { if (p is DownloadItem item) RetryDownload(item); });
        RemoveDownloadCommand = new RelayCommand(p => { if (p is DownloadItem item) RemoveDownload(item); });
        ClearFinishedDownloadsCommand = new RelayCommand(ClearFinishedDownloads);

        OpenFileCommand = new RelayCommand(p => { if (p is string path) OpenFile(path); });
        OpenInExplorerCommand = new RelayCommand(p => { if (p is string path) OpenInExplorer(path); });
        OpenDownloadFolderCommand = new RelayCommand(p =>
        {
            if (p is DownloadItem item)
            {
                if (!string.IsNullOrWhiteSpace(item.OutputFilePath) && File.Exists(item.OutputFilePath))
                    OpenInExplorer(item.OutputFilePath);
                else
                    OpenFolder(item.DestinationFolder);
            }
        });

        DownloadAgainCommand = new RelayCommand(p =>
        {
            if (p is HistoryEntry entry)
            {
                ActiveTab = NavigationTab.Downloader;
                UrlInput = entry.Url;
                _ = AnalyzeCurrentUrlAsync();
            }
        });

        DeleteHistoryEntryCommand = new RelayCommand(p =>
        {
            if (p is HistoryEntry entry)
            {
                History.Remove(entry);
                _settingsService.SaveHistory(History);
            }
        });

        ClearHistoryCommand = new RelayCommand(() =>
        {
            History.Clear();
            _settingsService.SaveHistory(History);
            ShowToast("История загрузок очищена");
        });

        BrowseDefaultFolderCommand = new RelayCommand(BrowseDefaultFolder);
        OpenDefaultFolderCommand = new RelayCommand(() => OpenFolder(DefaultDownloadFolder));
        OpenToolsFolderCommand = new RelayCommand(() => OpenFolder(_toolManager.ToolsDirectory));
        GoToSettingsCommand = new RelayCommand(() => ActiveTab = NavigationTab.Settings);

        InstallOrUpdateToolsCommand = new AsyncRelayCommand(
            () => InstallOrUpdateToolsAsync(forceUpdateYtDlp: true),
            () => !IsInstallingTools);

        RefreshToolStatus();
    }

    // ==================== Collections & Options ====================
    public ObservableCollection<DownloadItem> Downloads { get; }
    public ObservableCollection<HistoryEntry> History { get; }
    public ICollectionView FilteredHistory { get; }

    public List<NamedOption<VideoQuality>> QualityOptions { get; }
    public List<NamedOption<OutputFormat>> FormatOptions { get; }
    public List<NamedOption<BrowserCookieSource>> CookieOptions { get; }
    public List<NamedOption<string>> FilenameTemplateOptions { get; }
    public List<int> ConcurrentOptions { get; }

    public int DownloadsCount => Downloads.Count;
    public int ActiveDownloadsCount => Downloads.Count(d => d.IsActive);
    public int HistoryCount => History.Count;

    // ==================== Navigation ====================
    public NavigationTab ActiveTab
    {
        get => _activeTab;
        set => SetProperty(ref _activeTab, value);
    }

    // ==================== URL & Preview ====================
    public string UrlInput
    {
        get => _urlInput;
        set
        {
            if (SetProperty(ref _urlInput, value))
            {
                OnUrlInputChanged();
                RelayCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public VideoPlatform DetectedPlatform
    {
        get => _detectedPlatform;
        private set => SetProperty(ref _detectedPlatform, value);
    }

    public string ParsedHint
    {
        get => _parsedHint;
        private set => SetProperty(ref _parsedHint, value);
    }

    public bool IsUrlValid
    {
        get => _isUrlValid;
        private set => SetProperty(ref _isUrlValid, value);
    }

    public bool LooksLikePlaylist
    {
        get => _looksLikePlaylist;
        private set => SetProperty(ref _looksLikePlaylist, value);
    }

    public bool DownloadEntirePlaylist
    {
        get => _downloadEntirePlaylist;
        set => SetProperty(ref _downloadEntirePlaylist, value);
    }

    public VideoInfo? PreviewInfo
    {
        get => _previewInfo;
        private set => SetProperty(ref _previewInfo, value);
    }

    public bool IsAnalyzing
    {
        get => _isAnalyzing;
        private set
        {
            if (SetProperty(ref _isAnalyzing, value))
                RelayCommand.RaiseCanExecuteChanged();
        }
    }

    public string AnalyzeError
    {
        get => _analyzeError;
        private set => SetProperty(ref _analyzeError, value);
    }

    public VideoQuality SelectedQuality
    {
        get => _selectedQuality;
        set
        {
            if (SetProperty(ref _selectedQuality, value))
            {
                if (value == VideoQuality.AudioOnly && _selectedFormat != OutputFormat.Mp3)
                {
                    _selectedFormat = OutputFormat.Mp3;
                    OnPropertyChanged(nameof(SelectedFormat));
                }
                else if (value != VideoQuality.AudioOnly && _selectedFormat == OutputFormat.Mp3)
                {
                    _selectedFormat = OutputFormat.Mp4;
                    OnPropertyChanged(nameof(SelectedFormat));
                }
            }
        }
    }

    public OutputFormat SelectedFormat
    {
        get => _selectedFormat;
        set
        {
            if (SetProperty(ref _selectedFormat, value))
            {
                if (value == OutputFormat.Mp3 && _selectedQuality != VideoQuality.AudioOnly)
                {
                    _selectedQuality = VideoQuality.AudioOnly;
                    OnPropertyChanged(nameof(SelectedQuality));
                }
                else if (value != OutputFormat.Mp3 && _selectedQuality == VideoQuality.AudioOnly)
                {
                    _selectedQuality = VideoQuality.FullHd1080p;
                    OnPropertyChanged(nameof(SelectedQuality));
                }
            }
        }
    }

    // ==================== Settings Properties ====================
    public SaveFolderMode SaveFolderMode
    {
        get => _settings.SaveFolderMode;
        set
        {
            if (_settings.SaveFolderMode != value)
            {
                _settings.SaveFolderMode = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsDefaultFolderMode));
                OnPropertyChanged(nameof(SaveModeSummary));
                _settingsService.SaveSettings(_settings);
            }
        }
    }

    public bool IsDefaultFolderMode => SaveFolderMode == SaveFolderMode.AlwaysUseDefaultFolder;

    public string DefaultDownloadFolder
    {
        get => _settings.DefaultDownloadFolder;
        set
        {
            if (_settings.DefaultDownloadFolder != value)
            {
                _settings.DefaultDownloadFolder = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(SaveModeSummary));
                _settingsService.SaveSettings(_settings);
            }
        }
    }

    public string SaveModeSummary => SaveFolderMode == SaveFolderMode.AskEveryTime
        ? "Спрашивать папку каждый раз"
        : $"Папка: {DefaultDownloadFolder}";

    public VideoQuality DefaultQuality
    {
        get => _settings.DefaultQuality;
        set
        {
            if (_settings.DefaultQuality != value)
            {
                _settings.DefaultQuality = value;
                SelectedQuality = value;
                OnPropertyChanged();
                _settingsService.SaveSettings(_settings);
            }
        }
    }

    public OutputFormat DefaultFormat
    {
        get => _settings.DefaultFormat;
        set
        {
            if (_settings.DefaultFormat != value)
            {
                _settings.DefaultFormat = value;
                SelectedFormat = value;
                OnPropertyChanged();
                _settingsService.SaveSettings(_settings);
            }
        }
    }

    public string FilenameTemplate
    {
        get => _settings.FilenameTemplate;
        set
        {
            if (_settings.FilenameTemplate != value)
            {
                _settings.FilenameTemplate = value;
                OnPropertyChanged();
                _settingsService.SaveSettings(_settings);
            }
        }
    }

    public int MaxConcurrentDownloads
    {
        get => _settings.MaxConcurrentDownloads;
        set
        {
            var clamped = Math.Clamp(value, 1, 4);
            if (_settings.MaxConcurrentDownloads != clamped)
            {
                _settings.MaxConcurrentDownloads = clamped;
                OnPropertyChanged();
                _settingsService.SaveSettings(_settings);
                ProcessDownloadQueue();
            }
        }
    }

    public bool AutoPasteFromClipboard
    {
        get => _settings.AutoPasteFromClipboard;
        set
        {
            if (_settings.AutoPasteFromClipboard != value)
            {
                _settings.AutoPasteFromClipboard = value;
                OnPropertyChanged();
                _settingsService.SaveSettings(_settings);
            }
        }
    }

    public bool OpenFolderAfterDownload
    {
        get => _settings.OpenFolderAfterDownload;
        set
        {
            if (_settings.OpenFolderAfterDownload != value)
            {
                _settings.OpenFolderAfterDownload = value;
                OnPropertyChanged();
                _settingsService.SaveSettings(_settings);
            }
        }
    }

    public BrowserCookieSource CookieSource
    {
        get => _settings.CookieSource;
        set
        {
            if (_settings.CookieSource != value)
            {
                _settings.CookieSource = value;
                OnPropertyChanged();
                _settingsService.SaveSettings(_settings);
            }
        }
    }

    public string ProxyUrl
    {
        get => _settings.ProxyUrl;
        set
        {
            if (_settings.ProxyUrl != value)
            {
                _settings.ProxyUrl = value;
                OnPropertyChanged();
                _settingsService.SaveSettings(_settings);
            }
        }
    }

    // ==================== Engine / Tools Status ====================
    public bool IsYtDlpInstalled
    {
        get => _isYtDlpInstalled;
        private set
        {
            if (SetProperty(ref _isYtDlpInstalled, value))
            {
                OnPropertyChanged(nameof(AreToolsReady));
                OnPropertyChanged(nameof(EngineStatusLabel));
            }
        }
    }

    public bool IsFfmpegInstalled
    {
        get => _isFfmpegInstalled;
        private set
        {
            if (SetProperty(ref _isFfmpegInstalled, value))
            {
                OnPropertyChanged(nameof(AreToolsReady));
                OnPropertyChanged(nameof(EngineStatusLabel));
            }
        }
    }

    public bool AreToolsReady => IsYtDlpInstalled && IsFfmpegInstalled;

    public string EngineStatusLabel => AreToolsReady
        ? "Движок готов"
        : IsYtDlpInstalled
            ? "Нет FFmpeg (нажмите)"
            : "Установить движок";

    public string YtDlpVersion
    {
        get => _ytDlpVersion;
        private set => SetProperty(ref _ytDlpVersion, value);
    }

    public string ToolsDirectory => _toolManager.ToolsDirectory;

    public bool IsInstallingTools
    {
        get => _isInstallingTools;
        private set
        {
            if (SetProperty(ref _isInstallingTools, value))
                RelayCommand.RaiseCanExecuteChanged();
        }
    }

    public double ToolsInstallProgress
    {
        get => _toolsInstallProgress;
        private set => SetProperty(ref _toolsInstallProgress, value);
    }

    public string ToolsInstallStatus
    {
        get => _toolsInstallStatus;
        private set => SetProperty(ref _toolsInstallStatus, value);
    }

    // ==================== History Search & Toast ====================
    public string HistorySearchQuery
    {
        get => _historySearchQuery;
        set
        {
            if (SetProperty(ref _historySearchQuery, value))
                FilteredHistory.Refresh();
        }
    }

    public string ToastMessage
    {
        get => _toastMessage;
        private set => SetProperty(ref _toastMessage, value);
    }

    public bool IsToastVisible
    {
        get => _isToastVisible;
        private set => SetProperty(ref _isToastVisible, value);
    }

    public bool IsToastError
    {
        get => _isToastError;
        private set => SetProperty(ref _isToastError, value);
    }

    // ==================== Commands ====================
    public ICommand PasteUrlCommand { get; }
    public ICommand ClearUrlCommand { get; }
    public ICommand AnalyzeUrlCommand { get; }
    public ICommand StartDownloadCommand { get; }
    public ICommand CancelDownloadCommand { get; }
    public ICommand RetryDownloadCommand { get; }
    public ICommand RemoveDownloadCommand { get; }
    public ICommand ClearFinishedDownloadsCommand { get; }
    public ICommand OpenFileCommand { get; }
    public ICommand OpenInExplorerCommand { get; }
    public ICommand OpenDownloadFolderCommand { get; }
    public ICommand DownloadAgainCommand { get; }
    public ICommand DeleteHistoryEntryCommand { get; }
    public ICommand ClearHistoryCommand { get; }
    public ICommand BrowseDefaultFolderCommand { get; }
    public ICommand OpenDefaultFolderCommand { get; }
    public ICommand OpenToolsFolderCommand { get; }
    public ICommand GoToSettingsCommand { get; }
    public ICommand InstallOrUpdateToolsCommand { get; }

    // ==================== Public Lifecycle Methods ====================
    public async Task InitializeAsync()
    {
        RefreshToolStatus();
        if (IsYtDlpInstalled)
        {
            var version = await _toolManager.GetYtDlpVersionAsync();
            if (!string.IsNullOrWhiteSpace(version))
                YtDlpVersion = version;
        }
    }

    public void TryAutoPasteFromClipboard()
    {
        if (!AutoPasteFromClipboard || ActiveTab != NavigationTab.Downloader)
            return;

        if (!string.IsNullOrWhiteSpace(UrlInput))
            return;

        try
        {
            if (!Clipboard.ContainsText())
                return;

            var text = Clipboard.GetText().Trim();
            if (string.IsNullOrWhiteSpace(text) || text == _lastAutoPastedClipboard)
                return;

            if (UrlParserService.ContainsSupportedUrl(text))
            {
                _lastAutoPastedClipboard = text;
                UrlInput = text;
                ShowToast("Ссылка подставлена из буфера обмена");
                if (IsYtDlpInstalled)
                    _ = AnalyzeCurrentUrlAsync();
            }
        }
        catch
        {
            // Clipboard may be locked by another application
        }
    }

    public void HandleDroppedText(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return;

        ActiveTab = NavigationTab.Downloader;
        UrlInput = text.Trim();
        if (IsUrlValid && IsYtDlpInstalled)
            _ = AnalyzeCurrentUrlAsync();
    }

    public void Shutdown()
    {
        _analyzeCts?.Cancel();
        foreach (var item in Downloads.Where(d => d.IsActive))
        {
            item.CancellationTokenSource?.Cancel();
        }
        _settingsService.SaveSettings(_settings);
        _settingsService.SaveHistory(History);
    }

    // ==================== Internal Logic ====================
    private void OnUrlInputChanged()
    {
        var parsed = UrlParserService.Parse(UrlInput);
        IsUrlValid = parsed.IsValid;
        DetectedPlatform = parsed.Platform;
        ParsedHint = parsed.HintText;
        LooksLikePlaylist = parsed.LooksLikePlaylist;
        if (!parsed.LooksLikePlaylist)
            DownloadEntirePlaylist = false;

        AnalyzeError = string.Empty;
        if (PreviewInfo is not null && PreviewInfo.NormalizedUrl != parsed.NormalizedUrl)
            PreviewInfo = null;
    }

    private void PasteFromClipboard()
    {
        try
        {
            if (Clipboard.ContainsText())
            {
                var text = Clipboard.GetText().Trim();
                if (!string.IsNullOrWhiteSpace(text))
                {
                    UrlInput = text;
                    if (IsUrlValid && IsYtDlpInstalled)
                        _ = AnalyzeCurrentUrlAsync();
                }
            }
        }
        catch
        {
            ShowToast("Не удалось прочитать буфер обмена", isError: true);
        }
    }

    private void ClearUrlInput()
    {
        _analyzeCts?.Cancel();
        UrlInput = string.Empty;
        PreviewInfo = null;
        AnalyzeError = string.Empty;
        IsAnalyzing = false;
    }

    private async Task AnalyzeCurrentUrlAsync()
    {
        var parsed = UrlParserService.Parse(UrlInput);
        if (!parsed.IsValid)
            return;

        if (!IsYtDlpInstalled)
        {
            ShowToast("Сначала установите движок yt-dlp (кнопка слева внизу)", isError: true);
            return;
        }

        _analyzeCts?.Cancel();
        _analyzeCts = new CancellationTokenSource();
        var ct = _analyzeCts.Token;

        IsAnalyzing = true;
        AnalyzeError = string.Empty;

        try
        {
            var info = await _ytDlpService.FetchVideoInfoAsync(parsed, _settings, ct);
            if (!ct.IsCancellationRequested)
                PreviewInfo = info;
        }
        catch (OperationCanceledException)
        {
            // Superseded by newer analysis request
        }
        catch (Exception ex)
        {
            if (!ct.IsCancellationRequested)
                AnalyzeError = ex.Message;
        }
        finally
        {
            if (!ct.IsCancellationRequested)
                IsAnalyzing = false;
        }
    }

    private async Task StartDownloadAsync()
    {
        var parsed = UrlParserService.Parse(UrlInput);
        if (!parsed.IsValid)
        {
            ShowToast("Вставьте корректную ссылку на видео", isError: true);
            return;
        }

        if (!IsYtDlpInstalled)
        {
            var answer = MessageBox.Show(
                "Для скачивания видео требуется установить движок yt-dlp и FFmpeg (~50 МБ).\nУстановить автоматически прямо сейчас?",
                "Установка компонентов",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);

            if (answer == MessageBoxResult.Yes)
            {
                await InstallOrUpdateToolsAsync(forceUpdateYtDlp: false);
                if (!IsYtDlpInstalled)
                    return;
            }
            else
            {
                return;
            }
        }

        string? destinationFolder;
        if (SaveFolderMode == SaveFolderMode.AskEveryTime)
        {
            destinationFolder = PickFolder("Куда сохранить видео?", _settings.LastUsedFolder);
            if (string.IsNullOrWhiteSpace(destinationFolder))
                return;

            _settings.LastUsedFolder = destinationFolder;
            _settingsService.SaveSettings(_settings);
        }
        else
        {
            destinationFolder = DefaultDownloadFolder;
            if (string.IsNullOrWhiteSpace(destinationFolder))
            {
                destinationFolder = PickFolder("Выберите постоянную папку для загрузок", Environment.GetFolderPath(Environment.SpecialFolder.MyVideos));
                if (string.IsNullOrWhiteSpace(destinationFolder))
                    return;

                DefaultDownloadFolder = destinationFolder;
            }
        }

        var matchingPreview = PreviewInfo is not null && PreviewInfo.NormalizedUrl == parsed.NormalizedUrl
            ? PreviewInfo
            : null;

        var item = new DownloadItem
        {
            Url = parsed.NormalizedUrl,
            Platform = parsed.Platform,
            Quality = SelectedQuality,
            Format = SelectedFormat,
            DestinationFolder = destinationFolder,
            DownloadPlaylist = DownloadEntirePlaylist,
            Title = matchingPreview?.Title ?? parsed.NormalizedUrl,
            Uploader = matchingPreview?.Uploader ?? parsed.HintText,
            ThumbnailUrl = matchingPreview?.ThumbnailUrl ?? string.Empty,
            Status = DownloadStatus.Queued,
            StatusDetail = "Ожидание очереди..."
        };

        Downloads.Insert(0, item);
        ClearUrlInput();
        ShowToast("Видео добавлено в очередь загрузок");
        ProcessDownloadQueue();
    }

    private void ProcessDownloadQueue()
    {
        var runningCount = Downloads.Count(d =>
            d.Status is DownloadStatus.FetchingInfo or DownloadStatus.Downloading or DownloadStatus.Merging);

        var availableSlots = MaxConcurrentDownloads - runningCount;
        if (availableSlots <= 0)
            return;

        // Start oldest queued items first
        var nextItems = Downloads
            .Where(d => d.Status == DownloadStatus.Queued)
            .Reverse()
            .Take(availableSlots)
            .ToList();

        foreach (var item in nextItems)
        {
            _ = RunDownloadItemAsync(item);
        }
    }

    private async Task RunDownloadItemAsync(DownloadItem item)
    {
        item.CancellationTokenSource?.Dispose();
        item.CancellationTokenSource = new CancellationTokenSource();
        var ct = item.CancellationTokenSource.Token;

        item.Status = DownloadStatus.FetchingInfo;
        OnPropertyChanged(nameof(ActiveDownloadsCount));

        try
        {
            await _ytDlpService.DownloadAsync(item, _settings, ct);

            var entry = new HistoryEntry
            {
                Title = item.Title,
                Url = item.Url,
                Platform = item.Platform,
                QualityLabel = item.QualityBadge,
                FormatLabel = item.FormatBadge,
                FilePath = item.OutputFilePath,
                FolderPath = item.DestinationFolder,
                ThumbnailUrl = item.ThumbnailUrl,
                DownloadedAt = DateTime.Now
            };

            History.Insert(0, entry);
            _settingsService.SaveHistory(History);

            ShowToast($"Готово: {Truncate(item.Title, 46)}");

            if (OpenFolderAfterDownload)
            {
                if (!string.IsNullOrWhiteSpace(item.OutputFilePath) && File.Exists(item.OutputFilePath))
                    OpenInExplorer(item.OutputFilePath);
                else
                    OpenFolder(item.DestinationFolder);
            }
        }
        catch (OperationCanceledException)
        {
            ShowToast("Загрузка отменена");
        }
        catch (Exception ex)
        {
            ShowToast(Truncate(ex.Message, 80), isError: true);
        }
        finally
        {
            OnPropertyChanged(nameof(ActiveDownloadsCount));
            ProcessDownloadQueue();
        }
    }

    private void CancelDownload(DownloadItem item)
    {
        if (item.Status == DownloadStatus.Queued)
        {
            item.Status = DownloadStatus.Cancelled;
            item.StatusDetail = "Отменено";
            OnPropertyChanged(nameof(ActiveDownloadsCount));
            return;
        }

        item.CancellationTokenSource?.Cancel();
    }

    private void RetryDownload(DownloadItem item)
    {
        item.Progress = 0;
        item.Speed = string.Empty;
        item.Eta = string.Empty;
        item.SizeText = string.Empty;
        item.ErrorMessage = string.Empty;
        item.Status = DownloadStatus.Queued;
        item.StatusDetail = "Повторная попытка...";
        OnPropertyChanged(nameof(ActiveDownloadsCount));
        ProcessDownloadQueue();
    }

    private void RemoveDownload(DownloadItem item)
    {
        if (item.IsActive)
            item.CancellationTokenSource?.Cancel();

        Downloads.Remove(item);
    }

    private void ClearFinishedDownloads()
    {
        var finished = Downloads.Where(d => !d.IsActive).ToList();
        foreach (var item in finished)
            Downloads.Remove(item);
    }

    private void BrowseDefaultFolder()
    {
        var selected = PickFolder("Выберите постоянную папку для загрузок", DefaultDownloadFolder);
        if (!string.IsNullOrWhiteSpace(selected))
        {
            DefaultDownloadFolder = selected;
            ShowToast("Постоянная папка обновлена");
        }
    }

    private static string? PickFolder(string title, string? initialDirectory)
    {
        var dialog = new OpenFolderDialog
        {
            Title = title,
            Multiselect = false
        };

        if (!string.IsNullOrWhiteSpace(initialDirectory) && Directory.Exists(initialDirectory))
            dialog.InitialDirectory = initialDirectory;

        return dialog.ShowDialog() == true ? dialog.FolderName : null;
    }

    private async Task InstallOrUpdateToolsAsync(bool forceUpdateYtDlp)
    {
        if (IsInstallingTools)
            return;

        IsInstallingTools = true;
        ToolsInstallProgress = 0;
        ToolsInstallStatus = "Подготовка к установке...";

        var progress = new Progress<(double Percent, string Message)>(p =>
        {
            ToolsInstallProgress = p.Percent;
            ToolsInstallStatus = p.Message;
        });

        try
        {
            await _toolManager.InstallOrUpdateToolsAsync(forceUpdateYtDlp, progress);
            RefreshToolStatus();
            var version = await _toolManager.GetYtDlpVersionAsync();
            if (!string.IsNullOrWhiteSpace(version))
                YtDlpVersion = version;

            ShowToast("Движок yt-dlp и FFmpeg успешно установлены!");
        }
        catch (Exception ex)
        {
            ToolsInstallStatus = $"Ошибка: {ex.Message}";
            ShowToast("Не удалось скачать компоненты. Проверьте интернет.", isError: true);
        }
        finally
        {
            IsInstallingTools = false;
        }
    }

    private void RefreshToolStatus()
    {
        IsYtDlpInstalled = _toolManager.IsYtDlpAvailable;
        IsFfmpegInstalled = _toolManager.IsFfmpegAvailable;
        if (!IsYtDlpInstalled)
            YtDlpVersion = "Не установлен";
    }

    private bool FilterHistoryEntry(object obj)
    {
        if (obj is not HistoryEntry entry)
            return false;

        if (string.IsNullOrWhiteSpace(HistorySearchQuery))
            return true;

        var q = HistorySearchQuery.Trim();
        return entry.Title.Contains(q, StringComparison.OrdinalIgnoreCase)
               || entry.Url.Contains(q, StringComparison.OrdinalIgnoreCase)
               || entry.Platform.ToString().Contains(q, StringComparison.OrdinalIgnoreCase);
    }

    private void OpenFile(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            ShowToast("Файл был перемещён или удалён", isError: true);
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(filePath) { UseShellExecute = true });
        }
        catch
        {
            ShowToast("Не удалось открыть файл", isError: true);
        }
    }

    private void OpenInExplorer(string filePath)
    {
        try
        {
            if (File.Exists(filePath))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{filePath}\"")
                {
                    UseShellExecute = true
                });
            }
            else
            {
                var dir = Path.GetDirectoryName(filePath);
                if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
                    OpenFolder(dir);
                else
                    ShowToast("Папка не найдена", isError: true);
            }
        }
        catch
        {
            ShowToast("Не удалось открыть проводник", isError: true);
        }
    }

    private void OpenFolder(string folderPath)
    {
        try
        {
            Directory.CreateDirectory(folderPath);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folderPath}\"")
            {
                UseShellExecute = true
            });
        }
        catch
        {
            ShowToast("Не удалось открыть папку", isError: true);
        }
    }

    private async void ShowToast(string message, bool isError = false)
    {
        _toastCts?.Cancel();
        _toastCts = new CancellationTokenSource();
        var ct = _toastCts.Token;

        ToastMessage = message;
        IsToastError = isError;
        IsToastVisible = true;

        try
        {
            await Task.Delay(3400, ct);
            if (!ct.IsCancellationRequested)
                IsToastVisible = false;
        }
        catch (TaskCanceledException)
        {
            // Replaced by newer toast
        }
    }

    private static string Truncate(string value, int maxLen)
        => value.Length <= maxLen ? value : value[..(maxLen - 1)] + "…";
}
