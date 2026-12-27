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

    public SettingsService()
    {
        _appDataDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "MediaGrabber");
        Directory.CreateDirectory(_appDataDir);

        _settingsPath = Path.Combine(_appDataDir, "settings.json");
        _historyPath = Path.Combine(_appDataDir, "history.json");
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
                    return settings;
                }
            }
        }
        catch
        {
            // Fall back to defaults if settings file is corrupted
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
            // Ignore corrupted history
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
            // Ignore write errors
        }
    }
}
