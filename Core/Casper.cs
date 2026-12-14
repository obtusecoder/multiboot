using System.Text;
using System.Text.RegularExpressions;

namespace MultiBootUSB.Core;

/// <summary>How an Ubuntu-type ISO (one that uses casper: Ubuntu, its flavours, Mint) starts its live system.</summary>
public record CasperBoot(string Kernel, string Initrd, string Args);

/// <summary>
/// Ubuntu live systems ("casper"). Two things matter for a stick with several partitions:
///
/// - Saved files ("persistence"): started with the word "persistent", casper keeps changes on a
///   partition labelled "writable". The boot menu starts the ISO's own signed kernel directly
///   for that entry, adding "persistent".
/// - When started from a USB partition WITHOUT "nopersistent", casper makes a new "writable"
///   partition in the stick's free space by itself. That would take the space for more ISOs,
///   so "nopersistent" is added to the ISO's own menu, which is the fresh start used to install.
/// </summary>
public static class Casper
{
    public const string PersistLabel = "writable";

    /// <summary>GPT type for Linux filesystems: Windows doesn't give these a drive letter or offer to format them.</summary>
    public const string LinuxGptType = "{0FC63DAF-8483-4772-8E79-3D69D8477DE4}";

    /// <summary>The ISO's main menu file (relative path inside the ISO, using '/').</summary>
    public const string GrubCfg = "boot/grub/grub.cfg";

    static readonly Regex Safe = new(@"^[A-Za-z0-9_./=:,+\- ]*$");

    /// <summary>
    /// Reads the first menu entry of an ISO's grub.cfg: kernel, initrd and kernel arguments.
    /// Null when it isn't a casper ISO or the entry is too unusual to copy safely.
    /// </summary>
    public static CasperBoot? Parse(string grubCfg)
    {
        var lines = grubCfg.Replace("\r", "").Split('\n');
        int start = Array.FindIndex(lines, l => l.TrimStart().StartsWith("menuentry ", StringComparison.Ordinal));
        if (start < 0) return null;
        string? kernel = null, initrd = null, args = null;
        int depth = 0;
        for (int i = start; i < lines.Length; i++)
        {
            string l = lines[i].Trim();
            depth += l.Count(c => c == '{') - l.Count(c => c == '}');
            var parts = l.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2 && (parts[0] == "linux" || parts[0] == "linuxefi") && kernel == null)
            {
                kernel = parts[1];
                args = string.Join(' ', parts.Skip(2));
            }
            else if (parts.Length >= 2 && (parts[0] == "initrd" || parts[0] == "initrdefi") && initrd == null)
                initrd = string.Join(' ', parts.Skip(1));
            if (depth <= 0 && i > start) break;
        }
        if (kernel == null || initrd == null || args == null) return null;
        if (!kernel.StartsWith("/casper/", StringComparison.Ordinal)) return null;
        if (!Safe.IsMatch(kernel) || !Safe.IsMatch(initrd) || !Safe.IsMatch(args)) return null;
        if (initrd.Split(' ').Any(p => !p.StartsWith('/'))) return null;
        return new CasperBoot(kernel, initrd, args);
    }

    /// <summary>The kernel arguments with "persistent" added (before "---", which marks arguments copied to an installed system).</summary>
    public static string PersistentArgs(string args)
    {
        var words = args.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(w => w != "nopersistent" && w != "persistent").ToList();
        int dash = words.IndexOf("---");
        words.Insert(dash < 0 ? words.Count : dash, "persistent");
        return string.Join(' ', words);
    }

    /// <summary>True for the ISO menu files that get "nopersistent".</summary>
    public static bool IsMenuFile(string relativePath)
    {
        string p = relativePath.Replace('\\', '/').TrimStart('/');
        return p.Equals(GrubCfg, StringComparison.OrdinalIgnoreCase)
               || p.Equals("boot/grub/loopback.cfg", StringComparison.OrdinalIgnoreCase);
    }

    static readonly Regex LinuxLine = new(@"^(?<lead>[ \t]*linux(?:efi)?[ \t]+/casper/\S+)(?<rest>[^\r\n]*)(?=\r?\n|\z)", RegexOptions.Multiline);

    /// <summary>
    /// Adds "nopersistent" to every casper kernel line, so the ISO's own menu never makes a
    /// partition on the stick by itself. Null when nothing needed changing.
    /// </summary>
    public static byte[]? AddNoPersistent(byte[] data)
    {
        string text = Encoding.Latin1.GetString(data);
        string result = LinuxLine.Replace(text, m =>
        {
            string rest = m.Groups["rest"].Value;
            if (Regex.IsMatch(rest, @"(^|\s)nopersistent(\s|$)")) return m.Value;
            int dash = Regex.Match(rest, @"(^|\s)---(\s|$)") is { Success: true } d ? d.Index : -1;
            return dash < 0
                ? m.Groups["lead"].Value + rest.TrimEnd() + " nopersistent"
                : m.Groups["lead"].Value + rest[..dash] + " nopersistent" + rest[dash..];
        });
        return result == text ? null : Encoding.Latin1.GetBytes(result);
    }
}
