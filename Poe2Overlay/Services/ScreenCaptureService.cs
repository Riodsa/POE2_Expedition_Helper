using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Poe2Overlay.Models;
using Poe2Overlay.Native;
using Windows.Graphics.Imaging;

namespace Poe2Overlay.Services;

public class CapturedFrame
{
    public byte[] BgraPixels { get; set; } = Array.Empty<byte>();
    public int Width { get; set; }
    public int Height { get; set; }
    public RectD ScreenRegion { get; set; }
    public ulong ContentHash { get; set; }
}

public class ScreenCaptureService
{
    public CapturedFrame? CaptureRegion(RectD region)
    {
        int x = (int)Math.Round(region.X);
        int y = (int)Math.Round(region.Y);
        int w = (int)Math.Round(region.Width);
        int h = (int)Math.Round(region.Height);

        if (w < 16 || h < 16) return null;

        IntPtr hdcScreen = Win32Api.GetDC(IntPtr.Zero);
        if (hdcScreen == IntPtr.Zero) return null;

        IntPtr hdcMem = IntPtr.Zero;
        IntPtr hBitmap = IntPtr.Zero;
        IntPtr hOld = IntPtr.Zero;

        try
        {
            hdcMem = Win32Api.CreateCompatibleDC(hdcScreen);
            hBitmap = Win32Api.CreateCompatibleBitmap(hdcScreen, w, h);
            hOld = Win32Api.SelectObject(hdcMem, hBitmap);

            if (!Win32Api.BitBlt(hdcMem, 0, 0, w, h, hdcScreen, x, y, Win32Api.SRCCOPY))
                return null;

            var bmi = new Win32Api.BITMAPINFO
            {
                bmiHeader = new Win32Api.BITMAPINFOHEADER
                {
                    biSize = (uint)Marshal.SizeOf<Win32Api.BITMAPINFOHEADER>(),
                    biWidth = w,
                    biHeight = -h, // top-down DIB
                    biPlanes = 1,
                    biBitCount = 32,
                    biCompression = Win32Api.BI_RGB
                }
            };

            byte[] pixels = new byte[w * h * 4];
            int scanLines = Win32Api.GetDIBits(hdcMem, hBitmap, 0, (uint)h, pixels, ref bmi, Win32Api.DIB_RGB_COLORS);
            if (scanLines == 0) return null;

            return new CapturedFrame
            {
                BgraPixels = pixels,
                Width = w,
                Height = h,
                ScreenRegion = new RectD(x, y, w, h),
                ContentHash = ComputeSampledHash(pixels, w, h)
            };
        }
        finally
        {
            if (hOld != IntPtr.Zero && hdcMem != IntPtr.Zero) Win32Api.SelectObject(hdcMem, hOld);
            if (hBitmap != IntPtr.Zero) Win32Api.DeleteObject(hBitmap);
            if (hdcMem != IntPtr.Zero) Win32Api.DeleteDC(hdcMem);
            Win32Api.ReleaseDC(IntPtr.Zero, hdcScreen);
        }
    }

    /// <summary>
    /// Upscales and boosts contrast on PoE2 dark-background text for significantly better Windows OCR accuracy.
    /// </summary>
    public static SoftwareBitmap CreateEnhancedOcrBitmap(CapturedFrame frame, double scaleFactor = 2.0, double contrast = 1.35)
    {
        scaleFactor = Math.Clamp(scaleFactor, 1.0, 3.0);
        int srcW = frame.Width;
        int srcH = frame.Height;
        int dstW = Math.Max(1, (int)Math.Round(srcW * scaleFactor));
        int dstH = Math.Max(1, (int)Math.Round(srcH * scaleFactor));

        // Guard Windows OCR max dimension limit (generally ~2600px works best and fastest)
        if (dstW > 2800 || dstH > 2200)
        {
            double shrink = Math.Min(2800.0 / dstW, 2200.0 / dstH);
            dstW = Math.Max(1, (int)Math.Round(dstW * shrink));
            dstH = Math.Max(1, (int)Math.Round(dstH * shrink));
        }

        byte[] dst = new byte[dstW * dstH * 4];
        byte[] src = frame.BgraPixels;

        double xRatio = (double)(srcW - 1) / Math.Max(1, dstW - 1);
        double yRatio = (double)(srcH - 1) / Math.Max(1, dstH - 1);

        // Precompute contrast LUT (slight gamma brighten + contrast stretch for PoE2 gold/white text on dark UI)
        byte[] lut = new byte[256];
        for (int i = 0; i < 256; i++)
        {
            double v = ((i / 255.0) - 0.35) * contrast + 0.42;
            v = Math.Clamp(v, 0.0, 1.0);
            lut[i] = (byte)Math.Round(v * 255.0);
        }

        Parallel.For(0, dstH, y =>
        {
            double sy = y * yRatio;
            int y0 = (int)sy;
            int y1 = Math.Min(y0 + 1, srcH - 1);
            double fy = sy - y0;

            int dstRow = y * dstW * 4;
            int srcRow0 = y0 * srcW * 4;
            int srcRow1 = y1 * srcW * 4;

            for (int x = 0; x < dstW; x++)
            {
                double sx = x * xRatio;
                int x0 = (int)sx;
                int x1 = Math.Min(x0 + 1, srcW - 1);
                double fx = sx - x0;

                int i00 = srcRow0 + x0 * 4;
                int i10 = srcRow0 + x1 * 4;
                int i01 = srcRow1 + x0 * 4;
                int i11 = srcRow1 + x1 * 4;

                double w00 = (1 - fx) * (1 - fy);
                double w10 = fx * (1 - fy);
                double w01 = (1 - fx) * fy;
                double w11 = fx * fy;

                byte b = lut[(int)(src[i00] * w00 + src[i10] * w10 + src[i01] * w01 + src[i11] * w11)];
                byte g = lut[(int)(src[i00 + 1] * w00 + src[i10 + 1] * w10 + src[i01 + 1] * w01 + src[i11 + 1] * w11)];
                byte r = lut[(int)(src[i00 + 2] * w00 + src[i10 + 2] * w10 + src[i01 + 2] * w01 + src[i11 + 2] * w11)];

                int dIdx = dstRow + x * 4;
                dst[dIdx] = b;
                dst[dIdx + 1] = g;
                dst[dIdx + 2] = r;
                dst[dIdx + 3] = 255;
            }
        });

        return SoftwareBitmap.CreateCopyFromBuffer(
            dst.AsBuffer(),
            BitmapPixelFormat.Bgra8,
            dstW,
            dstH,
            BitmapAlphaMode.Ignore);
    }

    /// <summary>
    /// Extracts a tight sub-region from an already-captured frame (zero extra screen capture overhead).
    /// </summary>
    public static CapturedFrame? CropFrame(CapturedFrame source, RectD subScreenRegion)
    {
        int x0 = Math.Clamp((int)Math.Floor(subScreenRegion.X - source.ScreenRegion.X), 0, source.Width);
        int y0 = Math.Clamp((int)Math.Floor(subScreenRegion.Y - source.ScreenRegion.Y), 0, source.Height);
        int x1 = Math.Clamp((int)Math.Ceiling(subScreenRegion.Right - source.ScreenRegion.X), 0, source.Width);
        int y1 = Math.Clamp((int)Math.Ceiling(subScreenRegion.Bottom - source.ScreenRegion.Y), 0, source.Height);

        int w = x1 - x0;
        int h = y1 - y0;
        if (w < 24 || h < 20) return null;

        byte[] cropped = new byte[w * h * 4];
        int srcStride = source.Width * 4;
        int dstStride = w * 4;
        for (int row = 0; row < h; row++)
        {
            Buffer.BlockCopy(source.BgraPixels, (y0 + row) * srcStride + x0 * 4, cropped, row * dstStride, dstStride);
        }

        return new CapturedFrame
        {
            BgraPixels = cropped,
            Width = w,
            Height = h,
            ScreenRegion = new RectD(source.ScreenRegion.X + x0, source.ScreenRegion.Y + y0, w, h),
            ContentHash = ComputeSampledHash(cropped, w, h)
        };
    }

    /// <summary>
    /// Converts PoE2 light/gold/pale-blue text on dark translucent tooltips into sharp
    /// dark-ink-on-white grayscale (Windows.Media.Ocr's highest-accuracy domain).
    /// </summary>
    public static SoftwareBitmap CreateInvertedTextBitmap(CapturedFrame frame, double scaleFactor = 2.4, double contrast = 1.45)
    {
        scaleFactor = Math.Clamp(scaleFactor, 1.0, 3.5);
        int srcW = frame.Width;
        int srcH = frame.Height;
        int dstW = Math.Max(1, (int)Math.Round(srcW * scaleFactor));
        int dstH = Math.Max(1, (int)Math.Round(srcH * scaleFactor));

        if (dstW > 2800 || dstH > 2200)
        {
            double shrink = Math.Min(2800.0 / dstW, 2200.0 / dstH);
            dstW = Math.Max(1, (int)Math.Round(dstW * shrink));
            dstH = Math.Max(1, (int)Math.Round(dstH * shrink));
        }

        byte[] dst = new byte[dstW * dstH * 4];
        byte[] src = frame.BgraPixels;

        double xRatio = (double)(srcW - 1) / Math.Max(1, dstW - 1);
        double yRatio = (double)(srcH - 1) / Math.Max(1, dstH - 1);

        // Dark translucent tooltip bg (signal <= 0.17) -> pure white (255);
        // Dim bronze/gold/pale-blue PoE2 text (signal 0.38..0.85) -> crisp dark black ink (0..55).
        double floor = 0.17;
        double span = Math.Clamp(0.36 / Math.Max(0.85, contrast / 1.35), 0.24, 0.42);

        Parallel.For(0, dstH, y =>
        {
            double sy = y * yRatio;
            int y0 = (int)sy;
            int y1 = Math.Min(y0 + 1, srcH - 1);
            double fy = sy - y0;

            int dstRow = y * dstW * 4;
            int srcRow0 = y0 * srcW * 4;
            int srcRow1 = y1 * srcW * 4;

            for (int x = 0; x < dstW; x++)
            {
                double sx = x * xRatio;
                int x0 = (int)sx;
                int x1 = Math.Min(x0 + 1, srcW - 1);
                double fx = sx - x0;

                int i00 = srcRow0 + x0 * 4;
                int i10 = srcRow0 + x1 * 4;
                int i01 = srcRow1 + x0 * 4;
                int i11 = srcRow1 + x1 * 4;

                double w00 = (1 - fx) * (1 - fy);
                double w10 = fx * (1 - fy);
                double w01 = (1 - fx) * fy;
                double w11 = fx * fy;

                double b = src[i00] * w00 + src[i10] * w10 + src[i01] * w01 + src[i11] * w11;
                double g = src[i00 + 1] * w00 + src[i10 + 1] * w10 + src[i01 + 1] * w01 + src[i11 + 1] * w11;
                double r = src[i00 + 2] * w00 + src[i10 + 2] * w10 + src[i01 + 2] * w01 + src[i11 + 2] * w11;

                // Blend max-channel & luminance so colored gold/bronze/blue PoE2 text stays just as strong as white text
                double peak = Math.Max(r, Math.Max(g, b));
                double luma = 0.30 * r + 0.50 * g + 0.20 * b;
                double signal = (peak * 0.65 + luma * 0.35) / 255.0;

                double norm = Math.Clamp((signal - floor) / span, 0.0, 1.0);
                // Mild S-curve sharpening on text strokes without killing anti-aliased thin italics
                double ink = 1.0 - Math.Pow(norm, 1.15);
                byte gray = (byte)Math.Round(Math.Clamp(ink, 0.0, 1.0) * 255.0);

                int dIdx = dstRow + x * 4;
                dst[dIdx] = gray;
                dst[dIdx + 1] = gray;
                dst[dIdx + 2] = gray;
                dst[dIdx + 3] = 255;
            }
        });

        return SoftwareBitmap.CreateCopyFromBuffer(
            dst.AsBuffer(),
            BitmapPixelFormat.Bgra8,
            dstW,
            dstH,
            BitmapAlphaMode.Ignore);
    }

    /// <summary>
    /// Fast sampled FNV-1a hash of quantized brightness to detect whether a panel or tooltip changed between auto-scan ticks.
    /// </summary>
    private static ulong ComputeSampledHash(byte[] pixels, int w, int h)
    {
        ulong hash = 14695981039346656037UL;
        int stepX = Math.Max(4, w / 64);
        int stepY = Math.Max(4, h / 48);

        for (int y = 0; y < h; y += stepY)
        {
            int row = y * w * 4;
            for (int x = 0; x < w; x += stepX)
            {
                int idx = row + x * 4;
                // Quantize luminance to 5-bit bucket so subtle animations don't spam rescans while tooltip text changes register cleanly
                int luma = (pixels[idx] + pixels[idx + 1] * 2 + pixels[idx + 2]) >> 5;
                hash ^= (byte)luma;
                hash *= 1099511628211UL;
            }
        }
        return hash;
    }
}
