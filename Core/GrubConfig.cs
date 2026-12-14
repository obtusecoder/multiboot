using System.Text;

namespace MultiBootUSB.Core;

/// <summary>Writes the boot menu (GRUB's grub.cfg) for a stick.</summary>
public static class GrubConfig
{
    public const string RebootId = "mb-reboot";
    public const string ShutdownId = "mb-shutdown";
    public const string FirmwareId = "mb-firmware";

    public static string MenuId(string entryId) => "mb-" + entryId;
    public static string KeepFilesId(string entryId) => "mb-" + entryId + "-keep";

    public const string KeepFilesSuffix = " - keeps your files";
    public const string FreshSuffix = " - fresh (to install)";

    /// <summary>True when an entry gets a second "keeps your files" line in the menu.</summary>
    public static bool HasKeepFiles(StickEntry e) => e.Casper != null && e.PersistPartitionGuid != null;

    /// <summary>Lines in the menu for the ISOs (an Ubuntu entry with saved files has two).</summary>
    public static int Rows(StickManifest m) => m.Entries.Count + m.Entries.Count(HasKeepFiles);

    /// <summary>Path of the marker file that identifies an entry's partition.</summary>
    public static string MarkerPath(string entryId) => "/.mbusb/" + entryId;

    /// <summary>Highlight images written to EFI\BOOT\theme (theme.txt itself is made by MakeTheme).</summary>
    public static readonly string[] ThemeFiles =
    {
        "select_c.png", "select_n.png", "select_s.png", "select_e.png", "select_w.png",
        "select_nw.png", "select_ne.png", "select_sw.png", "select_se.png",
    };

    const int ItemHeight = 28, ItemSpacing = 4;

    /// <summary>GRUB's themed list always shows at least 3 rows; shorter menus get blank rows to fill it.</summary>
    const int MinRows = 3;

    /// <summary>
    /// The menu's look (GRUB theme). The list is sized to fit exactly the ISOs, so Reboot,
    /// Shut down and UEFI firmware settings (F10/F11/F12, shown at the bottom) sit just below it
    /// and only scroll into view if someone arrows past the last ISO. GRUB here can't hide
    /// entries completely. Secure Boot doesn't allow extra fonts, so GRUB's own font is used.
    /// </summary>
    public static string MakeTheme(StickManifest m)
    {
        int rows = Math.Max(MinRows, Rows(m));
        // Up to 12 ISOs fit on any screen; beyond that the list takes the middle of the screen
        string height = rows <= 12 ? (rows * (ItemHeight + ItemSpacing) + 4).ToString() : "58%";
        return $@"# Boot menu look, written by MultiBoot USB Builder
title-text: """"
desktop-color: ""#14171d""
# While an entry starts (and for 'c' / 'e'), GRUB's text area covers the whole screen,
# so clearing it leaves nothing of the menu or the PC maker's logo behind
terminal-left: ""0""
terminal-top: ""0""
terminal-width: ""100%""
terminal-height: ""100%""
terminal-border: ""0""

+ label {{
    top = 12%
    left = 0
    width = 100%
    height = 20
    align = ""center""
    text = ""{CleanTitle(m.MenuTitle)}""
    color = ""#ffffff""
}}

+ boot_menu {{
    left = 30%
    width = 40%
    top = 20%
    height = {height}
    item_color = ""#c3c8d2""
    selected_item_color = ""#ffffff""
    item_height = {ItemHeight}
    item_padding = 12
    item_spacing = {ItemSpacing}
    icon_width = 0
    icon_height = 0
    item_icon_space = 0
    selected_item_pixmap_style = ""select_*.png""
    scrollbar = false
}}

+ label {{
    id = ""__timeout__""
    top = 84%
    left = 0
    width = 100%
    height = 20
    align = ""center""
    color = ""#9aa3b2""
    text = ""Starting the default in %d seconds""
}}

+ label {{
    top = 88%
    left = 0
    width = 100%
    height = 20
    align = ""center""
    color = ""#c3c8d2""
    text = ""F10  Reboot        F11  Shut down        F12  UEFI firmware settings""
}}

+ label {{
    top = 93%
    left = 0
    width = 100%
    height = 20
    align = ""center""
    color = ""#6f7785""
    text = ""Up/Down to choose, Enter to start.   e: edit entry   c: command line""
}}
";
    }

    public static string Make(StickManifest m)
    {
        var sb = new StringBuilder();
        sb.Append("# Boot menu written by MultiBoot USB Builder. Changes here are replaced\n");
        sb.Append("# the next time the stick is built or edited.\n\n");

        // Graphics mode with a centred menu. The PC's own text mode isn't used: on some PCs it
        // isn't centred, and it leaves the PC maker's logo on screen behind the ISO's boot screen.
        // If graphics mode isn't available, GRUB's plain text menu is shown instead.
        sb.Append("set mb_theme=($root)/EFI/BOOT/theme\n");
        sb.Append("set mb_gfx=0\n");
        sb.Append("set gfxmode=auto\n");
        sb.Append("if terminal_output gfxterm; then\n");
        sb.Append("    set mb_gfx=1\n");
        sb.Append("    set theme=$mb_theme/theme.txt\n");
        sb.Append("fi\n\n");
        // Blank screen before an ISO starts, so its boot screen starts from black
        sb.Append("function mb_clear {\n");
        sb.Append("    set color_normal=black/black\n");
        sb.Append("    if [ \"$mb_gfx\" = \"1\" ]; then background_color black; fi\n");
        sb.Append("    clear\n");
        sb.Append("}\n\n");

        var def = m.Entries.FirstOrDefault(e => e.Id == m.DefaultEntryId) ?? m.Entries.FirstOrDefault();
        if (def != null) sb.Append($"set default=\"{MenuId(def.Id)}\"\n");
        if (m.TimeoutSeconds is int t && t >= 0)
        {
            sb.Append($"set timeout={t}\n");
            sb.Append("set timeout_style=menu\n");
        }
        else
        {
            sb.Append("set timeout=-1\n");   // wait until something is picked
        }
        sb.Append('\n');

        foreach (var e in m.Entries)
        {
            bool keep = HasKeepFiles(e);
            // The ISO's own menu: a fresh start (with "nopersistent" in it), the one to install from
            sb.Append($"menuentry \"  {Escape(e.MenuName + (keep ? FreshSuffix : ""))}\" --id {MenuId(e.Id)} {{\n");
            sb.Append("    mb_clear\n");
            sb.Append($"    search --no-floppy --file --set=root {MarkerPath(e.Id)}\n");
            sb.Append("    chainloader /EFI/BOOT/BOOTX64.EFI\n");
            sb.Append("}\n");
            if (keep)
            {
                // Ubuntu's own signed kernel started straight from here, told to use the saved-files
                // partition (label "writable"). Secure Boot checks the kernel's signature (via shim).
                var c = e.Casper!;
                sb.Append($"menuentry \"  {Escape(e.MenuName + KeepFilesSuffix)}\" --id {KeepFilesId(e.Id)} {{\n");
                sb.Append("    mb_clear\n");
                sb.Append($"    search --no-floppy --file --set=root {MarkerPath(e.Id)}\n");
                sb.Append("    set gfxpayload=keep\n");
                sb.Append($"    linux {c.Kernel} {Casper.PersistentArgs(c.Args)}\n");
                sb.Append($"    initrd {c.Initrd}\n");
                sb.Append("}\n");
            }
        }

        sb.Append('\n');
        // GRUB shows at least 3 rows: blank rows (that do nothing) keep the shortcut entries below them
        for (int i = Rows(m); i < MinRows; i++)
            sb.Append($"menuentry \" \" --id mb-blank{i} {{\n    true\n}}\n");

        // F10 / F11 / F12 (shown at the bottom of the screen). Listed after the ISOs, below the
        // visible part of the list, so they're there in GRUB's plain text menu too.
        sb.Append($"menuentry \"  Reboot (F10)\" --hotkey=f10 --id {RebootId} {{\n    reboot\n}}\n");
        sb.Append($"menuentry \"  Shut down (F11)\" --hotkey=f11 --id {ShutdownId} {{\n    halt\n}}\n");
        sb.Append("if fwsetup --is-supported; then\n");
        sb.Append($"    menuentry \"  UEFI firmware settings (F12)\" --hotkey=f12 --id {FirmwareId} {{\n        fwsetup\n    }}\n");
        sb.Append("fi\n");
        return sb.ToString();
    }

    /// <summary>Menu names can't break the menu: quotes, backslashes and $ are escaped, line breaks removed.</summary>
    public static string Escape(string s) =>
        Ascii(s).Replace("\r", " ").Replace("\n", " ")
         .Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("$", "\\$");

    /// <summary>
    /// The boot menu has no font for accents or symbols (they'd show as ?), so common ones are
    /// swapped for plain equivalents: dashes, curly quotes, accented letters.
    /// </summary>
    public static string Ascii(string s)
    {
        var sb = new System.Text.StringBuilder();
        foreach (char c in s.Normalize(System.Text.NormalizationForm.FormD))
        {
            if (c < 128) { sb.Append(c); continue; }
            switch (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c))
            {
                case System.Globalization.UnicodeCategory.NonSpacingMark: continue;   // accent on the letter before it
                case System.Globalization.UnicodeCategory.DashPunctuation: sb.Append('-'); continue;
                case System.Globalization.UnicodeCategory.InitialQuotePunctuation:
                case System.Globalization.UnicodeCategory.FinalQuotePunctuation:
                    sb.Append(c is '\u2018' or '\u2019' ? '\'' : '"'); continue;
                case System.Globalization.UnicodeCategory.SpaceSeparator: sb.Append(' '); continue;
            }
            sb.Append(c switch { '\u00DF' => "ss", '\u00E6' => "ae", '\u00C6' => "AE", '\u00F8' => "o", '\u00D8' => "O", '\u2026' => "...", _ => "?" });
        }
        return sb.ToString();
    }

    /// <summary>The boot menu title: plain characters only (it sits inside quotes in the theme); default if empty.</summary>
    public static string CleanTitle(string? s)
    {
        string t = Ascii(CleanName(s)).Replace("\"", "'").Replace("\\", "/");
        return t.Length == 0 ? StickManifest.DefaultMenuTitle : t.Length > 60 ? t[..60] : t;
    }

    /// <summary>Tidies a menu name typed by the user. Empty means "not allowed".</summary>
    public static string CleanName(string? s)
    {
        string n = (s ?? "").Replace("\r", " ").Replace("\n", " ").Replace("\t", " ").Trim();
        while (n.Contains("  ")) n = n.Replace("  ", " ");
        return n.Length > 80 ? n[..80] : n;
    }
}
