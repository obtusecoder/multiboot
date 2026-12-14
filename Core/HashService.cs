using System.Text.RegularExpressions;

namespace MultiBootUSB.Core;

/// <summary>
/// Finds the SHA-256 an ISO should have. Looks next to the ISO for:
///   ubuntu.iso.sha256 / ubuntu.sha256 / ubuntu.iso.sha256sum  (just the hash, or "hash  file")
///   SHA256SUMS / SHA256SUMS.txt / sha256sum.txt                (Ubuntu, Debian and others)
///   *CHECKSUM                                                   (Fedora: "SHA256 (file) = hash")
/// Only a line that names this ISO's file is used, except in a file named after the ISO,
/// which may hold just the hash.
/// </summary>
public static class HashService
{
    static readonly Regex HashOnly = new(@"^\s*([0-9a-fA-F]{64})\s*$");
    static readonly Regex GnuLine = new(@"^\s*([0-9a-fA-F]{64})\s+\*?(.+?)\s*$");
    static readonly Regex BsdLine = new(@"^\s*SHA256\s*\((.+?)\)\s*=\s*([0-9a-fA-F]{64})\s*$", RegexOptions.IgnoreCase);

    public static (string Hash, string Source)? FindExpected(string isoPath)
    {
        string dir = Path.GetDirectoryName(isoPath) ?? ".";
        string file = Path.GetFileName(isoPath);
        string stem = Path.GetFileNameWithoutExtension(isoPath);

        var ownFiles = new[] { file + ".sha256", stem + ".sha256", file + ".sha256sum", stem + ".sha256sum", file + ".sha256.txt" };
        foreach (var name in ownFiles)
        {
            string p = Path.Combine(dir, name);
            if (!File.Exists(p)) continue;
            var h = Parse(SafeRead(p), file, allowHashOnly: true);
            if (h != null) return (h, name);
        }

        IEnumerable<string> shared;
        try
        {
            shared = Directory.EnumerateFiles(dir)
                .Where(p =>
                {
                    string n = Path.GetFileName(p);
                    return n.Equals("SHA256SUMS", StringComparison.OrdinalIgnoreCase)
                        || n.Equals("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase)
                        || n.Equals("sha256sum.txt", StringComparison.OrdinalIgnoreCase)
                        || n.EndsWith("CHECKSUM", StringComparison.OrdinalIgnoreCase)
                        || n.EndsWith("CHECKSUM.txt", StringComparison.OrdinalIgnoreCase);
                })
                .ToList();
        }
        catch { return null; }

        foreach (var p in shared)
        {
            if (new FileInfo(p).Length > 1024 * 1024) continue;   // checksum files are small
            var h = Parse(SafeRead(p), file, allowHashOnly: false);
            if (h != null) return (h, Path.GetFileName(p));
        }
        return null;
    }

    /// <summary>Reads the hash for fileName out of checksum-file text. Returns lower-case hex or null.</summary>
    public static string? Parse(string text, string fileName, bool allowHashOnly)
    {
        var lines = text.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Trim().Length > 0).ToList();

        foreach (var line in lines)
        {
            var g = GnuLine.Match(line);
            if (g.Success && SameFile(g.Groups[2].Value, fileName)) return g.Groups[1].Value.ToLowerInvariant();
            var b = BsdLine.Match(line);
            if (b.Success && SameFile(b.Groups[1].Value, fileName)) return b.Groups[2].Value.ToLowerInvariant();
        }

        if (allowHashOnly)
        {
            var hashLines = lines.Where(l => !l.TrimStart().StartsWith('#')).ToList();
            if (hashLines.Count == 1)
            {
                var m = HashOnly.Match(hashLines[0]);
                if (m.Success) return m.Groups[1].Value.ToLowerInvariant();
            }
        }
        return null;
    }

    /// <summary>Cleans up a pasted hash. Returns null if it isn't a SHA-256.</summary>
    public static string? Normalise(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return null;
        string s = Regex.Replace(input, @"\s", "");
        if (s.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)) s = s[7..];
        return Regex.IsMatch(s, "^[0-9a-fA-F]{64}$") ? s.ToLowerInvariant() : null;
    }

    static bool SameFile(string listed, string fileName)
    {
        string n = listed.Trim().TrimStart('*').Replace('\\', '/');
        if (n.StartsWith("./")) n = n[2..];
        n = n.Split('/').Last();
        return n.Equals(fileName, StringComparison.OrdinalIgnoreCase);
    }

    static string SafeRead(string path)
    {
        try { return File.ReadAllText(path); } catch { return ""; }
    }
}
