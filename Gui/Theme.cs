using System.Drawing.Drawing2D;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace MultiBootUSB.Gui;

/// <summary>
/// Windows 11 look for the whole app: light or dark (following Windows' "app mode" setting, live),
/// Segoe UI Variable, flat rounded buttons, cards on a soft background, and a dark title bar in dark mode.
/// Every window calls Theme.ApplyWindow; controls made later (e.g. the Selected ISO panel) call Theme.Apply.
/// </summary>
public static class Theme
{
    public static bool Dark { get; private set; }

    /// <summary>Set to force light (false) or dark (true) regardless of Windows, e.g. for screenshots.</summary>
    public static bool? Force;

    /// <summary>Re-reads the mode (after changing Force) and re-themes every open window.</summary>
    public static void Reload()
    {
        Load();
        foreach (Form f in Application.OpenForms.Cast<Form>().ToList()) ApplyWindow(f);
        Changed?.Invoke();
    }

    // The colours of the current mode (Windows 11 / Fluent values)
    public static Color Bg, Surface, Border, Text, TextDim, Accent, OnAccent, Control, ControlHover, ControlPressed, ControlBorder,
        Danger, OnDanger, Success, WarnBg, WarnIcon, OkBg, OkIcon, InfoBg, InfoIcon, Input, Selection;

    public static Font Body { get; private set; } = SystemFonts.MessageBoxFont!;
    public static Font Strong { get; private set; } = SystemFonts.MessageBoxFont!;
    public static Font Title { get; private set; } = SystemFonts.MessageBoxFont!;

    /// <summary>Raised after the mode changes (Windows switched between light and dark).</summary>
    public static event Action? Changed;

    static Theme()
    {
        string family = HasFont("Segoe UI Variable Text") ? "Segoe UI Variable Text" : "Segoe UI";
        string display = HasFont("Segoe UI Variable Display") ? "Segoe UI Variable Display" : family;
        Body = new Font(family, 9.75f);
        Strong = new Font(HasFont("Segoe UI Variable Text Semibold") ? "Segoe UI Variable Text Semibold" : family, 9.75f,
                          HasFont("Segoe UI Variable Text Semibold") ? FontStyle.Regular : FontStyle.Bold);
        Title = new Font(display, 11.5f, FontStyle.Bold);
        Load();
        try { Application.AddMessageFilter(new KeyboardInput()); } catch { }
        try
        {
            SystemEvents.UserPreferenceChanged += (_, e) =>
            {
                if (e.Category != UserPreferenceCategory.General) return;
                bool was = Dark;
                Load();
                if (was == Dark) return;
                foreach (Form f in Application.OpenForms.Cast<Form>().ToList()) ApplyWindow(f);
                Changed?.Invoke();
            };
        }
        catch { /* no live switching then */ }
    }

    static bool HasFont(string name)
    {
        try { using var f = new FontFamily(name); return true; } catch { return false; }
    }

    static bool WindowsDark()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return k?.GetValue("AppsUseLightTheme") is int v && v == 0;
        }
        catch { return false; }
    }

    static Color C(int rgb) => Color.FromArgb(255, (rgb >> 16) & 255, (rgb >> 8) & 255, rgb & 255);

    static readonly Dictionary<string, (Color Light, Color Dark)> Roles = new();
    static readonly string[] TextRoles = { "Text", "TextDim", "Danger", "Success", "Accent", "WarnIcon" };

    static void Load()
    {
        Dark = Force ?? WindowsDark();
        (Color, Color) P(int light, int dark) => (C(light), C(dark));
        var p = new Dictionary<string, (Color Light, Color Dark)>
        {
            ["Bg"] = P(0xF3F3F3, 0x202020), ["Surface"] = P(0xFFFFFF, 0x2B2B2B), ["Border"] = P(0xE5E5E5, 0x1D1D1D),
            ["Text"] = P(0x1B1B1B, 0xFFFFFF), ["TextDim"] = P(0x616161, 0xC5C5C5), ["Accent"] = P(0x005FB8, 0x60CDFF),
            ["OnAccent"] = P(0xFFFFFF, 0x000000), ["Control"] = P(0xFBFBFB, 0x373737), ["ControlHover"] = P(0xF3F3F3, 0x3D3D3D),
            ["ControlPressed"] = P(0xEAEAEA, 0x323232), ["ControlBorder"] = P(0xD5D5D5, 0x474747), ["Danger"] = P(0xC42B1C, 0xFF99A4),
            ["OnDanger"] = P(0xFFFFFF, 0x000000), ["Success"] = P(0x0F7B0F, 0x6CCB5F), ["WarnBg"] = P(0xFFF4CE, 0x433519),
            ["WarnIcon"] = P(0x9D5D00, 0xFCE100), ["OkBg"] = P(0xDFF6DD, 0x393D1B), ["OkIcon"] = P(0x0F7B0F, 0x6CCB5F),
            ["InfoBg"] = P(0xF6F6F6, 0x2B2B2B), ["InfoIcon"] = P(0x005FB8, 0x60CDFF), ["Input"] = P(0xFFFFFF, 0x2D2D2D),
            ["Selection"] = P(0xCCE4F7, 0x264F78),
        };
        Roles.Clear();
        foreach (var kv in p) Roles[kv.Key] = kv.Value;
        Color G(string n) => Dark ? p[n].Dark : p[n].Light;
        Bg = G("Bg"); Surface = G("Surface"); Border = G("Border"); Text = G("Text"); TextDim = G("TextDim"); Accent = G("Accent");
        OnAccent = G("OnAccent"); Control = G("Control"); ControlHover = G("ControlHover"); ControlPressed = G("ControlPressed");
        ControlBorder = G("ControlBorder"); Danger = G("Danger"); OnDanger = G("OnDanger"); Success = G("Success"); WarnBg = G("WarnBg");
        WarnIcon = G("WarnIcon"); OkBg = G("OkBg"); OkIcon = G("OkIcon"); InfoBg = G("InfoBg"); InfoIcon = G("InfoIcon"); Input = G("Input");
        Selection = G("Selection");
    }

    /// <summary>A text colour set in code (any mode's value, or an old system colour) mapped to this mode's.</summary>
    static Color Map(Color c, Color fallback)
    {
        if (c.IsEmpty) return fallback;
        foreach (var (name, (l, d)) in Roles)
            if (TextRoles.Contains(name) && c.ToArgb() == l.ToArgb() || c.ToArgb() == d.ToArgb())
                return Dark ? d : l;
        if (c == SystemColors.GrayText || c.ToArgb() == SystemColors.GrayText.ToArgb()) return TextDim;
        if (c.ToArgb() == Color.Firebrick.ToArgb()) return Danger;
        if (c.ToArgb() == Color.DarkGreen.ToArgb()) return Success;
        return fallback;
    }

    // ---------------------------------------------------------------- windows and controls

    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)] static extern int SetWindowTheme(IntPtr hwnd, string? app, string? idList);
    [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr w, IntPtr l);

    /// <summary>Themes a whole window (and keeps the title bar in step with dark mode).</summary>
    public static void ApplyWindow(Form f)
    {
        if (f.Font.Name != Body.Name) f.Font = Body;
        f.BackColor = Bg;
        f.ForeColor = Text;
        if (f.IsHandleCreated) TitleBar(f);
        else f.HandleCreated += (_, _) => TitleBar(f);
        if (f.AcceptButton is Button ok) SetKind(ok, "accent");
        Apply(f);
        f.Invalidate(true);
    }

    static void TitleBar(Form f)
    {
        try { int on = Dark ? 1 : 0; DwmSetWindowAttribute(f.Handle, 20, ref on, 4); } catch { /* older Windows */ }
    }

    static readonly ConditionalWeakTable<Control, object> Styled = new();
    static readonly ConditionalWeakTable<Button, string> Kinds = new();

    /// <summary>"accent" (the main action), "danger" (erases things) or "normal".</summary>
    public static void SetKind(Button b, string kind)
    {
        Kinds.AddOrUpdate(b, kind);
        b.Invalidate();
    }

    /// <summary>Themes a control and everything in it (safe to call again, e.g. after rebuilding part of a window).</summary>
    public static void Apply(Control root)
    {
        ApplyOne(root);
        foreach (Control c in root.Controls) Apply(c);
    }

    static void ApplyOne(Control root)
    {
        switch (root)
        {
            case Card: root.BackColor = Surface; root.ForeColor = Text; root.Invalidate(); break;
            case ChangesBar: root.BackColor = Surface; root.Invalidate(); break;
            case CmdButton or NavRail or SpaceRing or Legend or TabStrip or IsoList: root.BackColor = InsideCard(root) ? Surface : Bg; root.Invalidate(); break;
            case ToggleSwitch: root.BackColor = InsideCard(root) ? Surface : Bg; root.Invalidate(); break;
            case InfoBar or FlatProgress or BootMenuPreview: root.Invalidate(); break;
            case PartitionMap: root.BackColor = Surface; root.ForeColor = Text; root.Invalidate(); break;
            case Button b: StyleButton(b); break;
            case TextBox t:
                t.BorderStyle = BorderStyle.FixedSingle;
                t.BackColor = t.ReadOnly && t.Multiline ? Surface : Input;
                t.ForeColor = Text;
                DarkScroll(t);
                break;
            case ComboBox cb:
                cb.FlatStyle = FlatStyle.Flat;
                cb.BackColor = Input;
                cb.ForeColor = Text;
                DarkScroll(cb, "DarkMode_CFD");
                break;
            case NumericUpDown n: n.BackColor = Input; n.ForeColor = Text; n.BorderStyle = BorderStyle.FixedSingle; break;
            case ListView lv: StyleList(lv); break;
            case CheckedListBox clb: clb.BackColor = Input; clb.ForeColor = Text; clb.BorderStyle = BorderStyle.FixedSingle; break;
            case ListBox lb: lb.BackColor = Input; lb.ForeColor = Text; lb.BorderStyle = BorderStyle.FixedSingle; break;
            case CheckBox or RadioButton:
                var bb = (ButtonBase)root;
                bb.ForeColor = Text;
                bb.BackColor = Color.Transparent;
                break;
            case LinkLabel ll:
                ll.LinkColor = ll.ActiveLinkColor = Accent;
                ll.DisabledLinkColor = TextDim;
                ll.BackColor = Color.Transparent;
                break;
            case TrackBar tb: tb.BackColor = root.Parent?.BackColor ?? Bg; break;
            case Label l:
                l.ForeColor = Map(l.ForeColor, Text);
                if (l.BackColor != Color.Transparent && !(l.Parent is Card)) l.BackColor = Color.Transparent;
                break;
            case TableLayoutPanel or FlowLayoutPanel or Panel:
                // Inside a card: the card's white; elsewhere the window's grey
                root.BackColor = InsideCard(root) ? Surface : Bg;
                root.ForeColor = Text;
                if (root is ScrollableControl { AutoScroll: true }) DarkScroll(root);
                break;
            case GroupBox g: g.ForeColor = Text; g.BackColor = InsideCard(g) ? Surface : Bg; break;
        }
    }

    static bool InsideCard(Control c)
    {
        for (var p = c.Parent; p != null; p = p.Parent) if (p is Card or CommandBar { Ghost: false }) return true;
        return false;
    }

    static void DarkScroll(Control c, string darkTheme = "DarkMode_Explorer")
    {
        void Set() { try { SetWindowTheme(c.Handle, Dark ? darkTheme : "Explorer", null); } catch { } }
        if (c.IsHandleCreated) Set();
        else c.HandleCreated += (_, _) => Set();
    }

    static void StyleList(ListView lv)
    {
        lv.BackColor = Surface;
        lv.ForeColor = Text;
        lv.BorderStyle = InsideCard(lv) ? BorderStyle.None : BorderStyle.FixedSingle;
        lv.GridLines = false;
        // Taller rows, like Windows 11 lists
        if (lv.SmallImageList == null) lv.SmallImageList = new ImageList { ImageSize = new Size(1, 28) };
        if (lv.View == View.Details && Styled.TryGetValue(lv, out _) == false)
        {
            Styled.Add(lv, true);
            lv.OwnerDraw = true;
            lv.DrawItem += (_, e) => e.DrawDefault = true;
            lv.DrawSubItem += (_, e) => e.DrawDefault = true;
            lv.DrawColumnHeader += (_, e) =>
            {
                var bg = lv.BackColor;
                using (var b = new SolidBrush(bg)) e.Graphics.FillRectangle(b, e.Bounds);
                using (var p = new Pen(Border))
                {
                    e.Graphics.DrawLine(p, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);
                    if (e.ColumnIndex > 0) e.Graphics.DrawLine(p, e.Bounds.Left, e.Bounds.Top + 6, e.Bounds.Left, e.Bounds.Bottom - 7);
                }
                var r = new Rectangle(e.Bounds.X + 6, e.Bounds.Y, e.Bounds.Width - 10, e.Bounds.Height);
                TextRenderer.DrawText(e.Graphics, e.Header?.Text, lv.Font, r, TextDim, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
            };
        }
        void Set()
        {
            try
            {
                SetWindowTheme(lv.Handle, Dark ? "DarkMode_Explorer" : "Explorer", null);
                IntPtr header = SendMessage(lv.Handle, 0x101F /* LVM_GETHEADER */, IntPtr.Zero, IntPtr.Zero);
                if (header != IntPtr.Zero) SetWindowTheme(header, Dark ? "DarkMode_ItemsView" : "ItemsView", null);
            }
            catch { }
        }
        if (lv.IsHandleCreated) Set();
        else lv.HandleCreated += (_, _) => Set();
    }

    // ---------------------------------------------------------------- buttons: flat, rounded, hover and pressed states

    static void StyleButton(Button b)
    {
        b.FlatStyle = FlatStyle.Flat;
        b.FlatAppearance.BorderSize = 0;
        b.FlatAppearance.MouseOverBackColor = Color.Transparent;
        b.FlatAppearance.MouseDownBackColor = Color.Transparent;
        b.BackColor = b.Parent?.BackColor ?? Bg;
        b.ForeColor = Text;
        if (b.MinimumSize.Height < 30) b.MinimumSize = new Size(Math.Max(b.MinimumSize.Width, 76), 30);
        b.Padding = new Padding(8, 0, 8, 0);
        if (Styled.TryGetValue(b, out _)) { b.Invalidate(); return; }
        Styled.Add(b, true);
        b.Cursor = Cursors.Hand;
        b.Paint += PaintButton;
        foreach (var ev in new Action<EventHandler>[] { h => b.MouseEnter += h, h => b.MouseLeave += h, h => b.EnabledChanged += h })
            ev((_, _) => b.Invalidate());
        b.MouseDown += (_, _) => b.Invalidate();
        b.MouseUp += (_, _) => b.Invalidate();
    }

    static void PaintButton(object? sender, PaintEventArgs e)
    {
        var b = (Button)sender!;
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(b.Parent?.BackColor ?? Bg);
        string kind = Kinds.TryGetValue(b, out var k) ? k : "normal";
        bool hover = b.Enabled && b.ClientRectangle.Contains(b.PointToClient(Cursor.Position));
        bool down = hover && (System.Windows.Forms.Control.MouseButtons & MouseButtons.Left) != 0;
        Color fill, text, border;
        if (kind is "accent" or "danger" && b.Enabled)
        {
            // Erasing buttons are a solid red in both modes (the pale red used for text is too faint as a fill)
            var baseC = kind == "accent" ? Accent : C(0xC42B1C);
            fill = down ? Blend(baseC, Bg, 0.25f) : hover ? Blend(baseC, Bg, 0.12f) : baseC;
            text = kind == "accent" ? OnAccent : Color.White;
            border = fill;
        }
        else
        {
            fill = !b.Enabled ? Blend(Control, Bg, 0.5f) : down ? ControlPressed : hover ? ControlHover : Control;
            text = b.Enabled ? Text : Blend(TextDim, Bg, 0.35f);
            border = ControlBorder;
        }
        var r = new Rectangle(0, 0, b.Width - 1, b.Height - 1);
        using (var path = Round(r, 4))
        {
            using var br = new SolidBrush(fill);
            g.FillPath(br, path);
            using var pen = new Pen(border);
            g.DrawPath(pen, path);
        }
        TextRenderer.DrawText(g, b.Text, b.Font, r, text, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        if (b.Focused && KeyboardInput.Last)
        {
            using var fp = new Pen(Accent, 1.5f);
            using var fpath = Round(new Rectangle(1, 1, b.Width - 3, b.Height - 3), 4);
            g.DrawPath(fp, fpath);
        }
    }

    public static Color Blend(Color a, Color b, float t) =>
        Color.FromArgb((int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));

    public static GraphicsPath Round(Rectangle r, int radius)
    {
        var p = new GraphicsPath();
        radius = Math.Min(radius, Math.Min(r.Width, r.Height) / 2);
        int d = radius * 2;
        if (d <= 1) { p.AddRectangle(r); return p; }
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    /// <summary>Remembers whether the keyboard or the mouse was used last, so focus rings only show for keyboard users.</summary>
    sealed class KeyboardInput : IMessageFilter
    {
        public static bool Last;
        public bool PreFilterMessage(ref Message m)
        {
            if (m.Msg == 0x100 && (Keys)(int)m.WParam == Keys.Tab) Last = true;           // WM_KEYDOWN Tab
            else if (m.Msg is 0x201 or 0x204) Last = false;                                 // mouse button down
            return false;
        }
    }

    /// <summary>Toolbar, menu and status bar drawn flat, with rounded highlights.</summary>
    public class Renderer : ToolStripRenderer
    {
        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
        {
            using var b = new SolidBrush(e.ToolStrip is ToolStripDropDown ? Surface : Bg);
            e.Graphics.FillRectangle(b, e.AffectedBounds);
        }

        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
        {
            if (e.ToolStrip is ToolStripDropDown)
            {
                using var p = new Pen(ControlBorder);
                e.Graphics.DrawRectangle(p, 0, 0, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1);
            }
            else if (e.ToolStrip is StatusStrip)
            {
                using var p = new Pen(Border);
                e.Graphics.DrawLine(p, 0, 0, e.ToolStrip.Width, 0);
            }
        }

        void Highlight(Graphics g, Rectangle r, bool pressed)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using var path = Round(new Rectangle(r.X + 2, r.Y + 2, r.Width - 5, r.Height - 5), 4);
            using var b = new SolidBrush(pressed ? ControlPressed : Dark ? C(0x2D2D2D) : C(0xE9E9E9));
            g.FillPath(b, path);
        }

        protected override void OnRenderButtonBackground(ToolStripItemRenderEventArgs e)
        {
            if (e.Item.Enabled && (e.Item.Selected || e.Item.Pressed)) Highlight(e.Graphics, new Rectangle(Point.Empty, e.Item.Size), e.Item.Pressed);
        }

        protected override void OnRenderDropDownButtonBackground(ToolStripItemRenderEventArgs e)
        {
            if (e.Item.Enabled && (e.Item.Selected || e.Item.Pressed)) Highlight(e.Graphics, new Rectangle(Point.Empty, e.Item.Size), e.Item.Pressed);
        }

        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            if (e.Item.Enabled && (e.Item.Selected || e.Item.Pressed)) Highlight(e.Graphics, new Rectangle(Point.Empty, e.Item.Size), false);
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = e.Item.Enabled ? (e.Item is ToolStripStatusLabel { IsLink: true } ? Accent : Text) : Blend(TextDim, Bg, 0.4f);
            base.OnRenderItemText(e);
        }

        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        {
            using var p = new Pen(ControlBorder);
            var r = e.Item.ContentRectangle;
            if (e.Vertical) e.Graphics.DrawLine(p, r.Width / 2, 8, r.Width / 2, r.Height - 8);
            else e.Graphics.DrawLine(p, 4, r.Height / 2, r.Width - 4, r.Height / 2);
        }

        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
        {
            e.ArrowColor = Text;
            base.OnRenderArrow(e);
        }

        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            TextRenderer.DrawText(e.Graphics, "✓", e.Item.Font, e.ImageRectangle, Text, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }
    }
}

/// <summary>A white (or dark grey) rounded panel with a title, like Windows 11 settings cards.</summary>
public class Card : Panel
{
    public string Title { get; set; }

    public Card(string title)
    {
        Title = title;
        DoubleBuffered = true;
        ResizeRedraw = true;
        Padding = new Padding(12, 34, 12, 10);
        Margin = new Padding(4);
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Theme.Bg);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var path = Theme.Round(new Rectangle(0, 0, Width - 1, Height - 1), 7);
        using var b = new SolidBrush(Theme.Surface);
        g.FillPath(b, path);
        using var p = new Pen(Theme.Dark ? Theme.Blend(Theme.Surface, Color.Black, 0.35f) : Theme.Border);
        g.DrawPath(p, path);
        TextRenderer.DrawText(g, Title, Theme.Strong, new Point(12, 10), Theme.Text);
    }
}

/// <summary>Windows 11 "InfoBar": a tinted rounded bar with an icon (warning, success or plain).</summary>
public class InfoBar : Control
{
    public enum Kinds { Info, Warning, Success }
    public Kinds Kind { get; set; }

    public InfoBar()
    {
        DoubleBuffered = true;
        ResizeRedraw = true;
        Height = 44;
    }

    protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Theme.Bg);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var (bg, icon, glyph) = Kind switch
        {
            Kinds.Warning => (Theme.WarnBg, Theme.WarnIcon, ""),
            Kinds.Success => (Theme.OkBg, Theme.OkIcon, ""),
            _ => (Theme.InfoBg, Theme.InfoIcon, ""),
        };
        using (var path = Theme.Round(new Rectangle(0, 0, Width - 1, Height - 1), 6))
        {
            using var b = new SolidBrush(bg);
            g.FillPath(b, path);
            using var p = new Pen(Theme.Blend(bg, Theme.Text, 0.08f));
            g.DrawPath(p, path);
        }
        using (var img = Icons.Make(glyph, 20, icon))
            if (img != null) g.DrawImage(img, 14, (Height - 20) / 2);
        TextRenderer.DrawText(g, Text, Theme.Strong, new Rectangle(44, 0, Width - 54, Height), Theme.Text,
            TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
    }
}

/// <summary>A slim rounded progress bar in the accent colour; Marquee shows "working" with a moving segment.</summary>
public class FlatProgress : Control
{
    int value;
    ProgressBarStyle style = ProgressBarStyle.Blocks;
    readonly System.Windows.Forms.Timer anim = new() { Interval = 30 };
    float phase;

    public int Value { get => value; set { this.value = Math.Clamp(value, 0, 100); Invalidate(); } }
    public int MarqueeAnimationSpeed { get; set; } = 30;
    public ProgressBarStyle Style
    {
        get => style;
        set { style = value; if (style == ProgressBarStyle.Marquee) anim.Start(); else anim.Stop(); Invalidate(); }
    }

    public FlatProgress()
    {
        DoubleBuffered = true;
        ResizeRedraw = true;
        Height = 6;
        anim.Tick += (_, _) => { phase = (phase + 0.012f) % 1.4f; Invalidate(); };
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) anim.Dispose();
        base.Dispose(disposing);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Theme.Bg);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        int h = Math.Min(Height, 6), y = (Height - h) / 2;
        using (var track = Theme.Round(new Rectangle(0, y, Width - 1, h - 1), h / 2))
        using (var tb = new SolidBrush(Theme.Dark ? Theme.Blend(Theme.Bg, Color.White, 0.18f) : Theme.Blend(Theme.Bg, Color.Black, 0.12f)))
            g.FillPath(tb, track);
        int x, w;
        if (style == ProgressBarStyle.Marquee) { w = Width / 3; x = (int)((phase - 0.4f) * Width); }
        else { x = 0; w = (int)(Width * value / 100.0); }
        if (w <= 0) return;
        var clip = new Rectangle(Math.Max(0, x), y, Math.Min(Width, x + w) - Math.Max(0, x), h - 1);
        if (clip.Width <= 0) return;
        using var bar = Theme.Round(clip, h / 2);
        using var bb = new SolidBrush(Theme.Accent);
        g.FillPath(bb, bar);
    }
}
