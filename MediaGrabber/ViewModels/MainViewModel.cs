using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using MediaGrabber.Converters;
using MediaGrabber.Models;
using MediaGrabber.Services;
using Microsoft.Win32;

namespace MediaGrabber.ViewModels;

public sealed class MainViewModel : ObservableObject
{
    private readonly SettingsService _settingsService;
    private readonly ToolManagerService _toolManager;
    private readonly VetroffProxyService _vetroffProxy;
    private readonly YtDlpService _ytDlpService;
    private readonly Aria2TorrentService _aria2Service;
    private readonly DirectFileDownloadService _directFileService;
    private readonly CatalogSearchService _catalogSearchService;
    private readonly AppUpdaterService _updaterService;
    private readonly AppSettings _settings;
    private readonly DispatcherTimer _vpnStatsTimer;

    private CancellationTokenSource? _analyzeCts;
    private CancellationTokenSource? _catalogCts;
    private CancellationTokenSource? _toastCts;
    private string _lastAutoPastedClipboard = string.Empty;

    private NavigationTab _activeTab = NavigationTab.Downloader;
    private string _urlInput = string.Empty;
    private VideoPlatform _detectedPlatform = VideoPlatform.Unknown;
    private DownloadKind _detectedKind = DownloadKind.Video;
    private string _parsedHint = string.Empty;
    private bool _isUrlValid;
    private bool _looksLikePlaylist;
    private bool _downloadEntirePlaylist;

    // Advanced video options & batch
    private bool _isBatchPanelOpen;
    private string _batchUrlsText = string.Empty;
    private string _clipStart = string.Empty;
    private string _clipEnd = string.Empty;

    private VideoInfo? _previewInfo;
    private VideoFormatOption? _selectedPreviewFormat;
    private bool _isAnalyzing;
    private string _analyzeError = string.Empty;

    private VideoQuality _selectedQuality;
    private OutputFormat _selectedFormat;

    // Catalog state
    private string _catalogQuery = string.Empty;
    private CatalogSourceFilter _catalogFilter = CatalogSourceFilter.All;
    private CatalogSortOrder _catalogSortOrder = CatalogSortOrder.Relevance;
    private NnmCategoryFilter _nnmCategory = NnmCategoryFilter.All;
    private int _catalogPage = 1;
    private bool _canLoadMoreCatalog;
    private bool _isSearchingCatalog;
    private string _catalogWarning = string.Empty;
    private bool _hasSearchedCatalog;

    // NNM-Club login state
    private string _nnmLoginUsername = string.Empty;
    private bool _isLoggingInNnm;
    private string _nnmLoginStatus = string.Empty;

    // VetrOFF Proxy state
    private VetroffServerProfile? _selectedVetroffProfile;
    private string _newVetroffLinkInput = string.Empty;
    private VetroffProfileInfo _vetroffProfile = new() { IsValid = false, ErrorMessage = "Ссылка не задана" };
    private bool _isVetroffBusy;
    private string _vetroffTestResult = string.Empty;
    private string _vetroffConnectionsText = string.Empty;

    // App Updater state
    private bool _isUpdateAvailable;
    private string _updateBannerText = string.Empty;
    private string _latestUpdateUrl = string.Empty;
    private bool _isCheckingUpdate;
    private bool _isUpdatingApp;
    private double _updateDownloadProgress;

    // Tools state
    private bool _isYtDlpInstalled;
    private bool _isFfmpegInstalled;
    private bool _isAria2Installed;
    private string _ytDlpVersion = "Не установлен";
    private bool _isInstallingTools;
    private double _toolsInstallProgress;
    private string _toolsInstallStatus = string.Empty;

    // History & Toast
    private string _historySearchQuery = string.Empty;
    private string _toastMessage = string.Empty;
    private bool _isToastVisible;
    private bool _isToastError;


    public MainViewModel()
    {
        _settingsService = new SettingsService();
        _toolManager = new ToolManagerService();
        _vetroffProxy = new VetroffProxyService();
        _ytDlpService = new YtDlpService(_toolManager, _vetroffProxy);
        _aria2Service = new Aria2TorrentService(_toolManager, _vetroffProxy);
        _directFileService = new DirectFileDownloadService(_vetroffProxy);
        _catalogSearchService = new CatalogSearchService(_ytDlpService, _vetroffProxy);
        _updaterService = new AppUpdaterService(_vetroffProxy);
        _settings = _settingsService.LoadSettings();

        // Route YouTube & NNM-Club thumbnails asynchronously through pooled VetrOFF HttpClient
        ProxiedImage.Configure(platform => _vetroffProxy.GetSharedHttpClient(platform, _settings));

        _selectedQuality = _settings.DefaultQuality;
        _selectedFormat = _settings.DefaultFormat;
        _nnmLoginUsername = _settings.NnmClubUsername;

        VetroffProfiles = new ObservableCollection<VetroffServerProfile>(_settings.VetroffProfiles);
        _selectedVetroffProfile = VetroffProfiles.FirstOrDefault(p => p.Id == _settings.SelectedVetroffProfileId)
                                  ?? VetroffProfiles.FirstOrDefault();

        if (_selectedVetroffProfile is not null)
        {
            _settings.VetroffLink = _selectedVetroffProfile.Link;
            _vetroffProfile = VetroffLinkParser.Parse(_selectedVetroffProfile.Link);
        }
        else
        {
            _vetroffProfile = VetroffLinkParser.Parse(_settings.VetroffLink);
        }

        _vetroffProxy.StateChanged += () =>
        {
            Application.Current?.Dispatcher.InvokeAsync(() =>
            {
                OnPropertyChanged(nameof(IsVetroffConnected));
                OnPropertyChanged(nameof(VetroffStatusLabel));
                OnPropertyChanged(nameof(VetroffToggleButtonText));
                OnPropertyChanged(nameof(VetroffLogLine));
                OnPropertyChanged(nameof(ShowCatalogVpnHint));
                if (!IsVetroffConnected)
                {
                    _vpnStatsTimer.Stop();
                    VetroffConnectionsText = string.Empty;
                }
                else
                {
                    ProxiedImage.ClearCache();
                    if (!_vpnStatsTimer.IsEnabled)
                        _vpnStatsTimer.Start();
                }
                RelayCommand.RaiseCanExecuteChanged();
            });
        };

        _vpnStatsTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        _vpnStatsTimer.Tick += (_, _) =>
        {
            if (IsVetroffConnected)
            {
                var conns = _vetroffProxy.GetActiveConnectionsCount();
                VetroffConnectionsText = conns > 0 ? $"Активных потоков: {conns}" : "Туннель активен";
            }
            else
            {
                _vpnStatsTimer.Stop();
                VetroffConnectionsText = string.Empty;
            }
        };

        Downloads = new ObservableCollection<DownloadItem>();
        Downloads.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(DownloadsCount));
            OnPropertyChanged(nameof(ActiveDownloadsCount));
        };

        CatalogResults = new ObservableCollection<CatalogItem>();
        CatalogResults.CollectionChanged += (_, _) => OnPropertyChanged(nameof(CatalogResultsCount));

        History = new ObservableCollection<HistoryEntry>();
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

        VetroffRouteOptions =
        [
            new(VetroffRouteMode.OnlyYouTubeAndNnm, "Строго только YouTube и NNM-Club (остальное напрямую)"),
            new(VetroffRouteMode.SmartRfBypass, "Умный (YouTube, NNM-Club и зарубежные через VPN; ВК и Rutube напрямую)"),
            new(VetroffRouteMode.AllTraffic, "Весь трафик приложения через VetrOFF Proxy")
        ];

        SpeedLimitOptions =
        [
            new(0, "Без ограничения"),
            new(1, "1 МБ/с"),
            new(3, "3 МБ/с"),
            new(5, "5 МБ/с"),
            new(10, "10 МБ/с"),
            new(25, "25 МБ/с"),
            new(50, "50 МБ/с")
        ];

        CatalogSortOptions =
        [
            new(CatalogSortOrder.Relevance, "По умолчанию / Сидам"),
            new(CatalogSortOrder.Seeders, "Больше сидов"),
            new(CatalogSortOrder.Size, "По размеру"),
            new(CatalogSortOrder.Date, "Сначала новые")
        ];

        NnmCategoryOptions =
        [
            new(NnmCategoryFilter.All, "Все разделы"),
            new(NnmCategoryFilter.Movies, "Фильмы"),
            new(NnmCategoryFilter.Series, "Сериалы"),
            new(NnmCategoryFilter.Games, "Игры"),
            new(NnmCategoryFilter.Software, "Программы"),
            new(NnmCategoryFilter.Music, "Музыка"),
            new(NnmCategoryFilter.Books, "Книги")
        ];

        ConcurrentOptions = [1, 2, 3, 4];

        // Downloader Commands
        PasteUrlCommand = new RelayCommand(PasteFromClipboard);
        OpenTorrentFileCommand = new RelayCommand(BrowseLocalTorrentFile);
        ClearUrlCommand = new RelayCommand(ClearUrlInput);
        ToggleBatchPanelCommand = new RelayCommand(() => IsBatchPanelOpen = !IsBatchPanelOpen);
        QueueBatchUrlsCommand = new AsyncRelayCommand(QueueBatchUrlsAsync, () => !string.IsNullOrWhiteSpace(BatchUrlsText));
        AnalyzeUrlCommand = new AsyncRelayCommand(AnalyzeCurrentUrlAsync, () => IsUrlValid && DetectedKind == DownloadKind.Video && !IsAnalyzing);
        StartDownloadCommand = new AsyncRelayCommand(StartDownloadFromInputAsync, () => IsUrlValid);

        PauseDownloadCommand = new AsyncRelayCommand(p => p is DownloadItem item ? PauseDownloadAsync(item) : Task.CompletedTask);
        ResumeDownloadCommand = new AsyncRelayCommand(p => p is DownloadItem item ? ResumeDownloadAsync(item) : Task.CompletedTask);
        CancelDownloadCommand = new RelayCommand(p => { if (p is DownloadItem item) CancelDownload(item); });
        RetryDownloadCommand = new RelayCommand(p => { if (p is DownloadItem item) RetryDownload(item); });
        RemoveDownloadCommand = new RelayCommand(p => { if (p is DownloadItem item) RemoveDownload(item); });
        ClearFinishedDownloadsCommand = new RelayCommand(ClearFinishedDownloads);

        OpenFileCommand = new RelayCommand(p => { if (p is string path) OpenFile(path); });
        OpenInExplorerCommand = new RelayCommand(p => { if (p is string path) OpenInExplorer(path); });
        OpenUrlInBrowserCommand = new RelayCommand(p => { if (p is string url) OpenUrlInBrowser(url); });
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

        // Catalog Commands
        SearchCatalogCommand = new AsyncRelayCommand(() => SearchCatalogAsync(resetPage: true), () => !string.IsNullOrWhiteSpace(CatalogQuery) && !IsSearchingCatalog);
        LoadMoreCatalogCommand = new AsyncRelayCommand(() => SearchCatalogAsync(resetPage: false), () => CanLoadMoreCatalog && !IsSearchingCatalog);
        DownloadCatalogItemCommand = new AsyncRelayCommand(p => p is CatalogItem item ? DownloadFromCatalogAsync(item) : Task.CompletedTask);
        SendCatalogItemToDownloaderCommand = new RelayCommand(p =>
        {
            if (p is CatalogItem item)
            {
                ActiveTab = NavigationTab.Downloader;
                UrlInput = item.Url;
                if (item.Kind == DownloadKind.Video && IsYtDlpInstalled)
                    _ = AnalyzeCurrentUrlAsync();
            }
        });

        // VetrOFF Proxy Commands
        ToggleVetroffCommand = new AsyncRelayCommand(ToggleVetroffAsync, () => !IsVetroffBusy);
        PasteVetroffLinkCommand = new RelayCommand(PasteVetroffProfileFromClipboard);
        AddVetroffProfileCommand = new RelayCommand(AddVetroffProfileFromInput);
        ImportVetroffFileCommand = new RelayCommand(ImportVetroffProfileFromFile);
        DeleteVetroffProfileCommand = new RelayCommand(p => { if (p is VetroffServerProfile prof) DeleteVetroffProfile(prof); });
        ActivateVetroffProfileCommand = new AsyncRelayCommand(p => p is VetroffServerProfile prof ? SwitchToVetroffProfileAsync(prof) : Task.CompletedTask);
        TestVetroffConnectionCommand = new AsyncRelayCommand(TestVetroffConnectionAsync, () => IsVetroffConnected && !IsVetroffBusy);

        // NNM-Club Auth Commands
        LogoutNnmClubCommand = new RelayCommand(LogoutNnmClub);

        // App Update Commands
        CheckAppUpdateCommand = new AsyncRelayCommand(() => CheckForAppUpdateAsync(silent: false), () => !IsCheckingUpdate && !IsUpdatingApp);
        InstallAppUpdateCommand = new AsyncRelayCommand(InstallAppUpdateAsync, () => IsUpdateAvailable && !IsUpdatingApp);

        // History Commands
        DownloadAgainCommand = new RelayCommand(p =>
        {
            if (p is HistoryEntry entry)
            {
                ActiveTab = NavigationTab.Downloader;
                UrlInput = entry.Url;
                if (DetectedKind == DownloadKind.Video && IsYtDlpInstalled)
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

        // Settings Commands
        BrowseDefaultFolderCommand = new RelayCommand(BrowseDefaultFolder);
        OpenDefaultFolderCommand = new RelayCommand(() => OpenFolder(DefaultDownloadFolder));
        OpenToolsFolderCommand = new RelayCommand(() => OpenFolder(_toolManager.ToolsDirectory));
        GoToSettingsCommand = new RelayCommand(() => ActiveTab = NavigationTab.Settings);

        InstallOrUpdateToolsCommand = new AsyncRelayCommand(
            () => InstallOrUpdateToolsAsync(forceUpdateYtDlp: true),
            () => !IsInstallingTools);
    }

    // ==================== Collections & Options ====================
    public ObservableCollection<DownloadItem> Downloads { get; }
    public ObservableCollection<CatalogItem> CatalogResults { get; }
    public ObservableCollection<HistoryEntry> History { get; }
    public ObservableCollection<VetroffServerProfile> VetroffProfiles { get; }
    public ICollectionView FilteredHistory { get; }

    public List<NamedOption<VideoQuality>> QualityOptions { get; }
    public List<NamedOption<OutputFormat>> FormatOptions { get; }
    public List<NamedOption<BrowserCookieSource>> CookieOptions { get; }
    public List<NamedOption<string>> FilenameTemplateOptions { get; }
    public List<NamedOption<VetroffRouteMode>> VetroffRouteOptions { get; }
    public List<NamedOption<int>> SpeedLimitOptions { get; }
    public List<NamedOption<CatalogSortOrder>> CatalogSortOptions { get; }
    public List<NamedOption<NnmCategoryFilter>> NnmCategoryOptions { get; }
    public List<int> ConcurrentOptions { get; }

    public int DownloadsCount => Downloads.Count;
    public int ActiveDownloadsCount => Downloads.Count(d => d.IsActive);
    public int CatalogResultsCount => CatalogResults.Count;
    public int HistoryCount => History.Count;
    public string AppVersionText => $"v{AppUpdaterService.CurrentVersion.Major}.{AppUpdaterService.CurrentVersion.Minor}.{AppUpdaterService.CurrentVersion.Build}";

    // ==================== Navigation ====================
    public NavigationTab ActiveTab
    {
        get => _activeTab;
        set => SetProperty(ref _activeTab, value);
    }

    // ==================== URL, Clip & Batch ====================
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

    public bool IsBatchPanelOpen
    {
        get => _isBatchPanelOpen;
        set => SetProperty(ref _isBatchPanelOpen, value);
    }

    public string BatchUrlsText
    {
        get => _batchUrlsText;
        set
        {
            if (SetProperty(ref _batchUrlsText, value))
                RelayCommand.RaiseCanExecuteChanged();
        }
    }

    public string ClipStart
    {
        get => _clipStart;
        set => SetProperty(ref _clipStart, value);
    }

    public string ClipEnd
    {
        get => _clipEnd;
        set => SetProperty(ref _clipEnd, value);
    }

    public VideoPlatform DetectedPlatform
    {
        get => _detectedPlatform;
        private set => SetProperty(ref _detectedPlatform, value);
    }

    public DownloadKind DetectedKind
    {
        get => _detectedKind;
        private set
        {
            if (SetProperty(ref _detectedKind, value))
                OnPropertyChanged(nameof(IsVideoUrlSelected));
        }
    }

    public bool IsVideoUrlSelected => !IsUrlValid || DetectedKind == DownloadKind.Video;

    public string ParsedHint
    {
        get => _parsedHint;
        private set => SetProperty(ref _parsedHint, value);
    }

    public bool IsUrlValid
    {
        get => _isUrlValid;
        private set
        {
            if (SetProperty(ref _isUrlValid, value))
                OnPropertyChanged(nameof(IsVideoUrlSelected));
        }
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
        private set
        {
            if (SetProperty(ref _previewInfo, value))
            {
                OnPropertyChanged(nameof(HasLiveFormats));
                if (value is not null && value.AvailableFormats.Count > 0)
                {
                    SelectedPreviewFormat = value.AvailableFormats.FirstOrDefault(f => f.Quality == SelectedQuality)
                                            ?? value.AvailableFormats[0];
                }
                else
                {
                    SelectedPreviewFormat = null;
                }
            }
        }
    }

    public bool HasLiveFormats => PreviewInfo is not null && PreviewInfo.AvailableFormats.Count > 0;

    public VideoFormatOption? SelectedPreviewFormat
    {
        get => _selectedPreviewFormat;
        set
        {
            if (SetProperty(ref _selectedPreviewFormat, value) && value is not null)
            {
                SelectedQuality = value.Quality;
            }
        }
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

    // ==================== Catalog Properties ====================
    public string CatalogQuery
    {
        get => _catalogQuery;
        set
        {
            if (SetProperty(ref _catalogQuery, value))
                RelayCommand.RaiseCanExecuteChanged();
        }
    }

    public CatalogSourceFilter CatalogFilter
    {
        get => _catalogFilter;
        set
        {
            if (SetProperty(ref _catalogFilter, value))
            {
                OnPropertyChanged(nameof(ShowCatalogVpnHint));
                OnPropertyChanged(nameof(ShowNnmFilters));
                if (!string.IsNullOrWhiteSpace(CatalogQuery) && _hasSearchedCatalog)
                    _ = SearchCatalogAsync(resetPage: true);
            }
        }
    }

    public bool ShowNnmFilters => CatalogFilter is CatalogSourceFilter.NnmClub or CatalogSourceFilter.All;

    public CatalogSortOrder CatalogSortOrder
    {
        get => _catalogSortOrder;
        set
        {
            if (SetProperty(ref _catalogSortOrder, value) && !string.IsNullOrWhiteSpace(CatalogQuery) && _hasSearchedCatalog)
                _ = SearchCatalogAsync(resetPage: true);
        }
    }

    public NnmCategoryFilter NnmCategory
    {
        get => _nnmCategory;
        set
        {
            if (SetProperty(ref _nnmCategory, value) && !string.IsNullOrWhiteSpace(CatalogQuery) && _hasSearchedCatalog)
                _ = SearchCatalogAsync(resetPage: true);
        }
    }

    public bool CanLoadMoreCatalog
    {
        get => _canLoadMoreCatalog;
        private set
        {
            if (SetProperty(ref _canLoadMoreCatalog, value))
                RelayCommand.RaiseCanExecuteChanged();
        }
    }

    public bool IsSearchingCatalog
    {
        get => _isSearchingCatalog;
        private set
        {
            if (SetProperty(ref _isSearchingCatalog, value))
                RelayCommand.RaiseCanExecuteChanged();
        }
    }

    public string CatalogWarning
    {
        get => _catalogWarning;
        private set => SetProperty(ref _catalogWarning, value);
    }

    public bool HasSearchedCatalog
    {
        get => _hasSearchedCatalog;
        private set => SetProperty(ref _hasSearchedCatalog, value);
    }

    public bool ShowCatalogVpnHint =>
        !IsVetroffConnected &&
        CatalogFilter is CatalogSourceFilter.All or CatalogSourceFilter.YouTube or CatalogSourceFilter.NnmClub;

    // ==================== NNM-Club Auth Properties ====================
    public string NnmLoginUsername
    {
        get => _nnmLoginUsername;
        set => SetProperty(ref _nnmLoginUsername, value);
    }

    public bool IsLoggingInNnm
    {
        get => _isLoggingInNnm;
        private set => SetProperty(ref _isLoggingInNnm, value);
    }

    public string NnmLoginStatus
    {
        get => _nnmLoginStatus;
        private set => SetProperty(ref _nnmLoginStatus, value);
    }

    public bool IsNnmLoggedIn => !string.IsNullOrWhiteSpace(_settings.NnmClubCookie);

    public string NnmAuthBadgeText => IsNnmLoggedIn
        ? (!string.IsNullOrWhiteSpace(_settings.NnmClubUsername) ? $"Авторизован: {_settings.NnmClubUsername}" : "Сессия NNM-Club активна")
        : "Гостевой режим";

    // ==================== VetrOFF Multi-Profile Properties ====================
    public string NewVetroffLinkInput
    {
        get => _newVetroffLinkInput;
        set => SetProperty(ref _newVetroffLinkInput, value);
    }

    public VetroffServerProfile? SelectedVetroffProfile
    {
        get => _selectedVetroffProfile;
        set
        {
            if (SetProperty(ref _selectedVetroffProfile, value))
            {
                _settings.SelectedVetroffProfileId = value?.Id;
                _settings.VetroffLink = value?.Link ?? string.Empty;
                VetroffProfile = VetroffLinkParser.Parse(_settings.VetroffLink);
                OnPropertyChanged(nameof(VetroffStatusLabel));
                OnPropertyChanged(nameof(VetroffToggleButtonText));
                _settingsService.SaveSettings(_settings);
            }
        }
    }

    public VetroffProfileInfo VetroffProfile
    {
        get => _vetroffProfile;
        private set => SetProperty(ref _vetroffProfile, value);
    }

    public int VetroffLocalPort
    {
        get => _settings.VetroffLocalPort;
        set
        {
            var clamped = Math.Clamp(value, 1025, 65000);
            if (_settings.VetroffLocalPort != clamped)
            {
                _settings.VetroffLocalPort = clamped;
                OnPropertyChanged();
                _settingsService.SaveSettings(_settings);
            }
        }
    }

    public VetroffRouteMode VetroffRouteMode
    {
        get => _settings.VetroffRouteMode;
        set
        {
            if (_settings.VetroffRouteMode != value)
            {
                _settings.VetroffRouteMode = value;
                OnPropertyChanged();
                _settingsService.SaveSettings(_settings);
            }
        }
    }

    public bool VetroffAutoConnect
    {
        get => _settings.VetroffAutoConnect;
        set
        {
            if (_settings.VetroffAutoConnect != value)
            {
                _settings.VetroffAutoConnect = value;
                OnPropertyChanged();
                _settingsService.SaveSettings(_settings);
            }
        }
    }

    public bool IsVetroffEmbeddedReady => _vetroffProxy.IsEmbeddedModuleAvailable;
    public bool IsVetroffConnected => _vetroffProxy.IsConnected;

    public bool IsVetroffBusy
    {
        get => _isVetroffBusy;
        private set
        {
            if (SetProperty(ref _isVetroffBusy, value))
            {
                OnPropertyChanged(nameof(VetroffStatusLabel));
                OnPropertyChanged(nameof(VetroffToggleButtonText));
                RelayCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public string VetroffStatusLabel => IsVetroffBusy
        ? "Подключение VetrOFF..."
        : IsVetroffConnected
            ? $"VetrOFF активен (:{VetroffLocalPort})"
            : VetroffProfile.IsValid
                ? "VetrOFF готов (выкл.)"
                : "VetrOFF не настроен";

    public string VetroffToggleButtonText => IsVetroffBusy
        ? "Запуск..."
        : IsVetroffConnected
            ? "Отключить VPN"
            : VetroffProfile.IsValid
                ? "Подключить VPN"
                : "Добавить сервер";

    public string VetroffLogLine => _vetroffProxy.LastLogLine;

    public string VetroffTestResult
    {
        get => _vetroffTestResult;
        private set => SetProperty(ref _vetroffTestResult, value);
    }

    public string VetroffConnectionsText
    {
        get => _vetroffConnectionsText;
        private set => SetProperty(ref _vetroffConnectionsText, value);
    }

    // ==================== App Update Properties ====================
    public bool IsUpdateAvailable
    {
        get => _isUpdateAvailable;
        private set
        {
            if (SetProperty(ref _isUpdateAvailable, value))
                RelayCommand.RaiseCanExecuteChanged();
        }
    }

    public string UpdateBannerText
    {
        get => _updateBannerText;
        private set => SetProperty(ref _updateBannerText, value);
    }

    public bool IsCheckingUpdate
    {
        get => _isCheckingUpdate;
        private set
        {
            if (SetProperty(ref _isCheckingUpdate, value))
                RelayCommand.RaiseCanExecuteChanged();
        }
    }

    public bool IsUpdatingApp
    {
        get => _isUpdatingApp;
        private set
        {
            if (SetProperty(ref _isUpdatingApp, value))
                RelayCommand.RaiseCanExecuteChanged();
        }
    }

    public double UpdateDownloadProgress
    {
        get => _updateDownloadProgress;
        private set => SetProperty(ref _updateDownloadProgress, value);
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

    public int SpeedLimitMBps
    {
        get => _settings.SpeedLimitMBps;
        set
        {
            var clamped = Math.Clamp(value, 0, 500);
            if (_settings.SpeedLimitMBps != clamped)
            {
                _settings.SpeedLimitMBps = clamped;
                OnPropertyChanged();
                _settingsService.SaveSettings(_settings);
                _ = _aria2Service.ApplySpeedLimitAsync(clamped);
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


    public bool ShowTorrentFilePicker
    {
        get => _settings.ShowTorrentFilePicker;
        set
        {
            if (_settings.ShowTorrentFilePicker != value)
            {
                _settings.ShowTorrentFilePicker = value;
                OnPropertyChanged();
                _settingsService.SaveSettings(_settings);
            }
        }
    }

    public bool DownloadSubtitles
    {
        get => _settings.DownloadSubtitles;
        set
        {
            if (_settings.DownloadSubtitles != value)
            {
                _settings.DownloadSubtitles = value;
                OnPropertyChanged();
                _settingsService.SaveSettings(_settings);
            }
        }
    }

    public bool EmbedThumbnail
    {
        get => _settings.EmbedThumbnail;
        set
        {
            if (_settings.EmbedThumbnail != value)
            {
                _settings.EmbedThumbnail = value;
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

    public string NnmClubCookie
    {
        get => _settings.NnmClubCookie;
        set
        {
            if (_settings.NnmClubCookie != value)
            {
                _settings.NnmClubCookie = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsNnmLoggedIn));
                OnPropertyChanged(nameof(NnmAuthBadgeText));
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

    public bool IsAria2Installed
    {
        get => _isAria2Installed;
        private set
        {
            if (SetProperty(ref _isAria2Installed, value))
            {
                OnPropertyChanged(nameof(AreToolsReady));
                OnPropertyChanged(nameof(EngineStatusLabel));
            }
        }
    }

    public bool AreToolsReady => IsYtDlpInstalled && IsFfmpegInstalled && IsAria2Installed;

    public string EngineStatusLabel => AreToolsReady
        ? "Все движки готовы"
        : !IsYtDlpInstalled
            ? "Установить движки"
            : !IsAria2Installed
                ? "Доустановить aria2c"
                : "Доустановить FFmpeg";

    public string YtDlpVersion
    {
        get => _ytDlpVersion;
        private set => SetProperty(ref _ytDlpVersion, value);
    }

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
    public ICommand OpenTorrentFileCommand { get; }
    public ICommand ClearUrlCommand { get; }
    public ICommand ToggleBatchPanelCommand { get; }
    public ICommand QueueBatchUrlsCommand { get; }
    public ICommand AnalyzeUrlCommand { get; }
    public ICommand StartDownloadCommand { get; }
    public ICommand PauseDownloadCommand { get; }
    public ICommand ResumeDownloadCommand { get; }
    public ICommand CancelDownloadCommand { get; }
    public ICommand RetryDownloadCommand { get; }
    public ICommand RemoveDownloadCommand { get; }
    public ICommand ClearFinishedDownloadsCommand { get; }
    public ICommand OpenFileCommand { get; }
    public ICommand OpenInExplorerCommand { get; }
    public ICommand OpenUrlInBrowserCommand { get; }
    public ICommand OpenDownloadFolderCommand { get; }

    public ICommand SearchCatalogCommand { get; }
    public ICommand LoadMoreCatalogCommand { get; }
    public ICommand DownloadCatalogItemCommand { get; }
    public ICommand SendCatalogItemToDownloaderCommand { get; }

    public ICommand ToggleVetroffCommand { get; }
    public ICommand PasteVetroffLinkCommand { get; }
    public ICommand AddVetroffProfileCommand { get; }
    public ICommand ImportVetroffFileCommand { get; }
    public ICommand DeleteVetroffProfileCommand { get; }
    public ICommand ActivateVetroffProfileCommand { get; }
    public ICommand TestVetroffConnectionCommand { get; }

    public ICommand LogoutNnmClubCommand { get; }
    public ICommand CheckAppUpdateCommand { get; }
    public ICommand InstallAppUpdateCommand { get; }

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
        // Offload startup disk I/O and PATH probing to background thread so window renders immediately
        var (history, queue, hasYtDlp, hasFfmpeg, hasAria2) = await Task.Run(() => (
            _settingsService.LoadHistory(),
            _settingsService.LoadQueue(),
            _toolManager.IsYtDlpAvailable,
            _toolManager.IsFfmpegAvailable,
            _toolManager.IsAria2Available));

        foreach (var entry in history)
            History.Add(entry);

        RestoreSavedQueueEntries(queue);

        IsYtDlpInstalled = hasYtDlp;
        IsFfmpegInstalled = hasFfmpeg;
        IsAria2Installed = hasAria2;
        OnPropertyChanged(nameof(IsVetroffEmbeddedReady));

        if (IsYtDlpInstalled)
        {
            var version = await _toolManager.GetYtDlpVersionAsync();
            if (!string.IsNullOrWhiteSpace(version))
                YtDlpVersion = version;
        }

        if (_settings.VetroffAutoConnect && _settings.VetroffEnabled && VetroffProfile.IsValid && IsVetroffEmbeddedReady)
        {
            await ConnectVetroffInternalAsync(silentError: true);
        }

        ProcessDownloadQueue();
        _ = CheckForAppUpdateAsync(silent: true);
    }

    public async Task LoginNnmClubAsync(string password)
    {
        if (IsLoggingInNnm)
            return;

        IsLoggingInNnm = true;
        NnmLoginStatus = "Выполняется вход на nnmclub.to...";
        try
        {
            var (ok, cookie, message) = await _catalogSearchService.LoginNnmClubAsync(NnmLoginUsername, password, _settings);
            NnmLoginStatus = message;
            if (ok)
            {
                _settings.NnmClubUsername = NnmLoginUsername.Trim();
                NnmClubCookie = cookie;
                ShowToast(message);
            }
            else
            {
                ShowToast(message, isError: true);
            }
        }
        catch (Exception ex)
        {
            NnmLoginStatus = ex.Message;
            ShowToast(ex.Message, isError: true);
        }
        finally
        {
            IsLoggingInNnm = false;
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
                if (DetectedKind == DownloadKind.Video && IsYtDlpInstalled)
                    _ = AnalyzeCurrentUrlAsync();
            }
        }
        catch
        {
            // Clipboard locked
        }
    }

    public void HandleDroppedText(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return;

        var lines = text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (lines.Length > 1)
        {
            ActiveTab = NavigationTab.Downloader;
            IsBatchPanelOpen = true;
            BatchUrlsText = text.Trim();
            ShowToast($"Вставлено {lines.Length} строк в пакетную загрузку");
            return;
        }

        ActiveTab = NavigationTab.Downloader;
        UrlInput = text.Trim();
        if (IsUrlValid && DetectedKind == DownloadKind.Video && IsYtDlpInstalled)
            _ = AnalyzeCurrentUrlAsync();
    }

    public void HandleDroppedFiles(string[] files)
    {
        var torrent = files.FirstOrDefault(f => f.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrWhiteSpace(torrent))
        {
            ActiveTab = NavigationTab.Downloader;
            UrlInput = torrent;
            ShowToast("Загружен .torrent файл — нажмите «Скачать»");
        }
    }

    public void Shutdown()
    {
        _vpnStatsTimer.Stop();
        _analyzeCts?.Cancel();
        _catalogCts?.Cancel();

        // Save pending & paused downloads so they resume automatically on next launch
        _settingsService.SaveQueue(Downloads);

        foreach (var item in Downloads.Where(d => d.IsActive))
            item.CancellationTokenSource?.Cancel();

        _aria2Service.Dispose();
        _vetroffProxy.Dispose();
        _settingsService.SaveSettings(_settings);
        _settingsService.SaveHistory(History);
    }

    // ==================== Multi-Profile VetrOFF Logic ====================
    private void PasteVetroffProfileFromClipboard()
    {
        try
        {
            if (Clipboard.ContainsText())
            {
                NewVetroffLinkInput = VetroffLinkParser.ExtractLink(Clipboard.GetText());
                AddVetroffProfileFromInput();
            }
        }
        catch
        {
            ShowToast("Не удалось прочитать буфер обмена", isError: true);
        }
    }

    private void ImportVetroffProfileFromFile()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Импорт ссылки VetrOFF Proxy",
            Filter = "Файлы профиля VetrOFF (*.txt;*.link)|*.txt;*.link|Все файлы (*.*)|*.*"
        };

        if (dialog.ShowDialog() == true)
        {
            try
            {
                var content = File.ReadAllText(dialog.FileName);
                NewVetroffLinkInput = VetroffLinkParser.ExtractLink(content);
                AddVetroffProfileFromInput();
            }
            catch (Exception ex)
            {
                ShowToast($"Ошибка чтения файла: {ex.Message}", isError: true);
            }
        }
    }

    private void AddVetroffProfileFromInput()
    {
        var link = VetroffLinkParser.ExtractLink(NewVetroffLinkInput);
        var parsed = VetroffLinkParser.Parse(link);
        if (!parsed.IsValid)
        {
            ShowToast(parsed.ErrorMessage, isError: true);
            return;
        }

        var existing = VetroffProfiles.FirstOrDefault(p => p.Link == link);
        if (existing is not null)
        {
            SelectedVetroffProfile = existing;
            NewVetroffLinkInput = string.Empty;
            ShowToast($"Выбран существующий профиль: {existing.ServerHost}");
            return;
        }

        var profile = new VetroffServerProfile
        {
            Name = parsed.PrimaryServer,
            Link = link,
            ServerHost = parsed.PrimaryServer,
            Transport = parsed.Transport
        };

        VetroffProfiles.Add(profile);
        SyncVetroffProfilesToSettings();
        SelectedVetroffProfile = profile;
        NewVetroffLinkInput = string.Empty;
        ShowToast($"Добавлен сервер VetrOFF: {profile.ServerHost}");
    }

    private void DeleteVetroffProfile(VetroffServerProfile profile)
    {
        bool wasSelected = SelectedVetroffProfile?.Id == profile.Id;
        if (wasSelected && IsVetroffConnected)
            _vetroffProxy.Stop();

        VetroffProfiles.Remove(profile);
        SyncVetroffProfilesToSettings();

        if (wasSelected)
            SelectedVetroffProfile = VetroffProfiles.FirstOrDefault();

        ShowToast($"Удалён сервер: {profile.ServerHost}");
    }

    private async Task SwitchToVetroffProfileAsync(VetroffServerProfile profile)
    {
        SelectedVetroffProfile = profile;
        await ConnectVetroffInternalAsync(silentError: false);
    }

    private void SyncVetroffProfilesToSettings()
    {
        _settings.VetroffProfiles = VetroffProfiles.ToList();
        _settingsService.SaveSettings(_settings);
    }

    private async Task ToggleVetroffAsync()
    {
        if (IsVetroffConnected)
        {
            _vetroffProxy.Stop();
            _settings.VetroffEnabled = false;
            _settingsService.SaveSettings(_settings);
            ShowToast("VetrOFF Proxy отключён");
            return;
        }

        if (!VetroffProfile.IsValid)
        {
            ActiveTab = NavigationTab.Settings;
            ShowToast("Добавьте ссылку vetroff:// в разделе Настройки", isError: true);
            return;
        }

        await ConnectVetroffInternalAsync(silentError: false);
    }

    private async Task ConnectVetroffInternalAsync(bool silentError)
    {
        IsVetroffBusy = true;
        VetroffTestResult = string.Empty;
        try
        {
            await _vetroffProxy.StartAsync(_settings);
            _settings.VetroffEnabled = true;
            _settingsService.SaveSettings(_settings);
            ShowToast($"VetrOFF подключён ({VetroffProfile.PrimaryServer})");
        }
        catch (Exception ex)
        {
            _settings.VetroffEnabled = false;
            _settingsService.SaveSettings(_settings);
            if (!silentError)
                ShowToast(Truncate(ex.Message, 90), isError: true);
        }
        finally
        {
            IsVetroffBusy = false;
            OnPropertyChanged(nameof(VetroffLogLine));
        }
    }

    private async Task TestVetroffConnectionAsync()
    {
        VetroffTestResult = "Проверка доступа к YouTube через VetrOFF...";
        var (ok, latencyMs, message) = await _vetroffProxy.TestConnectionAsync(_settings);
        VetroffTestResult = message;
        if (SelectedVetroffProfile is not null)
        {
            SelectedVetroffProfile.PingText = ok && latencyMs >= 0 ? $"{latencyMs} мс" : "Ошибка";
            SyncVetroffProfilesToSettings();
        }
        ShowToast(message, isError: !ok);
    }

    private void LogoutNnmClub()
    {
        _settings.NnmClubUsername = string.Empty;
        NnmClubCookie = string.Empty;
        NnmLoginStatus = "Выход выполнен";
        ShowToast("Сессия NNM-Club сброшена");
    }

    // ==================== Auto-Update Logic ====================
    private async Task CheckForAppUpdateAsync(bool silent)
    {
        if (IsCheckingUpdate || IsUpdatingApp)
            return;
        IsCheckingUpdate = true;
        try
        {
            var info = await _updaterService.CheckForUpdateAsync(_settings);
            IsUpdateAvailable = info.IsUpdateAvailable;
            _latestUpdateUrl = info.DownloadUrl;
            UpdateBannerText = info.IsUpdateAvailable
                ? $"Доступно обновление: {info.LatestTitle}"
                : $"Установлена актуальная версия ({info.CurrentVersion})";

            if (!silent)
                ShowToast(UpdateBannerText);
            else if (info.IsUpdateAvailable && !Downloads.Any(d => d.IsActive))
                await InstallAppUpdateAsync();
        }
        catch (Exception ex)
        {
            if (!silent)
                ShowToast($"Не удалось проверить обновления: {Truncate(ex.Message, 70)}", isError: true);
        }
        finally
        {
            IsCheckingUpdate = false;
        }
    }

    private async Task InstallAppUpdateAsync()
    {
        if (string.IsNullOrWhiteSpace(_latestUpdateUrl) || IsUpdatingApp)
            return;

        IsUpdatingApp = true;
        UpdateDownloadProgress = 0;
        try
        {
            var progress = new Progress<double>(p => UpdateDownloadProgress = p);
            await _updaterService.DownloadAndApplyUpdateAsync(_latestUpdateUrl, _settings, progress);
            ShowToast("Обновление загружено — перезапуск приложения...");
            await Task.Delay(500);
            Application.Current?.Shutdown();
        }
        catch (Exception ex)
        {
            ShowToast($"Ошибка обновления: {Truncate(ex.Message, 80)}", isError: true);
        }
        finally
        {
            IsUpdatingApp = false;
        }
    }

    // ==================== Catalog Search Logic ====================
    private async Task SearchCatalogAsync(bool resetPage)
    {
        if (string.IsNullOrWhiteSpace(CatalogQuery))
            return;

        _catalogCts?.Cancel();
        _catalogCts = new CancellationTokenSource();
        var ct = _catalogCts.Token;

        if (resetPage)
        {
            _catalogPage = 1;
            CatalogResults.Clear();
        }
        else
        {
            _catalogPage++;
        }

        IsSearchingCatalog = true;
        HasSearchedCatalog = true;
        CatalogWarning = string.Empty;

        try
        {
            var result = await _catalogSearchService.SearchAsync(
                CatalogQuery,
                CatalogFilter,
                CatalogSortOrder,
                NnmCategory,
                _catalogPage,
                _settings,
                ct);

            if (ct.IsCancellationRequested)
                return;

            var existingUrls = new HashSet<string>(CatalogResults.Select(c => c.Url), StringComparer.OrdinalIgnoreCase);
            foreach (var item in result.Items)
            {
                if (existingUrls.Add(item.Url))
                    CatalogResults.Add(item);
            }

            CanLoadMoreCatalog = result.HasMore;

            if (result.Warnings.Count > 0)
                CatalogWarning = string.Join("  |  ", result.Warnings);
            else if (CatalogResults.Count == 0)
                CatalogWarning = "По вашему запросу ничего не найдено. Попробуйте изменить запрос или включить VetrOFF Proxy.";
        }
        catch (OperationCanceledException)
        {
            // Superseded
        }
        catch (Exception ex)
        {
            if (!ct.IsCancellationRequested)
                CatalogWarning = ex.Message;
        }
        finally
        {
            if (!ct.IsCancellationRequested)
                IsSearchingCatalog = false;
        }
    }

    private async Task DownloadFromCatalogAsync(CatalogItem catalogItem)
    {
        var targetUrl = catalogItem.IsTorrent && !string.IsNullOrWhiteSpace(catalogItem.SecondaryUrl)
            ? catalogItem.SecondaryUrl
            : catalogItem.Url;

        await QueueDownloadAsync(
            url: targetUrl,
            platform: catalogItem.Platform,
            kind: catalogItem.Kind,
            title: catalogItem.Title,
            uploader: catalogItem.AuthorOrCategory,
            thumbnailUrl: catalogItem.ThumbnailUrl,
            downloadPlaylist: false);
    }

    // ==================== Downloader & Batch Logic ====================
    private void OnUrlInputChanged()
    {
        var parsed = UrlParserService.Parse(UrlInput);
        IsUrlValid = parsed.IsValid;
        DetectedPlatform = parsed.Platform;
        DetectedKind = parsed.Kind;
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
                var lines = text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                if (lines.Length > 1)
                {
                    IsBatchPanelOpen = true;
                    BatchUrlsText = text;
                    ShowToast($"Распознано {lines.Length} ссылок — открыта пакетная загрузка");
                    return;
                }

                if (!string.IsNullOrWhiteSpace(text))
                {
                    UrlInput = text;
                    if (IsUrlValid && DetectedKind == DownloadKind.Video && IsYtDlpInstalled)
                        _ = AnalyzeCurrentUrlAsync();
                }
            }
        }
        catch
        {
            ShowToast("Не удалось прочитать буфер обмена", isError: true);
        }
    }

    private async Task QueueBatchUrlsAsync()
    {
        var lines = BatchUrlsText
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(UrlParserService.Parse)
            .Where(p => p.IsValid)
            .ToList();

        if (lines.Count == 0)
        {
            ShowToast("В списке не найдено корректных ссылок", isError: true);
            return;
        }

        var folder = ResolveDestinationFolder();
        if (string.IsNullOrWhiteSpace(folder))
            return;

        int added = 0;
        foreach (var parsed in lines)
        {
            var item = new DownloadItem
            {
                Url = parsed.NormalizedUrl,
                Platform = parsed.Platform,
                Kind = parsed.Kind,
                Quality = SelectedQuality,
                Format = SelectedFormat,
                DestinationFolder = folder,
                DownloadPlaylist = false,
                DownloadSubtitles = DownloadSubtitles,
                EmbedThumbnail = EmbedThumbnail,
                Title = !string.IsNullOrWhiteSpace(parsed.SuggestedTitle) ? parsed.SuggestedTitle : parsed.NormalizedUrl,
                Uploader = parsed.HintText,
                Status = DownloadStatus.Queued,
                StatusDetail = "Ожидание очереди..."
            };
            Downloads.Insert(0, item);
            added++;
        }

        BatchUrlsText = string.Empty;
        IsBatchPanelOpen = false;
        ShowToast($"Добавлено в очередь: {added} ссылок");
        ProcessDownloadQueue();
        await Task.CompletedTask;
    }

    private void BrowseLocalTorrentFile()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Выберите .torrent файл",
            Filter = "Торрент-файлы (*.torrent)|*.torrent|Все файлы (*.*)|*.*"
        };

        if (dialog.ShowDialog() == true)
            UrlInput = dialog.FileName;
    }

    private void ClearUrlInput()
    {
        _analyzeCts?.Cancel();
        UrlInput = string.Empty;
        ClipStart = string.Empty;
        ClipEnd = string.Empty;
        PreviewInfo = null;
        AnalyzeError = string.Empty;
        IsAnalyzing = false;
    }

    private async Task AnalyzeCurrentUrlAsync()
    {
        var parsed = UrlParserService.Parse(UrlInput);
        if (!parsed.IsValid || parsed.Kind != DownloadKind.Video)
            return;

        if (!IsYtDlpInstalled)
        {
            ShowToast("Сначала установите компоненты (кнопка слева внизу)", isError: true);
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
            // Superseded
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

    private async Task StartDownloadFromInputAsync()
    {
        var parsed = UrlParserService.Parse(UrlInput);
        if (!parsed.IsValid)
        {
            ShowToast("Вставьте корректную ссылку, magnet или .torrent", isError: true);
            return;
        }

        var matchingPreview = PreviewInfo is not null && PreviewInfo.NormalizedUrl == parsed.NormalizedUrl
            ? PreviewInfo
            : null;

        var title = matchingPreview?.Title
                    ?? (!string.IsNullOrWhiteSpace(parsed.SuggestedTitle) ? parsed.SuggestedTitle : parsed.NormalizedUrl);

        var started = await QueueDownloadAsync(
            url: parsed.NormalizedUrl,
            platform: parsed.Platform,
            kind: parsed.Kind,
            title: title,
            uploader: matchingPreview?.Uploader ?? parsed.HintText,
            thumbnailUrl: matchingPreview?.ThumbnailUrl ?? string.Empty,
            downloadPlaylist: DownloadEntirePlaylist);

        if (started)
            ClearUrlInput();
    }

    private async Task<bool> QueueDownloadAsync(
        string url,
        VideoPlatform platform,
        DownloadKind kind,
        string title,
        string uploader,
        string thumbnailUrl,
        bool downloadPlaylist)
    {
        bool needYtDlp = kind == DownloadKind.Video && !IsYtDlpInstalled;
        bool needAria2 = kind == DownloadKind.Torrent && !IsAria2Installed;

        if (needYtDlp || needAria2)
        {
            var missingName = needAria2 ? "aria2c (для торрентов)" : "yt-dlp и FFmpeg (для видео)";
            var answer = MessageBox.Show(
                $"Для этой загрузки требуется установить {missingName}.\nУстановить компоненты автоматически прямо сейчас?",
                "Установка компонентов",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);

            if (answer == MessageBoxResult.Yes)
            {
                await InstallOrUpdateToolsAsync(forceUpdateYtDlp: false);
                if ((kind == DownloadKind.Video && !IsYtDlpInstalled) ||
                    (kind == DownloadKind.Torrent && !IsAria2Installed))
                    return false;
            }
            else
            {
                return false;
            }
        }

        // For torrents: optionally inspect .torrent metadata and show interactive File Picker!
        ResolvedTorrentInfo? preResolved = null;
        string selectedTorrentFiles = string.Empty;
        if (kind == DownloadKind.Torrent && ShowTorrentFilePicker)
        {
            try
            {
                ShowToast("Анализ содержимого торрента...");
                preResolved = await _aria2Service.InspectTorrentBeforeDownloadAsync(url, _settings);
                if (preResolved?.Metadata is not null && preResolved.Metadata.Files.Count > 1)
                {
                    var picker = new TorrentFilePickerWindow(preResolved.Metadata.Name, preResolved.Metadata.Files)
                    {
                        Owner = Application.Current?.MainWindow
                    };
                    if (picker.ShowDialog() != true)
                        return false;

                    selectedTorrentFiles = picker.SelectedFileIndices;
                    if (title.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                        title = preResolved.Metadata.Name;
                }
            }
            catch
            {
                // Proceed normally if pre-inspection couldn't parse files (e.g. magnet link)
            }
        }

        var destinationFolder = ResolveDestinationFolder();
        if (string.IsNullOrWhiteSpace(destinationFolder))
            return false;

        var item = new DownloadItem
        {
            Url = url,
            Platform = platform,
            Kind = kind,
            Quality = SelectedQuality,
            Format = SelectedFormat,
            DestinationFolder = destinationFolder,
            DownloadPlaylist = downloadPlaylist,
            SelectedTorrentFiles = selectedTorrentFiles,
            ClipStart = kind == DownloadKind.Video ? ClipStart.Trim() : string.Empty,
            ClipEnd = kind == DownloadKind.Video ? ClipEnd.Trim() : string.Empty,
            DownloadSubtitles = kind == DownloadKind.Video && DownloadSubtitles,
            EmbedThumbnail = kind == DownloadKind.Video && EmbedThumbnail,
            Title = string.IsNullOrWhiteSpace(title) ? url : title,
            Uploader = uploader,
            ThumbnailUrl = thumbnailUrl,
            Status = DownloadStatus.Queued,
            StatusDetail = "Ожидание очереди..."
        };

        Downloads.Insert(0, item);
        ShowToast($"Добавлено в загрузчик: {Truncate(item.Title, 44)}");

        if (preResolved is not null)
            _ = RunDownloadItemAsync(item, preResolved);
        else
            ProcessDownloadQueue();

        return true;
    }

    private string? ResolveDestinationFolder()
    {
        if (SaveFolderMode == SaveFolderMode.AskEveryTime)
        {
            var folder = PickFolder("Куда сохранить загрузку?", _settings.LastUsedFolder);
            if (string.IsNullOrWhiteSpace(folder))
                return null;

            _settings.LastUsedFolder = folder;
            _settingsService.SaveSettings(_settings);
            return folder;
        }

        var dest = DefaultDownloadFolder;
        if (string.IsNullOrWhiteSpace(dest))
        {
            dest = PickFolder("Выберите постоянную папку для загрузок", Environment.GetFolderPath(Environment.SpecialFolder.MyVideos));
            if (string.IsNullOrWhiteSpace(dest))
                return null;

            DefaultDownloadFolder = dest;
        }
        return dest;
    }

    private void RestoreSavedQueueEntries(List<SavedQueueEntry> saved)
    {
        foreach (var s in saved)
        {
            Downloads.Add(new DownloadItem
            {
                Url = s.Url,
                Platform = s.Platform,
                Kind = s.Kind,
                Quality = s.Quality,
                Format = s.Format,
                DestinationFolder = s.DestinationFolder,
                DownloadPlaylist = s.DownloadPlaylist,
                SelectedTorrentFiles = s.SelectedTorrentFiles,
                ClipStart = s.ClipStart,
                ClipEnd = s.ClipEnd,
                DownloadSubtitles = s.DownloadSubtitles,
                EmbedThumbnail = s.EmbedThumbnail,
                Title = s.Title,
                Uploader = s.Uploader,
                ThumbnailUrl = s.ThumbnailUrl,
                Status = s.WasPaused ? DownloadStatus.Paused : DownloadStatus.Queued,
                StatusDetail = s.WasPaused ? "На паузе (восстановлено)" : "Восстановлено в очередь"
            });
        }
    }

    private void ProcessDownloadQueue()
    {
        var runningCount = Downloads.Count(d =>
            d.Status is DownloadStatus.FetchingInfo or DownloadStatus.Downloading or DownloadStatus.Merging);

        var availableSlots = MaxConcurrentDownloads - runningCount;
        if (availableSlots <= 0)
            return;

        var nextItems = Downloads
            .Where(d => d.Status == DownloadStatus.Queued)
            .Reverse()
            .Take(availableSlots)
            .ToList();

        foreach (var item in nextItems)
            _ = RunDownloadItemAsync(item, preResolved: null);
    }

    private async Task RunDownloadItemAsync(DownloadItem item, ResolvedTorrentInfo? preResolved)
    {
        item.CancellationTokenSource?.Dispose();
        item.CancellationTokenSource = new CancellationTokenSource();
        var ct = item.CancellationTokenSource.Token;

        item.Status = DownloadStatus.FetchingInfo;
        OnPropertyChanged(nameof(ActiveDownloadsCount));

        try
        {
            switch (item.Kind)
            {
                case DownloadKind.Torrent:
                    await _aria2Service.DownloadTorrentAsync(item, _settings, preResolved, ct);
                    break;
                case DownloadKind.DirectFile:
                    await _directFileService.DownloadFileAsync(item, _settings, ct);
                    break;
                default:
                    await _ytDlpService.DownloadAsync(item, _settings, ct);
                    break;
            }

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

            var doneTitle = Truncate(item.Title, 46);
            ShowToast($"Готово: {doneTitle}");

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
            if (item.Status != DownloadStatus.Paused)
                ShowToast("Загрузка отменена");
        }
        catch (Exception ex)
        {
            ShowToast(Truncate(ex.Message, 85), isError: true);
        }
        finally
        {
            OnPropertyChanged(nameof(ActiveDownloadsCount));
            ProcessDownloadQueue();
        }
    }

    private async Task PauseDownloadAsync(DownloadItem item)
    {
        if (item.Kind == DownloadKind.Torrent && !string.IsNullOrWhiteSpace(item.Aria2Gid))
        {
            await _aria2Service.PauseAsync(item);
            return;
        }

        item.Status = DownloadStatus.Paused;
        item.StatusDetail = "На паузе";
        item.Speed = string.Empty;
        item.Eta = string.Empty;
        item.CancellationTokenSource?.Cancel();
        OnPropertyChanged(nameof(ActiveDownloadsCount));
        ProcessDownloadQueue();
    }

    private async Task ResumeDownloadAsync(DownloadItem item)
    {
        if (item.Kind == DownloadKind.Torrent && !string.IsNullOrWhiteSpace(item.Aria2Gid))
        {
            await _aria2Service.ResumeAsync(item);
            return;
        }

        item.Status = DownloadStatus.Queued;
        item.StatusDetail = "Возобновление...";
        OnPropertyChanged(nameof(ActiveDownloadsCount));
        ProcessDownloadQueue();
    }

    private void CancelDownload(DownloadItem item)
    {
        if (item.Status is DownloadStatus.Queued or DownloadStatus.Paused)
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
        item.Aria2Gid = string.Empty;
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
        var finished = Downloads.Where(d => !d.IsActive && !d.IsPaused).ToList();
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
            await _toolManager.InstallOrUpdateToolsAsync(forceUpdateYtDlp, _vetroffProxy, _settings, progress);
            RefreshToolStatus();
            var version = await _toolManager.GetYtDlpVersionAsync();
            if (!string.IsNullOrWhiteSpace(version))
                YtDlpVersion = version;

            ShowToast("Компоненты успешно установлены и обновлены!");
        }
        catch (Exception ex)
        {
            ToolsInstallStatus = $"Ошибка: {ex.Message}";
            ShowToast("Не удалось скачать компоненты. Попробуйте включить VetrOFF Proxy.", isError: true);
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
        IsAria2Installed = _toolManager.IsAria2Available;
        OnPropertyChanged(nameof(IsVetroffEmbeddedReady));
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
        if (string.IsNullOrWhiteSpace(filePath) || (!File.Exists(filePath) && !Directory.Exists(filePath)))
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

    private void OpenUrlInBrowser(string url)
    {
        if (string.IsNullOrWhiteSpace(url))
            return;

        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch
        {
            ShowToast("Не удалось открыть ссылку", isError: true);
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
            else if (Directory.Exists(filePath))
            {
                OpenFolder(filePath);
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
            await Task.Delay(3500, ct);
            if (!ct.IsCancellationRequested)
                IsToastVisible = false;
        }
        catch (TaskCanceledException)
        {
            // Replaced
        }
    }

    private static string Truncate(string value, int maxLen)
        => value.Length <= maxLen ? value : value[..(maxLen - 1)] + "…";
}
