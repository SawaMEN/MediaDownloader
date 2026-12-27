using System.IO;
using System.Text.Json;
using MediaGrabber.Models;

namespace MediaGrabber.Services;

public sealed class SettingsService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly string _appDataDir;
    private readonly string _settingsPath;
    private readonly string _historyPath;
    private readonly string _queuePath;

    public SettingsService()
    {
        _appDataDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "MediaGrabber");
        Directory.CreateDirectory(_appDataDir);

        _settingsPath = Path.Combine(_appDataDir, "settings.json");
        _historyPath = Path.Combine(_appDataDir, "history.json");
        _queuePath = Path.Combine(_appDataDir, "queue.json");
    }

    public AppSettings LoadSettings()
    {
        try
        {
            if (File.Exists(_settingsPath))
            {
                var json = File.ReadAllText(_settingsPath);
                var settings = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
                if (settings is not null)
                {
                    if (string.IsNullOrWhiteSpace(settings.DefaultDownloadFolder))
                        settings.DefaultDownloadFolder = new AppSettings().DefaultDownloadFolder;
                    if (string.IsNullOrWhiteSpace(settings.LastUsedFolder))
                        settings.LastUsedFolder = settings.DefaultDownloadFolder;
                    if (string.IsNullOrWhiteSpace(settings.FilenameTemplate))
                        settings.FilenameTemplate = "%(title)s.%(ext)s";
                    settings.MaxConcurrentDownloads = Math.Clamp(settings.MaxConcurrentDownloads, 1, 4);
                    settings.SpeedLimitMBps = Math.Clamp(settings.SpeedLimitMBps, 0, 500);
                    settings.VetroffProfiles ??= new List<VetroffServerProfile>();

                    // Migrate legacy single VetroffLink into VetroffProfiles list automatically
                    if (!string.IsNullOrWhiteSpace(settings.VetroffLink) && settings.VetroffProfiles.Count == 0)
                    {
                        var info = VetroffLinkParser.Parse(settings.VetroffLink);
                        if (info.IsValid)
                        {
                            var migrated = new VetroffServerProfile
                            {
                                Name = info.PrimaryServer,
                                Link = VetroffLinkParser.ExtractLink(settings.VetroffLink),
                                ServerHost = info.PrimaryServer,
                                Transport = info.Transport
                            };
                            settings.VetroffProfiles.Add(migrated);
                            settings.SelectedVetroffProfileId = migrated.Id;
                        }
                    }

                    return settings;
                }
            }
        }
        catch
        {
            // Fall back to defaults
        }

        return new AppSettings();
    }

    public void SaveSettings(AppSettings settings)
    {
        try
        {
            Directory.CreateDirectory(_appDataDir);
            var json = JsonSerializer.Serialize(settings, JsonOptions);
            File.WriteAllText(_settingsPath, json);
        }
        catch
        {
            // Ignore write errors
        }
    }

    public List<HistoryEntry> LoadHistory()
    {
        try
        {
            if (File.Exists(_historyPath))
            {
                var json = File.ReadAllText(_historyPath);
                return JsonSerializer.Deserialize<List<HistoryEntry>>(json, JsonOptions) ?? new List<HistoryEntry>();
            }
        }
        catch
        {
            // Ignore
        }

        return new List<HistoryEntry>();
    }

    public void SaveHistory(IEnumerable<HistoryEntry> entries)
    {
        try
        {
            Directory.CreateDirectory(_appDataDir);
            var list = entries.Take(300).ToList();
            var json = JsonSerializer.Serialize(list, JsonOptions);
            File.WriteAllText(_historyPath, json);
        }
        catch
        {
            // Ignore
        }
    }

    public List<SavedQueueEntry> LoadQueue()
    {
        try
        {
            if (File.Exists(_queuePath))
            {
                var json = File.ReadAllText(_queuePath);
                return JsonSerializer.Deserialize<List<SavedQueueEntry>>(json, JsonOptions) ?? new List<SavedQueueEntry>();
            }
        }
        catch
        {
            // Ignore
        }

        return new List<SavedQueueEntry>();
    }

    public void SaveQueue(IEnumerable<DownloadItem> items)
    {
        try
        {
            Directory.CreateDirectory(_appDataDir);
            var pending = items
                .Where(d => d.IsActive || d.IsPaused)
                .Select(d => new SavedQueueEntry
                {
                    Url = d.Url,
                    Platform = d.Platform,
                    Kind = d.Kind,
                    Quality = d.Quality,
                    Format = d.Format,
                    DestinationFolder = d.DestinationFolder,
                    DownloadPlaylist = d.DownloadPlaylist,
                    SelectedTorrentFiles = d.SelectedTorrentFiles,
                    ClipStart = d.ClipStart,
                    ClipEnd = d.ClipEnd,
                    DownloadSubtitles = d.DownloadSubtitles,
                    EmbedThumbnail = d.EmbedThumbnail,
                    Title = d.Title,
                    Uploader = d.Uploader,
                    ThumbnailUrl = d.ThumbnailUrl,
                    WasPaused = d.IsPaused
                })
                .ToList();

            var json = JsonSerializer.Serialize(pending, JsonOptions);
            File.WriteAllText(_queuePath, json);
        }
        catch
        {
            // Ignore
        }
    }
}
