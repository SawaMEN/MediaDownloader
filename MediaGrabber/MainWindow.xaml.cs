using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using MediaGrabber.Services;
using MediaGrabber.ViewModels;

namespace MediaGrabber;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;
    private readonly TrayIconService _trayIcon = new();
    private bool _forceExit;
    private bool _shownTrayHint;

    public MainWindow()
    {
        InitializeComponent();
        _viewModel = new MainViewModel();
        DataContext = _viewModel;

        _viewModel.TrayNotificationRequested += (title, message) =>
        {
            Dispatcher.InvokeAsync(() =>
            {
                if (!IsVisible || WindowState == WindowState.Minimized)
                    _trayIcon.ShowBalloon(title, message);
            });
        };

        _trayIcon.RestoreRequested += () => Dispatcher.InvokeAsync(RestoreFromTray);
        _trayIcon.ContextMenuRequested += () => Dispatcher.InvokeAsync(ShowTrayContextMenu);
    }

    private void Window_SourceInitialized(object? sender, EventArgs e)
    {
        _trayIcon.Attach(this);
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        await _viewModel.InitializeAsync();
    }

    private void Window_Activated(object? sender, EventArgs e)
    {
        _viewModel.TryAutoPasteFromClipboard();
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (!_forceExit && _viewModel.MinimizeToTrayOnClose)
        {
            e.Cancel = true;
            HideToTray();
            return;
        }

        _trayIcon.Dispose();
        _viewModel.Shutdown();
    }

    private void HideToTray()
    {
        Hide();
        if (!_shownTrayHint)
        {
            _shownTrayHint = true;
            _trayIcon.ShowBalloon("MediaGrabber работает в фоне", "Загрузки продолжаются. Нажмите на иконку в трее, чтобы открыть окно.");
        }
    }

    private void RestoreFromTray()
    {
        Show();
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;
        Activate();
    }

    private void ShowTrayContextMenu()
    {
        var menu = new ContextMenu();

        var openItem = new MenuItem { Header = "Открыть MediaGrabber" };
        openItem.Click += (_, _) => RestoreFromTray();
        menu.Items.Add(openItem);

        var vpnItem = new MenuItem
        {
            Header = _viewModel.IsVetroffConnected ? "Отключить VetrOFF VPN" : "Подключить VetrOFF VPN"
        };
        vpnItem.Click += (_, _) =>
        {
            if (_viewModel.ToggleVetroffCommand.CanExecute(null))
                _viewModel.ToggleVetroffCommand.Execute(null);
        };
        menu.Items.Add(vpnItem);

        menu.Items.Add(new Separator());

        var exitItem = new MenuItem { Header = "Выход" };
        exitItem.Click += (_, _) =>
        {
            _forceExit = true;
            Close();
        };
        menu.Items.Add(exitItem);

        menu.IsOpen = true;
    }

    private void HideToTrayButton_Click(object sender, RoutedEventArgs e) => HideToTray();

    private void MinimizeButton_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void MaximizeButton_Click(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState == WindowState.Maximized
            ? WindowState.Normal
            : WindowState.Maximized;
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();

    private async void NnmLoginButton_Click(object sender, RoutedEventArgs e)
    {
        var password = NnmPasswordBox.Password;
        NnmPasswordBox.Clear();
        await _viewModel.LoginNnmClubAsync(password);
    }

    private void UrlTextBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && _viewModel.StartDownloadCommand.CanExecute(null))
        {
            _viewModel.StartDownloadCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void CatalogSearchBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && _viewModel.SearchCatalogCommand.CanExecute(null))
        {
            _viewModel.SearchCatalogCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop) ||
            e.Data.GetDataPresent(DataFormats.UnicodeText) ||
            e.Data.GetDataPresent(DataFormats.Text))
        {
            e.Effects = DragDropEffects.Copy;
        }
        else
        {
            e.Effects = DragDropEffects.None;
        }
        e.Handled = true;
    }

    private void Window_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop) &&
            e.Data.GetData(DataFormats.FileDrop) is string[] files &&
            files.Length > 0)
        {
            _viewModel.HandleDroppedFiles(files);
            return;
        }

        string? dropped = null;
        if (e.Data.GetDataPresent(DataFormats.UnicodeText))
            dropped = e.Data.GetData(DataFormats.UnicodeText) as string;
        else if (e.Data.GetDataPresent(DataFormats.Text))
            dropped = e.Data.GetData(DataFormats.Text) as string;

        if (!string.IsNullOrWhiteSpace(dropped))
            _viewModel.HandleDroppedText(dropped);
    }
}
