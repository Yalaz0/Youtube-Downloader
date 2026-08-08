using System.Globalization;

namespace FastLoad.App.Services;

public interface ILocalizationService
{
    event EventHandler? LanguageChanged;
    string Language { get; }
    IReadOnlyList<string> SupportedLanguages { get; }
    string this[string key] { get; }
    bool Contains(string key);
    void SetLanguage(string language);
}

public sealed class LocalizationService : ILocalizationService
{
    private static readonly IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> Resources =
        new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.OrdinalIgnoreCase)
        {
            ["en-US"] = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["AppSubtitle"] = "Fast, reliable media downloads",
                ["ChooseFolder"] = "Choose download folder",
                ["Paste"] = "Paste",
                ["InputLabel"] = "YouTube links",
                ["InputHint"] = "Paste one or more YouTube links, one per line",
                ["AddDownload"] = "Add & download",
                ["AddQueue"] = "Add to queue",
                ["Video"] = "Video",
                ["Audio"] = "Audio",
                ["BestAvailable"] = "Best available",
                ["AudioQualityNote"] = "A higher MP3 bitrate cannot restore quality missing from YouTube's source.",
                ["Queue"] = "Download queue",
                ["EmptyTitle"] = "Your queue is ready",
                ["EmptyBody"] = "Paste a link, choose Video or Audio and a quality, then select Add & download.",
                ["Start"] = "Start",
                ["Pause"] = "Pause",
                ["Resume"] = "Resume",
                ["Cancel"] = "Cancel",
                ["Retry"] = "Retry",
                ["Show"] = "Show in folder",
                ["Remove"] = "Remove",
                ["TechnicalDetails"] = "Technical details",
                ["SavingTo"] = "Saving to",
                ["SavedFile"] = "Saved file",
                ["StartAll"] = "Start all",
                ["PauseAll"] = "Pause all",
                ["ResumeAll"] = "Resume all",
                ["Finalizing"] = "Finalizing",
                ["CancelAll"] = "Cancel all",
                ["ClearCompleted"] = "Clear completed",
                ["LegalNotice"] = "Download only content you own or are authorized to save.",
                ["Settings"] = "Settings",
                ["Appearance"] = "Appearance",
                ["Language"] = "Language",
                ["Concurrency"] = "Concurrent downloads",
                ["System"] = "System",
                ["Light"] = "Light",
                ["Dark"] = "Dark",
                ["Auto"] = "Auto",
                ["AddOnly"] = "Add only (don't start automatically)",
                ["English"] = "English",
                ["Turkish"] = "Turkish",
                ["Quality"] = "Quality",
                ["Playlist"] = "Playlist behavior",
                ["OverallProgress"] = "Overall download progress",
                ["Throughput"] = "Aggregate throughput history",
                ["Thumbnail"] = "Video thumbnail",
                ["ThisVideo"] = "This video",
                ["EntirePlaylist"] = "Entire playlist",
                ["CompletedSummary"] = "{0} completed / {1} total",
                ["ActiveSummary"] = "{0} active",
                ["Estimated"] = "estimated ({0} total(s) not exact)",
                ["NoClipboardText"] = "The clipboard does not contain text.",
                ["InvalidLinks"] = "Enter one or more valid YouTube links.",
                ["Duplicates"] = "Those links are already in the queue.",
                ["PlaylistChoiceRequired"] = "Choose Entire playlist to add a playlist-only link.",
                ["NoNewVideos"] = "No new videos were found.",
                ["AddedWithSkipped"] = "Added {0}; skipped {1} invalid and {2} duplicate link(s).",
                ["AddedDownloads"] = "Added {0} download(s).",
                ["TemporaryFailure"] = "Temporary download failure.",
                ["SelectedQualityUnavailable"] = "The selected quality is no longer available. Choose another quality to continue.",
                ["OutputFormat"] = "Output format",
                ["ItemProgress"] = "Item download progress",
                ["Preparing"] = "Preparing",
                ["FetchingMetadata"] = "Fetching details",
                ["Waiting"] = "Waiting",
                ["DownloadingVideo"] = "Downloading video",
                ["DownloadingAudio"] = "Downloading audio",
                ["Merging"] = "Finalizing",
                ["Converting"] = "Converting to MP3",
                ["Paused"] = "Paused",
                ["Retrying"] = "Retrying",
                ["Completed"] = "Completed",
                ["Cancelled"] = "Cancelled",
                ["Failed"] = "Failed",
                ["ResolutionPending"] = "Quality pending",
                ["Eta"] = "ETA {0}",
                ["Speed"] = "Speed",
                ["Remaining"] = "Remaining",
                ["Transferred"] = "Transferred",
                ["SizeExact"] = "{0} of {1}",
                ["SizeEstimated"] = "{0} of approx. {1}",
                ["SizeDownloadedUnknown"] = "{0} downloaded · total not available yet",
                ["SizeUnavailable"] = "Total size not available yet",
                ["CompletedLabel"] = "Completed / total",
                ["ActiveLabel"] = "Active",
                ["TotalSpeed"] = "Total speed",
                ["Calculating"] = "Calculating…",
                ["NotStarted"] = "Not started",
                ["WindowAutomation"] = "FastLoad download manager",
                ["HeaderAutomation"] = "FastLoad header",
                ["PreviewAutomation"] = "Resolved media preview",
                ["PreviewThumbnailAutomation"] = "Video preview thumbnail",
                ["Current"] = "Current",
                ["Average"] = "Average",
                ["Peak"] = "Peak"
            },
            ["tr-TR"] = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["AppSubtitle"] = "Hızlı ve güvenilir medya indirme",
                ["ChooseFolder"] = "İndirme klasörünü seç",
                ["Paste"] = "Yapıştır",
                ["InputLabel"] = "YouTube bağlantıları",
                ["InputHint"] = "Her satıra bir YouTube bağlantısı yapıştırın",
                ["AddDownload"] = "Ekle ve indir",
                ["AddQueue"] = "Kuyruğa ekle",
                ["Video"] = "Video",
                ["Audio"] = "Ses",
                ["BestAvailable"] = "En iyi kalite",
                ["AudioQualityNote"] = "Daha yüksek MP3 bit hızı, YouTube kaynağında bulunmayan kaliteyi geri getiremez.",
                ["Queue"] = "İndirme kuyruğu",
                ["EmptyTitle"] = "Kuyruğunuz hazır",
                ["EmptyBody"] = "Bir bağlantı yapıştırın, Video veya Ses ile kaliteyi seçin, ardından Ekle ve indir'i seçin.",
                ["Start"] = "Başlat",
                ["Pause"] = "Duraklat",
                ["Resume"] = "Sürdür",
                ["Cancel"] = "İptal",
                ["Retry"] = "Yeniden dene",
                ["Show"] = "Klasörde göster",
                ["Remove"] = "Kaldır",
                ["TechnicalDetails"] = "Teknik ayrıntılar",
                ["SavingTo"] = "Kaydedilecek klasör",
                ["SavedFile"] = "Kaydedilen dosya",
                ["StartAll"] = "Tümünü başlat",
                ["PauseAll"] = "Tümünü duraklat",
                ["ResumeAll"] = "Tümünü sürdür",
                ["Finalizing"] = "Sonlandırılıyor",
                ["CancelAll"] = "Tümünü iptal et",
                ["ClearCompleted"] = "Tamamlananları temizle",
                ["LegalNotice"] = "Yalnızca sahibi olduğunuz veya kaydetme yetkiniz bulunan içerikleri indirin.",
                ["Settings"] = "Ayarlar",
                ["Appearance"] = "Görünüm",
                ["Language"] = "Dil",
                ["Concurrency"] = "Eşzamanlı indirme",
                ["System"] = "Sistem",
                ["Light"] = "Açık",
                ["Dark"] = "Koyu",
                ["Auto"] = "Otomatik",
                ["AddOnly"] = "Yalnızca ekle (otomatik başlatma)",
                ["English"] = "İngilizce",
                ["Turkish"] = "Türkçe",
                ["Quality"] = "Kalite",
                ["Playlist"] = "Oynatma listesi davranışı",
                ["OverallProgress"] = "Genel indirme ilerlemesi",
                ["Throughput"] = "Toplam indirme hızı geçmişi",
                ["Thumbnail"] = "Video küçük resmi",
                ["ThisVideo"] = "Bu video",
                ["EntirePlaylist"] = "Tüm oynatma listesi",
                ["CompletedSummary"] = "{0} tamamlandı / toplam {1}",
                ["ActiveSummary"] = "{0} etkin",
                ["Estimated"] = "tahmini ({0} toplam kesin değil)",
                ["NoClipboardText"] = "Panoda metin yok.",
                ["InvalidLinks"] = "Bir veya daha fazla geçerli YouTube bağlantısı girin.",
                ["Duplicates"] = "Bu bağlantılar zaten kuyrukta.",
                ["PlaylistChoiceRequired"] = "Yalnızca oynatma listesi olan bir bağlantıyı eklemek için Tüm oynatma listesi'ni seçin.",
                ["NoNewVideos"] = "Yeni video bulunamadı.",
                ["AddedWithSkipped"] = "{0} eklendi; {1} geçersiz ve {2} yinelenen bağlantı atlandı.",
                ["AddedDownloads"] = "{0} indirme eklendi.",
                ["TemporaryFailure"] = "Geçici indirme hatası.",
                ["SelectedQualityUnavailable"] = "Seçilen kalite artık kullanılamıyor. Devam etmek için başka bir kalite seçin.",
                ["OutputFormat"] = "Çıktı biçimi",
                ["ItemProgress"] = "Öğe indirme ilerlemesi",
                ["Preparing"] = "Hazırlanıyor",
                ["FetchingMetadata"] = "Ayrıntılar alınıyor",
                ["Waiting"] = "Bekliyor",
                ["DownloadingVideo"] = "Video indiriliyor",
                ["DownloadingAudio"] = "Ses indiriliyor",
                ["Merging"] = "Sonlandırılıyor",
                ["Converting"] = "MP3'e dönüştürülüyor",
                ["Paused"] = "Duraklatıldı",
                ["Retrying"] = "Yeniden deneniyor",
                ["Completed"] = "Tamamlandı",
                ["Cancelled"] = "İptal edildi",
                ["Failed"] = "Başarısız",
                ["ResolutionPending"] = "Kalite bekleniyor",
                ["Eta"] = "Kalan {0}",
                ["Speed"] = "Hız",
                ["Remaining"] = "Kalan süre",
                ["Transferred"] = "Aktarılan",
                ["SizeExact"] = "{0} / {1}",
                ["SizeEstimated"] = "{0} / yaklaşık {1}",
                ["SizeDownloadedUnknown"] = "{0} indirildi · toplam henüz kullanılamıyor",
                ["SizeUnavailable"] = "Toplam boyut henüz kullanılamıyor",
                ["CompletedLabel"] = "Tamamlanan / toplam",
                ["ActiveLabel"] = "Etkin",
                ["TotalSpeed"] = "Toplam hız",
                ["Calculating"] = "Hesaplanıyor…",
                ["NotStarted"] = "Başlamadı",
                ["WindowAutomation"] = "FastLoad indirme yöneticisi",
                ["HeaderAutomation"] = "FastLoad üst bilgisi",
                ["PreviewAutomation"] = "Çözümlenen medya önizlemesi",
                ["PreviewThumbnailAutomation"] = "Video önizleme küçük resmi",
                ["Current"] = "Anlık",
                ["Average"] = "Ortalama",
                ["Peak"] = "En yüksek"
            }
        };

    public LocalizationService(string? language = null)
    {
        var requested = language ?? CultureInfo.CurrentUICulture.Name;
        Language = requested.StartsWith("tr", StringComparison.OrdinalIgnoreCase) ? "tr-TR" : "en-US";
    }

    public event EventHandler? LanguageChanged;
    public string Language { get; private set; }
    public IReadOnlyList<string> SupportedLanguages { get; } = ["en-US", "tr-TR"];
    public string this[string key] => Resources[Language].TryGetValue(key, out var value) ? value : Resources["en-US"].GetValueOrDefault(key, key);
    public bool Contains(string key) => Resources[Language].ContainsKey(key);

    public void SetLanguage(string language)
    {
        var normalized = language.StartsWith("tr", StringComparison.OrdinalIgnoreCase) ? "tr-TR" : "en-US";
        if (Language == normalized) return;
        Language = normalized;
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(normalized);
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(normalized);
        LanguageChanged?.Invoke(this, EventArgs.Empty);
    }
}
