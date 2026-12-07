using SkiaSharp;

namespace ComicPdfToEpub;

public static class ImageProcessor
{
    /// <summary>
    /// 外周の白余白を自動クロップし、上下左右に約2mm相当（高さの約1.14%）の均一余白を付与する
    /// </summary>
    public static SKBitmap TrimAndAdd2mmMargin(SKBitmap source)
    {
        int width = source.Width;
        int height = source.Height;

        const byte whiteThreshold = 245;

        int top = 0;
        int bottom = height - 1;
        int left = 0;
        int right = width - 1;

        for (int y = 0; y < height; y++)
        {
            if (!IsRowWhite(source, y, whiteThreshold))
            {
                top = y;
                break;
            }
        }

        for (int y = height - 1; y >= top; y--)
        {
            if (!IsRowWhite(source, y, whiteThreshold))
            {
                bottom = y;
                break;
            }
        }

        for (int x = 0; x < width; x++)
        {
            if (!IsColWhite(source, x, top, bottom, whiteThreshold))
            {
                left = x;
                break;
            }
        }

        for (int x = width - 1; x >= left; x--)
        {
            if (!IsColWhite(source, x, top, bottom, whiteThreshold))
            {
                right = x;
                break;
            }
        }

        if (right <= left || bottom <= top)
        {
            return source.Copy();
        }

        int cropWidth = right - left + 1;
        int cropHeight = bottom - top + 1;

        // 新書判コミック(高さ176mm)における2mmの比率 = 2 / 176 ≒ 0.01136 (約1.14%)
        int marginPx = Math.Max(4, (int)Math.Round(cropHeight * 0.0114));

        int finalWidth = cropWidth + (marginPx * 2);
        int finalHeight = cropHeight + (marginPx * 2);

        var result = new SKBitmap(finalWidth, finalHeight);
        using var canvas = new SKCanvas(result);
        canvas.Clear(SKColors.White);

        var srcRect = new SKRect(left, top, right + 1, bottom + 1);
        var destRect = new SKRect(marginPx, marginPx, marginPx + cropWidth, marginPx + cropHeight);

        canvas.DrawBitmap(source, srcRect, destRect);
        return result;
    }

    private static bool IsRowWhite(SKBitmap bmp, int y, byte threshold)
    {
        int nonWhiteCount = 0;
        int tolerance = Math.Max(2, bmp.Width / 400);

        for (int x = 0; x < bmp.Width; x += 2)
        {
            SKColor c = bmp.GetPixel(x, y);
            if (c.Red < threshold || c.Green < threshold || c.Blue < threshold)
            {
                nonWhiteCount++;
                if (nonWhiteCount > tolerance) return false;
            }
        }
        return true;
    }

    private static bool IsColWhite(SKBitmap bmp, int x, int top, int bottom, byte threshold)
    {
        int nonWhiteCount = 0;
        int tolerance = Math.Max(2, (bottom - top) / 400);

        for (int y = top; y <= bottom; y += 2)
        {
            SKColor c = bmp.GetPixel(x, y);
            if (c.Red < threshold || c.Green < threshold || c.Blue < threshold)
            {
                nonWhiteCount++;
                if (nonWhiteCount > tolerance) return false;
            }
        }
        return true;
    }
}