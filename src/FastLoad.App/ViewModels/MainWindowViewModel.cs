using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using System.Windows.Threading;
using FastLoad.App.Services;
using FastLoad.Core;

namespace FastLoad.App.ViewModels;

public sealed class MainWindowViewModel : ObservableObject, IDisposable
{
    private readonly IDownloadEngine _engine;
    private readonly IQueueStore _queueStore;
    private readonly IPreferencesStore _preferencesStore;
    private readonly IDesktopServices _desktop;
    private readonly ILocalizationService _localization;
    private readonly IUiPreferencesStore? _uiPreferencesStore;
    private readonly IThumbnailService? _thumbnails;
    private readonly IPreviewProvider _previewProvider;
    private readonly DispatcherTimer _uiTimer;
    private readonly DispatcherTimer _previewTimer;
    private readonly Dictionary<Guid, CancellationTokenSource> _running = [];
    private readonly Dictionary<Guid, Task> _activeTasks = [];
    private readonly Dictionary<Guid, Task> _preparationTasks = [];
    private readonly HashSet<Guid> _pauseRequested = [];
    private readonly SemaphoreSlim _saveGate = new(1, 1);
    private SemaphoreSlim _downloadSlots = new(2, 2);
    private readonly SemaphoreSlim _metadataSlots = new(4, 4);
    private readonly CancellationTokenSource _lifetimeCancellation = new();
    private string _inputText = string.Empty;
    private string _outputDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
    private string _message = string.Empty;
    private bool _messageIsError;
    private SelectionOption<MediaFormat> _selectedFormat;
    private SelectionOption<Quality> _selectedQuality;
    private string _selectedConcurrency = "Auto";
    private string _selectedTheme = "System";
    private string _selectedPlaylistMode = "This video";
    private string _selectedLanguage;
    private string _selectedDisplayQuality = "Best available";
    private bool _autoStart = true;
    private QueueItemViewModel? _selectedItem;
    private double _globalPercent;
    private bool _isGlobalIndeterminate;
    private string _footerSummary = "0 completed / 0 total";
    private string _completedMetric = "0 / 0";
    private string _activeMetric = "0";
    private string _speedMetric = "0 B/s";
    private string _overallMetric = "--";
    private bool _initialized;
    private bool _persistencePending;
    private DateTime _lastProgressSaveUtc = DateTime.MinValue;
    private CancellationTokenSource? _previewCancellation;
    private PreviewData? _resolvedPreview;
    private int _previewGeneration;
    private Task? _previewTask;
    private bool _isShuttingDown;
    private bool _hasUnavailableIntakeQuality;
    private readonly Queue<double> _throughputSamples = new(240);
    private IReadOnlyList<double> _throughputHistory = Array.Empty<double>();
    private string _throughputToolTip = "0 B/s";

    public MainWindowViewModel(IDownloadEngine engine, IQueueStore queueStore,
        IPreferencesStore preferencesStore, IDesktopServices desktop,
        ILocalizationService? localization = null, IUiPreferencesStore? uiPreferencesStore = null,
        IThumbnailService? thumbnails = null, IPreviewProvider? previewProvider = null)
    {
        _engine = engine; _queueStore = queueStore; _preferencesStore = preferencesStore; _desktop = desktop;
        _localization = localization ?? new LocalizationService("en-US");
        _uiPreferencesStore = uiPreferencesStore;
        _thumbnails = thumbnails;
        _previewProvider = previewProvider ?? new NullPreviewProvider();
        _selectedLanguage = _localization.Language;
        _selectedDisplayQuality = _localization["BestAvailable"];
        DisplayQualityOptions.Add(_selectedDisplayQuality);
        DisplayQualityOptions.Add("1080p");
        DisplayQualityOptions.Add("720p");
        Formats = [new("MP4 video", MediaFormat.Mp4)];
        Qualities = [new("Best available", Quality.BestAvailable), new("1080p", Quality.P1080), new("720p", Quality.P720)];
        _selectedFormat = Formats[0]; _selectedQuality = Qualities[0];
        PasteCommand = new RelayCommand(Paste);
        AddAndDownloadCommand = new AsyncRelayCommand(AddAndDownloadAsync, () => !string.IsNullOrWhiteSpace(InputText) && !_hasUnavailableIntakeQuality, SetError);
        ChooseOutputFolderCommand = new AsyncRelayCommand(ChooseOutputFolderAsync, onError: SetError);
        StartAllCommand = new AsyncRelayCommand(StartAllAsync, () => Items.Any(CanStart), SetError);
        PauseResumeAllCommand = new AsyncRelayCommand(PauseResumeAllAsync, () => GlobalPauseState.CanExecute, SetError);
        CancelAllCommand = new RelayCommand(CancelAll, () => _running.Count > 0);
        ClearCompletedCommand = new RelayCommand(ClearCompleted, () => Items.Any(x => x.Status == QueueStatus.Completed));
        SelectVideoCommand = new RelayCommand(SelectVideo);
        SelectAudioCommand = new RelayCommand(SelectAudio);
        _uiTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(125) };
        _uiTimer.Tick += OnUiTick;
        _uiTimer.Start();
        _previewTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(300) };
        _previewTimer.Tick += OnPreviewTimerTick;
        _localization.LanguageChanged += OnLanguageChanged;
    }

    public ObservableCollection<QueueItemViewModel> Items { get; } = [];
    public IReadOnlyList<SelectionOption<MediaFormat>> Formats { get; }
    public IReadOnlyList<SelectionOption<Quality>> Qualities { get; }
    public IReadOnlyList<string> ConcurrencyOptions => [_localization["Auto"], "1", "2", "3", "4"];
    public IReadOnlyList<string> ThemeOptions => [_localization["System"], _localization["Light"], _localization["Dark"]];
    public IReadOnlyList<string> PlaylistOptions => [_localization["ThisVideo"], _localization["EntirePlaylist"]];
    public IReadOnlyList<string> LanguageOptions => [_localization["English"], _localization["Turkish"]];
    public ObservableCollection<string> DisplayQualityOptions { get; } = [];
    public PreviewState Preview { get; } = new();
    public ICommand PasteCommand { get; }
    public ICommand AddAndDownloadCommand { get; }
    public ICommand ChooseOutputFolderCommand { get; }
    public ICommand StartAllCommand { get; }
    public ICommand PauseResumeAllCommand { get; }
    public ICommand CancelAllCommand { get; }
    public ICommand ClearCompletedCommand { get; }
    public ICommand SelectVideoCommand { get; }
    public ICommand SelectAudioCommand { get; }

    public string InputText
    {
        get => _inputText;
        set
        {
            if (!SetProperty(ref _inputText, value)) return;
            _previewTimer.Stop();
            Interlocked.Increment(ref _previewGeneration);
            _previewCancellation?.Cancel();
            if (value.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Length == 1 && !string.IsNullOrWhiteSpace(value))
                _previewTimer.Start();
            else Preview.IsVisible = false;
            RaiseCommandStates();
        }
    }
    public string OutputDirectory { get => _outputDirectory; private set => SetProperty(ref _outputDirectory, value); }
    public string Message => _message;
    public bool MessageIsError { get => _messageIsError; private set => SetProperty(ref _messageIsError, value); }
    public SelectionOption<MediaFormat> SelectedFormat
    {
        get => _selectedFormat;
        set
        {
            if (!SetProperty(ref _selectedFormat, value)) return;
            OnPropertyChanged(nameof(IsVideoSelected)); OnPropertyChanged(nameof(IsAudioSelected));
        }
    }
    public SelectionOption<Quality> SelectedQuality { get => _selectedQuality; set => SetProperty(ref _selectedQuality, value); }
    public string? SelectedDisplayQuality
    {
        get => _selectedDisplayQuality;
        set
        {
            if (string.IsNullOrWhiteSpace(value) || !SetProperty(ref _selectedDisplayQuality, value)) return;
            SelectedQuality = value switch { "1080p" => Qualities[1], "720p" => Qualities[2], _ => Qualities[0] };
            _hasUnavailableIntakeQuality = Preview.IsVisible && IsVideoSelected && value.EndsWith('p') && !Preview.Qualities.Contains(value);
            RaiseCommandStates();
        }
    }
    public string SelectedConcurrency
    {
        get => _selectedConcurrency;
        set
        {
            if (!SetProperty(ref _selectedConcurrency, value)) return;
            if (_running.Count == 0) ResetSlots();
            _ = SavePreferencesSafeAsync();
        }
    }
    public string SelectedTheme
    {
        get => _selectedTheme;
        set { if (SetProperty(ref _selectedTheme, value)) { ThemeManager.Apply(value); _ = SaveUiPreferencesSafeAsync(); OnPropertyChanged(nameof(IsSystemTheme)); OnPropertyChanged(nameof(IsLightTheme)); OnPropertyChanged(nameof(IsDarkTheme)); } }
    }
    public string? SelectedThemeDisplay
    {
        get => _localization[SelectedTheme];
        set { if (!string.IsNullOrWhiteSpace(value)) SelectedTheme = value == _localization["Dark"] ? "Dark" : value == _localization["Light"] ? "Light" : "System"; }
    }
    public string SelectedLanguage
    {
        get => _selectedLanguage;
        set { if (SetProperty(ref _selectedLanguage, value)) { _localization.SetLanguage(value); _ = SaveUiPreferencesSafeAsync(); } }
    }
    public string? SelectedLanguageDisplay
    {
        get => SelectedLanguage.StartsWith("tr", StringComparison.OrdinalIgnoreCase) ? _localization["Turkish"] : _localization["English"];
        set { if (!string.IsNullOrWhiteSpace(value)) SelectedLanguage = value == _localization["Turkish"] ? "tr-TR" : "en-US"; }
    }
    public bool AutoStart
    {
        get => _autoStart;
        set
        {
            if (!SetProperty(ref _autoStart, value)) return;
            OnPropertyChanged(nameof(AddDownloadText));
            _ = SaveUiPreferencesSafeAsync();
        }
    }
    public bool IsVideoSelected => SelectedFormat.Value != MediaFormat.Mp3Audio;
    public bool IsAudioSelected => SelectedFormat.Value == MediaFormat.Mp3Audio;
    public bool IsSystemTheme => SelectedTheme == "System";
    public bool IsLightTheme => SelectedTheme == "Light";
    public bool IsDarkTheme => SelectedTheme == "Dark";
    public string SelectedPlaylistMode { get => _selectedPlaylistMode; set => SetProperty(ref _selectedPlaylistMode, value); }
    public string? SelectedPlaylistDisplay
    {
        get => _localization[SelectedPlaylistMode == "Entire playlist" ? "EntirePlaylist" : "ThisVideo"];
        set { if (!string.IsNullOrWhiteSpace(value)) SelectedPlaylistMode = value == _localization["EntirePlaylist"] ? "Entire playlist" : "This video"; }
    }
    public string? SelectedConcurrencyDisplay
    {
        get => SelectedConcurrency == "Auto" ? _localization["Auto"] : SelectedConcurrency;
        set { if (!string.IsNullOrWhiteSpace(value)) SelectedConcurrency = value == _localization["Auto"] ? "Auto" : value; }
    }
    public QueueItemViewModel? SelectedItem { get => _selectedItem; set => SetProperty(ref _selectedItem, value); }
    public bool HasItems => Items.Count > 0;
    public double GlobalPercent { get => _globalPercent; private set => SetProperty(ref _globalPercent, value); }
    public bool IsGlobalIndeterminate { get => _isGlobalIndeterminate; private set => SetProperty(ref _isGlobalIndeterminate, value); }
    public string FooterSummary { get => _footerSummary; private set => SetProperty(ref _footerSummary, value); }
    public string CompletedMetric { get => _completedMetric; private set => SetProperty(ref _completedMetric, value); }
    public string ActiveMetric { get => _activeMetric; private set => SetProperty(ref _activeMetric, value); }
    public string SpeedMetric { get => _speedMetric; private set => SetProperty(ref _speedMetric, value); }
    public string OverallMetric { get => _overallMetric; private set => SetProperty(ref _overallMetric, value); }
    public IReadOnlyList<double> ThroughputHistory { get => _throughputHistory; private set => SetProperty(ref _throughputHistory, value); }
    public string ThroughputToolTip { get => _throughputToolTip; private set => SetProperty(ref _throughputToolTip, value); }
    public string PauseResumeAllText => GlobalPauseState.Label switch
    {
        "Resume all" => _localization["ResumeAll"],
        "Finalizing" => _localization["Finalizing"],
        _ => _localization["PauseAll"]
    };
    public string AppSubtitle => _localization["AppSubtitle"];
    public string ChooseFolderText => _localization["ChooseFolder"];
    public string PasteText => _localization["Paste"];
    public string InputLabel => _localization["InputLabel"];
    public string InputHint => _localization["InputHint"];
    public string AddDownloadText => _localization[AutoStart ? "AddDownload" : "AddQueue"];
    public string VideoText => _localization["Video"];
    public string AudioText => _localization["Audio"];
    public string AudioQualityNote => _localization["AudioQualityNote"];
    public string QueueText => _localization["Queue"];
    public string EmptyTitle => _localization["EmptyTitle"];
    public string EmptyBody => _localization["EmptyBody"];
    public string StartAllText => _localization["StartAll"];
    public string CancelAllText => _localization["CancelAll"];
    public string ClearCompletedText => _localization["ClearCompleted"];
    public string LegalNotice => _localization["LegalNotice"];
    public string SettingsText => _localization["Settings"];
    public string AppearanceText => _localization["Appearance"];
    public string LanguageText => _localization["Language"];
    public string ConcurrencyText => _localization["Concurrency"];
    public string AddOnlyText => _localization["AddOnly"];
    public string QualityText => _localization["Quality"];
    public string OutputFormatText => _localization["OutputFormat"];
    public string PlaylistText => _localization["Playlist"];
    public string OverallProgressText => _localization["OverallProgress"];
    public string CompletedLabel => _localization["CompletedLabel"];
    public string ActiveLabel => _localization["ActiveLabel"];
    public string TotalSpeedLabel => _localization["TotalSpeed"];
    public string ThroughputText => _localization["Throughput"];
    public string ThumbnailText => _localization["Thumbnail"];
    public string TechnicalDetailsText => _localization["TechnicalDetails"];
    public string WindowAutomationText => _localization["WindowAutomation"];
    public string HeaderAutomationText => _localization["HeaderAutomation"];
    public string PreviewAutomationText => _localization["PreviewAutomation"];
    public string PreviewThumbnailAutomationText => _localization["PreviewThumbnailAutomation"];
    private bool HasPausableRunning => _running.Keys.Any(id => Items.FirstOrDefault(x => x.Id == id)?.Status is not (QueueStatus.Merging or QueueStatus.Converting));
    private GlobalControlState GlobalPauseState => CalculateGlobalControlState(_running.Count, HasPausableRunning, Items.Any(x => x.Status == QueueStatus.Paused));

    internal static GlobalControlState CalculateGlobalControlState(int runningCount, bool hasPausableRunning, bool hasPaused) =>
        hasPausableRunning ? new("Stop all", true) :
        hasPaused ? new("Resume all", true) :
        runningCount > 0 ? new("Finalizing", false) : new("Stop all", false);

    public async Task InitializeAsync()
    {
        if (_initialized) return;
        _initialized = true;
        try
        {
            if (_uiPreferencesStore is not null)
            {
                var uiPreferences = await _uiPreferencesStore.LoadAsync();
                _autoStart = uiPreferences.AutoStart;
                SelectedTheme = uiPreferences.Theme is "Light" or "Dark" ? uiPreferences.Theme : "System";
                SelectedLanguage = string.IsNullOrWhiteSpace(uiPreferences.Language) ? _localization.Language : uiPreferences.Language;
                OnPropertyChanged(nameof(AutoStart));
            }
            var preferences = await _preferencesStore.LoadAsync();
            if (!string.IsNullOrWhiteSpace(preferences.OutputDirectory)) OutputDirectory = preferences.OutputDirectory;
            SelectedConcurrency = preferences.ConcurrentDownloads is >= 1 and <= 4 ? preferences.ConcurrentDownloads.ToString() : "Auto";
            foreach (var item in await _queueStore.LoadAsync()) Items.Add(CreateItem(item));
            Renumber(); UpdateSummary();
        }
        catch (Exception ex) { SetError(ex); }
    }

    private void Paste()
    {
        var text = _desktop.GetClipboardText();
        if (string.IsNullOrWhiteSpace(text)) { SetMessage(_localization["NoClipboardText"], true); return; }
        InputText = text; SetMessage(string.Empty, false);
        _previewTimer.Stop();
        _previewTask = ResolvePreviewAsync(text);
    }

    private async Task AddAndDownloadAsync()
    {
        var parsed = YouTubeUrl.ParseMany(InputText, Items.Select(x => x.Url));
        if (parsed.Valid.Count == 0)
        {
            SetMessage(parsed.Invalid.Count > 0 ? _localization["InvalidLinks"] : _localization["Duplicates"], true);
            return;
        }

        var added = new List<QueueItemViewModel>();
        var seen = new HashSet<string>(Items.Select(x => YouTubeUrl.CanonicalKey(x.Url)), StringComparer.OrdinalIgnoreCase);
        var playlistOnlySkipped = 0;
        foreach (var uri in parsed.Valid)
        {
            if (SelectedPlaylistMode == "Entire playlist" && YouTubeUrl.GetPlaylistId(uri) is not null)
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
                foreach (var entry in await _engine.GetPlaylistEntriesAsync(uri.AbsoluteUri, timeout.Token))
                {
                    if (!seen.Add(YouTubeUrl.CanonicalKey(entry.Url))) continue;
                    AddEntry(entry.Url, entry.MediaId, entry.Title, added);
                }
                continue;
            }

            var mediaId = YouTubeUrl.ExtractMediaId(uri);
            if (mediaId is null) { playlistOnlySkipped++; continue; }
            if (!seen.Add(YouTubeUrl.CanonicalKey(uri.AbsoluteUri))) continue;
            AddEntry(uri.AbsoluteUri, mediaId, mediaId, added);
        }
        if (added.Count == 0)
        {
            SetMessage(_localization[playlistOnlySkipped > 0 ? "PlaylistChoiceRequired" : "NoNewVideos"], true);
            return;
        }
        InputText = string.Empty;
        SetMessage(parsed.Invalid.Count > 0 || parsed.DuplicateCount > 0
            ? string.Format(CultureInfo.CurrentCulture, _localization["AddedWithSkipped"], added.Count, parsed.Invalid.Count, parsed.DuplicateCount)
            : string.Format(CultureInfo.CurrentCulture, _localization["AddedDownloads"], added.Count), false);
        OnPropertyChanged(nameof(HasItems)); UpdateSummary();
        await SaveQueueSafeAsync();
        foreach (var item in added) TrackPreparation(item, AutoStart);
    }

    private void AddEntry(string url, string mediaId, string title, ICollection<QueueItemViewModel> added)
    {
        var outputMode = IsAudioSelected ? OutputMode.AudioMp3 : OutputMode.VideoMp4;
        var videoHeight = outputMode == OutputMode.VideoMp4 ? ParseVideoHeight(SelectedDisplayQuality) : null;
        var audioBitrate = outputMode == OutputMode.AudioMp3 ? ParseAudioBitrate(SelectedDisplayQuality) : AudioBitrate.Best;
        var legacyQuality = videoHeight switch { 1080 => Quality.P1080, 720 => Quality.P720, _ => outputMode == OutputMode.AudioMp3 ? Quality.AudioOnly : Quality.BestAvailable };
        var legacyFormat = outputMode == OutputMode.AudioMp3 ? MediaFormat.Mp3Audio : MediaFormat.Mp4Video;
        var model = new QueueItem(Guid.NewGuid(), Items.Count + 1, url, mediaId,
            title, QueueStatus.Queued, legacyFormat, legacyQuality,
            OutputDirectory, AddedAt: DateTimeOffset.UtcNow, OutputMode: outputMode,
            VideoHeight: videoHeight, AudioBitrate: audioBitrate);
        var viewModel = CreateItem(model);
        if (_resolvedPreview is not null && YouTubeUrl.CanonicalKey(_resolvedPreview.Url) == YouTubeUrl.CanonicalKey(url))
            viewModel.ApplyPreview(_resolvedPreview);
        Items.Add(viewModel);
        added.Add(viewModel);
    }

    private async Task ChooseOutputFolderAsync()
    {
        var selected = _desktop.ChooseFolder(OutputDirectory);
        if (string.IsNullOrWhiteSpace(selected)) return;
        OutputDirectory = selected;
        await SavePreferencesSafeAsync();
    }

    private Task StartAllAsync() => Task.WhenAll(Items.Where(CanStart).Select(StartItemAsync));

    private async Task PrepareQueuedItemAsync(QueueItemViewModel item, bool startAfterMetadata)
    {
        if (_isShuttingDown) return;
        if (_resolvedPreview is null || YouTubeUrl.CanonicalKey(_resolvedPreview.Url) != YouTubeUrl.CanonicalKey(item.Url))
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token, _lifetimeCancellation.Token);
            var metadataSlotAcquired = false;
            try
            {
                await _metadataSlots.WaitAsync(linked.Token);
                metadataSlotAcquired = true;
                var preview = await _previewProvider.ResolveAsync(item.Url, linked.Token);
                if (preview is not null && !_isShuttingDown) item.ApplyPreview(preview);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { item.SetMetadataWarning(ex.Message); }
            finally { if (metadataSlotAcquired) _metadataSlots.Release(); }
            if (!_isShuttingDown) await SaveQueueSafeAsync();
        }
        if (!_isShuttingDown && startAfterMetadata && item.Status == QueueStatus.Queued) await StartItemAsync(item);
    }

    private void TrackPreparation(QueueItemViewModel item, bool startAfterMetadata)
    {
        if (_isShuttingDown || _preparationTasks.ContainsKey(item.Id)) return;
        var operation = PrepareQueuedItemAsync(item, startAfterMetadata);
        _preparationTasks[item.Id] = operation;
        _ = RemovePreparationWhenCompleteAsync(item.Id, operation);
    }

    private async Task RemovePreparationWhenCompleteAsync(Guid id, Task operation)
    {
        try { await operation; }
        finally { _preparationTasks.Remove(id); }
    }

    private Task PauseResumeAllAsync()
    {
        if (HasPausableRunning)
        {
            foreach (var pair in _running.ToArray())
            {
                var item = Items.FirstOrDefault(x => x.Id == pair.Key);
                if (item?.Status is QueueStatus.Merging or QueueStatus.Converting) continue;
                _pauseRequested.Add(pair.Key);
                pair.Value.Cancel();
            }
        }
        else
        {
            foreach (var item in Items.Where(x => x.Status == QueueStatus.Paused).ToArray()) _ = StartItemAsync(item);
        }
        UpdateSummary();
        return Task.CompletedTask;
    }

    private Task StartItemAsync(QueueItemViewModel item)
    {
        if (_isShuttingDown) return Task.CompletedTask;
        if (_activeTasks.TryGetValue(item.Id, out var existing)) return existing;
        var operation = RunItemAsync(item);
        _activeTasks[item.Id] = operation;
        _ = RemoveWhenCompleteAsync(item.Id, operation);
        return operation;
    }

    private async Task RemoveWhenCompleteAsync(Guid id, Task operation)
    {
        try { await operation; }
        finally { _activeTasks.Remove(id); }
    }

    private async Task RunItemAsync(QueueItemViewModel item)
    {
        if (!CanStart(item) || _running.ContainsKey(item.Id)) return;
        var cancellation = new CancellationTokenSource();
        _running[item.Id] = cancellation;
        item.SetStatus(QueueStatus.Preparing);
        UpdateSummary(); await SaveQueueSafeAsync();
        var slotAcquired = false;
        try
        {
            await _downloadSlots.WaitAsync(cancellation.Token);
            slotAcquired = true;
            for (var attempt = 0; attempt < 3; attempt++)
            {
                item.BeginAttempt();
                item.SetStatus(QueueStatus.Preparing);
                await SaveQueueSafeAsync();
                var progress = new CoalescingProgress(item);
                var result = await _engine.DownloadAsync(item.Snapshot, progress, cancellation.Token);
                item.FlushProgress();
                if (result.Cancelled)
                {
                    item.SetStatus(_pauseRequested.Contains(item.Id) ? QueueStatus.Paused : QueueStatus.Cancelled);
                    break;
                }
                if (!result.Success && attempt < 2 && RetryPolicy.IsTransient(result.Error ?? string.Empty))
                {
                    item.SetRetrying(result.Error ?? _localization["TemporaryFailure"]);
                    await SaveQueueSafeAsync();
                    await Task.Delay(RetryPolicy.Backoff(attempt, Random.Shared.NextDouble()), cancellation.Token);
                    continue;
                }
                item.ApplyResult(result);
                break;
            }
        }
        catch (OperationCanceledException) { item.SetStatus(_pauseRequested.Contains(item.Id) ? QueueStatus.Paused : QueueStatus.Cancelled); }
        catch (Exception ex) { item.SetStatus(QueueStatus.Failed, ex.Message); SetMessage($"{item.Title}: {ex.Message}", true); }
        finally
        {
            if (slotAcquired) _downloadSlots.Release();
            _running.Remove(item.Id); _pauseRequested.Remove(item.Id); cancellation.Dispose();
            UpdateSummary(); await SaveQueueSafeAsync();
            if (_running.Count == 0) ResetSlots();
        }
    }

    private Task PauseOrResumeItemAsync(QueueItemViewModel item)
    {
        if (item.Status == QueueStatus.Paused) return StartItemAsync(item);
        if (_running.TryGetValue(item.Id, out var cancellation))
        {
            _pauseRequested.Add(item.Id);
            cancellation.Cancel();
        }
        return Task.CompletedTask;
    }

    private void CancelItem(QueueItemViewModel item)
    {
        if (item.Status is QueueStatus.Merging or QueueStatus.Converting) return;
        _pauseRequested.Remove(item.Id);
        if (_running.TryGetValue(item.Id, out var cancellation)) cancellation.Cancel();
        else if (item.Status == QueueStatus.Queued) { item.SetStatus(QueueStatus.Cancelled); _ = SaveQueueSafeAsync(); }
    }

    private async Task RetryItemAsync(QueueItemViewModel item)
    {
        item.SetStatus(QueueStatus.Queued);
        await SaveQueueSafeAsync();
        await StartItemAsync(item);
    }

    private void RemoveItem(QueueItemViewModel item)
    {
        if (item.IsActive) return;
        Items.Remove(item); item.Dispose(); Renumber(); OnPropertyChanged(nameof(HasItems)); UpdateSummary(); _ = SaveQueueSafeAsync();
    }

    private void CancelAll()
    {
        foreach (var pair in _running.ToArray())
        {
            var item = Items.FirstOrDefault(x => x.Id == pair.Key);
            if (item?.Status is QueueStatus.Merging or QueueStatus.Converting) continue;
            pair.Value.Cancel();
        }
        foreach (var item in Items.Where(x => x.Status == QueueStatus.Queued)) item.SetStatus(QueueStatus.Cancelled);
        UpdateSummary();
    }

    private void ClearCompleted()
    {
        foreach (var item in Items.Where(x => x.Status == QueueStatus.Completed).ToArray()) { Items.Remove(item); item.Dispose(); }
        Renumber(); OnPropertyChanged(nameof(HasItems)); UpdateSummary(); _ = SaveQueueSafeAsync();
    }

    private QueueItemViewModel CreateItem(QueueItem model) => new(model, StartItemAsync, PauseOrResumeItemAsync, CancelItem, RetryItemAsync, RemoveItem, RevealItem, _localization, _thumbnails, item => { _ = SaveQueueSafeAsync(); });
    private static bool CanStart(QueueItemViewModel item) => item.Status is QueueStatus.Queued or QueueStatus.Paused;

    private void RevealItem(QueueItemViewModel item)
    {
        try { _desktop.RevealFile(item.Snapshot.FinalPath ?? string.Empty); }
        catch (Exception ex) { SetError(ex); }
    }

    private void OnUiTick(object? sender, EventArgs e)
    {
        var changed = false;
        foreach (var item in Items) changed |= item.FlushProgress();
        UpdateSummary();
        RecordThroughput();
        _persistencePending |= changed;
        if (_persistencePending && DateTime.UtcNow - _lastProgressSaveUtc >= TimeSpan.FromSeconds(1))
        {
            _persistencePending = false;
            _lastProgressSaveUtc = DateTime.UtcNow;
            _ = SaveQueueSafeAsync();
        }
    }

    private void RecordThroughput()
    {
        var current = Items.Sum(x => x.SpeedBytesPerSecond);
        _throughputSamples.Enqueue(current);
        while (_throughputSamples.Count > 240) _throughputSamples.Dequeue();
        ThroughputHistory = _throughputSamples.ToArray();
        var average = _throughputSamples.Count == 0 ? 0 : _throughputSamples.Average();
        var peak = _throughputSamples.Count == 0 ? 0 : _throughputSamples.Max();
        ThroughputToolTip = $"{_localization["Current"]} {FormatRate(current)} • {_localization["Average"]} {FormatRate(average)} • {_localization["Peak"]} {FormatRate(peak)}";
    }

    private void UpdateSummary()
    {
        var snapshots = Items.Select(x => x.Snapshot).ToArray();
        var progress = ProgressMath.Calculate(snapshots);
        GlobalPercent = (progress.Fraction ?? 0) * 100;
        var active = Items.Count(x => x.IsActive);
        IsGlobalIndeterminate = active > 0 && progress.TotalBytes <= 0;
        var speed = Items.Sum(x => x.SpeedBytesPerSecond);
        var completed = string.Format(CultureInfo.CurrentCulture, _localization["CompletedSummary"], Items.Count(x => x.Status == QueueStatus.Completed), Items.Count);
        var activeText = string.Format(CultureInfo.CurrentCulture, _localization["ActiveSummary"], active);
        var uncertainItems = progress.UnknownItems + progress.EstimatedItems;
        var certainty = uncertainItems > 0
            ? $" • {string.Format(CultureInfo.CurrentCulture, _localization["Estimated"], uncertainItems)}"
            : string.Empty;
        FooterSummary = $"{completed}  •  {activeText}  •  {FormatRate(speed)}{certainty}";
        CompletedMetric = $"{Items.Count(x => x.Status == QueueStatus.Completed)} / {Items.Count}";
        ActiveMetric = active.ToString(CultureInfo.CurrentCulture);
        SpeedMetric = FormatRate(speed);
        OverallMetric = progress.Fraction is null
            ? _localization[active > 0 ? "Calculating" : "NotStarted"]
            : $"{GlobalPercent:0}%{(!progress.IsExact ? " ~" : string.Empty)}";
        OnPropertyChanged(nameof(PauseResumeAllText));
        RaiseCommandStates();
    }

    private void Renumber() { for (var i = 0; i < Items.Count; i++) Items[i].UpdateOrder(i + 1); }
    private void ResetSlots()
    {
        var concurrency = SelectedConcurrency == "Auto" ? 2 : int.TryParse(SelectedConcurrency, out var parsed) ? Math.Clamp(parsed, 1, 4) : 2;
        _downloadSlots.Dispose(); _downloadSlots = new SemaphoreSlim(concurrency, concurrency);
    }

    private async Task SaveQueueSafeAsync()
    {
        await _saveGate.WaitAsync();
        try { await _queueStore.SaveAsync(Items.Select(x => x.Snapshot).ToArray()); }
        catch (Exception ex) { SetError(ex); }
        finally { _saveGate.Release(); }
    }

    private async Task SavePreferencesSafeAsync()
    {
        try
        {
            var concurrency = SelectedConcurrency == "Auto" ? 2 : int.TryParse(SelectedConcurrency, out var parsed) ? parsed : 2;
            await _preferencesStore.SaveAsync(new AppPreferences(OutputDirectory, concurrency));
        }
        catch (Exception ex) { SetError(ex); }
    }

    private async Task SaveUiPreferencesSafeAsync()
    {
        if (_uiPreferencesStore is null) return;
        try { await _uiPreferencesStore.SaveAsync(new UiPreferences(SelectedTheme, SelectedLanguage, AutoStart)); }
        catch (Exception ex) { SetError(ex); }
    }

    private void SelectVideo()
    {
        SelectedFormat = Formats[0];
        DisplayQualityOptions.Clear();
        foreach (var quality in Preview.IsVisible && Preview.Qualities.Count > 0 ? Preview.Qualities : new[] { _localization["BestAvailable"], "1080p", "720p" }) DisplayQualityOptions.Add(quality);
        SelectedDisplayQuality = DisplayQualityOptions[0];
        OnPropertyChanged(nameof(IsVideoSelected)); OnPropertyChanged(nameof(IsAudioSelected));
    }

    private void SelectAudio()
    {
        SelectedFormat = new SelectionOption<MediaFormat>("MP3 audio", MediaFormat.Mp3Audio);
        DisplayQualityOptions.Clear();
        foreach (var quality in new[] { _localization["BestAvailable"], "320 kbps", "256 kbps", "192 kbps", "128 kbps" }) DisplayQualityOptions.Add(quality);
        SelectedDisplayQuality = DisplayQualityOptions[0];
        OnPropertyChanged(nameof(IsVideoSelected)); OnPropertyChanged(nameof(IsAudioSelected));
    }

    private static int? ParseVideoHeight(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || !value.EndsWith('p') || !int.TryParse(value[..^1], NumberStyles.None, CultureInfo.InvariantCulture, out var height)) return null;
        return height is >= 1 and <= 4320 ? height : null;
    }

    private static AudioBitrate ParseAudioBitrate(string? value) => (value ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() switch
    {
        "320" => AudioBitrate.K320,
        "256" => AudioBitrate.K256,
        "192" => AudioBitrate.K192,
        "128" => AudioBitrate.K128,
        _ => AudioBitrate.Best
    };

    private async void OnPreviewTimerTick(object? sender, EventArgs e)
    {
        _previewTimer.Stop();
        _previewTask = ResolvePreviewAsync(InputText);
        await _previewTask;
    }

    private async Task ResolvePreviewAsync(string text)
    {
        if (_isShuttingDown) return;
        var generation = Interlocked.Increment(ref _previewGeneration);
        var candidate = text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).SingleOrDefault();
        if (candidate is null) { Preview.IsVisible = false; return; }
        var parsed = YouTubeUrl.ParseMany(candidate, []);
        if (parsed.Valid.Count != 1) { Preview.IsVisible = false; return; }
        _previewCancellation?.Cancel(); _previewCancellation?.Dispose();
        var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        _previewCancellation = cancellation;
        Preview.IsVisible = true; Preview.IsLoading = true; Preview.Title = candidate; Preview.Subtitle = _localization["FetchingMetadata"];
        try
        {
            var data = await _previewProvider.ResolveAsync(parsed.Valid[0].AbsoluteUri, cancellation.Token);
            if (data is null || generation != _previewGeneration) return;
            _resolvedPreview = data;
            Preview.Title = data.Title;
            Preview.Subtitle = string.Join("  •  ", new[] { data.Channel, data.Duration?.ToString(@"m\:ss", CultureInfo.CurrentCulture) }.Where(x => !string.IsNullOrWhiteSpace(x)));
            if (data.Thumbnail is not null && _thumbnails is not null) Preview.Thumbnail = await _thumbnails.GetAsync(data.Thumbnail, cancellation.Token);
            if (generation != _previewGeneration) return;
            Preview.Qualities = [_localization["BestAvailable"], .. data.VideoHeights.Distinct().OrderDescending().Select(x => $"{x}p")];
            var selected = SelectedDisplayQuality;
            DisplayQualityOptions.Clear(); foreach (var quality in Preview.Qualities) DisplayQualityOptions.Add(quality);
            _hasUnavailableIntakeQuality = IsVideoSelected && !string.IsNullOrWhiteSpace(selected) && selected.EndsWith('p') && !DisplayQualityOptions.Contains(selected);
            if (_hasUnavailableIntakeQuality) SetMessage(_localization["SelectedQualityUnavailable"], true);
            else SelectedDisplayQuality = selected ?? DisplayQualityOptions[0];
            RaiseCommandStates();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { SetMessage(ex.Message, true); Preview.IsVisible = false; }
        finally { if (generation == _previewGeneration) Preview.IsLoading = false; }
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        var videoHeight = ParseVideoHeight(SelectedDisplayQuality);
        var audioBitrate = ParseAudioBitrate(SelectedDisplayQuality);
        OnPropertyChanged(string.Empty);
        OnPropertyChanged(nameof(ThemeOptions)); OnPropertyChanged(nameof(SelectedThemeDisplay));
        OnPropertyChanged(nameof(LanguageOptions)); OnPropertyChanged(nameof(SelectedLanguageDisplay));
        OnPropertyChanged(nameof(PlaylistOptions)); OnPropertyChanged(nameof(SelectedPlaylistDisplay));
        OnPropertyChanged(nameof(ConcurrencyOptions)); OnPropertyChanged(nameof(SelectedConcurrencyDisplay));
        if (IsVideoSelected)
        {
            SelectVideo();
            if (videoHeight is { } height) SelectedDisplayQuality = $"{height}p";
        }
        else
        {
            SelectAudio();
            if (audioBitrate != AudioBitrate.Best) SelectedDisplayQuality = $"{(int)audioBitrate} kbps";
        }
        UpdateSummary();
    }

    private void RaiseCommandStates()
    {
        (AddAndDownloadCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (StartAllCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (PauseResumeAllCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (CancelAllCommand as RelayCommand)?.RaiseCanExecuteChanged();
        (ClearCompletedCommand as RelayCommand)?.RaiseCanExecuteChanged();
    }

    private void SetError(Exception exception) => SetMessage(exception.Message, true);
    private void SetMessage(string value, bool isError)
    {
        SetProperty(ref _message, value, nameof(Message));
        MessageIsError = isError && !string.IsNullOrWhiteSpace(value);
    }
    private static string FormatRate(double value)
    {
        if (value <= 0) return "0 B/s";
        string[] units = ["B/s", "KB/s", "MB/s", "GB/s"]; var unit = 0;
        while (value >= 1024 && unit < units.Length - 1) { value /= 1024; unit++; }
        return $"{value:0.#} {units[unit]}";
    }

    public async Task ShutdownAsync()
    {
        if (_isShuttingDown) return;
        _isShuttingDown = true;
        _uiTimer.Stop();
        _previewTimer.Stop();
        _lifetimeCancellation.Cancel();
        _previewCancellation?.Cancel(); _previewCancellation?.Dispose();
        _localization.LanguageChanged -= OnLanguageChanged;
        var preparations = _preparationTasks.Values.ToArray();
        if (preparations.Length > 0) await Task.WhenAll(preparations);
        if (_previewTask is not null) await _previewTask;
        foreach (var pair in _running.ToArray())
        {
            var item = Items.FirstOrDefault(x => x.Id == pair.Key);
            if (item?.Status is QueueStatus.Merging or QueueStatus.Converting) continue;
            _pauseRequested.Add(pair.Key);
            pair.Value.Cancel();
        }
        var active = _activeTasks.Values.ToArray();
        if (active.Length > 0) await Task.WhenAll(active);
        await SaveQueueSafeAsync();
        foreach (var item in Items) item.Dispose();
        if (_thumbnails is IAsyncDisposable asyncDisposable) await asyncDisposable.DisposeAsync();
        else (_thumbnails as IDisposable)?.Dispose();
        _metadataSlots.Dispose();
        _downloadSlots.Dispose();
        _lifetimeCancellation.Dispose();
        _saveGate.Dispose();
    }

    public void Dispose()
    {
        _uiTimer.Stop(); _previewTimer.Stop();
        foreach (var source in _running.Values) source.Cancel();
    }

    private sealed class CoalescingProgress(QueueItemViewModel target) : IProgress<DownloadEvent>
    {
        public void Report(DownloadEvent value) => target.QueueProgress(value);
    }
}

internal readonly record struct GlobalControlState(string Label, bool CanExecute);

public sealed record SelectionOption<T>(string Label, T Value)
{
    public override string ToString() => Label;
}
