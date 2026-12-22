using System.Net.Http;
using System.Text.RegularExpressions;

namespace MultiBootUSB.Core;

/// <summary>What an ISO is, worked out from its official file name.</summary>
public record DistroInfo(string Distro, string Flavour, string Version, string Edition, string FileName)
{
    /// <summary>"24.04.1" as a comparable version (missing parts count as 0).</summary>
    public Version Comparable => ParseVersion(Version);

    public static Version ParseVersion(string v)
    {
        var parts = v.Split('.').Select(p => int.TryParse(p, out int n) ? n : 0).ToList();
        while (parts.Count < 3) parts.Add(0);
        return new Version(parts[0], parts[1], parts[2]);
    }
}

/// <summary>A newer release than the one on the stick, and where to get it.</summary>
public record NewerIso(string EntryId, string MenuName, string CurrentVersion, string NewVersion, string FileName, string DownloadUrl, string PageUrl);

/// <summary>
/// An ISO offered under Download ISO. ZipSha256 is set when it comes inside a .zip with a published checksum
/// (Memtest86+); the others are checked against their published SHA-256 when they're added.
/// </summary>
public record IsoDownload(string Name, string Version, string FileName, string DownloadUrl, string PageUrl, string ZipSha256 = "", string ZipSource = "");

/// <summary>
/// Looks things up on the distributions' official download sites (HTTPS only): published SHA-256
/// checksums for ISOs that don't have a checksum file next to them, and newer releases of ISOs on
/// a stick. Everything here fails quietly (returns null/empty) when offline.
/// </summary>
public static class OnlineService
{
    static readonly HttpClient Http = MakeClient();

    static HttpClient MakeClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd($"BootHop/{Applier.ToolVersion}");
        return c;
    }

    static readonly string[] UbuntuFlavours =
        { "ubuntu", "kubuntu", "xubuntu", "lubuntu", "ubuntu-mate", "ubuntu-budgie", "ubuntustudio", "ubuntu-unity", "edubuntu", "ubuntukylin", "ubuntucinnamon" };

    /// <summary>Recognises the official file names of Ubuntu (and flavours), Linux Mint, Fedora and Debian.</summary>
    public static DistroInfo? Identify(string fileName)
    {
        string f = Path.GetFileName(fileName);
        var m = Regex.Match(f, @"^(?<fl>[a-z-]+?)-(?<v>\d+\.\d+(?:\.\d+)?)-(?<ed>desktop|live-server|desktop-legacy)-amd64\.iso$", RegexOptions.IgnoreCase);
        if (m.Success && UbuntuFlavours.Contains(m.Groups["fl"].Value.ToLowerInvariant()))
            return new DistroInfo("ubuntu", m.Groups["fl"].Value.ToLowerInvariant(), m.Groups["v"].Value, m.Groups["ed"].Value.ToLowerInvariant(), f);
        m = Regex.Match(f, @"^linuxmint-(?<v>\d+(?:\.\d+)?)-(?<ed>cinnamon|mate|xfce)-64bit\.iso$", RegexOptions.IgnoreCase);
        if (m.Success) return new DistroInfo("mint", "linuxmint", m.Groups["v"].Value, m.Groups["ed"].Value.ToLowerInvariant(), f);
        // Fedora 41+: Fedora-Workstation-Live-41-1.4.x86_64.iso; older: Fedora-Workstation-Live-x86_64-40-1.14.iso
        m = Regex.Match(f, @"^Fedora-(?<ed>[A-Za-z]+)-Live-(?:x86_64-)?(?<v>\d+)-(?<r>\d+\.\d+)(?:\.x86_64)?\.iso$");
        if (m.Success) return new DistroInfo("fedora", "fedora", m.Groups["v"].Value, m.Groups["ed"].Value, f);
        m = Regex.Match(f, @"^debian-(?<live>live-)?(?<v>\d+\.\d+\.\d+)-amd64-(?<ed>[A-Za-z0-9-]+)\.iso$");
        if (m.Success) return new DistroInfo("debian", m.Groups["live"].Success ? "debian-live" : "debian", m.Groups["v"].Value, m.Groups["ed"].Value, f);
        return null;
    }

    /// <summary>Where each distribution publishes the checksums for this release (tried in order).</summary>
    public static List<string> ChecksumUrls(DistroInfo d) => d.Distro switch
    {
        "ubuntu" when d.Flavour == "ubuntu" => new()
        {
            $"https://releases.ubuntu.com/{d.Version}/SHA256SUMS",
            $"https://old-releases.ubuntu.com/releases/{d.Version}/SHA256SUMS",
        },
        "ubuntu" => new()
        {
            $"https://cdimage.ubuntu.com/{d.Flavour}/releases/{d.Version}/release/SHA256SUMS",
            $"https://cdimage.ubuntu.com/{d.Flavour}/releases/{Series(d.Version)}/release/SHA256SUMS",
        },
        "mint" => new() { $"https://mirrors.kernel.org/linuxmint/stable/{d.Version}/sha256sum.txt" },
        "debian" when d.Flavour == "debian-live" => new()
        {
            "https://cdimage.debian.org/debian-cd/current-live/amd64/iso-hybrid/SHA256SUMS",
            $"https://cdimage.debian.org/cdimage/archive/{d.Version}-live/amd64/iso-hybrid/SHA256SUMS",
        },
        "debian" => new()
        {
            "https://cdimage.debian.org/debian-cd/current/amd64/iso-cd/SHA256SUMS",
            "https://cdimage.debian.org/debian-cd/current/amd64/iso-dvd/SHA256SUMS",
            $"https://cdimage.debian.org/cdimage/archive/{d.Version}/amd64/iso-cd/SHA256SUMS",
            $"https://cdimage.debian.org/cdimage/archive/{d.Version}/amd64/iso-dvd/SHA256SUMS",
        },
        _ => new(),
    };

    static string Series(string version) => string.Join('.', version.Split('.').Take(2));

    static async Task<string?> GetText(string url, CancellationToken ct)
    {
        try
        {
            using var r = await Http.GetAsync(url, ct);
            if (!r.IsSuccessStatusCode || r.RequestMessage?.RequestUri?.Scheme != "https") return null;
            return await r.Content.ReadAsStringAsync(ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException) { return null; }
    }

    /// <summary>The published SHA-256 for this ISO file name, and the page it came from. Null if not found or offline.</summary>
    public static async Task<(string Hash, string Source)?> LookupChecksum(string fileName, CancellationToken ct = default)
    {
        var d = Identify(fileName);
        if (d == null) return null;
        var urls = ChecksumUrls(d);
        if (d.Distro == "fedora") urls = await FedoraChecksumUrls(d, ct);
        foreach (var url in urls)
        {
            string? text = await GetText(url, ct);
            if (text == null) continue;
            string? hash = HashService.Parse(text, d.FileName, allowHashOnly: false);
            if (hash != null) return (hash, url);
        }
        return null;
    }

    static string FedoraIsoDir(string version, string edition) =>
        $"https://dl.fedoraproject.org/pub/fedora/linux/releases/{version}/{edition}/x86_64/iso/";

    static async Task<List<string>> FedoraChecksumUrls(DistroInfo d, CancellationToken ct)
    {
        string dir = FedoraIsoDir(d.Version, d.Edition);
        string? list = await GetText(dir, ct);
        return list == null ? new() : Links(list).Where(l => l.EndsWith("CHECKSUM", StringComparison.Ordinal)).Select(l => dir + l).ToList();
    }

    /// <summary>The file and folder names linked from a download site's folder listing.</summary>
    public static List<string> Links(string html) =>
        Regex.Matches(html, "href=\"([^\"?#]+)\"", RegexOptions.IgnoreCase)
            .Select(m => Uri.UnescapeDataString(m.Groups[1].Value))
            .Where(l => !l.StartsWith('/') && !l.StartsWith("..") && !l.Contains("://"))
            .Distinct().ToList();

    /// <summary>A newer release of the same kind (same Ubuntu series, newest Mint/Fedora/Debian), or null.</summary>
    public static async Task<NewerIso?> FindNewer(string entryId, string menuName, string isoFileName, CancellationToken ct = default)
    {
        var d = Identify(isoFileName);
        if (d == null || await Latest(d, ct) is not { } b || DistroInfo.ParseVersion(b.Version) <= d.Comparable) return null;
        return new NewerIso(entryId, menuName, d.Version, b.Version, b.File, b.Dir + b.File, b.Dir);
    }

    /// <summary>The names under Download ISO, in order.</summary>
    public static readonly IReadOnlyList<string> CatalogNames = new[]
    {
        "Ubuntu Desktop", "Ubuntu Server", "Linux Mint Cinnamon", "Linux Mint Xfce", "Debian Live (GNOME)", "Debian Installer", "Fedora Workstation", "Memtest86+",
    };

    /// <summary>The current release of each ISO under Download ISO; ones that can't be looked up are left out.</summary>
    public static async Task<List<IsoDownload>> Catalog(CancellationToken ct = default)
    {
        var ubuntu = NewestUbuntuLts(ct);
        async Task<IsoDownload?> Find(string name)
        {
            try
            {
                if (name == "Memtest86+") return await Memtest(name, ct);
                DistroInfo? d = name switch
                {
                    "Ubuntu Desktop" => await ubuntu is string s ? new("ubuntu", "ubuntu", s, "desktop", "") : null,
                    "Ubuntu Server" => await ubuntu is string s ? new("ubuntu", "ubuntu", s, "live-server", "") : null,
                    "Linux Mint Cinnamon" => new("mint", "linuxmint", "0", "cinnamon", ""),
                    "Linux Mint Xfce" => new("mint", "linuxmint", "0", "xfce", ""),
                    "Debian Live (GNOME)" => new("debian", "debian-live", "0", "gnome", ""),
                    "Debian Installer" => new("debian", "debian", "0", "netinst", ""),
                    "Fedora Workstation" => new("fedora", "fedora", "0", "Workstation", ""),
                    _ => null,
                };
                return d != null && await Latest(d, ct) is { } b ? new IsoDownload(name, b.Version, b.File, b.Dir + b.File, b.Dir) : null;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException) { return null; }
        }
        var found = await Task.WhenAll(CatalogNames.Select(Find));
        return found.Where(x => x != null).Select(x => x!).ToList();
    }

    /// <summary>"26.04": the newest long-term Ubuntu (April of even years) with a release folder.</summary>
    static async Task<string?> NewestUbuntuLts(CancellationToken ct)
    {
        string? list = await GetText("https://releases.ubuntu.com/", ct);
        return list == null ? null : NewestLts(Links(list));
    }

    public static string? NewestLts(IEnumerable<string> folders) =>
        folders.Select(l => Regex.Match(l, @"^(\d\d)\.04/$")).Where(m => m.Success && int.Parse(m.Groups[1].Value) % 2 == 0)
            .OrderByDescending(m => int.Parse(m.Groups[1].Value)).Select(m => m.Groups[1].Value + ".04").FirstOrDefault();

    const string MemtestPage = "https://www.memtest.org/";

    static async Task<IsoDownload?> Memtest(string name, CancellationToken ct)
    {
        string? html = await GetText(MemtestPage, ct);
        if (html == null || MemtestZip(html) is not { } z) return null;
        string dir = $"{MemtestPage}download/v{z.Version}/";
        string? sums = await GetText(dir + "sha256sum.txt", ct);
        string? hash = sums == null ? null : HashService.Parse(sums, z.File, allowHashOnly: false);
        if (hash == null) return null;   // never offered unchecked
        return new IsoDownload(name, z.Version, z.File[..^4], dir + z.File, MemtestPage, hash, dir + "sha256sum.txt");
    }

    /// <summary>The newest 64-bit ISO zip linked from Memtest86+'s page.</summary>
    public static (string Version, string File)? MemtestZip(string html) =>
        Regex.Matches(html, @"download/v(?<v>\d+\.\d+)/(?<f>mt86plus_\k<v>_x86_64\.iso\.zip)")
            .Select(m => ((string Version, string File)?)(m.Groups["v"].Value, m.Groups["f"].Value))
            .OrderByDescending(x => DistroInfo.ParseVersion(x!.Value.Version)).FirstOrDefault();

    /// <summary>
    /// Downloads an ISO from the list into the folder (nothing if it's already there) and returns its path. One that
    /// comes in a .zip has the .zip's checksum checked, then the ISO is taken out of it.
    /// </summary>
    public static async Task<string> Fetch(IsoDownload d, string folder, Action<long, long>? progress, CancellationToken ct)
    {
        string dest = Path.Combine(folder, d.FileName);
        if (d.ZipSha256.Length == 0)
        {
            if (!File.Exists(dest)) await Download(d.DownloadUrl, dest, progress, ct);
            return dest;
        }
        string zip = dest + ".zip";
        try
        {
            await Download(d.DownloadUrl, zip, progress, ct);
            await using (var fs = File.OpenRead(zip))
            {
                string got = Convert.ToHexString(await System.Security.Cryptography.SHA256.HashDataAsync(fs, ct));
                if (!got.Equals(d.ZipSha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException($"{Path.GetFileName(zip)} doesn't match its published SHA-256, so it wasn't used. Try again later.");
            }
            using var z = System.IO.Compression.ZipFile.OpenRead(zip);
            var iso = z.Entries.FirstOrDefault(e => e.Name.EndsWith(".iso", StringComparison.OrdinalIgnoreCase))
                      ?? throw new InvalidOperationException($"{Path.GetFileName(zip)} has no ISO in it.");
            System.IO.Compression.ZipFileExtensions.ExtractToFile(iso, dest, overwrite: true);
            return dest;
        }
        finally { try { File.Delete(zip); } catch { /* left in the folder */ } }
    }

    /// <summary>The newest file of this kind (same Ubuntu series; newest Mint, Fedora or Debian), or null.</summary>
    static async Task<(string File, string Dir, string Version)?> Latest(DistroInfo d, CancellationToken ct)
    {
        (string File, string Dir, string Version)? best = null;
        switch (d.Distro)
        {
            case "ubuntu":
            {
                string dir = d.Flavour == "ubuntu"
                    ? $"https://releases.ubuntu.com/{Series(d.Version)}/"
                    : $"https://cdimage.ubuntu.com/{d.Flavour}/releases/{Series(d.Version)}/release/";
                string? list = await GetText(dir, ct);
                if (list == null) return null;
                var rx = new Regex($@"^{Regex.Escape(d.Flavour)}-(?<v>{Regex.Escape(Series(d.Version))}(?:\.\d+)?)-{Regex.Escape(d.Edition)}-amd64\.iso$", RegexOptions.IgnoreCase);
                best = Links(list).Select(l => (l, rx.Match(l))).Where(x => x.Item2.Success)
                    .Select(x => (x.l, dir, x.Item2.Groups["v"].Value)).OrderByDescending(x => DistroInfo.ParseVersion(x.Value)).FirstOrDefault();
                break;
            }
            case "mint":
            {
                const string root = "https://mirrors.kernel.org/linuxmint/stable/";
                string? list = await GetText(root, ct);
                if (list == null) return null;
                var v = Links(list).Select(l => l.TrimEnd('/')).Where(l => Regex.IsMatch(l, @"^\d+(\.\d+)?$"))
                    .OrderByDescending(DistroInfo.ParseVersion).FirstOrDefault();
                if (v != null) best = ($"linuxmint-{v}-{d.Edition}-64bit.iso", root + v + "/", v);
                break;
            }
            case "fedora":
            {
                const string root = "https://dl.fedoraproject.org/pub/fedora/linux/releases/";
                string? list = await GetText(root, ct);
                if (list == null) return null;
                var v = Links(list).Select(l => l.TrimEnd('/')).Where(l => Regex.IsMatch(l, @"^\d+$")).OrderByDescending(int.Parse).FirstOrDefault();
                if (v == null) return null;
                string dir = FedoraIsoDir(v, d.Edition);
                string? files = await GetText(dir, ct);
                var iso = files == null ? null : Links(files).FirstOrDefault(l => l.EndsWith(".iso", StringComparison.Ordinal) && l.Contains("-Live-", StringComparison.Ordinal));
                if (iso != null) best = (iso, dir, v);
                break;
            }
            case "debian":
            {
                string dir = d.Flavour == "debian-live"
                    ? "https://cdimage.debian.org/debian-cd/current-live/amd64/iso-hybrid/"
                    : d.Edition.StartsWith("DVD", StringComparison.OrdinalIgnoreCase)
                        ? "https://cdimage.debian.org/debian-cd/current/amd64/iso-dvd/"
                        : "https://cdimage.debian.org/debian-cd/current/amd64/iso-cd/";
                string? list = await GetText(dir, ct);
                if (list == null) return null;
                var rx = new Regex($@"^debian-{(d.Flavour == "debian-live" ? "live-" : "")}(?<v>\d+\.\d+\.\d+)-amd64-{Regex.Escape(d.Edition)}\.iso$");
                best = Links(list).Select(l => (l, rx.Match(l))).Where(x => x.Item2.Success)
                    .Select(x => (x.l, dir, x.Item2.Groups["v"].Value)).OrderByDescending(x => DistroInfo.ParseVersion(x.Value)).FirstOrDefault();
                break;
            }
        }
        return best is { File: not null } ? best : null;
    }

    /// <summary>Downloads a file (to name.part, renamed when complete). Progress: bytes so far, total (or -1).</summary>
    public static async Task Download(string url, string destination, Action<long, long>? progress, CancellationToken ct)
    {
        if (!url.StartsWith("https://", StringComparison.Ordinal)) throw new InvalidOperationException("Only HTTPS downloads are used.");
        string part = destination + ".part";
        using var client = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"BootHop/{Applier.ToolVersion}");
        using var r = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        r.EnsureSuccessStatusCode();
        long total = r.Content.Headers.ContentLength ?? -1;
        await using (var input = await r.Content.ReadAsStreamAsync(ct))
        await using (var output = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20, FileOptions.Asynchronous))
        {
            var buf = new byte[1 << 20];
            long done = 0;
            int n;
            while ((n = await input.ReadAsync(buf, ct)) > 0)
            {
                await output.WriteAsync(buf.AsMemory(0, n), ct);
                done += n;
                progress?.Invoke(done, total);
            }
            if (total > 0 && done != total) throw new IOException($"The download stopped early ({Format.Size(done)} of {Format.Size(total)}).");
        }
        File.Move(part, destination, overwrite: true);
    }
}
