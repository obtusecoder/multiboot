using MultiBootUSB.Core;

namespace MultiBootUSB.Gui;

/// <summary>
/// A small picture of the stick's boot menu as it will look after the changes: title, the lines
/// in order (folders as one line each), the default highlighted, the countdown and the F-keys.
/// Clicking a line selects that ISO; dragging a line moves it; double-clicking renames it.
/// </summary>
public class BootMenuPreview : Control
{
    record Row(string Text, PlanEntry? Entry, bool IsDefault, bool IsFolder);

    List<Row> rows = new();
    string title = "";
    string footer = "", countdown = "";
    public event Action<PlanEntry>? EntryClicked;
    /// <summary>A line was dragged onto another: the first takes the second's place.</summary>
    public event Action<PlanEntry, PlanEntry>? EntryMoved;
    /// <summary>A line was double-clicked (folder lines: true).</summary>
    public event Action<PlanEntry, bool>? EntryRename;
    public bool Editable { get; set; }
    int dragFrom = -1, dragOver = -1;

    static readonly Color Back = Color.FromArgb(20, 23, 29), Text1 = Color.FromArgb(220, 223, 228),
        Dim = Color.FromArgb(140, 146, 156), Select = Color.FromArgb(45, 108, 223);

    public BootMenuPreview()
    {
        DoubleBuffered = true;
        ResizeRedraw = true;
        Height = 170;
        Font = new Font(FontFamily.GenericMonospace, 8.5f);
    }

    public void Display(StickPlan? plan)
    {
        rows = new();
        if (plan == null) { title = ""; footer = ""; countdown = ""; Invalidate(); return; }
        title = GrubConfig.CleanTitle(plan.MenuTitle);
        string? def = plan.EffectiveDefault;
        var doneFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in plan.Entries)
        {
            string folder = GrubConfig.CleanName(e.Folder);
            if (folder.Length > 0)
            {
                if (!doneFolders.Add(folder)) continue;
                int count = plan.Entries.Count(x => GrubConfig.CleanName(x.Folder).Equals(folder, StringComparison.OrdinalIgnoreCase));
                bool hasDefault = plan.Entries.Any(x => x.Id == def && GrubConfig.CleanName(x.Folder).Equals(folder, StringComparison.OrdinalIgnoreCase));
                rows.Add(new Row($"{folder}  ›  ({count})", e, hasDefault, true));
                continue;
            }
            string name = GrubConfig.CleanName(e.MenuName);
            bool keep = e.Casper != null && e.PersistBytes > 0;
            rows.Add(new Row(name + (keep ? GrubConfig.FreshSuffix : ""), e, e.Id == def, false));
            if (keep) rows.Add(new Row(name + GrubConfig.KeepFilesSuffix, e, false, false));
            if (e.Casper != null && (e.NewIso?.CasperSafe ?? (e.NewIso == null ? e.Existing?.CasperSafe : null)) != null)
                rows.Add(new Row(name + GrubConfig.SafeSuffix, e, false, false));
        }
        countdown = plan.TimeoutSeconds is int t ? $"Starts in {t} s" : "";
        footer = "F9 Check PC  F10 Reboot  F11 Off  F12 UEFI";
        Invalidate();
    }

    int RowHeight => Font.Height + (Editable ? LogicalToDeviceUnits(14) : 4);
    int ListTop => Font.Height + (Editable ? LogicalToDeviceUnits(36) : 14);
    int RowAt(int y) => y >= ListTop ? (y - ListTop) / RowHeight : -1;

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Back);
        if (rows.Count == 0 && title.Length == 0)
        {
            TextRenderer.DrawText(g, "The boot menu appears here.", Font, ClientRectangle, Dim, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            return;
        }
        TextRenderer.DrawText(g, title, Font, new Rectangle(0, Editable ? LogicalToDeviceUnits(16) : 6, Width, Font.Height), Text1, TextFormatFlags.HorizontalCenter);
        int x = Width / 8, w = Width - 2 * x, y = ListTop;
        int index = 0;
        int maxRows = Math.Max(1, (Height - ListTop - 2 * Font.Height - 12) / RowHeight);
        if (rows.Count > maxRows) maxRows = Math.Max(1, maxRows - 1);   // leave a row for "... and N more"
        foreach (var r in rows.Take(maxRows))
        {
            var rect = new Rectangle(x, y, w, RowHeight - 2);
            if (r.IsDefault) using (var b = new SolidBrush(Select)) g.FillRectangle(b, rect);
            if (Editable && dragFrom >= 0 && index == dragOver && dragOver != dragFrom)
                using (var b = new SolidBrush(Color.FromArgb(96, 165, 250))) g.FillRectangle(b, x, y - 2, w, 3);
            string lead = Editable ? "⋮⋮  " : "  ";
            TextRenderer.DrawText(g, lead + r.Text, Font, rect, r.IsFolder ? Color.FromArgb(255, 214, 140) : Text1,
                TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            if (r.Entry is { IsNew: true } && !r.IsFolder && Editable)
                TextRenderer.DrawText(g, "NEW  ", Font, rect, Color.FromArgb(143, 226, 143), TextFormatFlags.VerticalCenter | TextFormatFlags.Right);
            y += RowHeight;
            index++;
        }
        if (rows.Count > maxRows)
            TextRenderer.DrawText(g, $"  ... and {rows.Count - maxRows} more", Font, new Rectangle(x, y, w, RowHeight), Dim, TextFormatFlags.VerticalCenter);
        if (countdown.Length > 0)
            TextRenderer.DrawText(g, countdown, Font, new Rectangle(0, Height - 2 * Font.Height - (Editable ? LogicalToDeviceUnits(22) : 8), Width, Font.Height), Dim,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.EndEllipsis);
        TextRenderer.DrawText(g, footer, Font, new Rectangle(0, Height - Font.Height - (Editable ? LogicalToDeviceUnits(18) : 5), Width, Font.Height), Dim,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.EndEllipsis);
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        int i = RowAt(e.Y);
        if (i >= 0 && i < rows.Count && rows[i].Entry is PlanEntry pe) EntryClicked?.Invoke(pe);
    }

    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        base.OnMouseDoubleClick(e);
        int i = RowAt(e.Y);
        if (Editable && i >= 0 && i < rows.Count && rows[i].Entry is PlanEntry pe) EntryRename?.Invoke(pe, rows[i].IsFolder);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        int i = RowAt(e.Y);
        dragFrom = Editable && e.Button == MouseButtons.Left && i >= 0 && i < rows.Count ? i : -1;
        dragOver = dragFrom;
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (dragFrom >= 0 && dragOver >= 0 && dragOver != dragFrom && dragOver < rows.Count &&
            rows[dragFrom].Entry is PlanEntry a && rows[dragOver].Entry is PlanEntry b && a != b)
            EntryMoved?.Invoke(a, b);
        dragFrom = dragOver = -1;
        Invalidate();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        int i = RowAt(e.Y);
        Cursor = i >= 0 && i < rows.Count ? (Editable && dragFrom >= 0 ? Cursors.SizeNS : Cursors.Hand) : Cursors.Default;
        if (dragFrom >= 0 && e.Button == MouseButtons.Left)
        {
            int over = Math.Clamp(i < 0 ? 0 : i, 0, Math.Max(0, rows.Count - 1));
            if (over != dragOver) { dragOver = over; Invalidate(); }
        }
    }
}
