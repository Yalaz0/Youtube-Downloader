namespace FastLoad.App.Services;

using System.Windows.Media;

public sealed record PreviewData(
    string Url,
    string MediaId,
    string Title,
    string? Channel,
    TimeSpan? Duration,
    Uri? Thumbnail,
    IReadOnlyList<int> VideoHeights,
    long? SizeBytes);

public interface IPreviewProvider
{
    Task<PreviewData?> ResolveAsync(string url, CancellationToken cancellationToken = default);
}

public sealed class NullPreviewProvider : IPreviewProvider
{
    public Task<PreviewData?> ResolveAsync(string url, CancellationToken cancellationToken = default) => Task.FromResult<PreviewData?>(null);
}

public sealed class PreviewState : ViewModels.ObservableObject
{
    private bool _isVisible;
    private bool _isLoading;
    private string _title = string.Empty;
    private string _subtitle = string.Empty;
    private ImageSource? _thumbnail;
    private IReadOnlyList<string> _qualities = ["Best available"];

    public bool IsVisible { get => _isVisible; set => SetProperty(ref _isVisible, value); }
    public bool IsLoading { get => _isLoading; set => SetProperty(ref _isLoading, value); }
    public string Title { get => _title; set => SetProperty(ref _title, value); }
    public string Subtitle { get => _subtitle; set => SetProperty(ref _subtitle, value); }
    public ImageSource? Thumbnail { get => _thumbnail; set => SetProperty(ref _thumbnail, value); }
    public IReadOnlyList<string> Qualities { get => _qualities; set => SetProperty(ref _qualities, value); }
}
