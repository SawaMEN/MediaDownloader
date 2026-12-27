using System.Windows;
using System.Windows.Controls;
using MediaGrabber.Services;

namespace MediaGrabber;

public partial class TorrentFilePickerWindow : Window
{
    private readonly List<TorrentFileEntry> _allFiles;

    public string SelectedFileIndices { get; private set; } = string.Empty;

    public TorrentFilePickerWindow(string torrentName, List<TorrentFileEntry> files)
    {
        InitializeComponent();
        _allFiles = files;
        TorrentTitleText.Text = string.IsNullOrWhiteSpace(torrentName) ? "Содержимое торрента" : torrentName;
        FilesList.ItemsSource = _allFiles;
        UpdateSummary();
    }

    private void UpdateSummary()
    {
        var selected = _allFiles.Where(f => f.IsSelected).ToList();
        long totalBytes = selected.Sum(f => f.LengthBytes);
        SelectionSummaryText.Text = $"Выбрано {selected.Count} из {_allFiles.Count} файлов  •  {TorrentFileEntry.FormatBytes(totalBytes)}";
        ConfirmButton.IsEnabled = selected.Count > 0;
    }

    private void FileCheck_Changed(object sender, RoutedEventArgs e) => UpdateSummary();

    private void SelectAll_Click(object sender, RoutedEventArgs e)
    {
        foreach (var f in GetVisibleFiles())
            f.IsSelected = true;
        UpdateSummary();
    }

    private void DeselectAll_Click(object sender, RoutedEventArgs e)
    {
        foreach (var f in GetVisibleFiles())
            f.IsSelected = false;
        UpdateSummary();
    }

    private void FilterBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        var q = FilterBox.Text.Trim();
        FilterPlaceholder.Visibility = string.IsNullOrEmpty(q) ? Visibility.Visible : Visibility.Collapsed;
        FilesList.ItemsSource = string.IsNullOrEmpty(q)
            ? _allFiles
            : _allFiles.Where(f => f.RelativePath.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    private IEnumerable<TorrentFileEntry> GetVisibleFiles()
        => FilesList.ItemsSource as IEnumerable<TorrentFileEntry> ?? _allFiles;

    private void Confirm_Click(object sender, RoutedEventArgs e)
    {
        var selected = _allFiles.Where(f => f.IsSelected).ToList();
        if (selected.Count == 0)
            return;

        SelectedFileIndices = selected.Count == _allFiles.Count
            ? string.Empty
            : string.Join(",", selected.Select(f => f.Index));

        DialogResult = true;
        Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
