using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Windows.Input;
using System.Windows.Media;
using FastLoad.App.Services;
using FastLoad.Core;

namespace FastLoad.App.ViewModels;

public sealed class QueueItemViewModel : ObservableObject, IDisposable
{
    private readonly object _progressGate = new();
    private QueueItem _model;
    private DownloadEvent? _pendingProgress;
    private readonly ILocalizationService _localization;
    private readonly IThumbnailService? _thumbnails;
    private readonly Action<QueueItemViewModel>? _selectionChanged;
    private ImageSource? _thumbnail;
    private string? _channel;
    private string? _durationText;
    private IReadOnlyList<string> _availableQualities = ["Best available"];
    private IReadOnlyList<string> _videoQualities = ["Best available"];
    private CancellationTokenSource? _thumbnailCancellation;
    private Uri? _thumbnailUri;
    private bool _metadataResolved;
    private long? _metadataEstimatedBytes;
    private ProgressCertainty _progressCertainty;

    public QueueItemViewModel(QueueItem model, Func<QueueItemViewModel, Task> start,
        Func<QueueItemViewModel, Task> pauseOrResume, Action<QueueItemViewModel> cancel,
        Func<QueueItemViewModel, Task> retry, Action<QueueItemViewModel> remove, Action<QueueItemViewModel> reveal,
        ILocalizationService? localization = null, IThumbnailService? thumbnails = null,
        Action<QueueItemViewModel>? selectionChanged = null)
    {
        _model = model;
        _localization = localization ?? new LocalizationService("en-US");
        _progressCertainty = model.Status == QueueStatus.Completed && model.TotalBytes is > 0
            ? ProgressCertainty.Exact
            : model.TotalCertainty;
        _availableQualities = [_localization["BestAvailable"]];
        _videoQualities = _availableQualities;
        _thumbnails = thumbnails;
        _selectionChanged = selectionChanged;
        _localization.LanguageChanged += OnLanguageChanged;
        StartCommand = new AsyncRelayCommand(() => start(this), CanStart);
        PauseResumeCommand = new AsyncRelayCommand(() => pauseOrResume(this), CanPauseOrResume);
        CancelCommand = new RelayCommand(() => cancel(this), CanCancel);
        RetryCommand = new AsyncRelayCommand(() => retry(this), () => Status is QueueStatus.Failed or QueueStatus.Cancelled);
        RemoveCommand = new RelayCommand(() => remove(this), () => !IsActive);
        RevealCommand = new RelayCommand(() => reveal(this), () => Status == QueueStatus.Completed && !string.IsNullOrWhiteSpace(_model.FinalPath));
    }

    public Guid Id => _model.Id;
    public int Order => _model.Order;
    public string Url => _model.Url;
    public string Title => _model.Title;
    public string Resolution => _model.EffectiveOutputMode == OutputMode.AudioMp3
        ? string.Empty
        : string.IsNullOrWhiteSpace(_model.Resolution) ? _localization["ResolutionPending"] : _model.Resolution;
    public string FormatLabel => _model.EffectiveOutputMode == OutputMode.AudioMp3 ? "MP3" : "MP4";
    public QueueStatus Status => _model.Status;
    public string StatusText => _localization[Status switch
    {
        QueueStatus.Preparing => "Preparing",
        QueueStatus.FetchingMetadata => "FetchingMetadata",
        QueueStatus.Queued => "Waiting",
        QueueStatus.Downloading or QueueStatus.DownloadingVideo => "DownloadingVideo",
        QueueStatus.DownloadingAudio => "DownloadingAudio",
        QueueStatus.Merging => "Merging",
        QueueStatus.Converting => "Converting",
        QueueStatus.Paused => "Paused",
        QueueStatus.Retrying => "Retrying",
        QueueStatus.Completed => "Completed",
        QueueStatus.Cancelled => "Cancelled",
        QueueStatus.Failed => "Failed",
        _ => Status.ToString()
    }];
    public string PauseResumeText => Status == QueueStatus.Paused ? _localization["Resume"] : _localization["Pause"];
    public string StartText => _localization["Start"];
    public string CancelText => _localization["Cancel"];
    public string RetryText => _localization["Retry"];
    public string ShowText => _localization["Show"];
    public string RemoveText => _localization["Remove"];
    public string TechnicalDetailsText => _localization["TechnicalDetails"];
    public string OutputFormatText => _localization["OutputFormat"];
    public string QualityText => _localization["Quality"];
    public string ThumbnailText => _localization["Thumbnail"];
    public string ItemProgressText => _localization["ItemProgress"];
    public string QualityWarningText => _localization["SelectedQualityUnavailable"];
    public string TechnicalDetails => string.IsNullOrWhiteSpace(_model.Error) ? _model.Url : $"{_model.Error}\n{_model.Url}";
    public bool IsActive => Status is QueueStatus.Preparing or QueueStatus.FetchingMetadata or QueueStatus.Downloading or
        QueueStatus.DownloadingVideo or QueueStatus.DownloadingAudio or QueueStatus.Merging or QueueStatus.Converting or QueueStatus.Retrying;
    public double Percent => _model.TotalBytes is > 0 ? Math.Clamp(100d * _model.DownloadedBytes / _model.TotalBytes.Value, 0, 100) : 0;
    public bool IsIndeterminate => IsActive && _model.TotalBytes is not > 0;
    public string PercentText => _model.TotalBytes is > 0 ? $"{Percent:0}%" : "--";
    public string SizeText
    {
        get
        {
            var total = _model.TotalBytes ?? _metadataEstimatedBytes;
            if (total is > 0)
            {
                var key = _progressCertainty == ProgressCertainty.Exact ? "SizeExact" : "SizeEstimated";
                return string.Format(CultureInfo.CurrentCulture, _localization[key], FormatBytes(_model.DownloadedBytes), FormatBytes(total.Value));
            }

            return _model.DownloadedBytes > 0
                ? string.Format(CultureInfo.CurrentCulture, _localization["SizeDownloadedUnknown"], FormatBytes(_model.DownloadedBytes))
                : _localization["SizeUnavailable"];
        }
    }
    public string SpeedText => _model.SpeedBytesPerSecond is > 0 ? $"{FormatBytes((long)_model.SpeedBytesPerSecond.Value)}/s" : "--";
    public string EtaText => _model.EtaSeconds is >= 0
        ? string.Format(CultureInfo.CurrentCulture, _localization["Eta"], TimeSpan.FromSeconds(_model.EtaSeconds.Value).ToString(@"hh\:mm\:ss", CultureInfo.CurrentCulture))
        : string.Format(CultureInfo.CurrentCulture, _localization["Eta"], "--");
    public string SpeedLabel => _localization["Speed"];
    public string RemainingLabel => _localization["Remaining"];
    public string SizeLabel => _localization["Transferred"];
    public string OutputPathLabel => _localization[string.IsNullOrWhiteSpace(_model.FinalPath) ? "SavingTo" : "SavedFile"];
    public string OutputPathText => _model.FinalPath ?? _model.OutputDirectory;
    public string OutputPathAutomationText => $"{OutputPathLabel}: {OutputPathText}";
    public string OutputSummary => $"{FormatLabel}  •  {SelectedQuality}";
    public bool HasKnownPercent => _model.TotalBytes is > 0;
    public bool IsEstimatedProgress => HasKnownPercent && _progressCertainty != ProgressCertainty.Exact;
    public string CardAutomationText => $"{Title}; {StatusText}; {PercentText}; {SpeedText}; {EtaText}; {SizeText}; {OutputSummary}";
    public ImageSource? Thumbnail { get => _thumbnail; private set => SetProperty(ref _thumbnail, value); }
    public string? Channel { get => _channel; private set => SetProperty(ref _channel, value); }
    public string? DurationText { get => _durationText; private set => SetProperty(ref _durationText, value); }
    public IReadOnlyList<string> AvailableQualities { get => _availableQualities; private set => SetProperty(ref _availableQualities, value); }
    public IReadOnlyList<string> OutputModeOptions { get; } = ["MP4", "MP3"];
    public string? SelectedOutputMode
    {
        get => _model.EffectiveOutputMode == OutputMode.AudioMp3 ? "MP3" : "MP4";
        set
        {
            if (!CanEditSelection) return;
            if (string.IsNullOrWhiteSpace(value)) return;
            var mode = value == "MP3" ? OutputMode.AudioMp3 : OutputMode.VideoMp4;
            if (mode == _model.EffectiveOutputMode) return;
            _model = _model with
            {
                OutputMode = mode,
                Format = mode == OutputMode.AudioMp3 ? MediaFormat.Mp3Audio : MediaFormat.Mp4Video,
                Quality = mode == OutputMode.AudioMp3 ? Quality.AudioOnly : Quality.BestAvailable,
                VideoHeight = null,
                AudioBitrate = AudioBitrate.Best
            };
            _metadataEstimatedBytes = null;
            AvailableQualities = mode == OutputMode.AudioMp3
                ? [_localization["BestAvailable"], "320 kbps", "256 kbps", "192 kbps", "128 kbps"]
                : _videoQualities;
            NotifyAll();
            _selectionChanged?.Invoke(this);
        }
    }
    public string? SelectedQuality
    {
        get => _model.EffectiveOutputMode == OutputMode.AudioMp3
            ? _model.AudioBitrate == AudioBitrate.Best ? _localization["BestAvailable"] : $"{(int)_model.AudioBitrate} kbps"
            : _model.EffectiveVideoHeight is { } height ? $"{height}p" : _localization["BestAvailable"];
        set
        {
            if (!CanEditSelection || string.IsNullOrWhiteSpace(value)) return;
            if (_model.EffectiveOutputMode == OutputMode.AudioMp3)
            {
                var bitrate = value.Split(' ', StringSplitOptions.RemoveEmptyEntries)[0] switch
                {
                    "320" => AudioBitrate.K320, "256" => AudioBitrate.K256,
                    "192" => AudioBitrate.K192, "128" => AudioBitrate.K128,
                    _ => AudioBitrate.Best
                };
                _model = _model with { AudioBitrate = bitrate };
            }
            else
            {
                var height = value.EndsWith('p') && int.TryParse(value[..^1], NumberStyles.None, CultureInfo.InvariantCulture, out var parsed)
                    ? parsed : (int?)null;
                _model = _model with
                {
                    VideoHeight = height,
                    Quality = height switch { 1080 => Quality.P1080, 720 => Quality.P720, _ => Quality.BestAvailable }
                };
            }
            _metadataEstimatedBytes = null;
            NotifyAll();
            _selectionChanged?.Invoke(this);
        }
    }
    public bool CanEditSelection => Status is QueueStatus.Queued or QueueStatus.Paused;
    public bool HasUnavailableSelection => _metadataResolved && _model.EffectiveOutputMode == OutputMode.VideoMp4 &&
        _model.EffectiveVideoHeight is { } height && !_videoQualities.Contains($"{height}p");
    public long DownloadedBytes => _model.DownloadedBytes;
    public long? TotalBytes => _model.TotalBytes;
    public double SpeedBytesPerSecond => _model.SpeedBytesPerSecond ?? 0;
    public QueueItem Snapshot => _model;
    public ICommand StartCommand { get; }
    public ICommand PauseResumeCommand { get; }
    public ICommand CancelCommand { get; }
    public ICommand RetryCommand { get; }
    public ICommand RemoveCommand { get; }
    public ICommand RevealCommand { get; }

    public void ApplyPreview(PreviewData preview)
    {
        _metadataEstimatedBytes = _model.EffectiveOutputMode == OutputMode.VideoMp4 && _model.EffectiveVideoHeight is null
            ? preview.SizeBytes
            : null;
        _model = _model with { Title = preview.Title };
        _metadataResolved = true;
        Channel = preview.Channel;
        DurationText = preview.Duration is { } duration ? duration.ToString(duration.TotalHours >= 1 ? @"h\:mm\:ss" : @"m\:ss", CultureInfo.CurrentCulture) : null;
        var selected = SelectedQuality;
        _videoQualities = [_localization["BestAvailable"], .. preview.VideoHeights.Distinct().OrderDescending().Select(x => $"{x}p")];
        if (_model.EffectiveOutputMode == OutputMode.VideoMp4) AvailableQualities = _videoQualities;
        _thumbnailUri = preview.Thumbnail;
        NotifyAll();
    }

    public void SetStatus(QueueStatus status, string? error = null)
    {
        _model = _model with { Status = status, Error = error };
        NotifyAll();
    }

    public void BeginAttempt()
    {
        _model = _model with
        {
            DownloadedBytes = 0,
            TotalBytes = null,
            SpeedBytesPerSecond = null,
            EtaSeconds = null,
            Error = null,
            TotalCertainty = ProgressCertainty.Unknown
        };
        _progressCertainty = ProgressCertainty.Unknown;
        NotifyAll();
    }

    public void UpdateOrder(int order)
    {
        _model = _model with { Order = order };
        OnPropertyChanged(nameof(Order));
    }

    public void QueueProgress(DownloadEvent update)
    {
        lock (_progressGate)
        {
            _pendingProgress = update;
        }
    }

    public void SetMetadataWarning(string warning)
    {
        if (string.IsNullOrWhiteSpace(warning)) return;
        _model = _model with { Error = warning };
        OnPropertyChanged(nameof(TechnicalDetails));
    }

    public bool FlushProgress()
    {
        DownloadEvent? update;
        lock (_progressGate) { update = _pendingProgress; _pendingProgress = null; }
        if (update is null) return false;
        var downloaded = Math.Max(_model.DownloadedBytes, update.DownloadedBytes);
        var reportedTotal = update.TotalBytes ?? update.EstimatedTotalBytes;
        var total = MaxNullable(_model.TotalBytes, reportedTotal);
        if (update.Certainty != ProgressCertainty.Unknown)
            _progressCertainty = update.Certainty;
        else if (update.TotalBytes is > 0)
            _progressCertainty = ProgressCertainty.Exact;
        else if (update.EstimatedTotalBytes is > 0)
            _progressCertainty = ProgressCertainty.Estimated;
        _model = _model with
        {
            Status = update.Status,
            DownloadedBytes = downloaded,
            TotalBytes = total,
            TotalCertainty = _progressCertainty,
            SpeedBytesPerSecond = update.SpeedBytesPerSecond,
            EtaSeconds = update.EtaSeconds,
            Title = update.Title ?? _model.Title,
            Resolution = update.Resolution ?? _model.Resolution,
            FinalPath = update.FinalPath ?? _model.FinalPath,
            Error = update.Error
        };
        NotifyAll();
        return true;
    }

    public void SetRetrying(string error)
    {
        _model = _model with { Status = QueueStatus.Retrying, RetryCount = _model.RetryCount + 1, Error = error, SpeedBytesPerSecond = null, EtaSeconds = null };
        NotifyAll();
    }

    public void ApplyResult(DownloadResult result)
    {
        var friendlyError = result.Error == DownloadErrorCodes.SelectedQualityUnavailable
            ? _localization["SelectedQualityUnavailable"]
            : result.Error;
        if (result.Success && _model.TotalBytes is > 0) _progressCertainty = ProgressCertainty.Exact;
        _model = _model with
        {
            Status = result.Success ? QueueStatus.Completed : result.Cancelled ? QueueStatus.Cancelled : QueueStatus.Failed,
            FinalPath = result.FinalPath ?? _model.FinalPath,
            Error = friendlyError,
            SpeedBytesPerSecond = null,
            EtaSeconds = null,
            TotalCertainty = _progressCertainty
        };
        NotifyAll();
    }

    private bool CanStart() => (Status is QueueStatus.Queued or QueueStatus.Paused) && !HasUnavailableSelection;
    private bool CanPauseOrResume() => Status == QueueStatus.Paused || IsActive && Status is not QueueStatus.Merging and not QueueStatus.Converting;
    private bool CanCancel() => Status is QueueStatus.Queued or QueueStatus.Preparing or QueueStatus.FetchingMetadata or QueueStatus.Downloading or
        QueueStatus.DownloadingVideo or QueueStatus.DownloadingAudio or QueueStatus.Retrying;

    private void NotifyAll()
    {
        OnPropertyChanged(nameof(Title)); OnPropertyChanged(nameof(Resolution)); OnPropertyChanged(nameof(Status));
        OnPropertyChanged(nameof(StatusText)); OnPropertyChanged(nameof(IsActive)); OnPropertyChanged(nameof(Percent));
        OnPropertyChanged(nameof(IsIndeterminate)); OnPropertyChanged(nameof(PercentText)); OnPropertyChanged(nameof(SizeText));
        OnPropertyChanged(nameof(SpeedText)); OnPropertyChanged(nameof(EtaText)); OnPropertyChanged(nameof(DownloadedBytes));
        OnPropertyChanged(nameof(TotalBytes)); OnPropertyChanged(nameof(SpeedBytesPerSecond));
        OnPropertyChanged(nameof(PauseResumeText)); OnPropertyChanged(nameof(TechnicalDetails));
        OnPropertyChanged(nameof(CanEditSelection)); OnPropertyChanged(nameof(FormatLabel));
        OnPropertyChanged(nameof(SelectedOutputMode)); OnPropertyChanged(nameof(SelectedQuality));
        OnPropertyChanged(nameof(HasUnavailableSelection)); OnPropertyChanged(nameof(QualityWarningText));
        OnPropertyChanged(nameof(OutputSummary)); OnPropertyChanged(nameof(HasKnownPercent));
        OnPropertyChanged(nameof(IsEstimatedProgress)); OnPropertyChanged(nameof(CardAutomationText));
        OnPropertyChanged(nameof(SpeedLabel)); OnPropertyChanged(nameof(RemainingLabel)); OnPropertyChanged(nameof(SizeLabel));
        OnPropertyChanged(nameof(OutputPathLabel)); OnPropertyChanged(nameof(OutputPathText)); OnPropertyChanged(nameof(OutputPathAutomationText));
        RaiseCommandStates();
    }

    public async Task EnsureThumbnailAsync()
    {
        if (Thumbnail is not null || _thumbnails is null || string.IsNullOrWhiteSpace(_model.MediaId)) return;
        _thumbnailCancellation?.Cancel(); _thumbnailCancellation?.Dispose();
        _thumbnailCancellation = new CancellationTokenSource();
        await LoadThumbnailAsync(_thumbnailUri ?? new Uri($"https://i.ytimg.com/vi/{Uri.EscapeDataString(_model.MediaId)}/mqdefault.jpg"), _thumbnailCancellation.Token);
    }

    public void CancelThumbnailLoad() { _thumbnailCancellation?.Cancel(); }

    private async Task LoadThumbnailAsync(Uri uri, CancellationToken cancellationToken = default)
    {
        try { Thumbnail = await _thumbnails!.GetAsync(uri, cancellationToken); }
        catch (Exception ex) when (ex is HttpRequestException or IOException or TaskCanceledException or ObjectDisposedException) { }
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        _videoQualities = [_localization["BestAvailable"], .. _videoQualities.Where(static x => x.EndsWith('p'))];
        AvailableQualities = _model.EffectiveOutputMode == OutputMode.AudioMp3
            ? [_localization["BestAvailable"], "320 kbps", "256 kbps", "192 kbps", "128 kbps"]
            : _videoQualities;
        NotifyAll();
    }

    private void RaiseCommandStates()
    {
        (StartCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (PauseResumeCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (CancelCommand as RelayCommand)?.RaiseCanExecuteChanged();
        (RetryCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (RemoveCommand as RelayCommand)?.RaiseCanExecuteChanged();
        (RevealCommand as RelayCommand)?.RaiseCanExecuteChanged();
    }

    private static long? MaxNullable(long? left, long? right) => left is null ? right : right is null ? left : Math.Max(left.Value, right.Value);

    private static string FormatBytes(long value)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        var size = Math.Max(0, (double)value); var unit = 0;
        while (size >= 1024 && unit < units.Length - 1) { size /= 1024; unit++; }
        return string.Create(CultureInfo.CurrentCulture, $"{size:0.#} {units[unit]}");
    }

    public void Dispose() { _thumbnailCancellation?.Cancel(); _thumbnailCancellation?.Dispose(); _localization.LanguageChanged -= OnLanguageChanged; }
}
