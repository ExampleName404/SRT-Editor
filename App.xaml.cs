using System.IO;
using System.Windows;
using System.Windows.Threading;

namespace SrtEditor;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        base.OnStartup(e);
    }

    private static void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        string logPath = Path.Combine(AppContext.BaseDirectory, "cache", "crash.log");
        try
        {
            string? directory = Path.GetDirectoryName(logPath);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);
            string entry = $"[{DateTimeOffset.Now:O}]{Environment.NewLine}{e.Exception}{Environment.NewLine}{new string('-', 60)}{Environment.NewLine}";
            File.AppendAllText(logPath, entry);
        }
        catch (Exception)
        {
        }

        MessageBox.Show(
            $"Произошла непредвиденная ошибка.\n\n{e.Exception.Message}\n\nПодробности записаны в:\n{logPath}",
            "SRT Editor",
            MessageBoxButton.OK,
            MessageBoxImage.Error);
    }
}
