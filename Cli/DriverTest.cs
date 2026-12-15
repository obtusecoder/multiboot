using Microsoft.Win32;
using MultiBootUSB.Core;

namespace MultiBootUSB.Cli;

/// <summary>
/// --drivertest: run by the build on GitHub (which has internet): reads the real Dell, HP and Lenovo
/// catalogs, downloads and unpacks Intel's storage drivers and one pack per maker, and runs the
/// install script against this PC's own BIOS IDs. Nothing is written to any drive.
/// </summary>
public static class DriverTest
{
    public static int Run()
    {
        int failed = 0;
        void Check(bool ok, string what)
        {
            Console.WriteLine((ok ? "PASS " : "FAIL ") + what);
            if (!ok) failed++;
        }
        var ct = CancellationToken.None;
        string dir = Path.Combine(Path.GetTempPath(), "mbusb-drivertest");
        if (Directory.Exists(dir)) Directory.Delete(dir, true);
        Directory.CreateDirectory(dir);

        // ---- catalogs
        var problems = new List<string>();
        var all = DriverCatalog.LoadAll(problems, Console.WriteLine, ct).GetAwaiter().GetResult();
        foreach (var p in problems) Console.WriteLine("     problem: " + p);
        foreach (var maker in new[] { "Dell", "HP", "Lenovo" })
        {
            var mine = all.Where(p => p.Maker == maker).ToList();
            Check(mine.Count > 50, $"{maker} catalog: {mine.Count} models");
            Check(mine.All(p => p.Ids.Count > 0 && p.Url.StartsWith("https://")), $"{maker}: every model has IDs and an https download");
            Console.WriteLine($"     with a checksum: {mine.Count(p => p.Sha256.Length > 0 || p.Md5.Length > 0)}, Windows 11: {mine.Count(p => p.Os == "Windows 11")}");
            foreach (var p in mine.Take(3)) Console.WriteLine($"     e.g. {p.Model} [{p.IdKind} {string.Join(",", p.Ids.Take(4))}] {p.Os} {p.OsVersion} v{p.Version} {Format.Size(p.Size)} {p.Url}");
        }
        foreach (var q in new[] { "latitude 5440", "elitebook 840 g8", "thinkpad t14 gen 3", "optiplex 7010" })
        {
            var r = DriverCatalog.Search(all, q);
            Console.WriteLine($"     search \"{q}\": {r.Count} - {string.Join(" | ", r.Take(4).Select(x => x.Display + " " + x.Os))}");
        }

        // ---- Intel storage drivers
        try
        {
            using var http = DriverCatalog.MakeHttp();
            string exe = Path.Combine(dir, "SetupRST.exe");
            DriverPacks.Download(http, DriverPacks.RstUrl, exe, null, ct).GetAwaiter().GetResult();
            DriverPacks.CheckHash(exe, "", "", DriverPacks.RstSha512);
            Check(true, $"Intel RST downloaded and matches SHA-512 ({Format.Size(new FileInfo(exe).Length)})");
            string x = Path.Combine(dir, "rst");
            DriverPacks.Extract("Intel", exe, x, ct);
            var infs = Directory.EnumerateFiles(x, "*.inf", SearchOption.AllDirectories).ToList();
            var storage = infs.Where(DriverPacks.IsStorageInf).ToList();
            Check(storage.Count > 0, $"Intel RST unpacked: {infs.Count} inf, {storage.Count} disk-controller: {string.Join(", ", storage.Select(Path.GetFileName))}");
        }
        catch (Exception ex) { Check(false, "Intel RST: " + ex.Message); }

        // ---- one pack per maker: download, checksum, unpack
        using (var http = DriverCatalog.MakeHttp())
            foreach (var maker in new[] { "HP", "Dell", "Lenovo" })
            {
                var pick = all.Where(p => p.Maker == maker && p.Os == "Windows 11").OrderBy(p => p.Size > 0 ? p.Size : long.MaxValue).FirstOrDefault();
                if (pick == null) { Check(false, $"{maker}: no Windows 11 pack to try"); continue; }
                try
                {
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    string f = Path.Combine(dir, pick.FileName);
                    DriverPacks.Download(http, pick.Url, f, null, ct).GetAwaiter().GetResult();
                    DriverPacks.CheckHash(f, pick.Md5, pick.Sha256);
                    string x = Path.Combine(dir, maker + "-x");
                    var swx = System.Diagnostics.Stopwatch.StartNew();
                    try { DriverPacks.Extract(maker, f, x, ct); }
                    finally { Console.WriteLine($"     unpacking took {swx.Elapsed.TotalSeconds:0} s"); }
                    var infs = Directory.EnumerateFiles(x, "*.inf", SearchOption.AllDirectories).ToList();
                    Check(infs.Count > 0, $"{maker} {pick.Model}: downloaded {Format.Size(new FileInfo(f).Length)}, checksum OK, unpacked {infs.Count} inf " +
                                          $"({infs.Count(DriverPacks.IsStorageInf)} disk-controller) in {sw.Elapsed.TotalSeconds:0} s");
                    try { Directory.Delete(x, true); File.Delete(f); } catch { }
                }
                catch (Exception ex)
                {
                    Check(false, $"{maker} {pick.Model}: {ex.Message}");
                    // Where did it unpack to, if anywhere? (to learn each maker's unpacker)
                    foreach (var where in new[] { Path.Combine(dir, maker + "-x"), dir, @"C:\Drivers", @"C:\DRIVERS\SCCM", @"C:\SWTOOLS", @"C:\Lenovo", @"C:\SWSetup", Path.Combine(dir, "SCCM") })
                        if (Directory.Exists(where))
                            Console.WriteLine($"     {where}: " + string.Join(", ", Directory.EnumerateFileSystemEntries(where).Take(12).Select(Path.GetFileName)) +
                                              $" ({Directory.EnumerateFiles(where, "*.inf", SearchOption.AllDirectories).Count()} inf below)");
                    string f2 = Path.Combine(dir, pick.FileName);
                    // Try other ways of unpacking, to learn which one this maker's program wants
                    if (File.Exists(f2))
                    {
                        Console.WriteLine($"     session {System.Diagnostics.Process.GetCurrentProcess().SessionId}, interactive {Environment.UserInteractive}");
                        try
                        {
                            using var z = System.IO.Compression.ZipFile.OpenRead(f2);
                            Console.WriteLine($"     as a zip: {z.Entries.Count} entries, {z.Entries.Count(e => e.Name.EndsWith(".inf", StringComparison.OrdinalIgnoreCase))} inf; first: {string.Join(", ", z.Entries.Take(5).Select(e => e.FullName))}");
                        }
                        catch (Exception zx) { Console.WriteLine("     as a zip: " + zx.Message); }
                        var head = new byte[4096];
                        using (var fs = File.OpenRead(f2)) { fs.Seek(Math.Max(0, new FileInfo(f2).Length - 4096), SeekOrigin.Begin); fs.Read(head, 0, head.Length); }
                        Console.WriteLine("     ends with: " + System.Text.Encoding.ASCII.GetString(head.Where(b => b >= 32 && b < 127).ToArray()).Replace("  ", " ")[^Math.Min(200, head.Count(b => b >= 32 && b < 127))..]);
                    }
                    string innoLog = Path.Combine(dir, "inno.log");
                    if (File.Exists(f2))
                        foreach (var (args, shell) in maker == "HP"
                                     ? new[] { ("-pdf -f\"{0}\" -s", false), ("/s /e /f \"{0}\"", false) }
                                     : new[] { ("/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /DIR=\"{0}\" /LOG=\"" + innoLog + "\"", false) })
                        {
                            string t = Path.Combine(dir, maker + "-try" + Guid.NewGuid().ToString("N")[..6]);
                            if (maker != "HP") Directory.CreateDirectory(t);
                            var sw2 = System.Diagnostics.Stopwatch.StartNew();
                            try
                            {
                                var (code, outp) = DriverCatalog.RunTool(f2, string.Format(args, t), TimeSpan.FromMinutes(6), ct, checkExit: false, shell: shell);
                                int n = Directory.Exists(t) ? Directory.EnumerateFiles(t, "*.inf", SearchOption.AllDirectories).Count() : -1;
                                Console.WriteLine($"     try [{string.Format(args, "DIR")}] shell={shell}: exit {code}, {sw2.Elapsed.TotalSeconds:0} s, {n} inf {outp.Trim()}");
                            }
                            catch (Exception ex2) { Console.WriteLine($"     try [{args}] shell={shell}: {ex2.Message}"); }
                        }
                    if (File.Exists(innoLog)) Console.WriteLine("     Inno log:\n" + string.Join("\n", File.ReadAllLines(innoLog).Take(60).Select(l => "       " + l)));
                    if (File.Exists(f2))
                    {
                        var vi = System.Diagnostics.FileVersionInfo.GetVersionInfo(f2);
                        Console.WriteLine($"     file: {vi.FileDescription} / {vi.CompanyName} / {vi.InternalName} / {vi.OriginalFilename} / {vi.ProductName} {vi.ProductVersion}");
                    }
                }
            }

        // ---- the install script, matched against this PC's own BIOS IDs
        try
        {
            using var bios = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS");
            string sku = bios?.GetValue("SystemSKU") as string ?? "";
            string maker = bios?.GetValue("SystemManufacturer") as string ?? "";
            Console.WriteLine($"     this PC: {maker} / {bios?.GetValue("SystemProductName")} / SKU {sku} / board {bios?.GetValue("BaseBoardProduct")}");
            string mk = maker.Contains("dell", StringComparison.OrdinalIgnoreCase) ? "DELL"
                      : maker.StartsWith("HP", StringComparison.OrdinalIgnoreCase) || maker.Contains("hewlett", StringComparison.OrdinalIgnoreCase) ? "HP"
                      : maker.Contains("lenovo", StringComparison.OrdinalIgnoreCase) ? "LENOVO" : "OTHER";
            string tools = Path.Combine(dir, "tools");
            var store = new DriverStore { WindowsUpdate = false };
            store.Packs.Add(new StoredPack { Maker = mk, Model = "Test", IdKind = "SKU", Ids = { sku.Length > 0 ? sku : "NONE" }, Folder = @"Test\Pack" });
            DriverPacks.Save(tools, store);
            if (mk == "OTHER") File.WriteAllText(Path.Combine(DriverPacks.StoreRoot(tools), "index.txt"), $"OTHER|SKU|{(sku.Length > 0 ? sku : "NONE")}|Test\\Pack\r\n");
            Directory.CreateDirectory(Path.Combine(DriverPacks.StoreRoot(tools), "Test", "Pack"));
            string log = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), @"Setup\Scripts\MultiBootUSB-drivers.log");
            if (File.Exists(log)) File.Delete(log);
            DriverCatalog.RunTool(Path.Combine(Environment.SystemDirectory, "cmd.exe"), $"/c \"{Path.Combine(DriverPacks.StoreRoot(tools), DriverPacks.ScriptName)}\"", TimeSpan.FromMinutes(2), ct, checkExit: false);
            string text = File.Exists(log) ? File.ReadAllText(log) : "(no log)";
            Console.WriteLine("     script log:\n" + string.Join("\n", text.Split('\n').Select(l => "       " + l.TrimEnd())));
            Check(sku.Length == 0 || text.Contains(@"Installing the driver pack Test\Pack"), "install script matches this PC's SKU to its pack");
            Check(text.Contains("This PC:"), "install script reads the BIOS IDs");
        }
        catch (Exception ex) { Check(false, "install script: " + ex.Message); }

        try { Directory.Delete(dir, true); } catch { }
        Console.WriteLine(failed == 0 ? "DRIVERTEST PASSED" : $"DRIVERTEST: {failed} FAILED");
        return failed == 0 ? 0 : 1;
    }
}
