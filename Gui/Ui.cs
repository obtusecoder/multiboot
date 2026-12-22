using System.Drawing.Drawing2D;
using MultiBootUSB.Core;

namespace MultiBootUSB.Gui;

/// <summary>
/// Drawing helpers for the 1.0 window: line icons (drawn, so they look the same on every PC), status chips
/// and the coloured letter tiles used for ISOs.
/// </summary>
public static class Ui
{
    // ---------------------------------------------------------------- line icons (24 x 24 grid, like the mock-ups)

    public static void Icon(Graphics g, string name, RectangleF r, Color color, float stroke = 1.6f)
    {
        var state = g.Save();
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float s = Math.Min(r.Width, r.Height) / 24f;
        g.TranslateTransform(r.X + (r.Width - 24 * s) / 2, r.Y + (r.Height - 24 * s) / 2);
        g.ScaleTransform(s, s);
        using var pen = new Pen(color, stroke) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        void L(params float[] p) { var pts = new PointF[p.Length / 2]; for (int i = 0; i < pts.Length; i++) pts[i] = new PointF(p[2 * i], p[2 * i + 1]); g.DrawLines(pen, pts); }
        void R(float x, float y, float w, float h, int rad = 2) { using var path = RoundF(new RectangleF(x, y, w, h), rad); g.DrawPath(pen, path); }
        void C(float x, float y, float rad) => g.DrawEllipse(pen, x - rad, y - rad, 2 * rad, 2 * rad);
        switch (name)
        {
            case "stick": R(7, 9, 10, 13); L(9, 9, 9, 3, 15, 3, 15, 9); break;
            case "disc": C(12, 12, 9); C(12, 12, 2.5f); break;
            case "menu": L(4, 6, 20, 6); L(4, 12, 20, 12); L(4, 18, 14, 18); break;
            case "hamburger": L(4, 6, 20, 6); L(4, 12, 20, 12); L(4, 18, 20, 18); break;
            case "chip":
                R(6, 6, 12, 12, 1);
                foreach (float v in new[] { 9f, 15f }) { L(v, 3, v, 6); L(v, 18, v, 21); L(3, v, 6, v); L(18, v, 21, v); }
                break;
            case "wrench":
                g.DrawArc(pen, 12.5f, 3.5f, 8, 8, 135, 270);
                L(13.7f, 10.3f, 5.5f, 18.5f);
                break;
            case "shield":
                using (var p = new GraphicsPath())
                {
                    p.AddLine(12, 3, 4, 6);
                    p.AddLine(4, 6, 4, 12);
                    p.AddBezier(4, 12, 4, 16.5f, 7.4f, 20, 12, 21);
                    p.AddBezier(12, 21, 16.6f, 20, 20, 16.5f, 20, 12);
                    p.AddLine(20, 12, 20, 6);
                    p.CloseFigure();
                    g.DrawPath(pen, p);
                }
                L(8.5f, 12, 11, 14.5f, 15.5f, 9.5f);
                break;
            case "copy": R(8, 8, 12, 12); L(16, 8, 16, 4, 4, 4, 4, 16, 8, 16); break;
            case "pulse": L(3, 12, 7, 12, 10, 5, 14, 19, 17, 12, 21, 12); break;
            case "terminal": R(3, 4, 18, 16); L(7, 9, 10, 12, 7, 15); L(12, 15, 17, 15); break;
            case "gear":
                C(12, 12, 3);
                L(12, 2, 12, 5); L(12, 19, 12, 22); L(2, 12, 5, 12); L(19, 12, 22, 12);
                L(4.9f, 4.9f, 7, 7); L(17, 17, 19.1f, 19.1f); L(4.9f, 19.1f, 7, 17); L(17, 7, 19.1f, 4.9f);
                break;
            case "help":
                C(12, 12, 9);
                g.DrawArc(pen, 9.5f, 7, 5, 5, 180, 240);
                L(12, 12.2f, 12, 14);
                g.FillEllipse(new SolidBrush(color), 11.1f, 16.3f, 1.8f, 1.8f);
                break;
            case "refresh": g.DrawArc(pen, 4, 4, 16, 16, 20, 300); L(20, 5, 20, 10.5f, 14.5f, 10.5f); break;
            case "download": L(12, 4, 12, 16); L(6, 11, 12, 17, 18, 11); L(5, 20, 19, 20); break;
            case "doc": L(6, 3, 14, 3, 18, 7, 18, 21, 6, 21, 6, 3); L(14, 3, 14, 7, 18, 7); L(9, 12, 15, 12); L(9, 16, 15, 16); break;
            case "trash": L(4, 7, 20, 7); L(10, 11, 10, 17); L(14, 11, 14, 17); L(6, 7, 7, 20, 17, 20, 18, 7); L(9, 7, 9, 4, 15, 4, 15, 7); break;
            case "plus": L(12, 5, 12, 19); L(5, 12, 19, 12); break;
            case "folderplus": L(3, 6, 9, 6, 11, 8, 21, 8, 21, 19, 3, 19, 3, 6); L(12, 11, 12, 16); L(9.5f, 13.5f, 14.5f, 13.5f); break;
            case "folder": L(3, 6, 9, 6, 11, 8, 21, 8, 21, 19, 3, 19, 3, 6); break;
            case "up": L(12, 19, 12, 5); L(6, 11, 12, 5, 18, 11); break;
            case "down": L(12, 5, 12, 19); L(6, 13, 12, 19, 18, 13); break;
            case "into": L(4, 12, 15, 12); L(11, 7, 16, 12, 11, 17); L(20, 4, 20, 20); break;
            case "expand": L(4, 12, 20, 12); L(8, 8, 4, 12, 8, 16); L(16, 8, 20, 12, 16, 16); break;
            case "search": C(11, 11, 6.5f); L(16, 16, 20, 20); break;
            case "stop": R(6, 6, 12, 12, 2); break;
            case "more": foreach (float x in new[] { 6f, 12f, 18f }) g.FillEllipse(new SolidBrush(color), x - 1.3f, 10.7f, 2.6f, 2.6f); break;
            case "chevron": L(6, 9, 12, 15, 18, 9); break;
        }
        g.Restore(state);
    }

    static GraphicsPath RoundF(RectangleF r, float radius)
    {
        var p = new GraphicsPath();
        float d = radius * 2;
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    // ---------------------------------------------------------------- chips

    public enum ChipKind { Ok, Warn, New, Danger, Plain }

    public static (Color Back, Color Fore) ChipColors(ChipKind k) => k switch
    {
        ChipKind.Ok => (Theme.OkBg, Theme.Success),
        ChipKind.Warn => (Theme.WarnBg, Theme.WarnIcon),
        ChipKind.New => (Theme.Selection, Theme.Dark ? Theme.Accent : Theme.Accent),
        ChipKind.Danger => (Theme.Dark ? Color.FromArgb(68, 39, 38) : Color.FromArgb(253, 231, 233), Theme.Danger),
        _ => (Theme.Dark ? Color.FromArgb(58, 58, 58) : Color.FromArgb(235, 235, 235), Theme.TextDim),
    };

    public static Size ChipSize(Graphics g, string text, Font font) =>
        new(TextRenderer.MeasureText(g, text, font, Size.Empty, TextFormatFlags.NoPadding).Width + 18, font.Height + 6);

    /// <summary>Draws a rounded chip with its right edge at `right`, centred on `midY`; returns its rectangle.</summary>
    public static Rectangle Chip(Graphics g, string text, ChipKind kind, Font font, int right, int midY)
    {
        var size = ChipSize(g, text, font);
        var r = new Rectangle(right - size.Width, midY - size.Height / 2, size.Width, size.Height);
        var (back, fore) = ChipColors(kind);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var path = Theme.Round(r, size.Height / 2)) using (var b = new SolidBrush(back)) g.FillPath(b, path);
        TextRenderer.DrawText(g, text, font, r, fore, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        return r;
    }

    // ---------------------------------------------------------------- ISO letter tiles

    public static (Color, string) TileFor(string name, bool windows)
    {
        string n = name.ToLowerInvariant();
        string letter = name.TrimStart().Length > 0 ? char.ToUpperInvariant(name.TrimStart()[0]).ToString() : "?";
        Color c =
            windows || n.Contains("windows") ? Color.FromArgb(0, 120, 212)
            : n.Contains("ubuntu") || n.Contains("kubuntu") || n.Contains("xubuntu") ? Color.FromArgb(233, 84, 32)
            : n.Contains("fedora") ? Color.FromArgb(81, 162, 218)
            : n.Contains("kali") ? Color.FromArgb(54, 123, 240)
            : n.Contains("mint") ? Color.FromArgb(105, 165, 55)
            : n.Contains("debian") ? Color.FromArgb(168, 0, 48)
            : n.Contains("strelec") || n.Contains("winpe") || n.Contains("hiren") ? Color.FromArgb(92, 107, 192)
            : n.Contains("acronis") ? Color.FromArgb(0, 104, 179)
            : n.Contains("memtest") ? Color.FromArgb(46, 125, 50)
            : Palette[Math.Abs(StableHash(n)) % Palette.Length];
        return (c, letter);
    }

    static readonly Color[] Palette =
    {
        Color.FromArgb(0, 137, 123), Color.FromArgb(142, 68, 173), Color.FromArgb(211, 84, 0), Color.FromArgb(39, 174, 96),
        Color.FromArgb(41, 128, 185), Color.FromArgb(192, 57, 43), Color.FromArgb(127, 140, 141),
    };

    static int StableHash(string s) { int h = 17; foreach (char ch in s) h = unchecked(h * 31 + ch); return h; }

    public static void Tile(Graphics g, Rectangle r, string name, bool windows, Font font)
    {
        var (c, letter) = TileFor(name, windows);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var path = Theme.Round(r, Math.Max(3, r.Width / 4))) using (var b = new SolidBrush(c)) g.FillPath(b, path);
        TextRenderer.DrawText(g, letter, font, r, Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
    }

    /// <summary>The chip for an ISO in the list: what state it's in, in a word or two, and the hover text explaining it.</summary>
    public static (string Text, ChipKind Kind, string Tip) StatusOf(PlanEntry e)
    {
        string name = GrubConfig.CleanName(e.MenuName);
        if (e.NeedsWrite && e.NewIso!.HashStatus == HashStatus.Mismatch)
            return ("SHA-256 Mismatch", ChipKind.Danger, "This file doesn't match its published SHA-256. It may be damaged or not the real one.");
        if (e.LegacyImage)
            return ("Legacy Only", ChipKind.Warn, $"{name} starts only on PCs in legacy BIOS (CSM) mode");
        if (e.SecureBoot == SecureBootStatus.NeedsOff)
            return ("No Secure Boot", ChipKind.Warn, $"{name} does not support Secure Boot");
        if (e.IsReplace) return ("Replace", ChipKind.New, $"Replaced with {e.NewIso!.FileName} when you apply changes");
        if (e.IsNew) return ("New", ChipKind.New, "Written to the stick when you apply changes");
        return ("Ready", ChipKind.Ok, "On the stick and ready to start");
    }

    public static Font Scaled(Font f, float size, FontStyle style = FontStyle.Regular) => new(f.FontFamily, size, style);
}

/// <summary>A flat toolbar button with a line icon; the primary one is filled with the accent colour.</summary>
public class CmdButton : Button
{
    public string IconName { get; set; } = "";
    public bool Primary { get; set; }
    public bool Danger { get; set; }

    public CmdButton(string text, string icon, bool primary = false)
    {
        Text = text;
        IconName = icon;
        Primary = primary;
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        Cursor = Cursors.Hand;
        Margin = new Padding(0, 0, 2, 0);
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
        MouseEnter += (_, _) => Invalidate();
        MouseLeave += (_, _) => Invalidate();
        MouseDown += (_, _) => Invalidate();
        MouseUp += (_, _) => Invalidate();
        EnabledChanged += (_, _) => Invalidate();
    }

    public override Size GetPreferredSize(Size proposedSize)
    {
        using var g = CreateGraphics();
        int text = TextRenderer.MeasureText(g, Text, Primary ? Theme.Strong : Font).Width;
        int icon = IconName.Length > 0 ? LogicalToDeviceUnits(16) + LogicalToDeviceUnits(8) : 0;
        return new Size(text + icon + LogicalToDeviceUnits(16), LogicalToDeviceUnits(32));
    }

    protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); Size = GetPreferredSize(Size.Empty); Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Theme.Surface);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        bool hover = Enabled && ClientRectangle.Contains(PointToClient(Cursor.Position));
        bool down = hover && (MouseButtons & MouseButtons.Left) != 0;
        var r = new Rectangle(0, 0, Width - 1, Height - 1);
        Color text = Enabled ? Theme.Text : Theme.Blend(Theme.TextDim, Theme.Surface, 0.45f);
        if (Primary && Enabled)
        {
            var baseC = Danger ? Color.FromArgb(196, 43, 28) : Theme.Accent;
            using var path = Theme.Round(r, 4);
            using var b = new SolidBrush(down ? Theme.Blend(baseC, Theme.Bg, 0.25f) : hover ? Theme.Blend(baseC, Theme.Bg, 0.12f) : baseC);
            g.FillPath(b, path);
            text = Danger ? Color.White : Theme.OnAccent;
        }
        else if (hover)
        {
            using var path = Theme.Round(r, 4);
            using var b = new SolidBrush(down ? Theme.ControlPressed : Theme.Dark ? Color.FromArgb(61, 61, 61) : Color.FromArgb(240, 240, 240));
            g.FillPath(b, path);
        }
        int x = LogicalToDeviceUnits(8);
        if (IconName.Length > 0)
        {
            int s = LogicalToDeviceUnits(16);
            Ui.Icon(g, IconName, new RectangleF(x, (Height - s) / 2f, s, s), text, 1.8f);
            x += s + LogicalToDeviceUnits(8);
        }
        var font = Primary ? Theme.Strong : Font;
        TextRenderer.DrawText(g, Text, font, new Rectangle(x, 0, Width - x, Height), text, TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
        if (Focused && ShowFocusCues)
        {
            using var fp = new Pen(Theme.Accent, 1.5f);
            using var fpath = Theme.Round(new Rectangle(1, 1, Width - 3, Height - 3), 4);
            g.DrawPath(fp, fpath);
        }
    }
}

/// <summary>
/// The row under a page's title: a rounded bar of command buttons, or (on pages with no commands) one line
/// of description in the same place, so every page's content starts at the same height.
/// </summary>
public class CommandBar : Panel
{
    readonly FlowLayoutPanel flow = new() { Dock = DockStyle.Fill, WrapContents = false, AutoSize = false, Padding = new Padding(0) };
    readonly Label note = new() { AutoSize = false, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
    public bool Ghost { get; }

    public CommandBar(string? noteText = null)
    {
        Ghost = noteText != null;
        DoubleBuffered = true;
        ResizeRedraw = true;
        Height = LogicalToDeviceUnits(42);
        Dock = DockStyle.Top;
        Padding = Ghost ? new Padding(0) : new Padding(4);
        Margin = new Padding(0);
        if (Ghost) { note.Text = noteText; Controls.Add(note); }
        else Controls.Add(flow);
    }

    public string NoteText { get => note.Text; set => note.Text = value; }

    public CmdButton Add(string text, string icon, Action click, bool primary = false, string? tip = null, ToolTip? tips = null)
    {
        var b = new CmdButton(text, icon, primary);
        b.Size = b.GetPreferredSize(Size.Empty);
        b.Click += (_, _) => click();
        if (tip != null && tips != null) tips.SetToolTip(b, tip);
        flow.Controls.Add(b);
        return b;
    }

    public void Separator()
    {
        flow.Controls.Add(new SeparatorLine { Width = LogicalToDeviceUnits(9), Height = LogicalToDeviceUnits(32), Margin = new Padding(0) });
    }

    public void Restyle()
    {
        BackColor = Ghost ? Theme.Bg : Theme.Surface;
        flow.BackColor = BackColor;
        note.BackColor = Theme.Bg;
        note.ForeColor = Theme.TextDim;
        foreach (Control c in flow.Controls) { c.BackColor = BackColor; c.Invalidate(); }
        Invalidate(true);
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Theme.Bg);
        if (Ghost) return;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var path = Theme.Round(new Rectangle(0, 0, Width - 1, Height - 1), 7);
        using var b = new SolidBrush(Theme.Surface);
        g.FillPath(b, path);
        using var p = new Pen(Theme.Dark ? Theme.Blend(Theme.Surface, Color.Black, 0.35f) : Theme.Border);
        g.DrawPath(p, path);
    }

    class SeparatorLine : Control
    {
        public SeparatorLine() { SetStyle(ControlStyles.SupportsTransparentBackColor | ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint, true); }
        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Parent?.BackColor ?? Theme.Surface);
            using var p = new Pen(Theme.ControlBorder);
            int x = Width / 2;
            e.Graphics.DrawLine(p, x, Height / 2 - LogicalToDeviceUnits(10), x, Height / 2 + LogicalToDeviceUnits(10));
        }
    }
}

/// <summary>
/// The menu down the left: a ☰ button that shrinks it to icons, the USB drive card, the pages, and Command Line,
/// Settings and Help at the bottom. Drawn in one piece so nothing in it ever moves between pages; the icons sit
/// at the same height whether it shows labels or not.
/// </summary>
public class NavRail : Control
{
    public record Item(string Key, string Text, string Icon);

    public List<Item> Items { get; } = new();
    public List<Item> BottomItems { get; } = new();
    public Dictionary<string, string> Badges { get; } = new();
    string active = "";
    bool narrow;
    int hover = -1;   // index into AllRects
    readonly ToolTip tip = new() { InitialDelay = 300 };
    string tipShown = "";

    public string DriveTitle = "", DriveSub = "", DriveStatus = "";
    public Color DriveStatusColor = Color.Gray;
    public bool DriveEmpty;
    /// <summary>A highlighted line above the bottom items (e.g. "Update available"); null hides it.</summary>
    public string? Notice;

    public event Action<string>? ItemClicked;
    public event Action<Point>? DriveClicked;
    public event Action? ToggleClicked;
    public event Action? NoticeClicked;

    public NavRail()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        Dock = DockStyle.Left;
        Width = LogicalToDeviceUnits(226);
    }

    public bool Narrow
    {
        get => narrow;
        set { narrow = value; Width = LogicalToDeviceUnits(value ? 64 : 226); Invalidate(); }
    }

    public string Active { get => active; set { active = value; Invalidate(); } }

    public void Refresh2() => Invalidate();

    int S(int v) => LogicalToDeviceUnits(v);
    int Pad => S(narrow ? 8 : 10);
    int RowH => S(36);

    Rectangle ToggleRect => new(Pad, S(10), narrow ? Width - 2 * Pad : S(40), S(34));
    Rectangle DriveRect => new(Pad, S(10) + S(34) + S(6), Width - 2 * Pad, S(64));
    int ItemsTop => DriveRect.Bottom + S(12);
    Rectangle ItemRect(int i) => new(Pad, ItemsTop + i * RowH, Width - 2 * Pad, RowH - S(2));
    Rectangle BottomRect(int i) => new(Pad, Height - S(10) - (BottomItems.Count - i) * RowH, Width - 2 * Pad, RowH - S(2));
    int SeparatorY => Height - S(10) - BottomItems.Count * RowH - S(6);
    Rectangle NoticeRect => new(Pad, SeparatorY - S(6) - RowH, Width - 2 * Pad, RowH - S(2));

    // Everything clickable: toggle, drive, items, bottom items, notice
    List<(Rectangle Rect, string Key, string Text)> Targets()
    {
        var t = new List<(Rectangle, string, string)> { (ToggleRect, "#toggle", narrow ? "Show labels" : "Icons only"), (DriveRect, "#drive", DriveTitle) };
        for (int i = 0; i < Items.Count; i++) t.Add((ItemRect(i), Items[i].Key, Items[i].Text));
        for (int i = 0; i < BottomItems.Count; i++) t.Add((BottomRect(i), BottomItems[i].Key, BottomItems[i].Text));
        if (Notice != null) t.Add((NoticeRect, "#notice", Notice));
        return t;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Theme.Bg);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var border = new Pen(Theme.Border)) g.DrawLine(border, Width - 1, 0, Width - 1, Height);
        var targets = Targets();
        Color hoverFill = Theme.Dark ? Color.FromArgb(45, 45, 45) : Color.FromArgb(234, 234, 234);
        Color dimIcon = Theme.Blend(Theme.Text, Theme.Bg, 0.2f);

        // ☰
        var tr = ToggleRect;
        if (hover == 0) using (var path = Theme.Round(tr, 5)) using (var b = new SolidBrush(hoverFill)) g.FillPath(b, path);
        int iconS = S(18);
        int iconX(Rectangle r) => narrow ? r.X + (r.Width - iconS) / 2 : r.X + S(12);
        Ui.Icon(g, "hamburger", new RectangleF(iconX(tr), tr.Y + (tr.Height - iconS) / 2f, iconS, iconS), dimIcon);

        // USB drive card
        var dr = DriveRect;
        using (var path = Theme.Round(dr, 7))
        {
            using var b = new SolidBrush(hover == 1 ? Theme.Blend(Theme.Surface, Theme.Text, 0.04f) : Theme.Surface);
            g.FillPath(b, path);
            using var p = new Pen(Theme.Dark ? Theme.Blend(Theme.Surface, Color.Black, 0.35f) : Theme.Border);
            g.DrawPath(p, path);
        }
        if (narrow)
        {
            var ir = new RectangleF(dr.X + (dr.Width - iconS) / 2f, dr.Y + (dr.Height - iconS) / 2f, iconS, iconS);
            Ui.Icon(g, "stick", ir, Theme.Text);
            using var dot = new SolidBrush(DriveEmpty ? Theme.TextDim : DriveStatusColor);
            g.FillEllipse(dot, dr.Right - S(16), dr.Bottom - S(16), S(9), S(9));
        }
        else
        {
            int x = dr.X + S(12), w = dr.Width - S(24);
            var titleR = new Rectangle(x, dr.Y + S(12), w - S(16), Theme.Strong.Height);
            TextRenderer.DrawText(g, DriveTitle.Length > 0 ? DriveTitle : "No USB drive", Theme.Strong, titleR, Theme.Text, TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
            Ui.Icon(g, "chevron", new RectangleF(dr.Right - S(24), dr.Y + S(13), S(12), S(12)), Theme.TextDim, 2f);
            int y2 = dr.Bottom - S(12) - Font.Height;
            var statusSize = TextRenderer.MeasureText(g, DriveStatus, Font, Size.Empty, TextFormatFlags.NoPadding);
            int dotW = DriveStatus.Length > 0 ? S(12) : 0;
            var subR = new Rectangle(x, y2, w - statusSize.Width - dotW - S(6), Font.Height);
            TextRenderer.DrawText(g, DriveSub, Font, subR, Theme.TextDim, TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
            if (DriveStatus.Length > 0)
            {
                int sx = dr.Right - S(12) - statusSize.Width;
                using (var dot = new SolidBrush(DriveEmpty ? Theme.TextDim : DriveStatusColor))
                    if (DriveEmpty) using (var pen = new Pen(Theme.TextDim, 1.2f)) g.DrawEllipse(pen, sx - S(12), y2 + Font.Height / 2 - S(4), S(8), S(8));
                    else g.FillEllipse(dot, sx - S(12), y2 + Font.Height / 2 - S(4), S(8), S(8));
                TextRenderer.DrawText(g, DriveStatus, Font, new Point(sx, y2), DriveEmpty ? Theme.TextDim : DriveStatusColor, TextFormatFlags.NoPadding);
            }
        }

        // Pages, then the bottom items
        void Row(Rectangle r, Item item, int index)
        {
            bool on = item.Key == active;
            if (on || hover == index)
                using (var path = Theme.Round(r, 5)) using (var b = new SolidBrush(on ? Theme.Surface : hoverFill)) g.FillPath(b, path);
            if (on) using (var a = new SolidBrush(Theme.Accent)) g.FillRectangle(a, r.X, r.Y + S(2), S(3), r.Height - S(4));
            var ir = new RectangleF(iconX(r), r.Y + (r.Height - iconS) / 2f, iconS, iconS);
            Ui.Icon(g, item.Icon, ir, on ? Theme.Accent : dimIcon);
            Badges.TryGetValue(item.Key, out var badge);
            if (!narrow)
            {
                var font = on ? Theme.Strong : Font;
                TextRenderer.DrawText(g, item.Text, font, new Rectangle(r.X + S(46), r.Y, r.Width - S(56), r.Height), Theme.Text,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
                if (!string.IsNullOrEmpty(badge))
                {
                    var bs = TextRenderer.MeasureText(g, badge, Font, Size.Empty, TextFormatFlags.NoPadding);
                    var br = new Rectangle(r.Right - S(10) - Math.Max(bs.Width + S(12), S(22)), r.Y + (r.Height - S(20)) / 2, Math.Max(bs.Width + S(12), S(22)), S(20));
                    using (var path = Theme.Round(br, S(10))) using (var b = new SolidBrush(Theme.Accent)) g.FillPath(b, path);
                    TextRenderer.DrawText(g, badge, Font, br, Theme.OnAccent, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                }
            }
            else if (!string.IsNullOrEmpty(badge))
                using (var b = new SolidBrush(Theme.Accent)) g.FillEllipse(b, r.Right - S(14), r.Y + S(5), S(8), S(8));
        }
        for (int i = 0; i < Items.Count; i++) Row(ItemRect(i), Items[i], 2 + i);
        using (var sep = new Pen(Theme.Border)) g.DrawLine(sep, Pad, SeparatorY, Width - Pad, SeparatorY);
        for (int i = 0; i < BottomItems.Count; i++) Row(BottomRect(i), BottomItems[i], 2 + Items.Count + i);

        if (Notice != null)
        {
            var nr = NoticeRect;
            using (var path = Theme.Round(nr, 5)) using (var b = new SolidBrush(Theme.Selection)) g.FillPath(b, path);
            var ir = new RectangleF(iconX(nr), nr.Y + (nr.Height - iconS) / 2f, iconS, iconS);
            Ui.Icon(g, "download", ir, Theme.Accent);
            if (!narrow)
                TextRenderer.DrawText(g, Notice, Theme.Strong, new Rectangle(nr.X + S(46), nr.Y, nr.Width - S(52), nr.Height), Theme.Accent,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var t = Targets();
        int h = t.FindIndex(x => x.Rect.Contains(e.Location));
        if (h != hover) { hover = h; Invalidate(); }
        Cursor = h >= 0 ? Cursors.Hand : Cursors.Default;
        // Names on hover when only icons show (and the drive's name always)
        string want = h >= 0 && (narrow || t[h].Key == "#toggle" || t[h].Key == "#drive") ? t[h].Text : "";
        if (want != tipShown)
        {
            tipShown = want;
            if (want.Length == 0) tip.Hide(this);
            else tip.Show(want, this, t[h].Rect.Right + S(6), t[h].Rect.Y + S(6), 2500);
        }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        hover = -1;
        tipShown = "";
        tip.Hide(this);
        Invalidate();
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        if (e.Button != MouseButtons.Left) return;
        var hit = Targets().FirstOrDefault(x => x.Rect.Contains(e.Location));
        switch (hit.Key)
        {
            case null: return;
            case "#toggle": ToggleClicked?.Invoke(); break;
            case "#drive": DriveClicked?.Invoke(PointToScreen(new Point(DriveRect.X, DriveRect.Bottom + S(2)))); break;
            case "#notice": NoticeClicked?.Invoke(); break;
            default: ItemClicked?.Invoke(hit.Key); break;
        }
    }

    protected override void OnResize(EventArgs e) { base.OnResize(e); Invalidate(); }
}

/// <summary>
/// The bar along the bottom of every page: the changes waiting to be applied, free space, Review, Log and Apply.
/// While something runs it shows what it's doing, a progress bar, Log and Stop instead.
/// </summary>
public class ChangesBar : Control
{
    public readonly Button Review = new() { Text = "Review ▴" };
    public readonly Button Log = new() { Text = "Log" };
    public readonly Button Apply = new() { Text = "Apply" };
    public readonly Button Stop = new() { Text = "Stop", Visible = false };
    public readonly FlatProgress Progress = new() { Visible = false };

    public int Count;
    public List<(string Verb, string Name)> Summary = new();
    public string Right = "";
    public Color RightColor = Color.Empty;
    public string Empty = "No changes";
    bool running;
    public string RunText = "";

    public ChangesBar()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        Height = LogicalToDeviceUnits(58);
        Controls.AddRange(new Control[] { Review, Log, Apply, Stop, Progress });
        foreach (var b in new[] { Review, Log, Apply, Stop }) { b.AutoSize = false; b.MinimumSize = Size.Empty; }
        Theme.SetKind(Apply, "accent");
    }

    public bool Running
    {
        get => running;
        set { running = value; Review.Visible = Apply.Visible = !value; Stop.Visible = value; Progress.Visible = value; PerformLayout(); Invalidate(); }
    }

    int S(int v) => LogicalToDeviceUnits(v);

    Size BtnSize(Button b)
    {
        int w = TextRenderer.MeasureText(b.Text, b == Apply ? Theme.Strong : Font).Width + S(36);
        return new Size(Math.Max(S(84), w), S(36));
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        int x = Width - S(14), y = (Height - S(36)) / 2;
        foreach (var b in new[] { running ? Stop : Apply, Log, Review })
        {
            if (!b.Visible) continue;
            var sz = BtnSize(b);
            x -= sz.Width;
            b.Bounds = new Rectangle(x, y, sz.Width, sz.Height);
            x -= S(10);
        }
        if (running)
        {
            int left = S(20) + TextRenderer.MeasureText(RunText.Length > 0 ? RunText : "Working...", Font).Width + S(16);
            left = Math.Min(left, Width / 2);
            Progress.Bounds = new Rectangle(left, (Height - S(8)) / 2, Math.Max(S(40), x - left - S(6)), S(8));
        }
        RightEdge = x;
    }

    int RightEdge;

    public void SetRunText(string text) { RunText = text; PerformLayout(); Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Theme.Bg);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var path = Theme.Round(new Rectangle(0, 0, Width - 1, Height - 1), 7))
        {
            using var b = new SolidBrush(Theme.Surface);
            g.FillPath(b, path);
            using var p = new Pen(Theme.Dark ? Theme.Blend(Theme.Surface, Color.Black, 0.35f) : Theme.Border);
            g.DrawPath(p, path);
        }
        int x = S(20), mid = Height / 2;
        if (running)
        {
            TextRenderer.DrawText(g, RunText.Length > 0 ? RunText : "Working...", Font, new Rectangle(x, 0, Width / 2, Height), Theme.Text,
                TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
            return;
        }
        int rightLimit = RightEdge;
        if (Right.Length > 0)
        {
            var rs = TextRenderer.MeasureText(g, Right, Font, Size.Empty, TextFormatFlags.NoPadding);
            rightLimit -= rs.Width + S(8);
            TextRenderer.DrawText(g, Right, Font, new Point(rightLimit + S(4), mid - rs.Height / 2), RightColor.IsEmpty ? Theme.TextDim : RightColor, TextFormatFlags.NoPadding);
            rightLimit -= S(12);
        }
        if (Count == 0)
        {
            TextRenderer.DrawText(g, Empty, Font, new Rectangle(x, 0, rightLimit - x, Height), Theme.TextDim, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
            return;
        }
        // Count pill, then "Add Fedora 43 · Rename Strelec · ..." with the verbs in bold
        string n = Count.ToString();
        var ns = TextRenderer.MeasureText(g, n, Theme.Strong, Size.Empty, TextFormatFlags.NoPadding);
        var pill = new Rectangle(x, mid - S(10), Math.Max(S(26), ns.Width + S(14)), S(20));
        using (var path = Theme.Round(pill, S(10))) using (var b = new SolidBrush(Theme.Accent)) g.FillPath(b, path);
        TextRenderer.DrawText(g, n, Theme.Strong, pill, Theme.OnAccent, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        x = pill.Right + S(12);
        var clip = g.Clip;
        g.SetClip(new Rectangle(x, 0, Math.Max(0, rightLimit - x), Height));
        for (int i = 0; i < Summary.Count && x < rightLimit; i++)
        {
            var (verb, rest) = Summary[i];
            string sep = i < Summary.Count - 1 ? " · " : "";
            if (verb.Length > 0)
            {
                var vs = TextRenderer.MeasureText(g, verb + " ", Theme.Strong, Size.Empty, TextFormatFlags.NoPadding);
                TextRenderer.DrawText(g, verb + " ", Theme.Strong, new Point(x, mid - vs.Height / 2), Theme.Text, TextFormatFlags.NoPadding);
                x += vs.Width;
            }
            var rsz = TextRenderer.MeasureText(g, rest + sep, Font, Size.Empty, TextFormatFlags.NoPadding);
            TextRenderer.DrawText(g, rest + sep, Font, new Point(x, mid - rsz.Height / 2), Theme.Text, TextFormatFlags.NoPadding);
            x += rsz.Width;
        }
        g.Clip = clip;
    }
}

/// <summary>A ring showing how the stick's space is used, with the size in the middle.</summary>
public class SpaceRing : Control
{
    public List<(Color Color, long Bytes)> Parts = new();
    public string Big = "", Small = "";

    public SpaceRing()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        Size = new Size(LogicalToDeviceUnits(150), LogicalToDeviceUnits(150));
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Theme.Surface);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        int d = Math.Min(Width, Height) - 2;
        float thick = d * 0.15f;
        var r = new RectangleF(1 + thick / 2, 1 + thick / 2, d - thick, d - thick);
        long total = Math.Max(1, Parts.Sum(p => p.Bytes));
        float start = -90;
        using (var track = new Pen(Theme.Dark ? Color.FromArgb(58, 58, 58) : Color.FromArgb(235, 235, 235), thick)) g.DrawEllipse(track, r);
        foreach (var (c, bytes) in Parts)
        {
            float sweep = 360f * bytes / total;
            if (sweep <= 0) continue;
            using var pen = new Pen(c, thick);
            g.DrawArc(pen, r, start, sweep);
            start += sweep;
        }
        var bigFont = Ui.Scaled(Theme.Title, 15f, FontStyle.Bold);
        var bs = TextRenderer.MeasureText(g, Big, bigFont);
        var ss = TextRenderer.MeasureText(g, Small, Font);
        int top = (Height - bs.Height - ss.Height) / 2;
        TextRenderer.DrawText(g, Big, bigFont, new Rectangle(0, top, Width, bs.Height), Theme.Text, TextFormatFlags.HorizontalCenter);
        TextRenderer.DrawText(g, Small, Font, new Rectangle(0, top + bs.Height, Width, ss.Height), Theme.TextDim, TextFormatFlags.HorizontalCenter);
        bigFont.Dispose();
    }
}

/// <summary>A row of coloured squares with names (and optionally sizes in a column on the right).</summary>
public class Legend : Control
{
    public List<(Color Color, string Text, string Value)> Rows = new();
    public bool Vertical;

    public Legend()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
    }

    int S(int v) => LogicalToDeviceUnits(v);

    public int PreferredHeight => Vertical ? Rows.Count * (Font.Height + S(8)) : Font.Height + S(6);

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Theme.Surface);
        int x = 0, y = 0;
        foreach (var (c, text, value) in Rows)
        {
            int sq = S(10);
            int lineH = Font.Height + (Vertical ? S(8) : 0);
            using (var b = new SolidBrush(c)) g.FillRectangle(b, x, y + (lineH - sq) / 2, sq, sq);
            var ts = TextRenderer.MeasureText(g, text, Font, Size.Empty, TextFormatFlags.NoPadding);
            TextRenderer.DrawText(g, text, Font, new Point(x + sq + S(8), y + (lineH - ts.Height) / 2), Vertical ? Theme.Text : Theme.TextDim, TextFormatFlags.NoPadding);
            if (Vertical)
            {
                var vs = TextRenderer.MeasureText(g, value, Theme.Strong, Size.Empty, TextFormatFlags.NoPadding);
                TextRenderer.DrawText(g, value, Theme.Strong, new Point(Width - vs.Width, y + (lineH - vs.Height) / 2), Theme.Text, TextFormatFlags.NoPadding);
                y += lineH;
            }
            else x += sq + S(8) + ts.Width + S(18);
        }
    }
}

/// <summary>Tabs drawn as words with an accent line under the chosen one.</summary>
public class TabStrip : Control
{
    public List<string> Tabs = new();
    string selected = "";
    public event Action<string>? Changed;

    public TabStrip()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        Height = LogicalToDeviceUnits(34);
        Cursor = Cursors.Hand;
    }

    public string Selected { get => selected; set { selected = value; Invalidate(); } }

    List<(string Tab, Rectangle Rect)> Layout()
    {
        var list = new List<(string, Rectangle)>();
        int x = 0;
        using var g = CreateGraphics();
        foreach (var t in Tabs)
        {
            int w = TextRenderer.MeasureText(g, t, Theme.Strong, Size.Empty, TextFormatFlags.NoPadding).Width;
            list.Add((t, new Rectangle(x, 0, w, Height)));
            x += w + LogicalToDeviceUnits(22);
        }
        return list;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Theme.Surface);
        using (var line = new Pen(Theme.Border)) g.DrawLine(line, 0, Height - 1, Width, Height - 1);
        foreach (var (t, r) in Layout())
        {
            bool on = t == selected;
            TextRenderer.DrawText(g, t, on ? Theme.Strong : Font, r, on ? Theme.Text : Theme.Blend(Theme.Text, Theme.Surface, 0.15f),
                TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            if (on) using (var b = new SolidBrush(Theme.Accent)) g.FillRectangle(b, r.X, Height - LogicalToDeviceUnits(3), r.Width, LogicalToDeviceUnits(3));
        }
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        var hit = Layout().FirstOrDefault(x => x.Rect.Contains(e.Location));
        if (hit.Tab != null && hit.Tab != selected) { Selected = hit.Tab; Changed?.Invoke(hit.Tab); }
    }
}

/// <summary>A Windows 11 style on/off switch.</summary>
public class ToggleSwitch : CheckBox
{
    public ToggleSwitch()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
        Size = new Size(LogicalToDeviceUnits(40), LogicalToDeviceUnits(20));
        AutoSize = false;
        Cursor = Cursors.Hand;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Theme.Surface);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var r = new Rectangle(1, 1, Width - 3, Height - 3);
        int knob = r.Height - LogicalToDeviceUnits(8);
        using var path = Theme.Round(r, r.Height / 2);
        if (Checked)
        {
            using (var b = new SolidBrush(Enabled ? Theme.Accent : Theme.TextDim)) g.FillPath(b, path);
            using var k = new SolidBrush(Theme.OnAccent);
            g.FillEllipse(k, r.Right - knob - LogicalToDeviceUnits(4), r.Y + (r.Height - knob) / 2f, knob, knob);
        }
        else
        {
            using (var p = new Pen(Theme.TextDim)) g.DrawPath(p, path);
            using var k = new SolidBrush(Theme.TextDim);
            g.FillEllipse(k, r.X + LogicalToDeviceUnits(4), r.Y + (r.Height - knob) / 2f, knob, knob);
        }
    }
}
