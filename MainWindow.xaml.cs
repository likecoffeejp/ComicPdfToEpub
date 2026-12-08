using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PDFtoImage;
using SkiaSharp;

namespace ComicPdfToEpub;

public class PendingPdfItem
{
    public string PdfPath { get; set; } = string.Empty;
    public string DisplayName => Path.GetFileName(PdfPath);
    public string Title { get; set; } = string.Empty;
    public string TitleKana { get; set; } = string.Empty;
    public string Author { get; set; } = string.Empty;
    public string AuthorKana { get; set; } = string.Empty;
    public string Publisher { get; set; } = string.Empty;
    public bool IsAuthorAiDetected { get; set; }
    public bool IsPublisherAiDetected { get; set; }
    public BitmapImage? CoverPreview { get; set; }
}

public partial class MainWindow : Window
{
    private readonly ObservableCollection<PendingPdfItem> _pendingItems = [];
    private bool _isProcessing = false;
    private bool _isUpdatingUi = false;

    public MainWindow()
    {
        InitializeComponent();
        PdfQueueList.ItemsSource = _pendingItems;
        Log("準備完了。PDFファイルをドロップしてください。");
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
            .ToList();

        if (pdfFiles.Count == 0)
        {
            Log("有効なPDFファイルが見つかりませんでした。");
            return;
        }

        SetBusyState(true);
        string apiKey = ApiKeyBox.Password;

        try
        {
            foreach (var pdfPath in pdfFiles)
            {
                await LoadAndAnalyzePdfAsync(pdfPath, apiKey);
            }

            if (_pendingItems.Count > 0)
            {
                PdfQueueList.SelectedIndex = 0;
                CreateEpubButton.IsEnabled = true;
                Log("書誌情報を確認・必要に応じて入力し、「ePub作成」ボタンを押してください。");
            }
        }
        finally
        {
            SetBusyState(false);
        }
    }

    private async Task LoadAndAnalyzePdfAsync(string pdfPath, string apiKey)
    {
        string fileName = Path.GetFileName(pdfPath);
        string defaultTitle = Path.GetFileNameWithoutExtension(pdfPath);
        Log($"読み込み中: {fileName}");

        try
        {
            // 表紙（1ページ目）を低負荷DPIで抽出（ストリーム自動破棄・日本語パス例外回避のため byte[] を使用）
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

            // 現在保持されている著者名・出版社名（1冊目作成後の連続作成時や複数ドロップ時の引き継ぎ用）
            string retainedAuthor = AuthorInput.Text.Trim();
            string retainedAuthorKana = AuthorKanaInput.Text.Trim();
            string retainedPublisher = PublisherInput.Text.Trim();

            // AIによる表紙スキャン（書籍名カナ・著者名・著者名カナ・出版社名の推測）
            Log($"表紙をAIスキャン中: {fileName}");
            var (aiMeta, statusMsg) = await CoverAiAnalyzer.AnalyzeCoverAsync(coverBitmap, defaultTitle, apiKey);
            Log($"  {statusMsg}");

            bool authorDetected = !string.IsNullOrWhiteSpace(aiMeta.Author);
            bool publisherDetected = !string.IsNullOrWhiteSpace(aiMeta.Publisher);

            // AIで判別できた場合はAI結果を採用、判別できなかった場合は保持している値を引き継ぐ
            string resolvedAuthor = authorDetected ? aiMeta.Author : retainedAuthor;
            string resolvedAuthorKana = !string.IsNullOrWhiteSpace(aiMeta.AuthorKana)
                ? aiMeta.AuthorKana
                : (authorDetected ? string.Empty : retainedAuthorKana);
            string resolvedPublisher = publisherDetected ? aiMeta.Publisher : retainedPublisher;

            var item = new PendingPdfItem
            {
                PdfPath = pdfPath,
                Title = defaultTitle,
                TitleKana = aiMeta.TitleKana,
                Author = resolvedAuthor,
                AuthorKana = resolvedAuthorKana,
                Publisher = resolvedPublisher,
                IsAuthorAiDetected = authorDetected,
                IsPublisherAiDetected = publisherDetected,
                CoverPreview = previewImage
            };

            _pendingItems.Add(item);

            // 1冊目でAIが判別できた場合、UI欄も更新して以降の巻のデフォルト値として保持する
            _isUpdatingUi = true;
            if (authorDetected)
            {
                AuthorInput.Text = resolvedAuthor;
                AuthorKanaInput.Text = resolvedAuthorKana;
            }
            if (publisherDetected)
            {
                PublisherInput.Text = resolvedPublisher;
            }
            _isUpdatingUi = false;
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
            Log($"[エラー] PDF解析に失敗しました: {fileName} ({ex.Message})");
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
        item.TitleKana = TitleKanaInput.Text;
        item.Author = AuthorInput.Text;
        item.AuthorKana = AuthorKanaInput.Text;
        item.Publisher = PublisherInput.Text;

        // AI判別できなかった（未設定の）2冊目以降の待機アイテムにも、入力した著者名・出版社名を自動引き継ぎする
        foreach (var other in _pendingItems)
        {
            if (ReferenceEquals(other, item)) continue;

            if (!other.IsAuthorAiDetected)
            {
                other.Author = item.Author;
                other.AuthorKana = item.AuthorKana;
            }
            if (!other.IsPublisherAiDetected)
            {
                other.Publisher = item.Publisher;
            }
        }
    }

    private void ClearQueueButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isProcessing) return;

        _pendingItems.Clear();
        _isUpdatingUi = true;
        TitleInput.Text = string.Empty;
        TitleKanaInput.Text = string.Empty;
        AuthorInput.Text = string.Empty;
        AuthorKanaInput.Text = string.Empty;
        PublisherInput.Text = string.Empty;
        CoverPreviewImage.Source = null;
        _isUpdatingUi = false;
        CreateEpubButton.IsEnabled = false;
        Log("待機リストおよび入力欄をすべてクリアしました。");
    }

    private async void CreateEpubButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isProcessing || _pendingItems.Count == 0) return;

        // 書籍名が空欄の項目があるかチェック
        foreach (var item in _pendingItems)
        {
            if (string.IsNullOrWhiteSpace(item.Title))
            {
                PdfQueueList.SelectedItem = item;
                MessageBox.Show("書籍名が空欄です。書籍名を入力してください。", "入力確認", MessageBoxButton.OK, MessageBoxImage.Warning);
                TitleInput.Focus();
                return;
            }
        }

        SetBusyState(true);

        bool isRtl = ((ComboBoxItem)BindingDirectionCombo.SelectedItem).Tag.ToString() == "rtl";
        int dpi = int.Parse(((ComboBoxItem)DpiCombo.SelectedItem).Tag.ToString()!);
        bool trimMargin = TrimMarginCheck.IsChecked == true;

        var itemsToConvert = _pendingItems.ToList();
        int successCount = 0;

        // 2冊目以降の連続作成用に、現在の著者名・出版社名を保持
        string lastAuthor = AuthorInput.Text.Trim();
        string lastAuthorKana = AuthorKanaInput.Text.Trim();
        string lastPublisher = PublisherInput.Text.Trim();

        try
        {
            foreach (var item in itemsToConvert)
            {
                // アイテム側の著者名・出版社名が空の場合、保持している値を補完してePub作成に使用
                if (string.IsNullOrWhiteSpace(item.Author) && !string.IsNullOrWhiteSpace(lastAuthor))
                {
                    item.Author = lastAuthor;
                    item.AuthorKana = lastAuthorKana;
                }
                if (string.IsNullOrWhiteSpace(item.Publisher) && !string.IsNullOrWhiteSpace(lastPublisher))
                {
                    item.Publisher = lastPublisher;
                }

                bool ok = await ConvertSinglePdfToEpubAsync(item, isRtl, dpi, trimMargin);
                if (ok)
                {
                    successCount++;
                    lastAuthor = item.Author;
                    lastAuthorKana = item.AuthorKana;
                    lastPublisher = item.Publisher;
                    _pendingItems.Remove(item);
                }
            }

            Log($"変換処理終了: {successCount} / {itemsToConvert.Count} 件成功");
            if (_pendingItems.Count == 0)
            {
                CreateEpubButton.IsEnabled = false;
                CoverPreviewImage.Source = null;
                _isUpdatingUi = true;
                TitleInput.Text = string.Empty;
                TitleKanaInput.Text = string.Empty;
                // 次のPDFを連続ドロップした際に引き継げるよう、著者名・出版社名は保持する
                AuthorInput.Text = lastAuthor;
                AuthorKanaInput.Text = lastAuthorKana;
                PublisherInput.Text = lastPublisher;
                _isUpdatingUi = false;
            }
        }
        finally
        {
            SetBusyState(false);
            ConvertProgress.Value = 0;
        }
    }

    private async Task<bool> ConvertSinglePdfToEpubAsync(PendingPdfItem item, bool isRtl, int dpi, bool trimMargin)
    {
        string outputDir = Path.GetDirectoryName(item.PdfPath) ?? Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
        string safeFileName = SanitizeFileName(item.Title);
        string outputEpubPath = Path.Combine(outputDir, $"{safeFileName}.epub");

        Log($"ePub変換開始: 「{item.Title}」 (著者: {(string.IsNullOrWhiteSpace(item.Author) ? "未設定" : item.Author)} / 出版社: {(string.IsNullOrWhiteSpace(item.Publisher) ? "未設定" : item.Publisher)})");

        try
        {
            await Task.Run(() =>
            {
                if (!File.Exists(item.PdfPath))
                {
                    throw new FileNotFoundException("元のPDFファイルが見つかりません。", item.PdfPath);
                }

                // ストリーム自動破棄・日本語パス例外回避のため byte[] として読み込む
                byte[] pdfBytes = File.ReadAllBytes(item.PdfPath);
                int pageCount = Conversion.GetPageCount(pdfBytes);
                if (pageCount <= 0)
                {
                    throw new InvalidDataException("有効なページが存在しません。");
                }

                var pagesData = new List<EpubPageData>(pageCount);

                for (int i = 0; i < pageCount; i++)
                {
                    try
                    {
                        using SKBitmap rawBitmap = Conversion.ToImage(pdfBytes, page: i, options: new(Dpi: dpi))
                            ?? throw new InvalidDataException($"{i + 1}ページ目の画像化に失敗しました。");

                        using SKBitmap processedBitmap = trimMargin
                            ? ImageProcessor.TrimAndAdd2mmMargin(rawBitmap)
                            : rawBitmap.Copy();

                        using SKImage image = SKImage.FromBitmap(processedBitmap);
                        using SKData encoded = image.Encode(SKEncodedImageFormat.Jpeg, 88)
                            ?? throw new InvalidOperationException($"{i + 1}ページ目のJPEG圧縮に失敗しました。");

                        pagesData.Add(new EpubPageData
                        {
                            PageNumber = i + 1,
                            FileName = $"page_{i + 1:D4}.jpg",
                            ImageBytes = encoded.ToArray(),
                            Width = processedBitmap.Width,
                            Height = processedBitmap.Height
                        });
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

                EpubBuilder.BuildFixedLayoutEpub(
                    outputEpubPath,
                    item.Title.Trim(),
                    item.Author.Trim(),
                    item.Publisher.Trim(),
                    pagesData,
                    isRtl,
                    item.TitleKana.Trim(),
                    item.AuthorKana.Trim());
            });

            Log($"出力完了: {outputEpubPath}");
            return true;
        }
        catch (IOException ex)
        {
            Log($"[エラー] ファイル書き込み失敗（出力先ePubが別アプリで開かれている可能性があります）: {ex.Message}");
            MessageBox.Show($"ファイル書き込みエラー:\n{ex.Message}\n\n出力先のePubファイルが開かれていないか確認してください。", "書き込みエラー", MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
        catch (Exception ex)
        {
            Log($"[エラー] 変換失敗 ({item.DisplayName}): {ex.Message}");
            MessageBox.Show($"「{item.DisplayName}」の変換中にエラーが発生しました:\n{ex.Message}", "変換エラー", MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
    }

    private void SetBusyState(bool isBusy)
    {
        _isProcessing = isBusy;
        DropZone.AllowDrop = !isBusy;
        CreateEpubButton.IsEnabled = !isBusy && _pendingItems.Count > 0;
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