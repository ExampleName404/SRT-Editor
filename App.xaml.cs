using System.IO;
using System.Windows;
using System.Windows.Threading;

namespace SrtEditor;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        AppTheme.SetGlassTransparency(EditorPreferences.ReadGlassTransparency(), applyIfActive: false);
        AppTheme.Apply(EditorPreferences.ReadThemeId());
        AppUpdater.CleanupAfterUpdate();
        ShiftToolTip.EnsureRegistered();
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
        base.OnStartup(e);
    }

    private static void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        string logPath = WriteCrashLog(e.Exception, "UI");
        MessageBox.Show(
            $"Произошла непредвиденная ошибка.\n\n{e.Exception.Message}\n\nПодробности записаны в:\n{logPath}",
            "SRT Editor",
            MessageBoxButton.OK,
            MessageBoxImage.Error);
    }

    private static void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e) =>
        WriteCrashLog(e.ExceptionObject, "Background");

    private static string WriteCrashLog(object? exceptionObject, string source)
    {
        string logPath = AppPaths.CrashLogPath;
        try
        {
            string? directory = Path.GetDirectoryName(logPath);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);
            string entry = $"[{DateTimeOffset.Now:O}] [{source}]{Environment.NewLine}{exceptionObject}{Environment.NewLine}{new string('-', 60)}{Environment.NewLine}";
            File.AppendAllText(logPath, entry);
        }
        catch (Exception)
        {
        }

        return logPath;
    }
}
