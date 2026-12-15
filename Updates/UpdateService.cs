using System.Diagnostics;
using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MultiBootUSB.Updates;

/// <summary>A newer version found on GitHub.</summary>
public record UpdateInfo(string Version, string PageUrl, string DownloadUrl, long Size, string? Sha256);

/// <summary>
/// Checks GitHub for a newer release and installs it. Works like TenantHop's updater:
///  - reads update.json attached to the latest release (github.com itself, no API limits),
///    falling back to GitHub's release API;
///  - downloads BootHop.exe, checks its size and SHA-256;
///  - swaps it in place of the running .exe and restarts.
/// Only reads the public release list; nothing about you or your PC is sent.
/// </summary>
public static class UpdateService
{
    // The repo's old name: GitHub redirects it once it's renamed to boothop, so this works before and after the rename.
    public const string Repo = "obtusecoder/multiboot";
    const string NewRepo = "obtusecoder/boothop";
    const string AssetName = "BootHop.exe";
    const string ManifestUrl = $"https://github.com/{Repo}/releases/latest/download/update.json";
    const string LatestApi = $"https://api.github.com/repos/{Repo}/releases/latest";
    public const string ReleasesPage = $"https://github.com/{Repo}/releases/";
    const string DownloadPrefix = $"https://github.com/{Repo}/releases/download/";
    const string NewDownloadPrefix = $"https://github.com/{NewRepo}/releases/download/";

    /// <summary>Only downloads from this app's own releases, under its old or new repo name.</summary>
    static bool OwnDownload(string url) => url.StartsWith(DownloadPrefix) || url.StartsWith(NewDownloadPrefix);
    const long MaxDownload = 500L * 1024 * 1024;

    static readonly HttpClient Http = MakeClient();

    static HttpClient MakeClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        c.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("BootHop", CurrentVersion));
        c.DefaultRequestHeaders.CacheControl = new CacheControlHeaderValue { NoCache = true, NoStore = true };
        return c;
    }

    public static string CurrentVersion =>
        Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.0.0";

    // ---------------------------------------------------------------- versions

    /// <summary>"0.3.0" -> (0, 3, 0, null); a test build "0.3.0-beta.1" -> (0, 3, 0, "beta.1").</summary>
    public static (int, int, int, string?)? ParseVersion(string? v)
    {
        var m = Regex.Match((v ?? "").Trim(), @"^v?(\d+)\.(\d+)\.(\d+)(?:-([0-9A-Za-z.]+))?");
        if (!m.Success) return null;
        return (int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), int.Parse(m.Groups[3].Value),
                m.Groups[4].Success ? m.Groups[4].Value : null);
    }

    /// <summary>True when latest is a higher version than current. Test builds sort before their release.</summary>
    public static bool IsNewer(string? latest, string? current)
    {
        var a = ParseVersion(latest);
        var b = ParseVersion(current);
        if (a == null || b == null) return false;
        var (a1, a2, a3, ap) = a.Value;
        var (b1, b2, b3, bp) = b.Value;
        if (a1 != b1) return a1 > b1;
        if (a2 != b2) return a2 > b2;
        if (a3 != b3) return a3 > b3;
        return ComparePre(ap, bp) > 0;
    }

    static int ComparePre(string? a, string? b)
    {
        if (a == b) return 0;
        if (a == null) return 1;
        if (b == null) return -1;
        var pa = a.Split('.');
        var pb = b.Split('.');
        for (int i = 0; i < Math.Max(pa.Length, pb.Length); i++)
        {
            if (i >= pa.Length) return -1;
            if (i >= pb.Length) return 1;
            bool na = int.TryParse(pa[i], out int ia);
            bool nb = int.TryParse(pb[i], out int ib);
            if (na && nb) { if (ia != ib) return ia > ib ? 1 : -1; }
            else if (pa[i] != pb[i]) return string.CompareOrdinal(pa[i], pb[i]) > 0 ? 1 : -1;
        }
        return 0;
    }

    // ---------------------------------------------------------------- checking

    /// <summary>Returns the newer version, or null when this is up to date. Throws if GitHub can't be reached.</summary>
    public static async Task<UpdateInfo?> CheckAsync()
    {
        try
        {
            var r = await CheckManifestAsync();
            if (r.usable) return r.info;
        }
        catch { /* fall back to the API */ }
        return await CheckApiAsync();
    }

    static async Task<(bool usable, UpdateInfo? info)> CheckManifestAsync()
    {
        using var res = await Http.GetAsync(ManifestUrl);
        if (!res.IsSuccessStatusCode) return (false, null);
        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
        var root = doc.RootElement;
        string version = root.GetProperty("version").GetString()?.TrimStart('v') ?? "";
        if (ParseVersion(version) == null) return (false, null);
        if (!IsNewer(version, CurrentVersion)) return (true, null);

        foreach (var f in root.GetProperty("files").EnumerateArray())
        {
            if (f.GetProperty("name").GetString() != AssetName) continue;
            string sha = f.GetProperty("sha256").GetString() ?? "";
            long size = f.GetProperty("size").GetInt64();
            if (!Regex.IsMatch(sha, "^[0-9a-fA-F]{64}$")) return (false, null);
            return (true, new UpdateInfo(version, $"{ReleasesPage}tag/v{version}",
                $"{DownloadPrefix}v{version}/{AssetName}", size, sha.ToLowerInvariant()));
        }
        return (false, null);
    }

    static async Task<UpdateInfo?> CheckApiAsync()
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, LatestApi);
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        using var res = await Http.SendAsync(req);
        if ((int)res.StatusCode == 404) return null;   // no releases yet
        res.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
        var root = doc.RootElement;
        if (root.GetProperty("draft").GetBoolean() || root.GetProperty("prerelease").GetBoolean()) return null;
        string tag = root.GetProperty("tag_name").GetString() ?? "";
        if (!IsNewer(tag, CurrentVersion)) return null;
        string version = tag.TrimStart('v');

        foreach (var a in root.GetProperty("assets").EnumerateArray())
        {
            if (a.GetProperty("name").GetString() != AssetName) continue;
            string url = a.GetProperty("browser_download_url").GetString() ?? "";
            if (!OwnDownload(url)) break;
            string? sha = null;
            if (a.TryGetProperty("digest", out var d) && d.GetString() is string dg &&
                Regex.Match(dg, "^sha256:([0-9a-fA-F]{64})$") is { Success: true } m)
                sha = m.Groups[1].Value.ToLowerInvariant();
            return new UpdateInfo(version, $"{ReleasesPage}tag/{tag}", url, a.GetProperty("size").GetInt64(), sha);
        }
        // A release without the .exe: point at the page instead
        return new UpdateInfo(version, $"{ReleasesPage}tag/{tag}", "", 0, null);
    }

    // ---------------------------------------------------------------- installing

    static string ExePath => Environment.ProcessPath ?? throw new InvalidOperationException("Can't find this program's file.");
    static string OldPath => ExePath + ".old";

    /// <summary>
    /// Downloads the new .exe next to this one, checks it, swaps it in and starts it.
    /// The caller should close the app straight after this returns.
    /// </summary>
    public static async Task InstallAsync(UpdateInfo u, IProgress<int>? progress = null)
    {
        if (string.IsNullOrEmpty(u.DownloadUrl) || !OwnDownload(u.DownloadUrl))
            throw new InvalidOperationException("This release has no BootHop.exe to download.");
        if (u.Size <= 0 || u.Size > MaxDownload)
            throw new InvalidOperationException("The update's size looks wrong, so it wasn't downloaded.");

        string exe = ExePath;
        string part = exe + ".download";
        try
        {
            using (var res = await Http.GetAsync(u.DownloadUrl, HttpCompletionOption.ResponseHeadersRead))
            {
                res.EnsureSuccessStatusCode();
                using var input = await res.Content.ReadAsStreamAsync();
                using var output = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None);
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var buf = new byte[1 << 20];
                long got = 0;
                int last = -1, read;
                while ((read = await input.ReadAsync(buf)) > 0)
                {
                    got += read;
                    if (got > u.Size) throw new InvalidOperationException("The download was bigger than expected.");
                    hash.AppendData(buf, 0, read);
                    await output.WriteAsync(buf.AsMemory(0, read));
                    int pct = (int)(got * 100 / u.Size);
                    if (pct != last) progress?.Report(last = pct);
                }
                if (got != u.Size) throw new InvalidOperationException("The download was incomplete.");
                string sha = Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
                if (u.Sha256 != null && sha != u.Sha256)
                    throw new InvalidOperationException("The download didn't match its published SHA-256, so it wasn't installed.");
            }
        }
        catch (UnauthorizedAccessException)
        {
            TryDelete(part);
            throw new InvalidOperationException($"Can't update: no permission to write to {Path.GetDirectoryName(exe)}.");
        }
        catch
        {
            TryDelete(part);
            throw;
        }

        // Windows lets a running .exe be renamed (not overwritten), so: rename this one,
        // put the new one in its place, start it. The new copy deletes the .old file.
        TryDelete(OldPath);
        try
        {
            File.Move(exe, OldPath);
        }
        catch (Exception ex)
        {
            TryDelete(part);
            throw new InvalidOperationException(
                $"Can't replace the program file in {Path.GetDirectoryName(exe)} ({ex.Message}). " +
                "Move the .exe to a folder you can write to, such as Documents, and try again.");
        }
        try
        {
            File.Move(part, exe);
        }
        catch
        {
            File.Move(OldPath, exe);   // put things back
            TryDelete(part);
            throw;
        }
        Process.Start(new ProcessStartInfo { FileName = exe, UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(exe)! });
    }

    /// <summary>Removes the previous version's .exe left by an update (it may still be closing).</summary>
    public static void CleanUpOldVersion()
    {
        Task.Run(async () =>
        {
            for (int i = 0; i < 20 && File.Exists(OldPath); i++)
            {
                TryDelete(OldPath);
                await Task.Delay(500);
            }
        });
    }

    static void TryDelete(string p)
    {
        try { if (File.Exists(p)) File.Delete(p); } catch { /* still in use */ }
    }
}
