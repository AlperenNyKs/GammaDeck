using System;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Forms = System.Windows.Forms;

namespace GammaDeck;

/// <summary>A BGRA32 image held in memory for the before / after preview.</summary>
internal sealed class PreviewImage
{
    public int Width { get; }
    public int Height { get; }
    public byte[] Pixels { get; }
    private byte[]? _output; // reused: a new multi-megabyte array per slider step would churn the large object heap

    public PreviewImage(int width, int height, byte[] pixels)
    {
        Width = width;
        Height = height;
        Pixels = pixels;
    }

    public WriteableBitmap ToBitmap()
    {
        var bmp = new WriteableBitmap(Width, Height, 96, 96, PixelFormats.Bgra32, null);
        bmp.WritePixels(new Int32Rect(0, 0, Width, Height), Pixels, Width * 4, 0);
        return bmp;
    }

    /// <summary>
    /// Applies the settings the way the hardware does: color matrix (compositor) first, then the gamma ramp (scan-out).
    /// </summary>
    public void RenderInto(WriteableBitmap target, ColorSettings settings, QuickOverlay? overlay = null)
    {
        var ramp = settings.BuildRamp(overlay);
        var lr = new byte[256];
        var lg = new byte[256];
        var lb = new byte[256];
        for (int i = 0; i < 256; i++)
        {
            lr[i] = (byte)(ramp[i] >> 8);
            lg[i] = (byte)(ramp[256 + i] >> 8);
            lb[i] = (byte)(ramp[512 + i] >> 8);
        }

        var m = ColorMath.EffectMatrix(settings);
        bool identity = ColorMath.IsIdentity(m);
        var src = Pixels;
        var dst = _output ??= new byte[src.Length];
        for (int p = 0; p < src.Length; p += 4)
        {
            int b = src[p], g = src[p + 1], r = src[p + 2];
            if (!identity)
            {
                double nr = m[0] * r + m[1] * g + m[2] * b;
                double ng = m[3] * r + m[4] * g + m[5] * b;
                double nb = m[6] * r + m[7] * g + m[8] * b;
                r = (int)Math.Clamp(nr + 0.5, 0, 255);
                g = (int)Math.Clamp(ng + 0.5, 0, 255);
                b = (int)Math.Clamp(nb + 0.5, 0, 255);
            }
            dst[p] = lb[b];
            dst[p + 1] = lg[g];
            dst[p + 2] = lr[r];
            dst[p + 3] = 255;
        }
        target.WritePixels(new Int32Rect(0, 0, Width, Height), dst, Width * 4, 0);
    }

    /// <summary>
    /// Synthetic chart: grey ramp, near-black and near-white steps (where dark games hide detail),
    /// a hue band and a few common colors.
    /// </summary>
    public static PreviewImage TestPattern(int w = 960, int h = 540)
    {
        var px = new byte[w * h * 4];
        void Set(int x, int y, double r, double g, double b)
        {
            int i = (y * w + x) * 4;
            px[i] = (byte)Math.Clamp(b, 0, 255);
            px[i + 1] = (byte)Math.Clamp(g, 0, 255);
            px[i + 2] = (byte)Math.Clamp(r, 0, 255);
            px[i + 3] = 255;
        }

        int band = h / 6;
        // Dark background.
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++) Set(x, y, 12, 13, 15);

        // 1: grey ramp.
        for (int y = 0; y < band; y++)
            for (int x = 0; x < w; x++) { double v = x * 255.0 / (w - 1); Set(x, y, v, v, v); }

        // 2: near-black steps 0..30 (shadow detail) and 3: near-white steps 225..255.
        int steps = 16;
        for (int s = 0; s < steps; s++)
        {
            double dark = s * 2, light = 225 + s * 2;
            int x0 = s * w / steps, x1 = (s + 1) * w / steps;
            for (int y = band; y < 2 * band; y++)
                for (int x = x0; x < x1; x++) Set(x, y, dark, dark, dark);
            for (int y = 2 * band; y < 3 * band; y++)
                for (int x = x0; x < x1; x++) Set(x, y, light, light, light);
        }

        // 4: hue band, fading to dark at the bottom.
        for (int y = 3 * band; y < 4 * band; y++)
        {
            double fade = 1 - (y - 3 * band) / (double)band * 0.85;
            for (int x = 0; x < w; x++)
            {
                var (r, g, b) = ColorMath.HueToRgb(x * 360.0 / w);
                Set(x, y, r * 255 * fade, g * 255 * fade, b * 255 * fade);
            }
        }

        // 5-6: color patches (skin, foliage, sky, dark camo, and primaries) in two rows.
        (double R, double G, double B)[] patches =
        {
            (224, 172, 140), (86, 112, 52), (110, 150, 210), (52, 56, 40), (34, 30, 26), (60, 70, 82),
            (200, 40, 40), (40, 170, 70), (40, 80, 200), (220, 200, 40), (40, 190, 200), (190, 60, 180),
        };
        int cols = patches.Length / 2;
        for (int k = 0; k < patches.Length; k++)
        {
            int col = k % cols, row = k / cols;
            int x0 = col * w / cols + 6, x1 = (col + 1) * w / cols - 6;
            int y0 = (4 + row) * band + 6, y1 = (5 + row) * band - 6;
            if (row == 1) y1 = h - 6;
            for (int y = y0; y < y1; y++)
                for (int x = x0; x < x1; x++) Set(x, y, patches[k].R, patches[k].G, patches[k].B);
        }
        return new PreviewImage(w, h, px);
    }

    /// <summary>Loads an image file, scaled to fit within maxWidth x maxHeight.</summary>
    public static PreviewImage? Load(string path, int maxWidth = 1280, int maxHeight = 720)
    {
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.UriSource = new Uri(path, UriKind.Absolute);
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.EndInit();
            return FromSource(bmp, maxWidth, maxHeight);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>Screenshot of a display (the gamma ramp is applied after capture, so it is not in the image).</summary>
    public static PreviewImage? CaptureScreen(string device)
    {
        var screen = Forms.Screen.AllScreens.FirstOrDefault(s => s.DeviceName == device) ?? Forms.Screen.PrimaryScreen;
        if (screen == null) return null;
        var b = screen.Bounds;
        using var bmp = new System.Drawing.Bitmap(b.Width, b.Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var g = System.Drawing.Graphics.FromImage(bmp))
            g.CopyFromScreen(b.Left, b.Top, 0, 0, b.Size);

        var data = bmp.LockBits(new System.Drawing.Rectangle(0, 0, b.Width, b.Height),
            System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        try
        {
            var src = BitmapSource.Create(b.Width, b.Height, 96, 96, PixelFormats.Bgra32, null,
                data.Scan0, data.Stride * b.Height, data.Stride);
            return FromSource(src, 1280, 720);
        }
        finally
        {
            bmp.UnlockBits(data);
        }
    }

    private static PreviewImage FromSource(BitmapSource source, int maxWidth, int maxHeight)
    {
        double scale = Math.Min(1.0, Math.Min(maxWidth / (double)source.PixelWidth, maxHeight / (double)source.PixelHeight));
        BitmapSource scaled = scale < 1.0 ? new TransformedBitmap(source, new ScaleTransform(scale, scale)) : source;
        var converted = new FormatConvertedBitmap(scaled, PixelFormats.Bgra32, null, 0);
        int w = converted.PixelWidth, h = converted.PixelHeight;
        var px = new byte[w * h * 4];
        converted.CopyPixels(px, w * 4, 0);
        return new PreviewImage(w, h, px);
    }
}

/// <summary>Built-in starting points shown as chips under the preview.</summary>
internal static class Presets
{
    public static readonly (string Key, Func<ColorSettings> Create)[] All =
    {
        ("PresetDefault", () => new ColorSettings()),
        ("PresetNight", () => new ColorSettings { Gamma = 1.8, Shadows = 45, BlackLevel = 0.02, Contrast = 6, Saturation = 110 }),
        ("PresetVivid", () => new ColorSettings { Gamma = 1.05, Contrast = 12, Saturation = 135 }),
        ("PresetWarm", () => new ColorSettings { Temperature = 4800, Gamma = 1.05 }),
        ("PresetCinema", () => new ColorSettings { Contrast = 18, Shadows = -15, Highlights = -12, Saturation = 90, Temperature = 6100 }),
        ("PresetDaylight", () => new ColorSettings { Gamma = 1.25, Shadows = 20, Highlights = -20, Exposure = 5 }),
    };
}
