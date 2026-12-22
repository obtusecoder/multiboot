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

    public const string SafeSuffix = " - safe graphics";

    /// <summary>
    /// Each ISO's own boot file is stored under this name instead of the standard EFI\BOOT\BOOTX64.EFI,
    /// so PCs don't list every ISO partition in their own boot list (F11/F12): only the stick's menu
    /// shows. The menu starts it by this name (or the standard one on ISOs written before 0.6.1).
    /// </summary>
    public const string HiddenLoader = "EFI/BOOT/MBUSBX64.EFI", StandardLoader = "EFI/BOOT/BOOTX64.EFI";

    public const string CheckId = "mb-checkpc";

    /// <summary>True when an entry gets a second "keeps your files" line in the menu.</summary>
    public static bool HasKeepFiles(StickEntry e) => e.Casper != null && e.PersistPartitionGuid != null;

    /// <summary>One line of the menu for an ISO: its title, id, and how it starts.</summary>
    public record Line(string Title, string Id, StickEntry Entry, CasperBoot? Kernel, string Args);

    /// <summary>
    /// The menu lines for one ISO. Ubuntu-type ISOs are started directly (their own signed kernel),
    /// so with two of them on the stick each line always starts the right one; their own menu would
    /// look for "the first Ubuntu" on the stick. Everything else starts its own boot file.
    /// </summary>
    public static List<Line> LinesFor(StickEntry e)
    {
        var lines = new List<Line>();
        if (e.Casper is not CasperBoot c)
        {
            lines.Add(new Line(e.MenuName, MenuId(e.Id), e, null, ""));
            return lines;
        }
        bool keep = HasKeepFiles(e);
        lines.Add(new Line(e.MenuName + (keep ? FreshSuffix : ""), MenuId(e.Id), e, c, Casper.FreshArgs(c.Args)));
        if (keep) lines.Add(new Line(e.MenuName + KeepFilesSuffix, KeepFilesId(e.Id), e, c, Casper.PersistentArgs(c.Args)));
        if (e.CasperSafe is CasperBoot safe) lines.Add(new Line(e.MenuName + SafeSuffix, MenuId(e.Id) + "-safe", e, safe, Casper.FreshArgs(safe.Args)));
        return lines;
    }

    /// <summary>Folders in menu order (each where its first entry is), with their entries.</summary>
    public static List<(string Name, string Id, List<StickEntry> Entries)> Folders(StickManifest m)
    {
        var result = new List<(string, string, List<StickEntry>)>();
        foreach (var e in m.Entries.Where(e => !string.IsNullOrWhiteSpace(e.Folder)))
        {
            string name = CleanName(e.Folder);
            int i = result.FindIndex(f => f.Item1.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (i < 0) result.Add((name, "mb-f" + (result.Count + 1), new List<StickEntry> { e }));
            else result[i].Item3.Add(e);
        }
        return result;
    }

    /// <summary>The id GRUB needs to start an entry by default ("folder&gt;entry" for one in a folder).</summary>
    public static string DefaultPath(StickManifest m, StickEntry e)
    {
        var f = Folders(m).FirstOrDefault(f => f.Entries.Contains(e));
        return f.Id != null ? $"{f.Id}>{MenuId(e.Id)}" : MenuId(e.Id);
    }

    /// <summary>
    /// Rows in the main menu, for the theme's list height. The list is exactly that tall, so the F9-F12
    /// lines sit just below it; a folder or the check menu with more lines than that scrolls.
    /// </summary>
    public static int Rows(StickManifest m)
    {
        var folders = Folders(m);
        return m.Entries.Where(e => string.IsNullOrWhiteSpace(e.Folder)).Sum(e => LinesFor(e).Count) + folders.Count;
    }

    /// <summary>A whole-image entry's own menu file (only plain path characters, so it can't break the menu).</summary>
    static string MenuPath(StickEntry e) =>
        System.Text.RegularExpressions.Regex.IsMatch(e.MenuFile, @"^/[A-Za-z0-9_./-]+$") ? e.MenuFile : "/boot/grub/grub.cfg";

    /// <summary>Path of the marker file that identifies an entry's partition.</summary>
    public static string MarkerPath(string entryId) => "/.mbusb/" + entryId;

    /// <summary>Highlight images written to EFI\BOOT\theme (theme.txt itself is made by MakeTheme).</summary>
    public static readonly string[] ThemeFiles =
    {
        "select_c.png", "select_n.png", "select_s.png", "select_e.png", "select_w.png",
        "select_nw.png", "select_ne.png", "select_sw.png", "select_se.png",
    };

    /// <summary>Folder on the boot partition with the kernels that can be approved on a PC (see StickEntry.ApproveFile).</summary>
    public const string ApproveFolder = "APPROVE";

    /// <summary>A short file name for an ISO's kernel, as it shows on the PC's approval screen ("Kali-2026.4.efi").</summary>
    public static string ApproveName(string menuName, HashSet<string> used)
    {
        string n = System.Text.RegularExpressions.Regex.Replace(Ascii(CleanName(menuName)), "[^A-Za-z0-9.]+", "-").Trim('-', '.');
        if (n.Length > 28) n = n[..28].TrimEnd('-', '.');
        if (n.Length == 0) n = "Linux";
        string name = n + ".efi";
        for (int i = 2; !used.Add(name); i++) name = $"{n}-{i}.efi";
        return name;
    }

    /// <summary>An unsigned ISO that can be approved on a PC, so its line opens a small menu when Secure Boot is on.</summary>
    static bool CanApprove(StickEntry e) => e.WholeImage && e.SecureBoot == SecureBootStatus.NeedsOff && e.ApproveFile.Length > 0 && SafeArg(e.MenuKernel) != "-";

    const int ItemHeight = 28, ItemSpacing = 4;

    /// <summary>GRUB's themed list always shows at least 3 rows; shorter menus get blank rows to fill it.</summary>
    const int MinRows = 3;

    /// <summary>The same look for PCs in legacy mode, without F12 (there are no UEFI settings to open).</summary>
    public static string MakeLegacyTheme(StickManifest m) => MakeTheme(m).Replace("      F12  UEFI firmware settings", "");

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
        return $@"# Boot menu look, written by BootHop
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
    left = 20%
    width = 60%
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
    text = ""F9  Check this PC      F10  Reboot      F11  Shut down      F12  UEFI firmware settings""
}}

+ label {{
    top = 93%
    left = 0
    width = 100%
    height = 20
    align = ""center""
    color = ""#6f7785""
    text = ""Up/Down to choose, Enter to start, Esc to go back.   e: edit entry   c: command line""
}}
";
    }

    public static string Make(StickManifest m)
    {
        var sb = new StringBuilder();
        sb.Append("# Boot menu written by BootHop. Changes here are replaced\n");
        sb.Append("# the next time the stick is built or edited.\n\n");

        // Graphics mode with a centred menu. The PC's own text mode isn't used: on some PCs it
        // isn't centred, and it leaves the PC maker's logo on screen behind the ISO's boot screen.
        // If graphics mode isn't available, GRUB's plain text menu is shown instead.
        // How this PC started the stick decides what can start: "pc" = old-style BIOS (legacy) mode
        sb.Append("set mb_boot=$root\n");
        sb.Append("set mb_mode=uefi\n");
        sb.Append("if [ \"$grub_platform\" = \"pc\" ]; then set mb_mode=legacy; fi\n");
        sb.Append("set mb_sb=$shim_lock\n");
        sb.Append("set mb_theme=($root)/EFI/BOOT/theme\n");
        sb.Append("set mb_look=$mb_theme/theme.txt\n");
        sb.Append("if [ \"$mb_mode\" = \"legacy\" ]; then set mb_look=$mb_theme/legacy.txt; fi\n");
        sb.Append("set mb_gfx=0\n");
        sb.Append("set gfxmode=auto\n");
        sb.Append("if terminal_output gfxterm; then\n");
        sb.Append("    set mb_gfx=1\n");
        sb.Append("    set theme=$mb_look\n");
        sb.Append("fi\n\n");
        // Blank screen before an ISO starts, so its boot screen starts from black
        sb.Append("function mb_clear {\n");
        sb.Append("    set color_normal=black/black\n");
        sb.Append("    if [ \"$mb_gfx\" = \"1\" ]; then background_color black; fi\n");
        sb.Append("    clear\n");
        sb.Append("}\n\n");
        // An ISO's boot file or kernel was refused: say why in plain words (GRUB's own error stays above),
        // then restart, as GRUB can't load anything else reliably after a refusal
        sb.Append("function mb_refused {\n");
        sb.Append("    set color_normal=white/black\n");
        sb.Append("    echo \"\"\n");
        sb.Append("    if [ \"$shim_lock\" = \"y\" ]; then\n");
        sb.Append("        echo \"This ISO can't start with Secure Boot on: its boot file isn't signed with a key this PC trusts.\"\n");
        sb.Append("        echo \"\"\n");
        sb.Append("        echo \"To start it: restart, press F12 in the stick's menu (UEFI firmware settings),\"\n");
        sb.Append("        echo \"turn Secure Boot off, save and restart. Turn it back on afterwards if you need it.\"\n");
        sb.Append("    else\n");
        sb.Append("        echo \"This ISO couldn't be started (the error above says why).\"\n");
        sb.Append("    fi\n");
        sb.Append("    echo \"\"\n");
        sb.Append("    echo \"Press Esc to restart the PC.\"\n");
        sb.Append("    sleep --interruptible 3600\n");
        sb.Append("    reboot\n");
        sb.Append("}\n\n");

        // Approving an unsigned kernel on this PC (Secure Boot stays on): the signed boot loader's own approval screen
        sb.Append("function mb_approve {\n");
        sb.Append("    set color_normal=white/black\n");
        sb.Append("    if [ \"$mb_gfx\" = \"1\" ]; then background_color black; fi\n");
        sb.Append("    clear\n");
        sb.Append("    echo \"Approve $1 on this PC\"\n");
        sb.Append("    echo \"\"\n");
        sb.Append("    echo \"Secure Boot stays on. This PC will trust this copy of $1 until the approval is removed.\"\n");
        sb.Append("    echo \"Only do this on a PC you own or have permission to change.\"\n");
        sb.Append("    echo \"\"\n");
        sb.Append("    echo \"A blue screen opens next. These steps are not shown there, so take a photo of them:\"\n");
        sb.Append("    echo \"\"\n");
        sb.Append("    echo \"  1. Press any key within 10 seconds\"\n");
        sb.Append("    echo \"  2. Enroll hash from disk\"\n");
        sb.Append($"    echo \"  3. {StickStore.BootLabel}\"\n");
        sb.Append($"    echo \"  4. {ApproveFolder}/\"\n");
        sb.Append("    echo \"  5. $2\"\n");
        sb.Append("    echo \"  6. Continue, then Yes, then Reboot\"\n");
        sb.Append("    echo \"\"\n");
        sb.Append("    echo \"Then start the stick again and pick Start $1.\"\n");
        sb.Append("    echo \"It may still stop while starting: with Secure Boot on, Linux can refuse drivers that are not signed.\"\n");
        sb.Append("    echo \"\"\n");
        sb.Append("    echo \"Press Esc to open the blue screen, or turn the PC off to cancel.\"\n");
        sb.Append("    sleep --interruptible 3600\n");
        sb.Append("    chainloader ($mb_boot)/EFI/BOOT/mmx64.efi\n");
        sb.Append("}\n");
        sb.Append("function mb_notapproved {\n");
        sb.Append("    set color_normal=white/black\n");
        sb.Append("    echo \"\"\n");
        sb.Append("    echo \"$1 is not approved on this PC yet, and Secure Boot is on.\"\n");
        sb.Append("    echo \"\"\n");
        sb.Append("    echo \"Start the stick again and pick Approve $1 on this PC, or turn Secure Boot off (F12 in the stick's menu).\"\n");
        sb.Append("    echo \"\"\n");
        sb.Append("    echo \"Press Esc to restart the PC.\"\n");
        sb.Append("    sleep --interruptible 3600\n");
        sb.Append("    reboot\n");
        sb.Append("}\n\n");

        // Picked although its line says it can't start this way: explain, then back to the menu
        sb.Append("function mb_wrongmode {\n");
        sb.Append("    set color_normal=white/black\n");
        sb.Append("    if [ \"$mb_gfx\" = \"1\" ]; then background_color black; fi\n");
        sb.Append("    clear\n");
        sb.Append("    echo \"$1\"\n");
        sb.Append("    echo \"\"\n");
        sb.Append("    if [ \"$mb_mode\" = \"legacy\" ]; then\n");
        sb.Append("        echo \"This needs UEFI, but this PC started the stick in legacy (BIOS) mode.\"\n");
        sb.Append("        echo \"\"\n");
        sb.Append("        echo \"To start it: restart, open the PC's boot menu and pick the line for this USB drive that says UEFI.\"\n");
        sb.Append("    else\n");
        sb.Append("        echo \"This is a DOS image. It needs legacy (BIOS) mode, but this PC started the stick in UEFI mode.\"\n");
        sb.Append("        echo \"\"\n");
        sb.Append("        echo \"To start it: turn on Legacy boot (also called CSM) in the PC's firmware settings, turn Secure Boot off,\"\n");
        sb.Append("        echo \"then pick this USB drive in the PC's boot menu, on the line that doesn't say UEFI.\"\n");
        sb.Append("        echo \"Many newer PCs don't have a legacy mode, so it can't start on them.\"\n");
        sb.Append("    fi\n");
        sb.Append("    echo \"\"\n");
        sb.Append("    echo \"Press Esc to go back to the menu.\"\n");
        sb.Append("    sleep --interruptible 3600\n");
        sb.Append("}\n\n");

        var def = m.Entries.FirstOrDefault(e => e.Id == m.DefaultEntryId) ?? m.Entries.FirstOrDefault();
        if (def != null) sb.Append($"set default=\"{DefaultPath(m, def)}\"\n");
        if (m.TimeoutSeconds is int t && t >= 0)
        {
            sb.Append($"set timeout={t}\n");
            sb.Append("set timeout_style=menu\n");
        }
        else
        {
            sb.Append("set timeout=-1\n");   // wait until something is picked
        }
        // Folders are menus of their own: they need the look and these settings passed on
        foreach (var v in new[] { "mb_gfx", "mb_theme", "mb_look", "mb_boot", "mb_mode", "mb_sb" }) sb.Append($"export {v}\n");
        sb.Append('\n');
        // The default can't start on this PC as it was started: don't count down to a warning
        if (def != null && Warnings(def).ToList() is { Count: > 0 } warn)
        {
            foreach (var (test, _) in warn) sb.Append($"if {test}; then set timeout=-1; fi\n");
            sb.Append('\n');
        }

        AppendCheck(sb, m);

        var folders = Folders(m);
        var done = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int topRows = 0;
        foreach (var e in m.Entries)
        {
            if (string.IsNullOrWhiteSpace(e.Folder))
            {
                foreach (var line in LinesFor(e)) { AppendLine(sb, line, "", m); topRows++; }
                continue;
            }
            var f = folders.First(x => x.Entries.Contains(e));
            if (!done.Add(f.Name)) continue;
            sb.Append($"submenu \"  {Escape(f.Name)}\" --id {f.Id} {{\n");
            sb.Append("    if [ \"$mb_gfx\" = \"1\" ]; then set theme=$mb_look; fi\n");
            int rows = 0;
            foreach (var fe in f.Entries)
                foreach (var line in LinesFor(fe)) { AppendLine(sb, line, "    ", m); rows++; }
            AppendShortcuts(sb, rows, "    ", m);
            sb.Append("}\n");
            topRows++;
        }
        sb.Append('\n');
        AppendShortcuts(sb, topRows, "", m);
        return sb.ToString();
    }

    /// <summary>
    /// The only way of starting the PC an entry works with: "legacy" for DOS disk images, "uefi" for ISOs started
    /// by their own UEFI boot file, null when both work (Linux whose kernel the stick's menu starts itself).
    /// </summary>
    public static string? OnlyMode(StickEntry e) =>
        e.LegacyImage ? "legacy" : e.WholeImage || e.Casper != null ? null : "uefi";

    /// <summary>When an entry can't start (a GRUB test), and what its menu line says then.</summary>
    static IEnumerable<(string Test, string Text)> Warnings(StickEntry e)
    {
        if (e.SecureBoot == SecureBootStatus.NeedsOff && !e.LegacyImage) yield return ("[ \"$mb_sb\" = \"y\" ]", CanApprove(e) ? "approve once" : "no Secure Boot");
        if (OnlyMode(e) == "uefi") yield return ("[ \"$mb_mode\" = \"legacy\" ]", "UEFI only");
        if (OnlyMode(e) == "legacy") yield return ("[ \"$mb_mode\" = \"uefi\" ]", "legacy BIOS only");
    }

    static void AppendLine(StringBuilder sb, Line line, string ind, StickManifest m)
    {
        // The line itself says when it can't start on this PC as it was started
        string title = Escape(line.Title);
        var warnings = Warnings(line.Entry).ToList();
        if (warnings.Count > 0)
        {
            sb.Append($"{ind}set mb_title=\"{title}\"\n");
            foreach (var (test, text) in warnings)
            {
                // The name is shortened, never the warning (an 800 x 600 screen shows about 55 letters)
                int room = 48 - text.Length;
                string cut = line.Title.Length > room ? line.Title[..(room - 3)].TrimEnd() + "..." : line.Title;
                sb.Append($"{ind}if {test}; then set mb_title=\"{Escape(cut)}  ({text})\"; fi\n");
            }
            title = "$mb_title";
        }
        if (CanApprove(line.Entry))
        {
            // Secure Boot on: a small menu to start it (once approved) or approve it. Off: it just starts
            string name = Escape(line.Title);
            sb.Append($"{ind}if [ \"$mb_sb\" = \"y\" ]; then\n");
            sb.Append($"{ind}submenu \"  {title}\" --id {line.Id} {{\n");
            sb.Append($"{ind}    if [ \"$mb_gfx\" = \"1\" ]; then set theme=$mb_look; fi\n");
            sb.Append($"{ind}    menuentry \"  Start {name}\" --id {line.Id}-start {{\n");
            sb.Append($"{ind}        mb_clear\n");
            sb.Append($"{ind}        search --no-floppy --fs-uuid --set=root {line.Entry.FsUuid}\n");
            sb.Append($"{ind}        if linux {SafeArg(line.Entry.MenuKernel)}; then configfile {MenuPath(line.Entry)}; else mb_notapproved \"{name}\"; fi\n");
            sb.Append($"{ind}    }}\n");
            sb.Append($"{ind}    menuentry \"  Approve {name} on this PC\" --id {line.Id}-approve {{\n");
            sb.Append($"{ind}        mb_approve \"{name}\" \"{line.Entry.ApproveFile}\"\n");
            sb.Append($"{ind}    }}\n");
            AppendShortcuts(sb, 2, ind + "    ", m);
            sb.Append($"{ind}}}\n");
            sb.Append($"{ind}else\n");
            AppendEntry(sb, line, ind, title);
            sb.Append($"{ind}fi\n");
            return;
        }
        AppendEntry(sb, line, ind, title);
    }

    static void AppendEntry(StringBuilder sb, Line line, string ind, string title)
    {
        sb.Append($"{ind}menuentry \"  {title}\" --id {line.Id} {{\n");
        if (OnlyMode(line.Entry) is string mode)
            sb.Append($"{ind}    if [ \"$mb_mode\" != \"{mode}\" ]; then mb_wrongmode \"{Escape(line.Title)}\"; else\n");
        sb.Append($"{ind}    mb_clear\n");
        if (line.Entry.LegacyImage)
        {
            // A DOS disk image: memdisk (from the stick's boot partition) loads it into memory and starts it as a drive
            sb.Append($"{ind}    search --no-floppy --file --set=root {MarkerPath(line.Entry.Id)}\n");
            sb.Append($"{ind}    set gfxpayload=text\n");
            sb.Append($"{ind}    if linux16 ($mb_boot)/EFI/BOOT/memdisk {(line.Entry.LegacyFloppy ? "floppy" : "harddisk")}; then initrd16 /{DiskImage.LegacyFile}; else mb_refused; fi\n");
            sb.Append($"{ind}    fi\n");
            sb.Append($"{ind}}}\n");
            return;
        }
        if (line.Entry.WholeImage)
        {
            // The whole ISO is on its own partition, unchanged: open its own menu from there (Esc comes back here)
            sb.Append($"{ind}    search --no-floppy --fs-uuid --set=root {line.Entry.FsUuid}\n");
            // With Secure Boot on, its kernel is tried first, so a refusal gets the plain message
            // instead of the ISO's menu failing with GRUB's error
            if (SafeArg(line.Entry.MenuKernel) is string kern && kern != "-")
                sb.Append($"{ind}    if [ \"$shim_lock\" = \"y\" ]; then if linux {kern}; then true; else mb_refused; fi; fi\n");
            sb.Append($"{ind}    configfile {MenuPath(line.Entry)}\n");
            sb.Append($"{ind}}}\n");
            return;
        }
        sb.Append($"{ind}    search --no-floppy --file --set=root {MarkerPath(line.Entry.Id)}\n");
        if (line.Kernel is CasperBoot k)
        {
            // Ubuntu's own signed kernel, started straight from here (Secure Boot checks it via shim)
            sb.Append($"{ind}    set gfxpayload=keep\n");
            sb.Append($"{ind}    if linux {k.Kernel} {line.Args}; then initrd {k.Initrd}; else mb_refused; fi\n");
        }
        else
        {
            sb.Append($"{ind}    set mb_loader=/{StandardLoader}\n");
            sb.Append($"{ind}    if [ -f /{HiddenLoader} ]; then set mb_loader=/{HiddenLoader}; fi\n");
            sb.Append($"{ind}    if chainloader $mb_loader; then true; else mb_refused; fi\n");
            sb.Append($"{ind}    fi\n");
        }
        sb.Append($"{ind}}}\n");
    }

    // Blank rows to fill GRUB's minimum list, then the F9-F12 shortcuts below the visible list
    static void AppendShortcuts(StringBuilder sb, int rows, string ind, StickManifest m)
    {
        for (int i = rows; i < MinRows; i++)
            sb.Append($"{ind}menuentry \" \" --id mb-blank{i} {{\n{ind}    true\n{ind}}}\n");
        AppendCheckMenu(sb, m, ind);
        sb.Append($"{ind}menuentry \"  Reboot (F10)\" --hotkey=f10 --id {RebootId} {{\n{ind}    reboot\n{ind}}}\n");
        sb.Append($"{ind}menuentry \"  Shut down (F11)\" --hotkey=f11 --id {ShutdownId} {{\n{ind}    halt\n{ind}}}\n");
        sb.Append($"{ind}if [ \"$mb_mode\" = \"uefi\" ]; then if fwsetup --is-supported; then\n");
        sb.Append($"{ind}    menuentry \"  UEFI firmware settings (F12)\" --hotkey=f12 --id {FirmwareId} {{\n{ind}        fwsetup\n{ind}    }}\n");
        sb.Append($"{ind}fi; fi\n");
    }

    /// <summary>Every menu line as a check: (title, entry id, "chain" or "linux", kernel path).</summary>
    static IEnumerable<(string Title, string Id, string Kind, string Kernel)> Checks(StickManifest m) =>
        m.Entries.SelectMany(LinesFor).Select(l => l.Entry.WholeImage
            ? (l.Title, l.Entry.Id, "iso", SafeArg(l.Entry.FsUuid) + " " + SafeArg(l.Entry.MenuKernel))
            : (l.Title, l.Entry.Id, l.Entry.LegacyImage ? "dos" : l.Kernel != null ? "linux" : "chain", l.Kernel?.Kernel ?? ""));

    static string SafeArg(string s) => System.Text.RegularExpressions.Regex.IsMatch(s, @"^[A-Za-z0-9_./-]+$") ? s : "-";

    // F9: a menu of its own with "Check everything" and one line per ISO line
    static void AppendCheckMenu(StringBuilder sb, StickManifest m, string ind)
    {
        sb.Append($"{ind}submenu \"  Check this PC (F9)\" --hotkey=f9 --id {CheckId} {{\n");
        sb.Append($"{ind}    if [ \"$mb_gfx\" = \"1\" ]; then set theme=$mb_look; fi\n");
        sb.Append($"{ind}    menuentry \"  Check everything on the stick\" --id mb-check-all {{\n");
        sb.Append($"{ind}        mb_check_start\n");
        foreach (var c in Checks(m)) sb.Append($"{ind}        mb_try \"{Escape(c.Title)}\" {c.Id} {c.Kind} {c.Kernel}\n");
        sb.Append($"{ind}        mb_check_end\n");
        sb.Append($"{ind}    }}\n");
        int n = 0;
        foreach (var c in Checks(m))
        {
            sb.Append($"{ind}    menuentry \"  Check only: {Escape(c.Title)}\" --id mb-check-{++n} {{\n");
            sb.Append($"{ind}        mb_check_start\n");
            sb.Append($"{ind}        mb_try \"{Escape(c.Title)}\" {c.Id} {c.Kind} {c.Kernel}\n");
            sb.Append($"{ind}        mb_check_end\n");
            sb.Append($"{ind}    }}\n");
        }
        sb.Append($"{ind}}}\n");
    }

    /// <summary>
    /// "Check this PC" (F9): loads (without starting) each ISO's boot file or kernel the way its menu
    /// line would, so this PC's Secure Boot settings decide, and shows OK / REFUSED with the PC's reason.
    /// GRUB can't unload a file, and after one is refused it can't load others reliably, so checking stops
    /// at the first refused one and the PC restarts afterwards (also so nothing loaded here is started).
    /// </summary>
    static void AppendCheck(StringBuilder sb, StickManifest m)
    {
        sb.Append("function mb_check_start {\n");
        sb.Append("    set mb_refused=0\n");
        sb.Append("    set mb_wrong=0\n");
        sb.Append("    set color_normal=white/black\n");
        sb.Append("    if [ \"$mb_gfx\" = \"1\" ]; then background_color black; fi\n");
        sb.Append("    clear\n");
        sb.Append("    echo \"Check this PC: can the ISOs on this stick start here?\"\n");
        sb.Append("    echo \"\"\n");
        sb.Append("    if [ \"$mb_mode\" = \"legacy\" ]; then\n");
        sb.Append("        echo \"This PC started the stick in legacy (BIOS) mode. Nothing is started.\"\n");
        sb.Append("    elif [ \"$shim_lock\" = \"y\" ]; then\n");
        sb.Append("        echo \"Secure Boot is ON. Each signed boot file is checked against this PC's Secure Boot keys\"\n");
        sb.Append("        echo \"and its list of blocked files. Nothing is started.\"\n");
        sb.Append("    else\n");
        sb.Append("        echo \"Secure Boot is OFF (or not enforced) on this PC, so it doesn't block anything.\"\n");
        sb.Append("    fi\n");
        sb.Append("    echo \"\"\n");
        sb.Append("}\n");
        sb.Append("function mb_try {\n");
        sb.Append("    if [ \"$mb_refused\" = \"1\" ]; then echo \"  not checked $1\"; return; fi\n");
        sb.Append("    if [ \"$3\" = \"chain\" -a \"$mb_mode\" = \"legacy\" ]; then echo \"  UEFI ONLY   $1\"; set mb_wrong=1; return; fi\n");
        sb.Append("    if [ \"$3\" = \"dos\" -a \"$mb_mode\" = \"uefi\" ]; then echo \"  LEGACY ONLY $1\"; set mb_wrong=1; return; fi\n");
        // A whole-ISO partition is found by its filesystem id, and its menu's first kernel is checked
        sb.Append("    if [ \"$3\" = \"iso\" ]; then\n");
        sb.Append("        if search --no-floppy --fs-uuid --set=root $4; then\n");
        sb.Append("            if [ \"$5\" = \"-\" ]; then echo \"  FOUND       $1 (its kernel isn't known, so it can't be checked)\"\n");
        sb.Append("            elif linux $5; then echo \"  OK          $1\"; else echo \"  REFUSED     $1\"; set mb_refused=1; fi\n");
        sb.Append("        else\n");
        sb.Append("            echo \"  NOT FOUND   $1 (its partition is missing from the stick)\"\n");
        sb.Append("        fi\n");
        sb.Append("        return\n");
        sb.Append("    fi\n");
        sb.Append("    if search --no-floppy --file --set=root /.mbusb/$2; then\n");
        sb.Append("        if [ \"$3\" = \"linux\" ]; then\n");
        sb.Append("            if linux $4; then echo \"  OK          $1\"; else echo \"  REFUSED     $1\"; set mb_refused=1; fi\n");
        sb.Append("        elif [ \"$3\" = \"dos\" ]; then\n");
        sb.Append("            echo \"  OK          $1\"\n");
        sb.Append("        else\n");
        sb.Append("            set mb_loader=/" + StandardLoader + "\n");
        sb.Append("            if [ -f /" + HiddenLoader + " ]; then set mb_loader=/" + HiddenLoader + "; fi\n");
        sb.Append("            if chainloader $mb_loader; then echo \"  OK          $1\"; else echo \"  REFUSED     $1\"; set mb_refused=1; fi\n");
        sb.Append("        fi\n");
        sb.Append("    else\n");
        sb.Append("        echo \"  NOT FOUND   $1 (its partition is missing from the stick)\"\n");
        sb.Append("    fi\n");
        sb.Append("}\n");
        sb.Append("function mb_check_end {\n");
        sb.Append("    echo \"\"\n");
        sb.Append("    if [ \"$mb_wrong\" = \"1\" ]; then\n");
        sb.Append("        echo \"UEFI ONLY / LEGACY ONLY: needs the PC started the other way (its firmware settings and boot menu decide).\"\n");
        sb.Append("    fi\n");
        sb.Append("    if [ \"$mb_refused\" = \"1\" ]; then\n");
        sb.Append("        echo \"REFUSED: this PC's Secure Boot won't start it; the 'error:' line above is the PC's reason.\"\n");
        sb.Append("        echo \"Update that ISO (or this PC's firmware), or turn Secure Boot off for this install.\"\n");
        sb.Append("        echo \"Checking stops at a refused file (GRUB can't check more after one); use Check only:\"\n");
        sb.Append("        echo \"to check the others one at a time.\"\n");
        sb.Append("    else\n");
        sb.Append("        if [ \"$mb_wrong\" = \"0\" ]; then echo \"Everything checked can start on this PC.\"; fi\n");
        sb.Append("    fi\n");
        sb.Append("    echo \"\"\n");
        sb.Append("    echo \"Press Esc to restart the PC. (It restarts after a check, so nothing loaded here is started.)\"\n");
        sb.Append("    sleep --interruptible 3600\n");
        sb.Append("    reboot\n");
        sb.Append("}\n\n");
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
