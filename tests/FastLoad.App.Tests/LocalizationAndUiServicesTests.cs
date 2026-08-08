using FastLoad.App.Services;
using System.IO;
using Xunit;

namespace FastLoad.App.Tests;

public sealed class LocalizationAndUiServicesTests
{
    private static readonly string[] RequiredKeys =
    [
        "AppSubtitle", "ChooseFolder", "Paste", "InputLabel", "InputHint", "AddDownload", "Video", "Audio",
        "BestAvailable", "AudioQualityNote", "Queue", "EmptyTitle", "EmptyBody", "Start", "Pause", "Resume",
        "Cancel", "Retry", "Show", "Remove", "TechnicalDetails", "StartAll", "PauseAll", "ResumeAll", "Finalizing",
        "CancelAll", "ClearCompleted", "LegalNotice", "Settings", "Appearance", "Language", "Concurrency",
        "CompletedSummary", "ActiveSummary", "Estimated", "Preparing", "FetchingMetadata", "Waiting",
        "DownloadingVideo", "DownloadingAudio", "Merging", "Converting", "Paused", "Retrying", "Completed",
        "Cancelled", "Failed", "ResolutionPending", "Eta", "Current", "Average", "Peak", "System", "Light",
        "Dark", "Auto", "AddOnly", "English", "Turkish", "Quality", "Playlist", "OverallProgress", "Throughput",
        "Thumbnail", "ThisVideo", "EntirePlaylist", "NoClipboardText", "InvalidLinks", "Duplicates",
        "PlaylistChoiceRequired", "NoNewVideos", "AddedWithSkipped", "AddedDownloads", "TemporaryFailure",
        "SelectedQualityUnavailable", "OutputFormat", "ItemProgress", "AddQueue", "Speed", "Remaining",
        "Transferred", "SizeExact", "SizeEstimated", "SizeDownloadedUnknown", "SizeUnavailable",
        "CompletedLabel", "ActiveLabel", "TotalSpeed", "Calculating", "NotStarted", "WindowAutomation",
        "HeaderAutomation", "PreviewAutomation", "PreviewThumbnailAutomation", "SavingTo", "SavedFile"
    ];

    [Theory]
    [InlineData("en-US")]
    [InlineData("tr-TR")]
    public void EveryVisibleStringExistsInEachLanguage(string language)
    {
        var localization = new LocalizationService(language);
        foreach (var key in RequiredKeys)
        {
            Assert.True(localization.Contains(key), $"{language} is missing {key}.");
            Assert.False(string.IsNullOrWhiteSpace(localization[key]));
        }
    }

    [Fact]
    public void LanguageSelectionNormalizesSupportedCulturesAndRaisesOneChange()
    {
        var localization = new LocalizationService("en-US");
        var changes = 0;
        localization.LanguageChanged += (_, _) => changes++;

        localization.SetLanguage("tr");
        localization.SetLanguage("tr-TR");

        Assert.Equal("tr-TR", localization.Language);
        Assert.Equal(1, changes);
        Assert.Equal("İndirme kuyruğu", localization["Queue"]);
    }

    [Fact]
    public async Task ThumbnailServiceRejectsNonHttpsWithoutNetworkAccess()
    {
        var cache = Path.Combine(Path.GetTempPath(), "FastLoadTests", Guid.NewGuid().ToString("N"));
        using var service = new ThumbnailService(cache);

        var image = await service.GetAsync(new Uri("http://example.test/thumb.jpg"));

        Assert.Null(image);
        Assert.False(Directory.Exists(cache));
    }

    [Fact]
    public async Task UiPreferencesRoundTripThemeLanguageAndAutoStart()
    {
        var directory = Path.Combine(Path.GetTempPath(), "FastLoadTests", Guid.NewGuid().ToString("N"));
        var path = Path.Combine(directory, "ui.json");
        var store = new JsonUiPreferencesStore(path);

        await store.SaveAsync(new UiPreferences("Dark", "tr-TR", false));
        var restored = await store.LoadAsync();

        Assert.Equal(new UiPreferences("Dark", "tr-TR", false), restored);
    }
}
