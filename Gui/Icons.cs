using System.Drawing.Drawing2D;
using System.Drawing.Text;

namespace MultiBootUSB.Gui;

/// <summary>
/// Toolbar icons drawn from Windows' own icon font (Segoe Fluent Icons on Windows 11, Segoe MDL2
/// Assets on Windows 10), so no image files have to be bundled. No icon font: no icon, text only.
/// </summary>
public static class Icons
{
    public const string Refresh = "", Check = "", Sync = "", Download = "", Copy = "",
        Print = "", Tools = "", Drive = "", Delete = "", Command = "", Add = "",
        Up = "", Down = "", Folder = "", Drivers = "";

    static readonly FontFamily? Family = Find("Segoe Fluent Icons") ?? Find("Segoe MDL2 Assets");

    static FontFamily? Find(string name)
    {
        try { return new FontFamily(name); } catch (ArgumentException) { return null; }
    }

    public static Bitmap? Make(string glyph, int size, Color color)
    {
        if (Family == null) return null;
        var bmp = new Bitmap(size, size);
        using var g = Graphics.FromImage(bmp);
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var font = new Font(Family, size * 0.72f, GraphicsUnit.Pixel);
        using var brush = new SolidBrush(color);
        using var fmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString(glyph, font, brush, new RectangleF(0, 0, size, size), fmt);
        return bmp;
    }
}
