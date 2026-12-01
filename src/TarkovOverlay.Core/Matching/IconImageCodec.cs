using SkiaSharp;
using TarkovOverlay.Core.Detection;

namespace TarkovOverlay.Core.Matching;

/// <summary>
/// Decodes tarkov.dev item icons (WebP, PNG, JPEG) into <see cref="RgbImage"/>. Transparent pixels
/// are composited over a stash-like dark grey so catalog icons compare fairly with a cell crop.
/// </summary>
public static class IconImageCodec
{
    public static readonly byte BackdropR = 36, BackdropG = 36, BackdropB = 36;

    public static RgbImage? TryDecode(byte[] bytes)
    {
        if (bytes is not { Length: > 16 }) return null;
        try
        {
            using var bmp = SKBitmap.Decode(bytes);
            if (bmp is null || bmp.Width < 4 || bmp.Height < 4) return null;
            var dst = new RgbImage(bmp.Width, bmp.Height);
            for (int y = 0; y < bmp.Height; y++)
                for (int x = 0; x < bmp.Width; x++)
                {
                    var p = bmp.GetPixel(x, y);
                    if (p.Alpha >= 250)
                        dst.Set(x, y, p.Red, p.Green, p.Blue);
                    else if (p.Alpha <= 5)
                        dst.Set(x, y, BackdropR, BackdropG, BackdropB);
                    else
                    {
                        int a = p.Alpha;
                        byte r = (byte)((p.Red * a + BackdropR * (255 - a) + 127) / 255);
                        byte g = (byte)((p.Green * a + BackdropG * (255 - a) + 127) / 255);
                        byte b = (byte)((p.Blue * a + BackdropB * (255 - a) + 127) / 255);
                        dst.Set(x, y, r, g, b);
                    }
                }
            return dst;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>Encodes a PNG (tests and optional cache seeds).</summary>
    public static byte[] EncodePng(RgbImage src)
    {
        using var bmp = new SKBitmap(src.Width, src.Height, SKColorType.Bgra8888, SKAlphaType.Opaque);
        for (int y = 0; y < src.Height; y++)
            for (int x = 0; x < src.Width; x++)
            {
                var (r, g, b) = src.Get(x, y);
                bmp.SetPixel(x, y, new SKColor(r, g, b, 255));
            }
        using var image = SKImage.FromBitmap(bmp);
        using var data = image.Encode(SKEncodedImageFormat.Png, 90);
        return data.ToArray();
    }
}
