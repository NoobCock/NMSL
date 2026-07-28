using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace NMSL.Client.Services;

/// <summary>
/// Temporary client-side avatar image helpers: load any image, resize to square
/// PNG ≤ 128px / 256 KiB for upload. Full cosmetics system later.
/// </summary>
public static class AvatarImageCodec
{
    public const int MaxEdge = 128;
    public const int MaxPngBytes = 256 * 1024;

    /// <summary>Load file → 128×128 PNG. Returns null + error on failure.</summary>
    public static byte[]? LoadAndEncode(string filePath, out string error)
    {
        error = "";
        try
        {
            if (!File.Exists(filePath))
            {
                error = "File not found.";
                return null;
            }
            var bi = new BitmapImage();
            bi.BeginInit();
            bi.UriSource = new Uri(Path.GetFullPath(filePath));
            bi.CacheOption = BitmapCacheOption.OnLoad;
            bi.EndInit();
            bi.Freeze();
            return EncodeSquarePng(bi, out error);
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return null;
        }
    }

    public static byte[]? EncodeSquarePng(BitmapSource source, out string error)
    {
        error = "";
        try
        {
            int w = source.PixelWidth;
            int h = source.PixelHeight;
            if (w < 1 || h < 1)
            {
                error = "Invalid image.";
                return null;
            }
            int side = Math.Min(w, h);
            int x = (w - side) / 2;
            int y = (h - side) / 2;
            var cropped = new CroppedBitmap(source, new Int32Rect(x, y, side, side));
            cropped.Freeze();

            var scaled = new TransformedBitmap(cropped,
                new ScaleTransform((double)MaxEdge / side, (double)MaxEdge / side));
            scaled.Freeze();

            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(scaled));
            using var ms = new MemoryStream();
            encoder.Save(ms);
            byte[] png = ms.ToArray();
            if (png.Length > MaxPngBytes)
            {
                error = "Image still too large after resize (" + png.Length + " bytes).";
                return null;
            }
            return png;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return null;
        }
    }

    public static ImageSource? ToImageSource(byte[]? png)
    {
        if (png == null || png.Length == 0)
            return null;
        try
        {
            using var ms = new MemoryStream(png);
            var bi = new BitmapImage();
            bi.BeginInit();
            bi.StreamSource = ms;
            bi.CacheOption = BitmapCacheOption.OnLoad;
            bi.EndInit();
            bi.Freeze();
            return bi;
        }
        catch
        {
            return null;
        }
    }
}
