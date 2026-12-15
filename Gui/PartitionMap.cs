using MultiBootUSB.Core;

namespace MultiBootUSB.Gui;

/// <summary>
/// A bar showing the stick's partitions from start to end, as they'll be after the changes:
/// boot menu, ISOs (new ones highlighted), the tools partition and free space.
/// Hovering a block shows its name and size.
/// </summary>
public class PartitionMap : Control
{
    List<StickPlan.MapBlock> blocks = new();
    long diskSize = 1;
    readonly ToolTip tip = new();
    int hover = -1;

    /// <summary>A block was clicked (an ISO, its saved files, the tools partition or free space).</summary>
    public event Action<StickPlan.MapBlock>? BlockClicked;

    static bool Clickable(StickPlan.MapBlock b) => b.Kind is "iso" or "new" or "persist" or "tools" or "free";

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        var laid = Arrange();
        int i = laid.FindIndex(l => l.Rect.Contains(e.Location));
        if (i >= 0 && Clickable(laid[i].Block)) BlockClicked?.Invoke(laid[i].Block);
    }

    static Color ColorOf(string kind) =>
        kind == "free" ? (Theme.Dark ? Color.FromArgb(58, 58, 58) : Color.FromArgb(229, 229, 229))
        : Colors.TryGetValue(kind, out var c) ? c : Color.Gray;

    static readonly Dictionary<string, Color> Colors = new()
    {
        ["boot"] = Color.FromArgb(96, 104, 120),
        ["iso"] = Color.FromArgb(59, 130, 246),
        ["new"] = Color.FromArgb(34, 197, 94),
        ["tools"] = Color.FromArgb(245, 158, 11),
        ["persist"] = Color.FromArgb(168, 85, 247),
        ["other"] = Color.FromArgb(148, 163, 184),
        ["free"] = Color.FromArgb(229, 231, 235),
    };

    public PartitionMap()
    {
        DoubleBuffered = true;
        Height = 64;
        Dock = DockStyle.Top;
        Margin = new Padding(3, 6, 3, 4);
        ResizeRedraw = true;
    }

    public void Display(List<StickPlan.MapBlock> newBlocks, long size)
    {
        blocks = newBlocks;
        diskSize = Math.Max(1, size);
        hover = -1;
        Invalidate();
    }

    public void Clear() => Display(new(), 1);

    // Blocks get at least a few pixels so tiny ones (the boot menu) stay visible
    List<(StickPlan.MapBlock Block, Rectangle Rect)> Arrange()
    {
        var result = new List<(StickPlan.MapBlock, Rectangle)>();
        int width = Width - 2, top = 1, height = 30;
        if (blocks.Count == 0 || width <= 0) return result;
        const int minPx = 6;
        double scale = (double)width / diskSize;
        int fixedPx = blocks.Count(b => b.Size * scale < minPx) * minPx;
        double bigScale = (width - fixedPx) / Math.Max(1.0, blocks.Where(b => b.Size * scale >= minPx).Sum(b => (double)b.Size));
        double x = 1;
        foreach (var b in blocks)
        {
            double w = b.Size * scale < minPx ? minPx : b.Size * bigScale;
            result.Add((b, new Rectangle((int)Math.Round(x), top, Math.Max(1, (int)Math.Round(x + w) - (int)Math.Round(x)), height)));
            x += w;
        }
        return result;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Theme.Bg);
        var laid = Arrange();
        if (laid.Count == 0)
        {
            TextRenderer.DrawText(g, "Pick a USB drive to see its layout.", Font, new Point(2, 8), Theme.TextDim);
            return;
        }
        for (int i = 0; i < laid.Count; i++)
        {
            var (b, r) = laid[i];
            using var brush = new SolidBrush(ColorOf(b.Kind));
            g.FillRectangle(brush, r);
            using var pen = new Pen(i == hover ? Theme.Text : Parent?.BackColor ?? Theme.Bg, i == hover ? 2 : 1);
            g.DrawRectangle(pen, r.X, r.Y, r.Width - 1, r.Height - 1);
            string text = b.Kind == "free" ? $"Free {Format.Size(b.Size)}" : $"{b.Name} {Format.Size(b.Size)}";
            var size = TextRenderer.MeasureText(text, Font);
            if (size.Width + 6 <= r.Width)
                TextRenderer.DrawText(g, text, Font, new Rectangle(r.X, r.Y, r.Width, r.Height),
                    b.Kind == "tools" ? Color.Black : b.Kind == "free" ? Theme.Text : Color.White,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        }

        // Key under the bar
        int kx = 2, ky = 38;
        foreach (var (kind, label) in new[] { ("boot", "Boot menu"), ("iso", "On stick"), ("new", "Being written"), ("persist", "Ubuntu saved files"), ("tools", "Tools"), ("free", "Free") })
        {
            using var brush = new SolidBrush(ColorOf(kind));
            g.FillRectangle(brush, kx, ky + 4, 12, 12);
            g.DrawRectangle(Pens.Gray, kx, ky + 4, 12, 12);
            TextRenderer.DrawText(g, label, Font, new Point(kx + 16, ky + 2), Theme.Text);
            kx += 16 + TextRenderer.MeasureText(label, Font).Width + 14;
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var laid = Arrange();
        int i = laid.FindIndex(l => l.Rect.Contains(e.Location));
        if (i == hover) return;
        hover = i;
        Invalidate();
        if (i < 0) { tip.Hide(this); Cursor = Cursors.Default; return; }
        var b = laid[i].Block;
        Cursor = Clickable(b) && BlockClicked != null ? Cursors.Hand : Cursors.Default;
        string what = b.Kind switch
        {
            "boot" => "Boot menu partition",
            "new" => $"{b.Name} (being written)",
            "tools" => "Tools partition (exFAT; shows in Explorer)",
            "persist" => $"{b.Name} (Ubuntu's saved files, ext4; Windows can't show these)",
            "free" => "Free space",
            "other" => "Partition made by Windows",
            _ => b.Name,
        };
        string action = BlockClicked == null ? "" : b.Kind switch
        {
            "iso" or "new" => "\nClick to select it",
            "persist" => "\nClick to change its size",
            "tools" => "\nClick to change its size",
            "free" => "\nClick to add an ISO",
            _ => "",
        };
        tip.Show($"{what}\n{Format.Size(b.Size)}{action}", this, e.X + 12, e.Y + 18);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        hover = -1;
        tip.Hide(this);
        Invalidate();
    }
}
