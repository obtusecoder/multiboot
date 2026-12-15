using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace MultiBootUSB.Core;

/// <summary>
/// One maker's driver pack for one PC model, from the maker's official catalog.
/// IdKind says which of the PC's own IDs it matches at install time:
/// SKU = Dell's system ID (BIOS SystemSKU), BOARD = HP's platform ID (BaseBoardProduct),
/// TYPE = Lenovo's machine type (first 4 characters of SystemProductName).
/// </summary>
public record DriverPackInfo(
    string Maker, string Model, string IdKind, List<string> Ids, string Os, string OsVersion,
    string Url, string Md5, string Sha256, long Size, string Version, string Released)
{
    public string FileName => Path.GetFileName(new Uri(Url).AbsolutePath);
    public string Display => $"{Maker} {Model}";
}

/// <summary>
/// Downloads and reads the official driver-pack catalogs of Dell, HP and Lenovo, and searches them by model.
/// Only Windows 11 packs are offered, or Windows 10 for a model that has no Windows 11 pack (they work on 11).
/// </summary>
public static class DriverCatalog
{
    public const string DellUrl = "https://downloads.dell.com/catalog/DriverPackCatalog.cab";
    public const string HpUrl = "https://hpia.hpcloud.hp.com/downloads/driverpackcatalog/HPClientDriverPackCatalog.cab";
    public const string LenovoUrl = "https://download.lenovo.com/cdrt/td/catalogv2.xml";

    static readonly HttpClient Http = MakeHttp();

    public static HttpClient MakeHttp()
    {
        var h = new HttpClient { Timeout = TimeSpan.FromMinutes(60) };
        h.DefaultRequestHeaders.UserAgent.ParseAdd($"MultiBootUSB/{Applier.ToolVersion} (+https://github.com/obtusecoder/multiboot)");
        return h;
    }

    static string CacheDir => Path.Combine(Path.GetTempPath(), "MultiBootUSB", "catalogs");

    /// <summary>
    /// All packs from the three catalogs (downloaded once a day, kept in the temp folder).
    /// A maker whose catalog can't be fetched is skipped and named in `problems`.
    /// </summary>
    public static async Task<List<DriverPackInfo>> LoadAll(List<string> problems, Action<string>? log, CancellationToken ct)
    {
        var all = new List<DriverPackInfo>();
        foreach (var (maker, url, parse) in new (string, string, Func<XDocument, List<DriverPackInfo>>)[]
                 { ("Dell", DellUrl, ParseDell), ("HP", HpUrl, ParseHp), ("Lenovo", LenovoUrl, ParseLenovo) })
        {
            try
            {
                log?.Invoke($"Reading {maker}'s driver pack catalog...");
                var doc = await Fetch(url, ct);
                var packs = Best(parse(doc));
                log?.Invoke($"    {packs.Count} {maker} models.");
                all.AddRange(packs);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                problems.Add($"{maker}: {ex.Message}");
                log?.Invoke($"    Couldn't read {maker}'s catalog: {ex.Message}");
            }
        }
        return all;
    }

    static async Task<XDocument> Fetch(string url, CancellationToken ct)
    {
        Directory.CreateDirectory(CacheDir);
        string name = Path.GetFileName(new Uri(url).AbsolutePath);
        string file = Path.Combine(CacheDir, name);
        if (!File.Exists(file) || DateTime.UtcNow - File.GetLastWriteTimeUtc(file) > TimeSpan.FromHours(24))
        {
            string tmp = file + ".part";
            using (var resp = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                resp.EnsureSuccessStatusCode();
                await using var fs = File.Create(tmp);
                await resp.Content.CopyToAsync(fs, ct);
            }
            File.Move(tmp, file, true);
        }
        string xml = file;
        if (name.EndsWith(".cab", StringComparison.OrdinalIgnoreCase))
        {
            // Dell's and HP's catalogs come as a .cab: Windows' own expand.exe unpacks it
            string outDir = Path.Combine(CacheDir, Path.GetFileNameWithoutExtension(name));
            Directory.CreateDirectory(outDir);
            foreach (var old in Directory.GetFiles(outDir)) File.Delete(old);
            xml = Path.Combine(outDir, Path.GetFileNameWithoutExtension(name) + ".xml");
            var (_, output) = RunTool(Path.Combine(Environment.SystemDirectory, "expand.exe"), $"\"{file}\" \"{xml}\"", TimeSpan.FromMinutes(5), ct, checkExit: false);
            if (!File.Exists(xml)) xml = Directory.GetFiles(outDir, "*.xml").FirstOrDefault() ?? "";
            if (xml.Length == 0)
            {
                var head = new byte[8];
                using (var f = File.OpenRead(file)) f.Read(head, 0, 8);
                long len = new FileInfo(file).Length;
                try { File.Delete(file); } catch { /* fetched again next time */ }
                throw new InvalidOperationException($"the catalog couldn't be unpacked ({len} bytes, starts {Convert.ToHexString(head)}; expand said: {output.Trim()})");
            }
        }
        // Some catalogs start with a byte-order mark or stray bytes before "<"
        string text = await File.ReadAllTextAsync(xml, ct);
        int lt = text.IndexOf('<');
        return XDocument.Parse(lt > 0 ? text[lt..] : text);
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern IntPtr CreateJobObject(IntPtr attrs, string? name);
    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    static extern bool QueryInformationJobObject(IntPtr job, int infoClass, out JobAccounting info, int size, IntPtr returned);
    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    static extern bool TerminateJobObject(IntPtr job, uint exitCode);
    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    static extern bool CloseHandle(IntPtr h);

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct JobAccounting
    {
        public long TotalUserTime, TotalKernelTime, ThisPeriodTotalUserTime, ThisPeriodTotalKernelTime;
        public uint TotalPageFaultCount, TotalProcesses, ActiveProcesses, TotalTerminatedProcesses;
    }

    /// <summary>
    /// Runs a program and waits for it and every program it starts (makers' unpackers often hand over to a
    /// second program and exit at once); throws if it fails or takes too long.
    /// </summary>
    public static (int Exit, string Output) RunTool(string exe, string args, TimeSpan timeout, CancellationToken ct, bool checkExit = true, bool shell = false)
    {
        IntPtr job = OperatingSystem.IsWindows() ? CreateJobObject(IntPtr.Zero, null) : IntPtr.Zero;
        try
        {
            // shell: started the way Explorer starts a program (some makers' installers need a normal window and no redirected output)
            using var p = System.Diagnostics.Process.Start(shell
                ? new System.Diagnostics.ProcessStartInfo(exe, args) { UseShellExecute = true, WindowStyle = System.Diagnostics.ProcessWindowStyle.Hidden }
                : new System.Diagnostics.ProcessStartInfo(exe, args)
                  {
                      UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                  })!;
            if (job != IntPtr.Zero) AssignProcessToJobObject(job, p.Handle);
            var outTask = shell ? Task.FromResult("") : p.StandardOutput.ReadToEndAsync();
            var errTask = shell ? Task.FromResult("") : p.StandardError.ReadToEndAsync();
            var until = DateTime.UtcNow + timeout;
            bool Running()
            {
                if (!p.HasExited) return true;
                if (job == IntPtr.Zero) return false;
                return QueryInformationJobObject(job, 1, out var info, System.Runtime.InteropServices.Marshal.SizeOf<JobAccounting>(), IntPtr.Zero)
                       && info.ActiveProcesses > 0;
            }
            while (Running())
            {
                if (ct.IsCancellationRequested || DateTime.UtcNow > until)
                {
                    try { if (job != IntPtr.Zero) TerminateJobObject(job, 1); p.Kill(true); } catch { /* already gone */ }
                    ct.ThrowIfCancellationRequested();
                    throw new TimeoutException($"{Path.GetFileName(exe)} took too long.");
                }
                Thread.Sleep(500);
            }
            p.WaitForExit();
            string output = (outTask.Wait(5000) ? outTask.Result : "") + (errTask.Wait(1000) ? errTask.Result : "");
            if (checkExit && p.ExitCode != 0) throw new InvalidOperationException($"{Path.GetFileName(exe)} failed (exit code {p.ExitCode}). {output.Trim()}");
            return (p.ExitCode, output);
        }
        finally
        {
            if (job != IntPtr.Zero) CloseHandle(job);
        }
    }

    // ------------------------------------------------------------ reading the catalogs (any namespace)

    static IEnumerable<XElement> All(XContainer x, string name) =>
        x.Descendants().Where(e => e.Name.LocalName.Equals(name, StringComparison.OrdinalIgnoreCase));

    static IEnumerable<XElement> Kids(XElement x, string name) =>
        x.Elements().Where(e => e.Name.LocalName.Equals(name, StringComparison.OrdinalIgnoreCase));

    /// <summary>An attribute or a child element's text, whichever the catalog uses.</summary>
    static string Val(XElement x, string name)
    {
        var a = x.Attributes().FirstOrDefault(a => a.Name.LocalName.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (a != null) return a.Value.Trim();
        return Kids(x, name).FirstOrDefault()?.Value.Trim() ?? "";
    }

    static long Long(string s) => long.TryParse(s, out long v) ? v : 0;

    static string Hex(string s, int len) => Regex.IsMatch(s ?? "", $"^[0-9A-Fa-f]{{{len}}}$") ? s.ToLowerInvariant() : "";

    public static List<DriverPackInfo> ParseDell(XDocument doc)
    {
        var list = new List<DriverPackInfo>();
        var root = doc.Root!;
        string baseLoc = Val(root, "baseLocation");
        if (baseLoc.Length == 0) baseLoc = "downloads.dell.com";
        if (!baseLoc.StartsWith("http", StringComparison.OrdinalIgnoreCase)) baseLoc = "https://" + baseLoc;
        foreach (var p in All(doc, "DriverPackage"))
        {
            if (!Val(p, "type").Equals("Win", StringComparison.OrdinalIgnoreCase)) continue;   // not the WinPE packs
            var oses = All(p, "OperatingSystem").ToList();
            string osCode = string.Join(" ", oses.Select(o => Val(o, "osCode")));
            if (oses.Any(o => Val(o, "osArch") is string a && a.Length > 0 && !a.Contains("64"))) continue;
            string os = Regex.IsMatch(osCode, "(Windows ?11|W11)", RegexOptions.IgnoreCase) ? "Windows 11"
                      : Regex.IsMatch(osCode, "(Windows ?10|W10)", RegexOptions.IgnoreCase) ? "Windows 10" : "";
            if (os.Length == 0) continue;
            string path = Val(p, "path");
            if (path.Length == 0) continue;
            string sha = All(p, "Hash").Where(h => Val(h, "algorithm").Contains("SHA256", StringComparison.OrdinalIgnoreCase))
                                       .Select(h => Hex(h.Value.Trim(), 64)).FirstOrDefault(h => h.Length > 0) ?? "";
            foreach (var brand in All(p, "Brand"))
            {
                string brandName = Kids(brand, "Display").FirstOrDefault()?.Value.Trim() ?? "";
                foreach (var m in Kids(brand, "Model"))
                {
                    string model = Val(m, "name");
                    string id = Val(m, "systemID");
                    if (model.Length == 0 || id.Length == 0) continue;
                    // "5440" under Latitude -> "Latitude 5440"; not for category brands ("Dell Desktops") whose models are named in full
                    if (brandName.Length > 0 && !brandName.Contains(' ') && !model.StartsWith(brandName, StringComparison.OrdinalIgnoreCase)
                        && !model.StartsWith("Dell", StringComparison.OrdinalIgnoreCase))
                        model = brandName + " " + model;
                    list.Add(new DriverPackInfo("Dell", model, "SKU", new() { id.ToUpperInvariant() }, os, "",
                        baseLoc.TrimEnd('/') + "/" + path.TrimStart('/'), Hex(Val(p, "hashMD5"), 32), sha,
                        Long(Val(p, "size")), Val(p, "dellVersion"), Val(p, "dateTime")));
                }
            }
        }
        // A model listed several times (one per system ID): one entry with all its IDs
        return list.GroupBy(x => (x.Model, x.Url))
                   .Select(g => g.First() with { Ids = g.SelectMany(x => x.Ids).Distinct().ToList() }).ToList();
    }

    public static List<DriverPackInfo> ParseHp(XDocument doc)
    {
        var softpaqs = new Dictionary<string, XElement>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in All(doc, "SoftPaq")) { string id = Val(s, "Id"); if (id.Length > 0) softpaqs[id] = s; }
        var list = new List<DriverPackInfo>();
        foreach (var p in All(doc, "ProductOSDriverPack"))
        {
            string osName = Val(p, "OSName");
            string os = osName.Contains("Windows 11", StringComparison.OrdinalIgnoreCase) ? "Windows 11"
                      : osName.Contains("Windows 10", StringComparison.OrdinalIgnoreCase) ? "Windows 10" : "";
            if (os.Length == 0 || osName.Contains("32-bit", StringComparison.OrdinalIgnoreCase)) continue;
            if (!softpaqs.TryGetValue(Val(p, "SoftPaqId"), out var sp)) continue;
            string url = Val(sp, "Url");
            if (url.Length == 0) continue;
            if (!url.StartsWith("http", StringComparison.OrdinalIgnoreCase)) url = "https://" + url.TrimStart('/');
            var ids = Val(p, "SystemId").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                                         .Select(i => i.ToUpperInvariant()).Distinct().ToList();
            string model = Val(p, "SystemName");
            if (ids.Count == 0 || model.Length == 0) continue;
            string osVer = Regex.Match(osName, @"\b(\d\d[Hh]\d)\b").Value.ToUpperInvariant();
            list.Add(new DriverPackInfo("HP", model, "BOARD", ids, os, osVer, url, Hex(Val(sp, "MD5"), 32), Hex(Val(sp, "SHA256"), 64),
                Long(Val(sp, "Size")), Val(sp, "Version"), Val(sp, "DateReleased")));
        }
        return list;
    }

    public static List<DriverPackInfo> ParseLenovo(XDocument doc)
    {
        var list = new List<DriverPackInfo>();
        foreach (var m in All(doc, "Model"))
        {
            string model = Val(m, "name");
            var types = All(m, "Type").Select(t => t.Value.Trim().ToUpperInvariant()).Where(t => t.Length == 4).Distinct().ToList();
            if (model.Length == 0 || types.Count == 0) continue;
            foreach (var s in Kids(m, "SCCM"))
            {
                string osCode = Val(s, "os");
                string os = osCode.Equals("win11", StringComparison.OrdinalIgnoreCase) ? "Windows 11"
                          : osCode.Equals("win10", StringComparison.OrdinalIgnoreCase) ? "Windows 10" : "";
                string url = s.Value.Trim();
                if (os.Length == 0 || !url.StartsWith("http", StringComparison.OrdinalIgnoreCase)) continue;
                string crc = Val(s, "crc");
                string ver = Val(s, "version");
                list.Add(new DriverPackInfo("Lenovo", model, "TYPE", types, os, ver == "*" ? "" : ver.ToUpperInvariant(), url,
                    Hex(crc, 32), Hex(crc, 64), 0, ver, Val(s, "date")));
            }
        }
        return list;
    }

    /// <summary>One pack per model: Windows 11 if there is one, the newest Windows version, then the newest pack.</summary>
    public static List<DriverPackInfo> Best(List<DriverPackInfo> packs) =>
        packs.GroupBy(p => (p.Maker, Key: p.Model.ToUpperInvariant()))
             .Select(g => g.OrderByDescending(p => p.Os == "Windows 11")
                           .ThenByDescending(p => p.OsVersion, StringComparer.OrdinalIgnoreCase)
                           .ThenByDescending(p => p.Released, StringComparer.OrdinalIgnoreCase).First())
             .OrderBy(p => p.Maker).ThenBy(p => p.Model, StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>Packs whose maker and model contain every word typed (e.g. "elitebook 840 g8"), or that match a typed ID.</summary>
    public static List<DriverPackInfo> Search(IEnumerable<DriverPackInfo> packs, string text)
    {
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return new();
        return packs.Where(p => words.All(w => p.Display.Contains(w, StringComparison.OrdinalIgnoreCase)
                                               || p.Ids.Any(i => i.Equals(w, StringComparison.OrdinalIgnoreCase))))
                    .Take(300).ToList();
    }
}
