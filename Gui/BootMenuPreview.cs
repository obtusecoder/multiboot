using MultiBootUSB.Core;

namespace MultiBootUSB.Gui;

/// <summary>
/// A small picture of the stick's boot menu as it will look after the changes: title, the lines
/// in order (folders as one line each), the default highlighted, the countdown and the F-keys.
/// Clicking a line selects that ISO.
/// </summary>
public class BootMenuPreview : Control
{
    record Row(string Text, PlanEntry? Entry, bool IsDefault, bool IsFolder);

    List<Row> rows = new();
    string title = "";
    string footer = "", countdown = "";
    public event Action<PlanEntry>? EntryClicked;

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
        countdown = plan.TimeoutSeconds is int t ? $"Starts the highlighted one in {t} s" : "";
        footer = "F9 Check PC  F10 Reboot  F11 Off  F12 UEFI";
        Invalidate();
    }

    int RowHeight => Font.Height + 4;
    int ListTop => Font.Height + 14;

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Back);
        if (rows.Count == 0 && title.Length == 0)
        {
            TextRenderer.DrawText(g, "The boot menu appears here.", Font, ClientRectangle, Dim, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            return;
        }
        TextRenderer.DrawText(g, title, Font, new Rectangle(0, 6, Width, Font.Height), Text1, TextFormatFlags.HorizontalCenter);
        int x = Width / 8, w = Width - 2 * x, y = ListTop;
        int maxRows = Math.Max(1, (Height - ListTop - 2 * Font.Height - 12) / RowHeight);
        if (rows.Count > maxRows) maxRows = Math.Max(1, maxRows - 1);   // leave a row for "... and N more"
        foreach (var r in rows.Take(maxRows))
        {
            var rect = new Rectangle(x, y, w, RowHeight - 2);
            if (r.IsDefault) using (var b = new SolidBrush(Select)) g.FillRectangle(b, rect);
            TextRenderer.DrawText(g, "  " + r.Text, Font, rect, r.IsFolder ? Color.FromArgb(255, 214, 140) : Text1,
                TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            y += RowHeight;
        }
        if (rows.Count > maxRows)
            TextRenderer.DrawText(g, $"  ... and {rows.Count - maxRows} more", Font, new Rectangle(x, y, w, RowHeight), Dim, TextFormatFlags.VerticalCenter);
        if (countdown.Length > 0)
            TextRenderer.DrawText(g, countdown, Font, new Rectangle(0, Height - 2 * Font.Height - 8, Width, Font.Height), Dim,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.EndEllipsis);
        TextRenderer.DrawText(g, footer, Font, new Rectangle(0, Height - Font.Height - 5, Width, Font.Height), Dim,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.EndEllipsis);
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        int i = (e.Y - ListTop) / RowHeight;
        if (e.Y >= ListTop && i >= 0 && i < rows.Count && rows[i].Entry is PlanEntry pe) EntryClicked?.Invoke(pe);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        int i = (e.Y - ListTop) / RowHeight;
        Cursor = e.Y >= ListTop && i >= 0 && i < rows.Count ? Cursors.Hand : Cursors.Default;
    }
}
