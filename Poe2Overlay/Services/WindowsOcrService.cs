using Poe2Overlay.Models;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;

namespace Poe2Overlay.Services;

public class WindowsOcrService
{
    private readonly OcrEngine? _engine;

    public bool IsAvailable => _engine != null;
    public string LanguageTag => _engine?.RecognizerLanguage.LanguageTag ?? "Unavailable";

    public WindowsOcrService()
    {
        try
        {
            var en = new Language("en");
            if (OcrEngine.IsLanguageSupported(en))
                _engine = OcrEngine.TryCreateFromLanguage(en);

            _engine ??= OcrEngine.TryCreateFromUserProfileLanguages();
        }
        catch
        {
            _engine = null;
        }
    }

    public async Task<List<OcrLineBox>> RecognizeFrameAsync(CapturedFrame frame, double scaleFactor = 2.0, double contrast = 1.35)
    {
        if (_engine == null) return new List<OcrLineBox>();
        using SoftwareBitmap bmp = ScreenCaptureService.CreateEnhancedOcrBitmap(frame, scaleFactor, contrast);
        return await RecognizeBitmapAsync(frame, bmp);
    }

    public async Task<List<OcrLineBox>> RecognizeFrameInvertedAsync(CapturedFrame frame, double scaleFactor = 2.4, double contrast = 1.45)
    {
        if (_engine == null) return new List<OcrLineBox>();
        using SoftwareBitmap bmp = ScreenCaptureService.CreateInvertedTextBitmap(frame, scaleFactor, contrast);
        return await RecognizeBitmapAsync(frame, bmp);
    }

    private async Task<List<OcrLineBox>> RecognizeBitmapAsync(CapturedFrame frame, SoftwareBitmap bmp)
    {
        var results = new List<OcrLineBox>();
        if (_engine == null) return results;

        double scaleBackX = (double)frame.Width / bmp.PixelWidth;
        double scaleBackY = (double)frame.Height / bmp.PixelHeight;

        OcrResult ocrResult = await _engine.RecognizeAsync(bmp);

        foreach (var line in ocrResult.Lines)
        {
            if (string.IsNullOrWhiteSpace(line.Text)) continue;

            double minX = double.MaxValue, minY = double.MaxValue;
            double maxR = double.MinValue, maxB = double.MinValue;
            var wordBoxes = new List<OcrWordBox>();

            foreach (var word in line.Words)
            {
                var br = word.BoundingRect;
                double sx = frame.ScreenRegion.X + br.X * scaleBackX;
                double sy = frame.ScreenRegion.Y + br.Y * scaleBackY;
                double sw = br.Width * scaleBackX;
                double sh = br.Height * scaleBackY;

                minX = Math.Min(minX, sx);
                minY = Math.Min(minY, sy);
                maxR = Math.Max(maxR, sx + sw);
                maxB = Math.Max(maxB, sy + sh);

                wordBoxes.Add(new OcrWordBox
                {
                    Text = word.Text,
                    ScreenBounds = new RectD(sx, sy, sw, sh)
                });
            }

            if (wordBoxes.Count == 0) continue;

            results.Add(new OcrLineBox
            {
                Text = line.Text.Trim(),
                ScreenBounds = new RectD(minX, minY, Math.Max(1, maxR - minX), Math.Max(1, maxB - minY)),
                Words = wordBoxes
            });
        }

        return results;
    }
}
