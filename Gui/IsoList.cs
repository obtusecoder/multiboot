using System.Drawing.Drawing2D;
using MultiBootUSB.Core;

namespace MultiBootUSB.Gui;

/// <summary>
/// The ISOs as cards in boot menu order, with a heading for each boot menu folder (its ISOs together, where the
/// folder appears in the menu). Each card has a letter tile, the name, its size, a one or two word status chip
/// (hover for what it means) and a ⋯ menu. Drag a card to reorder; ISO files can be dropped on it too.
/// </summary>
public class IsoList : Panel
{
    record Row(PlanEntry? Entry, string Folder, Rectangle Rect);

    StickPlan? plan;
    List<Row> rows = new();
    PlanEntry? selected;
    PlanEntry? hoverEntry;
    Point downAt;
    PlanEntry? downEntry;
    int dropLine = -1;   // y of the insertion line while dragging a card
    readonly ToolTip tip = new() { InitialDelay = 250 };
    string tipShown = "";
    public string EmptyText = "Drag ISO or image files here, or click Add Image.";

    public event Action? SelectionChanged;
    public event Action<PlanEntry, Point>? MoreClicked;
    public event Action<PlanEntry, PlanEntry>? Reordered;   // moving, target (takes the target's place)
    public event Action<PlanEntry>? Activated;

    public IsoList()
    {
        DoubleBuffered = true;
        ResizeRedraw = true;
        AutoScroll = true;
        AllowDrop = true;
        TabStop = true;
        SetStyle(ControlStyles.Selectable | ControlStyles.UserMouse, true);
    }

    int S(int v) => LogicalToDeviceUnits(v);
    int CardH => S(58);
    int HeaderH => S(30);
    int Gap => S(6);

    public PlanEntry? Selected
    {
        get => selected;
        set { selected = value; Invalidate(); EnsureVisible(value); }
    }

    public void Display(StickPlan? p, PlanEntry? select)
    {
        plan = p;
        if (p == null || select == null || !p.Entries.Contains(select)) select = p?.Entries.Contains(selected!) == true ? selected : null;
        selected = select;
        Arrange();
        Invalidate();
        EnsureVisible(selected);
    }

    /// <summary>The order the cards are shown in: the boot menu's (a folder's ISOs together where it first appears).</summary>
    public static List<PlanEntry> MenuOrder(StickPlan plan)
    {
        var order = new List<PlanEntry>();
        var done = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in plan.Entries)
        {
            string f = GrubConfig.CleanName(e.Folder);
            if (f.Length == 0) { order.Add(e); continue; }
            if (!done.Add(f)) continue;
            order.AddRange(plan.Entries.Where(x => GrubConfig.CleanName(x.Folder).Equals(f, StringComparison.OrdinalIgnoreCase)));
        }
        return order;
    }

    void Arrange()
    {
        rows = new();
        if (plan == null) { AutoScrollMinSize = Size.Empty; return; }
        int y = S(2), w = ClientSize.Width - S(4);
        string? lastFolder = null;
        foreach (var e in MenuOrder(plan))
        {
            string f = GrubConfig.CleanName(e.Folder);
            if (f.Length > 0 && !f.Equals(lastFolder, StringComparison.OrdinalIgnoreCase))
            {
                rows.Add(new Row(null, f, new Rectangle(S(2), y, w, HeaderH)));
                y += HeaderH;
            }
            else if (f.Length == 0 && lastFolder is { Length: > 0 })
            {
                rows.Add(new Row(null, "", new Rectangle(S(2), y, w, HeaderH)));   // back at the top level of the menu
                y += HeaderH;
            }
            lastFolder = f;
            rows.Add(new Row(e, f, new Rectangle(S(2), y, w, CardH)));
            y += CardH + Gap;
        }
        AutoScrollMinSize = new Size(0, y + S(4));
    }

    protected override void OnResize(EventArgs e) { base.OnResize(e); Arrange(); Invalidate(); }

    void EnsureVisible(PlanEntry? e)
    {
        var r = rows.FirstOrDefault(x => x.Entry == e)?.Rect;
        if (r == null) return;
        int top = -AutoScrollPosition.Y;
        if (r.Value.Top < top) AutoScrollPosition = new Point(0, r.Value.Top);
        else if (r.Value.Bottom > top + ClientSize.Height) AutoScrollPosition = new Point(0, r.Value.Bottom - ClientSize.Height + S(4));
    }

    Rectangle View(Rectangle r) => new(r.X, r.Y + AutoScrollPosition.Y, r.Width, r.Height);
    Row? RowAt(Point p) => rows.FirstOrDefault(r => r.Entry != null && View(r.Rect).Contains(p));
    Rectangle MoreRect(Rectangle card) => new(card.Right - S(40), card.Y + (card.Height - S(28)) / 2, S(28), S(28));
    Rectangle ChipRect(Graphics g, PlanEntry e, Rectangle card)
    {
        var (text, _, _) = Ui.StatusOf(e);
        var size = Ui.ChipSize(g, text, Font);
        return new Rectangle(MoreRect(card).X - S(14) - size.Width, card.Y + (card.Height - size.Height) / 2, size.Width, size.Height);
    }

    protected override void OnPaint(PaintEventArgs pe)
    {
        var g = pe.Graphics;
        g.Clear(Theme.Bg);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        if (plan == null || plan.Entries.Count == 0)
        {
            TextRenderer.DrawText(g, plan == null ? "" : EmptyText, Font, ClientRectangle, Theme.TextDim, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            return;
        }
        var tileFont = new Font(Theme.Strong.FontFamily, 11f, FontStyle.Bold);
        foreach (var row in rows)
        {
            var r = View(row.Rect);
            if (r.Bottom < 0 || r.Top > Height) continue;
            if (row.Entry == null)
            {
                string head = row.Folder.Length > 0 ? row.Folder.ToUpperInvariant() : "TOP OF MENU";
                var hs = TextRenderer.MeasureText(g, head, Font, Size.Empty, TextFormatFlags.NoPadding);
                int hy = r.Bottom - S(8) - hs.Height;
                TextRenderer.DrawText(g, head, Font, new Point(r.X + S(2), hy), Theme.TextDim, TextFormatFlags.NoPadding);
                using var line = new Pen(Theme.Border);
                g.DrawLine(line, r.X + hs.Width + S(12), hy + hs.Height / 2, r.Right, hy + hs.Height / 2);
                continue;
            }
            var e = row.Entry;
            bool sel = e == selected;
            using (var path = Theme.Round(r, 7))
            {
                using var b = new SolidBrush(e == hoverEntry && !sel ? Theme.Blend(Theme.Surface, Theme.Text, 0.03f) : Theme.Surface);
                g.FillPath(b, path);
                using var p = new Pen(sel ? Theme.Accent : Theme.Dark ? Theme.Blend(Theme.Surface, Color.Black, 0.35f) : Theme.Border, sel ? 2f : 1f);
                g.DrawPath(p, path);
            }
            int x = r.X + S(14);
            // drag handle
            using (var dots = new SolidBrush(Theme.Blend(Theme.TextDim, Theme.Surface, 0.35f)))
                for (int dx = 0; dx < 2; dx++)
                    for (int dy = -1; dy <= 1; dy++)
                        g.FillEllipse(dots, x + dx * S(6), r.Y + r.Height / 2 + dy * S(6) - S(1), S(3), S(3));
            x += S(24);
            var tile = new Rectangle(x, r.Y + (r.Height - S(34)) / 2, S(34), S(34));
            Ui.Tile(g, tile, GrubConfig.CleanName(e.MenuName), e.NewIso?.IsWindows ?? e.Existing!.IsWindows, tileFont);
            x = tile.Right + S(14);
            var chip = ChipRect(g, e, r);
            int textW = chip.X - x - S(10);
            TextRenderer.DrawText(g, GrubConfig.CleanName(e.MenuName), Theme.Strong, new Rectangle(x, r.Y + S(10), textW, Theme.Strong.Height),
                Theme.Text, TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
            TextRenderer.DrawText(g, SubText(e), Font, new Rectangle(x, r.Bottom - S(10) - Font.Height, textW, Font.Height),
                Theme.TextDim, TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
            var (ct, ck, _) = Ui.StatusOf(e);
            Ui.Chip(g, ct, ck, Font, chip.Right, chip.Y + chip.Height / 2);
            var more = MoreRect(r);
            Ui.Icon(g, "more", more, Theme.TextDim);
        }
        if (dropLine >= 0)
            using (var b = new SolidBrush(Theme.Accent)) g.FillRectangle(b, S(4), dropLine + AutoScrollPosition.Y - S(2), ClientSize.Width - S(8), S(3));
        tileFont.Dispose();
    }

    static string SubText(PlanEntry e)
    {
        var parts = new List<string> { e.SizeText };
        if (e.IsReplace) parts.Add($"{e.Existing!.IsoFileName} → {Path.GetFileName(e.NewIso!.Path)}");
        if (e.NewIso?.EditionsText is { Length: > 0 } ed) parts.Add(ed);
        if (e.PersistBytes > 0) parts.Add($"Keeps Files {Format.Size(Core.Layout.RoundUp(e.PersistBytes))}");
        return string.Join(" · ", parts);
    }

    // ---------------------------------------------------------------- mouse and keys

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        var row = RowAt(e.Location);
        downAt = e.Location;
        downEntry = row?.Entry;
        if (row?.Entry is not PlanEntry pe) return;
        if (pe != selected) { selected = pe; Invalidate(); SelectionChanged?.Invoke(); }
        if (e.Button == MouseButtons.Right || MoreRect(View(row.Rect)).Contains(e.Location))
        {
            downEntry = null;
            MoreClicked?.Invoke(pe, PointToScreen(e.Location));
        }
    }

    protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); downEntry = null; }

    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        base.OnMouseDoubleClick(e);
        if (RowAt(e.Location)?.Entry is PlanEntry pe) Activated?.Invoke(pe);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var row = RowAt(e.Location);
        if (row?.Entry != hoverEntry) { hoverEntry = row?.Entry; Invalidate(); }
        // Hover text for the status chip
        string want = "";
        if (row?.Entry is PlanEntry pe)
        {
            using var g = CreateGraphics();
            if (ChipRect(g, pe, View(row.Rect)).Contains(e.Location)) want = Ui.StatusOf(pe).Tip;
        }
        if (want != tipShown)
        {
            tipShown = want;
            if (want.Length == 0) tip.Hide(this);
            else tip.Show(want, this, e.X + S(12), e.Y - S(30), 4000);
        }
        if (downEntry != null && e.Button == MouseButtons.Left &&
            (Math.Abs(e.X - downAt.X) > SystemInformation.DragSize.Width || Math.Abs(e.Y - downAt.Y) > SystemInformation.DragSize.Height))
        {
            var moving = downEntry;
            downEntry = null;
            DoDragDrop(new DataObject(typeof(PlanEntry).FullName!, moving), DragDropEffects.Move);
            dropLine = -1;
            Invalidate();
        }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        hoverEntry = null;
        tipShown = "";
        tip.Hide(this);
        Invalidate();
    }

    public static PlanEntry? DraggedEntry(DragEventArgs e) => e.Data?.GetData(typeof(PlanEntry).FullName!) as PlanEntry;

    /// <summary>The card a dragged card would take the place of (null over empty space: the end).</summary>
    public PlanEntry? DropTarget(Point screen)
    {
        var p = PointToClient(screen);
        return RowAt(p)?.Entry;
    }

    protected override void OnDragOver(DragEventArgs e)
    {
        if (DraggedEntry(e) != null)
        {
            e.Effect = DragDropEffects.Move;
            var target = DropTarget(new Point(e.X, e.Y));
            var r = rows.FirstOrDefault(x => x.Entry == target)?.Rect;
            int y = r?.Top - Gap / 2 ?? (rows.LastOrDefault()?.Rect.Bottom ?? 0) + Gap / 2;
            if (y != dropLine) { dropLine = y; Invalidate(); }
            return;
        }
        base.OnDragOver(e);
    }

    protected override void OnDragLeave(EventArgs e) { base.OnDragLeave(e); dropLine = -1; Invalidate(); }

    protected override void OnDragDrop(DragEventArgs e)
    {
        if (DraggedEntry(e) is PlanEntry moving)
        {
            dropLine = -1;
            var target = DropTarget(new Point(e.X, e.Y)) ?? plan?.Entries.LastOrDefault();
            if (target != null && target != moving) Reordered?.Invoke(moving, target);
            Invalidate();
            return;
        }
        base.OnDragDrop(e);
    }

    protected override bool IsInputKey(Keys keyData) => keyData is Keys.Up or Keys.Down || base.IsInputKey(keyData);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (plan == null || plan.Entries.Count == 0 || e.Modifiers != Keys.None) return;
        var order = MenuOrder(plan);
        int i = selected != null ? order.IndexOf(selected) : -1;
        if (e.KeyCode == Keys.Down) i = Math.Min(order.Count - 1, i + 1);
        else if (e.KeyCode == Keys.Up) i = Math.Max(0, i - 1);
        else return;
        Selected = order[i];
        SelectionChanged?.Invoke();
        e.Handled = true;
    }

    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
}
