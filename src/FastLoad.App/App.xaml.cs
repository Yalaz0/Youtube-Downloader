using System.Windows;
using System.IO;
using System.Net.Http;
using FastLoad.App.Services;
using FastLoad.App.ViewModels;
using FastLoad.Infrastructure;

namespace FastLoad.App;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        ThemeManager.StartMonitoring();
        ThemeManager.Apply("System");

        var configuredDataRoot = Environment.GetEnvironmentVariable("FASTLOAD_DATA_ROOT");
        var dataDirectory = !string.IsNullOrWhiteSpace(configuredDataRoot) && Path.IsPathFullyQualified(configuredDataRoot)
            ? Path.GetFullPath(configuredDataRoot)
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FastLoad");
        Directory.CreateDirectory(dataDirectory);

        var processRunner = new ProcessRunner();
        var bootstrapper = new RuntimeBootstrapper(AppContext.BaseDirectory, dataDirectory);
        var runtimeTask = Task.Run(() => bootstrapper.PrepareAsync());
        var engineTask = CreateEngineAsync(runtimeTask, processRunner);
        var deferredEngine = new DeferredMediaDownloadEngine(engineTask);
        var engine = new DownloadEngineAdapter(deferredEngine);
        var queue = new QueueStoreAdapter(new JsonQueueStore(Path.Combine(dataDirectory, "queue.json")));
        var defaultOutput = GetDefaultOutputDirectory();
        var preferences = new PreferencesStoreAdapter(
            new JsonPreferencesStore(Path.Combine(dataDirectory, "preferences.json")), defaultOutput);
        var localization = new LocalizationService();
        var uiPreferences = new JsonUiPreferencesStore(Path.Combine(dataDirectory, "ui-preferences.json"));
        var thumbnails = new ThumbnailService(Path.Combine(dataDirectory, "cache", "thumbnails"));
        var viewModel = new MainWindowViewModel(engine, queue, preferences, new DesktopServices(),
            localization, uiPreferences, thumbnails, engine);

        MainWindow = new MainWindow(viewModel);
        MainWindow.Show();

        _ = CheckEngineUpdateAsync(runtimeTask, processRunner, dataDirectory);
    }

    private static string GetDefaultOutputDirectory()
    {
        var applicationDirectory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(AppContext.BaseDirectory));
        var parent = Directory.GetParent(applicationDirectory)?.FullName;
        return parent is not null && Path.GetFileName(applicationDirectory).Equals("FastLoad - Çalıştır", StringComparison.OrdinalIgnoreCase)
            ? Path.Combine(parent, "İndirilen Videolar")
            : Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
    }

    private static async Task<IMediaDownloadEngine> CreateEngineAsync(Task<string> runtimeTask, IProcessRunner runner)
    {
        var runtimeDirectory = await runtimeTask.ConfigureAwait(false);
        return new YtDlpMediaDownloadEngine(runner, new ToolLocator(runtimeDirectory));
    }

    private static async Task CheckEngineUpdateAsync(Task<string> runtimeTask, IProcessRunner runner, string dataDirectory)
    {
        try
        {
            var currentRoot = await runtimeTask.ConfigureAwait(false);
            var runtimeRoot = Path.Combine(dataDirectory, "runtime");
            if (!currentRoot.StartsWith(Path.GetFullPath(runtimeRoot) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return;
            using var httpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(45) };
            var updater = new YtDlpUpdateService(httpClient, runner, runtimeRoot, currentRoot,
                Path.Combine(dataDirectory, "engine-update.json"));
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            await updater.CheckAsync(cancellationToken: timeout.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            try
            {
                var logDirectory = Path.Combine(dataDirectory, "logs");
                Directory.CreateDirectory(logDirectory);
                await File.AppendAllTextAsync(Path.Combine(logDirectory, "engine.log"),
                    $"{DateTimeOffset.UtcNow:u} Engine preparation/update failed: {ex.Message}{Environment.NewLine}").ConfigureAwait(false);
            }
            catch (Exception) { }
        }
    }
}
