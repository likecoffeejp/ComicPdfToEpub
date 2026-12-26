using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PDFtoImage;
using SkiaSharp;

namespace ComicPdfToEpub;

public partial class PendingPdfItem : INotifyPropertyChanged
{
    private string _epubSizeText = string.Empty;
    private bool _isConverted;

    public string PdfPath { get; set; } = string.Empty;
    public string DisplayName => Path.GetFileName(PdfPath);
    public string Title { get; set; } = string.Empty;
    public string SeriesName { get; set; } = string.Empty;
    public string SeriesPosition { get; set; } = string.Empty;
    public string TitleKana { get; set; } = string.Empty;
    public string Author { get; set; } = string.Empty;
    public string AuthorKana { get; set; } = string.Empty;
    public string Publisher { get; set; } = string.Empty;
    public BitmapImage? CoverPreview { get; set; }

    public bool IsConverted
    {
        get => _isConverted;
        set
        {
            if (_isConverted != value)
            {
                _isConverted = value;
                OnPropertyChanged();
            }
        }
    }

    public string EpubSizeText
    {
        get => _epubSizeText;
        set
        {
            if (_epubSizeText != value)
            {
                _epubSizeText = value;
                OnPropertyChanged();
            }
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}

public class AppUserSettings
{
    public string BindingDirection { get; set; } = "rtl";
    public string Dpi { get; set; } = "200";
    public bool TrimMarginEnabled { get; set; } = true;
    public double MarginMm { get; set; } = 0.0;
    public bool InsertBlankPage2 { get; set; } = true;
}

public partial class MainWindow : Window
{
    private readonly ObservableCollection<PendingPdfItem> _pendingItems = [];
    private bool _isProcessing = false;
    private bool _isUpdatingUi = false;

    private static readonly string SettingsFilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ComicPdfToEpub",
        "settings.json");

    public MainWindow()
    {
        InitializeComponent();

        string appVersion = GetAppVersionString();
        Title = $"{Title} {appVersion}";

        LoadUserSettings();
        PdfQueueList.ItemsSource = _pendingItems;
        Log($"準備完了 ({appVersion})。PDFファイルをドロップしてください。");
    }

    private static string GetAppVersionString()
    {
        var assembly = Assembly.GetExecutingAssembly();

        string? infoVersion = assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
            .InformationalVersion;

        if (!string.IsNullOrWhiteSpace(infoVersion))
        {
            int plusIndex = infoVersion.IndexOf('+');
            string cleanVersion = plusIndex >= 0 ? infoVersion[..plusIndex] : infoVersion;
            return cleanVersion.StartsWith('v') ? cleanVersion : $"v{cleanVersion}";
        }

        Version? asmVersion = assembly.GetName().Version;
        if (asmVersion != null)
        {
            return $"v{asmVersion.Major}.{asmVersion.Minor}.{asmVersion.Build}";
        }

        return "v1.0.0";
    }

    private void LoadUserSettings()
    {
        try
        {
            if (File.Exists(SettingsFilePath))
            {
                string json = File.ReadAllText(SettingsFilePath);
                var settings = JsonSerializer.Deserialize<AppUserSettings>(json);
                if (settings != null)
                {
                    SelectComboBoxItemByTag(BindingDirectionCombo, settings.BindingDirection);
                    SelectComboBoxItemByTag(DpiCombo, settings.Dpi);
                    TrimMarginCheck.IsChecked = settings.TrimMarginEnabled;
                    double safeMm = Math.Max(0.0, settings.MarginMm);
                    MarginMmInput.Text = safeMm.ToString("0.##", CultureInfo.InvariantCulture);
                    InsertBlankPage2Check.IsChecked = settings.InsertBlankPage2;
                }
            }
        }
        catch
        {
            // 設定ファイル破損時はデフォルト値を維持
        }

        UpdateMarginInputEnabledState();
    }

    private void SaveUserSettings()
    {
        try
        {
            string? dir = Path.GetDirectoryName(SettingsFilePath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            string directionTag = (BindingDirectionCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "rtl";
            string dpiTag = (DpiCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "200";

            var settings = new AppUserSettings
            {
                BindingDirection = directionTag,
                Dpi = dpiTag,
                TrimMarginEnabled = TrimMarginCheck.IsChecked == true,
                MarginMm = ParseMarginMm(),
                InsertBlankPage2 = InsertBlankPage2Check.IsChecked == true
            };

            string json = JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(SettingsFilePath, json);
        }
        catch
        {
            // 保存失敗時は終了処理を妨げない
        }
    }

    private static void SelectComboBoxItemByTag(ComboBox comboBox, string? targetTag)
    {
        if (string.IsNullOrWhiteSpace(targetTag)) return;

        foreach (var obj in comboBox.Items)
        {
            if (obj is ComboBoxItem item &&
                string.Equals(item.Tag?.ToString(), targetTag, StringComparison.OrdinalIgnoreCase))
            {
                comboBox.SelectedItem = item;
                return;
            }
        }
    }

    private double ParseMarginMm()
    {
        if (double.TryParse(MarginMmInput.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double mm) && mm >= 0.0)
        {
            return mm;
        }
        return 0.0;
    }

    private void TrimMarginCheck_Changed(object sender, RoutedEventArgs e)
    {
        UpdateMarginInputEnabledState();
    }

    private void UpdateMarginInputEnabledState()
    {
        if (MarginMmInput == null || TrimMarginCheck == null) return;
        MarginMmInput.IsEnabled = TrimMarginCheck.IsChecked == true;
    }

    private void Window_Closing(object sender, CancelEventArgs e)
    {
        SaveUserSettings();
    }

    private void Log(string message)
    {
        Dispatcher.Invoke(() =>
        {
            LogBox.AppendText($"[{DateTime.Now:HH:mm:ss}] {message}\n");
            LogBox.ScrollToEnd();
        });
    }

    private void DropZone_DragEnter(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = DragDropEffects.Copy;
            DropZone.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#313244"));
        }
        else
        {
            e.Effects = DragDropEffects.None;
        }
    }

    private void DropZone_DragLeave(object sender, DragEventArgs e)
    {
        DropZone.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#252536"));
    }

    private async void DropZone_Drop(object sender, DragEventArgs e)
    {
        DropZone.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#252536"));

        if (_isProcessing)
        {
            MessageBox.Show("現在処理中です。完了までお待ちください。", "処理中", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (e.Data.GetData(DataFormats.FileDrop) is not string[] droppedFiles) return;

        var pdfFiles = droppedFiles
            .Where(f => File.Exists(f) && Path.GetExtension(f).Equals(".pdf", StringComparison.OrdinalIgnoreCase))
            .OrderBy(f => f, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        if (pdfFiles.Count == 0)
        {
            Log("有効なPDFファイルが見つかりませんでした。");
            return;
        }

        SetBusyState(true);

        try
        {
            int firstNewIndex = _pendingItems.Count;

            foreach (var pdfPath in pdfFiles)
            {
                await LoadPdfAsync(pdfPath);
            }

            // ドロップされた書籍リスト全体から同一シリーズ（同一書名＋巻数）を自動判定してセット
            DetectSeriesForPendingItems();

            if (_pendingItems.Count > firstNewIndex)
            {
                PdfQueueList.SelectedIndex = -1;
                PdfQueueList.SelectedIndex = firstNewIndex;
            }
            else if (_pendingItems.Count > 0 && PdfQueueList.SelectedIndex < 0)
            {
                PdfQueueList.SelectedIndex = 0;
            }

            if (_pendingItems.Any(i => !i.IsConverted))
            {
                CreateEpubButton.IsEnabled = true;
                Log("書誌情報・シリーズ設定を確認し、「ePub作成」ボタンを押してください。");
            }
        }
        finally
        {
            SetBusyState(false);
        }
    }

    /// <summary>
    /// 同一書名で始まる本が2冊以上ある場合、シリーズ名と巻数（group-position）を自動設定する
    /// </summary>
    private void DetectSeriesForPendingItems()
    {
        var parsedList = _pendingItems
            .Select(item => new
            {
                Item = item,
                Parsed = ParseSeriesAndVolume(item.Title)
            })
            .ToList();

        var seriesGroups = parsedList
            .Where(x => !string.IsNullOrWhiteSpace(x.Parsed.SeriesBase))
            .GroupBy(x => x.Parsed.SeriesBase, StringComparer.CurrentCultureIgnoreCase)
            .Where(g => g.Count() >= 2);

        foreach (var group in seriesGroups)
        {
            string canonicalSeriesName = group.First().Parsed.SeriesBase;
            int fallbackIndex = 1;

            foreach (var entry in group)
            {
                if (string.IsNullOrWhiteSpace(entry.Item.SeriesName))
                {
                    entry.Item.SeriesName = canonicalSeriesName;
                }
                if (string.IsNullOrWhiteSpace(entry.Item.SeriesPosition))
                {
                    entry.Item.SeriesPosition = !string.IsNullOrWhiteSpace(entry.Parsed.VolumeNumber)
                        ? entry.Parsed.VolumeNumber
                        : fallbackIndex.ToString(CultureInfo.InvariantCulture);
                }
                fallbackIndex++;
            }

            Log($"シリーズ自動検出: 「{canonicalSeriesName}」（全{group.Count()}冊）をシリーズに設定しました。");
        }
    }

    /// <summary>
    /// 書籍名からシリーズ名と巻数を抽出する
    /// 例: "ワンピース 第01巻" -> ("ワンピース", "1")
    ///     "ワンピース 01-02"  -> ("ワンピース", "01-02")
    ///     "進撃の巨人 Vol.01-02巻" -> ("進撃の巨人", "01-02")
    /// </summary>
    private static (string SeriesBase, string VolumeNumber) ParseSeriesAndVolume(string rawTitle)
    {
        if (string.IsNullOrWhiteSpace(rawTitle))
            return (string.Empty, string.Empty);

        // 全角数字・全角ハイフン（－）などを半角に正規化
        string normalized = rawTitle.Normalize(System.Text.NormalizationForm.FormKC).Trim();

        var match = SeriesVolumeRegex().Match(normalized);
        if (match.Success)
        {
            string baseTitle = match.Groups["series"].Value.Trim(' ', ' ', '-', '_', '・', '：', ':');
            string rawNum = match.Groups["num"].Value;

            // "01-02" のようなハイフン付き形式は int.TryParse が false になるため、そのまま返す
            if (int.TryParse(rawNum, NumberStyles.Integer, CultureInfo.InvariantCulture, out int volInt))
            {
                return (baseTitle, volInt.ToString(CultureInfo.InvariantCulture));
            }
            return (baseTitle, rawNum);
        }

        return (normalized, string.Empty);
    }

    [GeneratedRegex(@"^(?<series>.+?)(?:[\s \-_・：:]*)(?:第|Vol\.?|VOL\.?|vol\.?|#|No\.?|NO\.?)?\s*(?<num>\d+(?:-\d+|\.\d+)?)\s*(?:巻|話|部)?\s*(?:\([^)]*\)|\[[^\]]*\])?$")]
    private static partial Regex SeriesVolumeRegex();

    private async Task LoadPdfAsync(string pdfPath)
    {
        string fileName = Path.GetFileName(pdfPath);
        string defaultTitle = Path.GetFileNameWithoutExtension(pdfPath);
        Log($"読み込み中: {fileName}");

        try
        {
            using SKBitmap? coverBitmap = await Task.Run(() =>
            {
                byte[] pdfBytes = File.ReadAllBytes(pdfPath);
                int count = Conversion.GetPageCount(pdfBytes);
                if (count <= 0)
                {
                    throw new InvalidDataException("PDFにページが含まれていません。");
                }
                return Conversion.ToImage(pdfBytes, page: 0, options: new(Dpi: 120));
            });

            if (coverBitmap == null)
            {
                throw new InvalidDataException("表紙画像のレンダリングに失敗しました。");
            }

            BitmapImage previewImage = ConvertToBitmapImage(coverBitmap);

            string retainedAuthor = AuthorInput.Text.Trim();
            string retainedAuthorKana = AuthorKanaInput.Text.Trim();
            string retainedPublisher = PublisherInput.Text.Trim();

            var item = new PendingPdfItem
            {
                PdfPath = pdfPath,
                Title = defaultTitle,
                TitleKana = string.Empty,
                Author = retainedAuthor,
                AuthorKana = retainedAuthorKana,
                Publisher = retainedPublisher,
                CoverPreview = previewImage
            };

            _pendingItems.Add(item);
            Log($"読み込み完了: {fileName}");
        }
        catch (UnauthorizedAccessException)
        {
            Log($"[エラー] ファイルへのアクセス権がありません: {fileName}");
        }
        catch (IOException ex)
        {
            Log($"[エラー] ファイルが開けません（他アプリで使用中か破損しています）: {fileName} ({ex.Message})");
        }
        catch (Exception ex)
        {
            Log($"[エラー] PDF読み込みに失敗しました: {fileName} ({ex.Message})");
        }
    }

    private void CoverPreviewBorder_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount != 2) return;
        if (PdfQueueList.SelectedItem is not PendingPdfItem item || item.CoverPreview == null) return;

        try
        {
            string safeName = SanitizeFileName(item.Title);
            string tempImagePath = Path.Combine(Path.GetTempPath(), $"ComicCoverPreview_{safeName}.png");

            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(item.CoverPreview));
            using (var fileStream = new FileStream(tempImagePath, FileMode.Create, FileAccess.Write, FileShare.Read))
            {
                encoder.Save(fileStream);
            }

            Process.Start(new ProcessStartInfo
            {
                FileName = tempImagePath,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            Log($"[エラー] 表紙画像を外部アプリで開けませんでした: {ex.Message}");
            MessageBox.Show($"表紙画像を開けませんでした:\n{ex.Message}", "起動エラー", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void PdfQueueList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (PdfQueueList.SelectedItem is not PendingPdfItem item)
        {
            CoverPreviewImage.Source = null;
            return;
        }

        _isUpdatingUi = true;
        TitleInput.Text = item.Title;
        SeriesNameInput.Text = item.SeriesName;
        SeriesPosInput.Text = item.SeriesPosition;
        TitleKanaInput.Text = item.TitleKana;

        if (!string.IsNullOrWhiteSpace(item.Author))
        {
            AuthorInput.Text = item.Author;
            AuthorKanaInput.Text = item.AuthorKana;
        }
        else if (!string.IsNullOrWhiteSpace(AuthorInput.Text))
        {
            item.Author = AuthorInput.Text.Trim();
            item.AuthorKana = AuthorKanaInput.Text.Trim();
        }
        else
        {
            AuthorInput.Text = string.Empty;
            AuthorKanaInput.Text = string.Empty;
        }

        if (!string.IsNullOrWhiteSpace(item.Publisher))
        {
            PublisherInput.Text = item.Publisher;
        }
        else if (!string.IsNullOrWhiteSpace(PublisherInput.Text))
        {
            item.Publisher = PublisherInput.Text.Trim();
        }
        else
        {
            PublisherInput.Text = string.Empty;
        }

        CoverPreviewImage.Source = item.CoverPreview;
        _isUpdatingUi = false;
    }

    private void MetadataInput_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_isUpdatingUi || PdfQueueList.SelectedItem is not PendingPdfItem item) return;

        item.Title = TitleInput.Text;
        item.SeriesName = SeriesNameInput.Text;
        item.SeriesPosition = SeriesPosInput.Text;
        item.TitleKana = TitleKanaInput.Text;
        item.Author = AuthorInput.Text;
        item.AuthorKana = AuthorKanaInput.Text;
        item.Publisher = PublisherInput.Text;

        foreach (var other in _pendingItems)
        {
            if (ReferenceEquals(other, item) || other.IsConverted) continue;

            other.Author = item.Author;
            other.AuthorKana = item.AuthorKana;
            other.Publisher = item.Publisher;
        }
    }

    private void ClearQueueButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isProcessing) return;

        _pendingItems.Clear();
        _isUpdatingUi = true;
        TitleInput.Text = string.Empty;
        SeriesNameInput.Text = string.Empty;
        SeriesPosInput.Text = string.Empty;
        TitleKanaInput.Text = string.Empty;
        AuthorInput.Text = string.Empty;
        AuthorKanaInput.Text = string.Empty;
        PublisherInput.Text = string.Empty;
        CoverPreviewImage.Source = null;
        _isUpdatingUi = false;
        CreateEpubButton.IsEnabled = false;
        Log("書籍リストおよび入力欄をすべてクリアしました。");
    }

    private async void CreateEpubButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isProcessing) return;

        var itemsToConvert = _pendingItems.Where(i => !i.IsConverted).ToList();
        if (itemsToConvert.Count == 0) return;

        foreach (var item in itemsToConvert)
        {
            if (string.IsNullOrWhiteSpace(item.Title))
            {
                PdfQueueList.SelectedItem = item;
                MessageBox.Show("書籍名が空欄です。書籍名を入力してください。", "入力確認", MessageBoxButton.OK, MessageBoxImage.Warning);
                TitleInput.Focus();
                return;
            }
        }

        double marginMm = 0.0;
        if (TrimMarginCheck.IsChecked == true)
        {
            if (!double.TryParse(MarginMmInput.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out marginMm) || marginMm < 0.0 || marginMm > 30.0)
            {
                MessageBox.Show("余白量は 0 ～ 30 の数値（mm）で入力してください。", "入力確認", MessageBoxButton.OK, MessageBoxImage.Warning);
                MarginMmInput.Focus();
                return;
            }
        }

        SetBusyState(true);

        bool isRtl = ((ComboBoxItem)BindingDirectionCombo.SelectedItem).Tag.ToString() == "rtl";
        int dpi = int.Parse(((ComboBoxItem)DpiCombo.SelectedItem).Tag.ToString()!);
        bool trimMargin = TrimMarginCheck.IsChecked == true;
        bool insertBlankPage2 = InsertBlankPage2Check.IsChecked == true;
        double marginRatio = marginMm / 176.0;

        int successCount = 0;

        string lastAuthor = AuthorInput.Text.Trim();
        string lastAuthorKana = AuthorKanaInput.Text.Trim();
        string lastPublisher = PublisherInput.Text.Trim();

        try
        {
            foreach (var item in itemsToConvert)
            {
                if (string.IsNullOrWhiteSpace(item.Author) && !string.IsNullOrWhiteSpace(lastAuthor))
                {
                    item.Author = lastAuthor;
                    item.AuthorKana = lastAuthorKana;
                }
                if (string.IsNullOrWhiteSpace(item.Publisher) && !string.IsNullOrWhiteSpace(lastPublisher))
                {
                    item.Publisher = lastPublisher;
                }

                long? createdBytes = await ConvertSinglePdfToEpubAsync(item, isRtl, dpi, trimMargin, marginRatio, marginMm, insertBlankPage2);
                if (createdBytes.HasValue)
                {
                    successCount++;
                    lastAuthor = item.Author;
                    lastAuthorKana = item.AuthorKana;
                    lastPublisher = item.Publisher;

                    double sizeMb = createdBytes.Value / (1024.0 * 1024.0);
                    item.EpubSizeText = $"{sizeMb:0.00} MB";
                    item.IsConverted = true;
                }
            }

            Log($"変換処理終了: {successCount} / {itemsToConvert.Count} 件成功");

            _isUpdatingUi = true;
            AuthorInput.Text = lastAuthor;
            AuthorKanaInput.Text = lastAuthorKana;
            PublisherInput.Text = lastPublisher;
            _isUpdatingUi = false;
        }
        finally
        {
            SetBusyState(false);
            ConvertProgress.Value = 0;
        }
    }

    private async Task<long?> ConvertSinglePdfToEpubAsync(PendingPdfItem item, bool isRtl, int dpi, bool trimMargin, double marginRatio, double marginMm, bool insertBlankPage2)
    {
        string outputDir = Path.GetDirectoryName(item.PdfPath) ?? Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
        string safeFileName = SanitizeFileName(item.Title);
        string outputEpubPath = Path.Combine(outputDir, $"{safeFileName}.epub");

        // XMLやCSS等のオーバーヘッドを考慮し、目標上限を96MB（100MB未満）に設定
        const long maxEpubImageBytes = 96L * 1024 * 1024;
        const int jpegQuality = 88;

        string trimDesc = trimMargin ? $"余白カット有効(残し余白 {marginMm:0.##}mm)" : "余白カット無効";
        string seriesDesc = !string.IsNullOrWhiteSpace(item.SeriesName)
            ? $" / シリーズ: {item.SeriesName} #{item.SeriesPosition}"
            : "";
        Log($"ePub変換開始: 「{item.Title}」 [{trimDesc}]{seriesDesc}");

        try
        {
            await Task.Run(() =>
            {
                if (!File.Exists(item.PdfPath))
                {
                    throw new FileNotFoundException("元のPDFファイルが見つかりません。", item.PdfPath);
                }

                byte[] pdfBytes = File.ReadAllBytes(item.PdfPath);
                int pageCount = Conversion.GetPageCount(pdfBytes);
                if (pageCount <= 0)
                {
                    throw new InvalidDataException("有効なページが存在しません。");
                }

                int capacity = insertBlankPage2 ? pageCount + 1 : pageCount;
                var pagesData = new List<EpubPageData>(capacity);
                int nextPageNumber = 1;
                long totalImageBytes = 0;

                // 1. まずは元の画像サイズ（指定DPI）のまま全ページを変換
                for (int i = 0; i < pageCount; i++)
                {
                    try
                    {
                        using SKBitmap rawBitmap = Conversion.ToImage(pdfBytes, page: i, options: new(Dpi: dpi))
                            ?? throw new InvalidDataException($"{i + 1}ページ目の画像化に失敗しました。");

                        using SKBitmap processedBitmap = trimMargin
                            ? ImageProcessor.TrimAndAdd2mmMargin(rawBitmap, marginRatio)
                            : rawBitmap.Copy();

                        using SKImage image = SKImage.FromBitmap(processedBitmap);
                        using SKData encoded = image.Encode(SKEncodedImageFormat.Jpeg, jpegQuality)
                            ?? throw new InvalidOperationException($"{i + 1}ページ目のJPEG圧縮に失敗しました。");

                        byte[] imgBytes = encoded.ToArray();
                        int pageNum = nextPageNumber++;
                        pagesData.Add(new EpubPageData
                        {
                            PageNumber = pageNum,
                            FileName = $"page_{pageNum:D4}.jpg",
                            ImageBytes = imgBytes,
                            Width = processedBitmap.Width,
                            Height = processedBitmap.Height
                        });
                        totalImageBytes += imgBytes.Length;

                        // 2ページ目の白紙画像（表紙と同サイズ）を追加
                        if (i == 0 && insertBlankPage2)
                        {
                            int coverWidth = processedBitmap.Width;
                            int coverHeight = processedBitmap.Height;
                            byte[] blankJpegBytes = CreateBlankWhiteJpeg(coverWidth, coverHeight);
                            int blankPageNum = nextPageNumber++;

                            pagesData.Add(new EpubPageData
                            {
                                PageNumber = blankPageNum,
                                FileName = $"page_{blankPageNum:D4}.jpg",
                                ImageBytes = blankJpegBytes,
                                Width = coverWidth,
                                Height = coverHeight
                            });
                            totalImageBytes += blankJpegBytes.Length;

                            Log($"  2ページ目に表紙と同サイズ ({coverWidth}x{coverHeight}) の白紙イメージを追加しました。");
                        }
                    }
                    catch (OutOfMemoryException)
                    {
                        throw new OutOfMemoryException($"メモリ不足が発生しました（{i + 1}ページ目）。DPIを150または200に下げて再試行してください。");
                    }

                    int current = i + 1;
                    Dispatcher.Invoke(() =>
                    {
                        ConvertProgress.Maximum = pageCount;
                        ConvertProgress.Value = current;
                    });

                    if (current % 25 == 0 || current == pageCount)
                    {
                        Log($"  ページ処理中... {current} / {pageCount}");
                    }
                }

                // 2. 合計サイズが100MB上限（安全値96MB）を超えそうな場合のみ、収まるように自動縮小
                int resizeAttempt = 0;
                while (totalImageBytes > maxEpubImageBytes && resizeAttempt < 3)
                {
                    resizeAttempt++;
                    double currentMb = totalImageBytes / (1024.0 * 1024.0);
                    double scale = Math.Sqrt((double)maxEpubImageBytes / totalImageBytes) * 0.95;
                    Log($"  [自動リサイズ] 画像合計 {currentMb:0.0} MB が上限を超えるため、全ページを {scale * 100:0.0}% に縮小します（試行 {resizeAttempt} 回目）...");

                    long newTotalBytes = 0;
                    for (int p = 0; p < pagesData.Count; p++)
                    {
                        var page = pagesData[p];
                        int newWidth = Math.Max(100, (int)Math.Round(page.Width * scale));
                        int newHeight = Math.Max(100, (int)Math.Round(page.Height * scale));

                        byte[] resizedBytes = ResizeJpeg(page.ImageBytes, newWidth, newHeight, jpegQuality);
                        page.ImageBytes = resizedBytes;
                        page.Width = newWidth;
                        page.Height = newHeight;
                        newTotalBytes += resizedBytes.Length;
                    }

                    totalImageBytes = newTotalBytes;
                    Log($"  [自動リサイズ完了] 縮小後の画像合計: {totalImageBytes / (1024.0 * 1024.0):0.0} MB");
                }

                EpubBuilder.BuildFixedLayoutEpub(
                    outputEpubPath,
                    item.Title.Trim(),
                    item.Author.Trim(),
                    item.Publisher.Trim(),
                    pagesData,
                    isRtl,
                    item.TitleKana.Trim(),
                    item.AuthorKana.Trim(),
                    item.SeriesName.Trim(),
                    item.SeriesPosition.Trim());
            });

            long fileSizeBytes = new FileInfo(outputEpubPath).Length;
            double fileSizeMb = fileSizeBytes / (1024.0 * 1024.0);
            Log($"出力完了: {outputEpubPath} ({fileSizeMb:0.00} MB)");
            return fileSizeBytes;
        }
        catch (IOException ex)
        {
            Log($"[エラー] ファイル書き込み失敗（出力先ePubが別アプリで開かれている可能性があります）: {ex.Message}");
            MessageBox.Show($"ファイル書き込みエラー:\n{ex.Message}\n\n出力先のePubファイルが開かれていないか確認してください。", "書き込みエラー", MessageBoxButton.OK, MessageBoxImage.Error);
            return null;
        }
        catch (Exception ex)
        {
            Log($"[エラー] 変換失敗 ({item.DisplayName}): {ex.Message}");
            MessageBox.Show($"「{item.DisplayName}」の変換中にエラーが発生しました:\n{ex.Message}", "変換エラー", MessageBoxButton.OK, MessageBoxImage.Error);
            return null;
        }
    }

    /// <summary>
    /// JPEGバイト配列を指定サイズに高品質縮小して再エンコードする（SkiaSharp v3警告非発生版）
    /// </summary>
    private static byte[] ResizeJpeg(byte[] jpegBytes, int newWidth, int newHeight, int quality)
    {
        using var sourceBitmap = SKBitmap.Decode(jpegBytes)
            ?? throw new InvalidOperationException("リサイズ元画像のデコードに失敗しました。");

        using var resizedBitmap = new SKBitmap(newWidth, newHeight, sourceBitmap.ColorType, sourceBitmap.AlphaType);
        using (var canvas = new SKCanvas(resizedBitmap))
        {
            canvas.Clear(SKColors.White);
            using var sourceImage = SKImage.FromBitmap(sourceBitmap);
            var srcRect = new SKRect(0, 0, sourceBitmap.Width, sourceBitmap.Height);
            var destRect = new SKRect(0, 0, newWidth, newHeight);
            canvas.DrawImage(sourceImage, srcRect, destRect, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        }

        using var outputImage = SKImage.FromBitmap(resizedBitmap);
        using var encoded = outputImage.Encode(SKEncodedImageFormat.Jpeg, quality)
            ?? throw new InvalidOperationException("リサイズ後のJPEGエンコードに失敗しました。");

        return encoded.ToArray();
    }

    private static byte[] CreateBlankWhiteJpeg(int width, int height)
    {
        using var blankBitmap = new SKBitmap(width, height, SKColorType.Rgba8888, SKAlphaType.Opaque);
        using (var canvas = new SKCanvas(blankBitmap))
        {
            canvas.Clear(SKColors.White);
        }

        using SKImage image = SKImage.FromBitmap(blankBitmap);
        using SKData encoded = image.Encode(SKEncodedImageFormat.Jpeg, 88)
            ?? throw new InvalidOperationException("白紙ページのJPEG生成に失敗しました。");

        return encoded.ToArray();
    }

    private void SetBusyState(bool isBusy)
    {
        _isProcessing = isBusy;
        DropZone.AllowDrop = !isBusy;
        CreateEpubButton.IsEnabled = !isBusy && _pendingItems.Any(i => !i.IsConverted);
        ClearQueueButton.IsEnabled = !isBusy;
    }

    private static string SanitizeFileName(string name)
    {
        char[] invalidChars = Path.GetInvalidFileNameChars();
        string cleaned = new string(name.Trim().Select(c => invalidChars.Contains(c) ? '_' : c).ToArray());
        return string.IsNullOrWhiteSpace(cleaned) ? "OutputBook" : cleaned;
    }

    private static BitmapImage ConvertToBitmapImage(SKBitmap skBitmap)
    {
        using SKImage image = SKImage.FromBitmap(skBitmap);
        using SKData data = image.Encode(SKEncodedImageFormat.Png, 90);
        using var stream = new MemoryStream(data.ToArray());

        var bitmapImage = new BitmapImage();
        bitmapImage.BeginInit();
        bitmapImage.CacheOption = BitmapCacheOption.OnLoad;
        bitmapImage.StreamSource = stream;
        bitmapImage.EndInit();
        bitmapImage.Freeze();
        return bitmapImage;
    }
}