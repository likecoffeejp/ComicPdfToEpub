using SkiaSharp;
using System.Drawing.Imaging;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ComicPdfToEpub;

public class BookMetadataResult
{
    [JsonPropertyName("author")]
    public string Author { get; set; } = string.Empty;

    [JsonPropertyName("publisher")]
    public string Publisher { get; set; } = string.Empty;
}

public static class CoverAiAnalyzer
{
    private static readonly HttpClient _httpClient = new()
    {
        Timeout = TimeSpan.FromSeconds(25)
    };

    /// <summary>
    /// 表紙画像をGemini APIに送信し、著者名と出版社名を推測する
    /// </summary>
    public static async Task<(BookMetadataResult Result, string StatusMessage)> AnalyzeCoverAsync(
        SKBitmap coverBitmap, string apiKey)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            return (new BookMetadataResult(), "APIキー未設定のためAIスキャンをスキップしました。手動で入力してください。");
        }

        try
        {
            // AI送信用に長辺1024px以下に縮小して軽量化
            using SKBitmap resized = ResizeForAi(coverBitmap, 1024);
            using SKImage image = SKImage.FromBitmap(resized);
            using SKData encoded = image.Encode(SKEncodedImageFormat.Jpeg, 80);
            string base64Image = Convert.ToBase64String(encoded.ToArray());

            string endpoint = $"https://generativelanguage.googleapis.com/v1beta/models/gemini-2.5-flash:generateContent?key={apiKey.Trim()}";

            var requestBody = new
            {
                contents = new[]
                {
                    new
                    {
                        parts = new object[]
                        {
                            new
                            {
                                text = "この日本の書籍（主にコミック）の表紙画像を読み取り、著者名（author）と出版社名（publisher）を抽出してください。" +
                                       "画像から判別できない項目は推測せず空文字 \"\" にしてください。" +
                                       "必ず次のJSON形式のみで出力してください: {\"author\": \"著者名\", \"publisher\": \"出版社名\"}"
                            },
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
                return (new BookMetadataResult(), $"AIスキャン失敗 (HTTP {(int)response.StatusCode})。手動で入力してください。");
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
            parsed.Author = parsed.Author?.Trim() ?? string.Empty;
            parsed.Publisher = parsed.Publisher?.Trim() ?? string.Empty;

            if (string.IsNullOrEmpty(parsed.Author) && string.IsNullOrEmpty(parsed.Publisher))
            {
                return (parsed, "AIで著者・出版社を判別できませんでした。手動で入力してください。");
            }

            return (parsed, $"AIスキャン完了（著者: {(string.IsNullOrEmpty(parsed.Author) ? "不明" : parsed.Author)} / 出版社: {(string.IsNullOrEmpty(parsed.Publisher) ? "不明" : parsed.Publisher)}）");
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
        var sampling = new SKSamplingOptions(SKCubicResampler.Mitchell);

        source.ScalePixels(resized, sampling);

//        source.ScalePixels(resized, SKFilterQuality.Medium);
        return resized;
    }
}