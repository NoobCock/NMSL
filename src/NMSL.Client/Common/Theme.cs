using System.Windows.Media;

namespace NMSL.Client.Common;

/// <summary>Frozen brushes for view-model-driven coloring (grid rows, result banner).</summary>
public static class Theme
{
    public static readonly Brush Good = Frozen(0x3F, 0xBF, 0x6F);
    public static readonly Brush Bad = Frozen(0xE5, 0x48, 0x4D);
    public static readonly Brush Warn = Frozen(0xE8, 0xB3, 0x39);
    public static readonly Brush Muted = Frozen(0x8E, 0x9A, 0xAF);
    public static readonly Brush Accent = Frozen(0xFF, 0x55, 0x00);

    private static Brush Frozen(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}
