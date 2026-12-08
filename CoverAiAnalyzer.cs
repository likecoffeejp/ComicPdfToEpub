using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using SkiaSharp;

namespace ComicPdfToEpub;

public class BookMetadataResult
{
    [JsonPropertyName("title_kana")]
    public string TitleKana { get; set; } = string.Empty;

    [JsonPropertyName("author")]
    public string Author { get; set; } = string.Empty;

    [JsonPropertyName("author_kana")]
    public string AuthorKana { get; set; } = string.Empty;

    [JsonPropertyName("publisher")]
    public string Publisher { get; set; } = string.Empty;
}

public static class CoverAiAnalyzer
{
    private static readonly HttpClient _httpClient = new()
    {
        Timeout = TimeSpan.FromSeconds(25)
    };

    private static string? _cachedModelPath;

    /// <summary>
    /// 表紙画像とPDFファイル名をGemini APIに送信し、書籍名(カナ)・著者名・著者名(カナ)・出版社名を推測する
    /// </summary>
    public static async Task<(BookMetadataResult Result, string StatusMessage)> AnalyzeCoverAsync(
        SKBitmap coverBitmap, string defaultTitle, string apiKey)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            return (new BookMetadataResult(), "APIキー未設定のためAIスキャンをスキップしました。手動で入力してください。");
        }

        string trimmedKey = apiKey.Trim();

        try
        {
            // 利用可能なFlashモデルを自動取得（例: "models/gemini-2.5-flash" 等）
            string modelPath = await ResolveAvailableFlashModelAsync(trimmedKey);
            string endpoint = $"https://generativelanguage.googleapis.com/v1beta/{modelPath}:generateContent?key={trimmedKey}";

            // AI送信用に長辺1024px以下に縮小して軽量化
            using SKBitmap resized = ResizeForAi(coverBitmap, 1024);
            using SKImage image = SKImage.FromBitmap(resized);
            using SKData encoded = image.Encode(SKEncodedImageFormat.Jpeg, 80);
            string base64Image = Convert.ToBase64String(encoded.ToArray());

            string promptText =
                $"この日本の書籍（主にコミック）の表紙画像とファイル名「{defaultTitle}」から、以下の書誌情報を抽出・推測してください。\n" +
                "1. title_kana: 書籍名の読み仮名（全角カタカナ。巻数や記号は元の表記に合わせるか自然な読みに統一。例: エイリアンストリート 01-02）\n" +
                "2. author: 著者名（画像から判別できない場合は空文字 \"\"）\n" +
                "3. author_kana: 著者名の読み仮名（全角カタカナ、スペースなし。例: ナリタミナコ。判別できない場合は空文字 \"\"）\n" +
                "4. publisher: 出版社名（画像から判別できない場合は空文字 \"\"）\n" +
                "必ず次のJSON形式のみで出力してください: " +
                "{\"title_kana\": \"書籍名カナ\", \"author\": \"著者名\", \"author_kana\": \"著者名カナ\", \"publisher\": \"出版社名\"}";

            var requestBody = new
            {
                contents = new[]
                {
                    new
                    {
                        parts = new object[]
                        {
                            new { text = promptText },
                            new
                            {
                                inline_data = new
                                {
                                    mime_type = "image/jpeg",
                                    data = base64Image
                                }
                            }
                        }
                    }
                },
                generationConfig = new
                {
                    responseMimeType = "application/json",
                    temperature = 0.1
                }
            };

            string jsonPayload = JsonSerializer.Serialize(requestBody);
            using var content = new StringContent(jsonPayload, Encoding.UTF8, "application/json");
            using var response = await _httpClient.PostAsync(endpoint, content);

            if (!response.IsSuccessStatusCode)
            {
                _cachedModelPath = null;
                string errDetail = await ExtractApiErrorAsync(response);
                return (new BookMetadataResult(), $"AIスキャン失敗 (HTTP {(int)response.StatusCode}: {errDetail})。手動で入力してください。");
            }

            string responseJson = await response.Content.ReadAsStringAsync();
            using JsonDocument doc = JsonDocument.Parse(responseJson);

            string? generatedText = doc.RootElement
                .GetProperty("candidates")[0]
                .GetProperty("content")
                .GetProperty("parts")[0]
                .GetProperty("text")
                .GetString();

            if (string.IsNullOrWhiteSpace(generatedText))
            {
                return (new BookMetadataResult(), "AIから有効な応答が得られませんでした。手動で入力してください。");
            }

            var parsed = JsonSerializer.Deserialize<BookMetadataResult>(generatedText) ?? new BookMetadataResult();
            parsed.TitleKana = parsed.TitleKana?.Trim() ?? string.Empty;
            parsed.Author = parsed.Author?.Trim() ?? string.Empty;
            parsed.AuthorKana = parsed.AuthorKana?.Trim() ?? string.Empty;
            parsed.Publisher = parsed.Publisher?.Trim() ?? string.Empty;

            if (string.IsNullOrEmpty(parsed.TitleKana) &&
                string.IsNullOrEmpty(parsed.Author) &&
                string.IsNullOrEmpty(parsed.Publisher))
            {
                return (parsed, "AIで書誌情報を判別できませんでした。手動で入力してください。");
            }

            string authorSummary = string.IsNullOrEmpty(parsed.Author)
                ? "不明"
                : $"{parsed.Author}{(string.IsNullOrEmpty(parsed.AuthorKana) ? "" : $" ({parsed.AuthorKana})")}";

            return (parsed, $"AIスキャン完了（書籍カナ: {(string.IsNullOrEmpty(parsed.TitleKana) ? "不明" : parsed.TitleKana)} / 著者: {authorSummary} / 出版社: {(string.IsNullOrEmpty(parsed.Publisher) ? "不明" : parsed.Publisher)}）");
        }
        catch (TaskCanceledException)
        {
            return (new BookMetadataResult(), "AIスキャンがタイムアウトしました。手動で入力してください。");
        }
        catch (HttpRequestException ex)
        {
            return (new BookMetadataResult(), $"通信エラーによりAIスキャンをスキップしました: {ex.Message}");
        }
        catch (Exception ex)
        {
            return (new BookMetadataResult(), $"AI解析中に予期しないエラーが発生しました: {ex.Message}");
        }
    }

    /// <summary>
    /// モデル一覧APIから generateContent に対応した利用可能な最新Flashモデルを自動選択する
    /// </summary>
    private static async Task<string> ResolveAvailableFlashModelAsync(string apiKey)
    {
        if (!string.IsNullOrEmpty(_cachedModelPath))
        {
            return _cachedModelPath;
        }

        string listUrl = $"https://generativelanguage.googleapis.com/v1beta/models?key={apiKey}";
        using var response = await _httpClient.GetAsync(listUrl);
        if (!response.IsSuccessStatusCode)
        {
            string errDetail = await ExtractApiErrorAsync(response);
            throw new HttpRequestException($"モデル一覧取得失敗 (HTTP {(int)response.StatusCode}: {errDetail})");
        }

        string json = await response.Content.ReadAsStringAsync();
        using JsonDocument doc = JsonDocument.Parse(json);

        var candidates = new List<string>();
        if (doc.RootElement.TryGetProperty("models", out JsonElement modelsArray))
        {
            foreach (JsonElement m in modelsArray.EnumerateArray())
            {
                string? name = m.TryGetProperty("name", out var nProp) ? nProp.GetString() : null;
                if (string.IsNullOrEmpty(name)) continue;

                bool supportsGenerate = false;
                if (m.TryGetProperty("supportedGenerationMethods", out JsonElement methodsProp))
                {
                    foreach (JsonElement method in methodsProp.EnumerateArray())
                    {
                        if (method.GetString() == "generateContent")
                        {
                            supportsGenerate = true;
                            break;
                        }
                    }
                }

                if (supportsGenerate && name.Contains("gemini", StringComparison.OrdinalIgnoreCase))
                {
                    candidates.Add(name);
                }
            }
        }

        // 標準の flash モデル（画像・TTS・埋め込み専用を除外）を新しい順に優先選択
        string? selected = candidates
            .Where(n => n.Contains("flash", StringComparison.OrdinalIgnoreCase)
                     && !n.Contains("image", StringComparison.OrdinalIgnoreCase)
                     && !n.Contains("tts", StringComparison.OrdinalIgnoreCase)
                     && !n.Contains("thinking", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(n => n, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault()
            ?? candidates.OrderByDescending(n => n, StringComparer.OrdinalIgnoreCase).FirstOrDefault();

        if (string.IsNullOrEmpty(selected))
        {
            throw new InvalidOperationException("このAPIキーで利用可能なGeminiモデルが見つかりませんでした。");
        }

        _cachedModelPath = selected;
        return selected;
    }

    private static async Task<string> ExtractApiErrorAsync(HttpResponseMessage response)
    {
        try
        {
            string body = await response.Content.ReadAsStringAsync();
            using JsonDocument doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("error", out var err) &&
                err.TryGetProperty("message", out var msg))
            {
                return msg.GetString() ?? response.ReasonPhrase ?? "Unknown error";
            }
        }
        catch { }

        return response.ReasonPhrase ?? "Unknown error";
    }

    private static SKBitmap ResizeForAi(SKBitmap source, int maxDimension)
    {
        if (source.Width <= maxDimension && source.Height <= maxDimension)
        {
            return source.Copy();
        }

        float scale = Math.Min((float)maxDimension / source.Width, (float)maxDimension / source.Height);
        int newWidth = Math.Max(1, (int)(source.Width * scale));
        int newHeight = Math.Max(1, (int)(source.Height * scale));

        var resized = new SKBitmap(newWidth, newHeight);
        source.ScalePixels(resized, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        return resized;
    }
}