using System.IO;
using System.Text;
using System.Windows;

namespace MediaGrabber;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        DispatcherUnhandledException += (_, args) =>
        {
            ReportFailure(args.Exception);
            args.Handled = true;
            Shutdown(1);
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception error)
                WriteFailure(error);
        };
        try
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            base.OnStartup(e);
        }
        catch (Exception error)
        {
            ReportFailure(error);
            Shutdown(1);
        }
    }

    private static string WriteFailure(Exception error)
    {
        var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MediaGrabber", "startup-error.log");
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.AppendAllText(path, $"{DateTimeOffset.Now:O}{Environment.NewLine}{error}{Environment.NewLine}");
            return path;
        }
        catch { return "Не удалось записать журнал."; }
    }

    private static void ReportFailure(Exception error)
    {
        var path = WriteFailure(error);
        MessageBox.Show($"Ошибка MediaGrabber: {error.Message}\n\nЖурнал: {path}", "MediaGrabber", MessageBoxButton.OK, MessageBoxImage.Error);
    }
}
