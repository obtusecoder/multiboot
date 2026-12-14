using System.Text;

namespace MultiBootUSB.Core;

/// <summary>Writes the boot menu (GRUB's grub.cfg) for a stick.</summary>
public static class GrubConfig
{
    public const string RebootId = "mb-reboot";
    public const string ShutdownId = "mb-shutdown";
    public const string FirmwareId = "mb-firmware";

    public static string MenuId(string entryId) => "mb-" + entryId;

    /// <summary>Path of the marker file that identifies an entry's partition.</summary>
    public static string MarkerPath(string entryId) => "/.mbusb/" + entryId;

    public static string Make(StickManifest m)
    {
        var sb = new StringBuilder();
        sb.Append("# Boot menu written by MultiBoot USB Builder. Changes here are replaced\n");
        sb.Append("# the next time the stick is built or edited.\n\n");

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
            sb.Append($"menuentry \"{Escape(e.MenuName)}\" --id {MenuId(e.Id)} {{\n");
            sb.Append($"    search --no-floppy --file --set=root {MarkerPath(e.Id)}\n");
            sb.Append("    chainloader /EFI/BOOT/BOOTX64.EFI\n");
            sb.Append("}\n");
        }

        sb.Append('\n');
        sb.Append($"menuentry \"Reboot\" --id {RebootId} {{\n    reboot\n}}\n");
        sb.Append($"menuentry \"Shut down\" --id {ShutdownId} {{\n    halt\n}}\n");
        sb.Append("if fwsetup --is-supported; then\n");
        sb.Append($"    menuentry \"UEFI firmware settings\" --id {FirmwareId} {{\n        fwsetup\n    }}\n");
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

    /// <summary>Tidies a menu name typed by the user. Empty means "not allowed".</summary>
    public static string CleanName(string? s)
    {
        string n = (s ?? "").Replace("\r", " ").Replace("\n", " ").Replace("\t", " ").Trim();
        while (n.Contains("  ")) n = n.Replace("  ", " ");
        return n.Length > 80 ? n[..80] : n;
    }
}
