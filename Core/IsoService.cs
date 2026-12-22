using System.Security.Cryptography;

namespace MultiBootUSB.Core;

public static class IsoService
{
    /// <summary>
    /// Mounts the ISO with Windows' built-in ISO support and returns its drive root,
    /// e.g. "F:\". If the ISO is already mounted, the existing drive letter is used.
    /// </summary>
    public static string Mount(string isoPath) => MountWithLabel(isoPath).Root;

    /// <summary>Mounts the ISO; WasMounted = it was already open (e.g. double-clicked), so leave it open afterwards.</summary>
    public static (string Root, bool WasMounted) MountForUse(string isoPath)
    {
        if (DiskImage.IsDiskImage(isoPath)) return (DiskImage.Extract(isoPath).Root, false);
        bool was = false;
        try
        {
            was = PowerShellRunner.Run($"(Get-DiskImage -ImagePath {PowerShellRunner.Quote(isoPath)}).Attached")
                .Trim().Equals("True", StringComparison.OrdinalIgnoreCase);
        }
        catch { /* treat as not mounted */ }
        return (MountWithLabel(isoPath).Root, was);
    }

    /// <summary>Mounts the ISO and returns its drive root and volume label (one PowerShell call).</summary>
    public static (string Root, string Label) MountWithLabel(string isoPath)
    {
        if (DiskImage.IsDiskImage(isoPath)) return DiskImage.Extract(isoPath);
        string q = PowerShellRunner.Quote(isoPath);
        string result = PowerShellRunner.Run($@"
$img = Get-DiskImage -ImagePath {q}
if (-not $img.Attached) {{ $img = Mount-DiskImage -ImagePath {q} -StorageType ISO -PassThru }}
# The drive letter can take a moment to appear after mounting
for ($i = 0; $i -lt 20; $i++) {{
    $v = Get-DiskImage -ImagePath {q} | Get-Volume
    if ($v.DriveLetter) {{ Write-Output ""$($v.DriveLetter)|$($v.FileSystemLabel)""; return }}
    Start-Sleep -Milliseconds 500
}}
throw 'The ISO mounted but Windows did not give it a drive letter.'");
        var parts = result.Trim().Split('|', 2);
        return (parts[0].Trim() + @":\", parts.Length > 1 ? parts[1] : "");
    }

    public static void Dismount(string isoPath)
    {
        if (DiskImage.IsDiskImage(isoPath)) { DiskImage.Release(isoPath); return; }
        try { PowerShellRunner.Run($"Dismount-DiskImage -ImagePath {PowerShellRunner.Quote(isoPath)} | Out-Null"); }
        catch { /* not mounted any more - nothing to do */ }
    }

    /// <summary>The ISO's own GRUB menu, as a path from the ISO's root ("/boot/grub/grub.cfg"); null if it has none.</summary>
    static string? WholeImageMenu(string root)
    {
        foreach (var rel in new[] { "boot/grub/grub.cfg", "EFI/boot/grub.cfg", "boot/grub2/grub.cfg" })
            if (File.Exists(Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar)))) return "/" + rel;
        return null;
    }

    /// <summary>The kernel of the first "linux" line in a GRUB menu file (path only); empty if there is none.</summary>
    public static string FirstKernel(string cfgPath)
    {
        try
        {
            foreach (var raw in File.ReadLines(cfgPath))
            {
                var parts = raw.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 2 && parts[0] is "linux" or "linuxefi" && parts[1].StartsWith('/') && !parts[1].Contains('$'))
                    return parts[1];
            }
        }
        catch { /* no kernel to check */ }
        return "";
    }

    /// <summary>
    /// GRUB's id for an ISO 9660 filesystem: its "modified" date from the primary volume descriptor
    /// (sector 16), as "YYYY-MM-DD-hh-mm-ss-cc". Empty if the ISO has none.
    /// </summary>
    public static string Iso9660Uuid(string isoPath)
    {
        try
        {
            using var f = File.OpenRead(isoPath);
            var pvd = new byte[2048];
            f.Position = 16 * 2048;
            if (f.Read(pvd, 0, pvd.Length) != pvd.Length) return "";
            return Iso9660Uuid(pvd);
        }
        catch { return ""; }
    }

    public static string Iso9660Uuid(byte[] pvd)
    {
        if (pvd[0] != 1 || System.Text.Encoding.ASCII.GetString(pvd, 1, 5) != "CD001") return "";
        string d = System.Text.Encoding.ASCII.GetString(pvd, 830, 16);
        if (!d.All(char.IsAsciiDigit) || d.All(c => c == '0')) return "";
        return $"{d[..4]}-{d[4..6]}-{d[6..8]}-{d[8..10]}-{d[10..12]}-{d[12..14]}-{d[14..16]}";
    }

    /// <summary>
    /// Opens the ISO and checks it can be used: it must boot on UEFI, and every file
    /// must fit on FAT32 (Windows' install.wim is the exception: it gets split).
    /// Also works out the ISO's SHA-256 and looks for a checksum file next to it.
    /// Throws with a plain-English reason if the ISO can't be used.
    /// </summary>
    public static IsoImage Analyse(string isoPath, Action<string>? log = null)
    {
        var iso = new IsoImage { Path = Path.GetFullPath(isoPath) };

        // The SHA-256 is worked out at the same time as the ISO is checked
        log?.Invoke($"    Working out SHA-256 of {iso.FileName}...");
        var hashTask = Task.Run(() => Sha256OfFile(iso.Path));

        bool wasMounted = false;
        iso.IsDiskImage = DiskImage.IsDiskImage(iso.Path);
        if (iso.IsDiskImage) DiskImage.Extract(iso.Path, log);   // copies out its EFI partition's files (says why if it can't)
        else try
        {
            wasMounted = PowerShellRunner.Run($"(Get-DiskImage -ImagePath {PowerShellRunner.Quote(iso.Path)}).Attached")
                .Trim().Equals("True", StringComparison.OrdinalIgnoreCase);
        }
        catch { /* treat as not mounted */ }
        var (root, label) = MountWithLabel(iso.Path);
        try
        {
            iso.VolumeLabel = label;

            // A DOS image: one file on the stick, started in legacy BIOS mode
            if (iso.IsDiskImage && File.Exists(Path.Combine(root, DiskImage.LegacyFile)) && DiskImage.LegacyKind(iso.Path) is string kind)
            {
                iso.LegacyImage = true;
                iso.LegacyFloppy = kind == "floppy";
                iso.FileBytes = iso.ContentBytes = new FileInfo(Path.Combine(root, DiskImage.LegacyFile)).Length;
                iso.FileCount = 1;
                iso.VolumeLabel = "";
                log?.Invoke($"    {iso.FileName}: a DOS image. It starts only on PCs in legacy BIOS (CSM) mode; the menu says so on other PCs.");
                goto analysed;
            }

            if (!File.Exists(Path.Combine(root, @"EFI\BOOT\BOOTX64.EFI")))
                throw new InvalidOperationException(
                    $"{iso.FileName} has no UEFI boot file (EFI\\BOOT\\BOOTX64.EFI), so it can't boot on UEFI.");

            string wim = Path.Combine(root, @"sources\install.wim");
            string esd = Path.Combine(root, @"sources\install.esd");
            iso.IsWindows = File.Exists(wim) || File.Exists(esd);
            iso.WindowsBased = IsWindowsBased(root);
            if (File.Exists(wim)) iso.WimBytes = new FileInfo(wim).Length;
            if (File.Exists(esd)) iso.EsdBytes = new FileInfo(esd).Length;

            iso.FileCount = new DirectoryInfo(root).EnumerateDirectories("*", SearchOption.AllDirectories).Count();
            FileInfo? tooBig = null;
            foreach (var f in new DirectoryInfo(root).EnumerateFiles("*", SearchOption.AllDirectories))
            {
                iso.FileCount++;
                iso.ContentBytes += f.Length;
                bool isTheWim = f.FullName.Equals(wim, StringComparison.OrdinalIgnoreCase)
                                || f.FullName.Equals(esd, StringComparison.OrdinalIgnoreCase);
                if (f.Length > Format.Fat32MaxFile && !isTheWim) tooBig ??= f;
            }
            iso.FileBytes = new FileInfo(iso.Path).Length;
            if (tooBig != null)
            {
                // Linux with a file over 4 GB (Kali's filesystem.squashfs): the whole ISO goes on the stick unchanged
                string? menu = iso.IsWindows ? null : WholeImageMenu(root);
                string uuid = menu == null ? "" : Iso9660Uuid(iso.Path);
                if (menu == null || uuid.Length == 0)
                    throw new InvalidOperationException(
                        $"{iso.FileName} contains {tooBig.Name} ({Format.Size(tooBig.Length)}), which is too big for FAT32 " +
                        "and can't be split" + (iso.IsWindows ? "." : ", and it has no GRUB menu (boot\\grub\\grub.cfg) the stick could start it from."));
                iso.WholeImage = true;
                iso.MenuFile = menu;
                iso.FsUuid = uuid;
                iso.MenuKernel = FirstKernel(Path.Combine(root, menu.TrimStart('/').Replace('/', Path.DirectorySeparatorChar)));
                log?.Invoke($"{iso.FileName}: {tooBig.Name} is {Format.Size(tooBig.Length)}, too big for FAT32, so the whole ISO is " +
                            "written to its own partition unchanged and started with its own menu.");
            }

            // Ubuntu-type live system: how it starts, so a "keeps your files" entry can be offered
            // (not for a whole-image ISO: its files can't be changed, so it starts from its own menu)
            string grubCfg = Path.Combine(root, Casper.GrubCfg.Replace('/', Path.DirectorySeparatorChar));
            if (!iso.IsWindows && !iso.WholeImage && File.Exists(grubCfg))
            {
                string text = File.ReadAllText(grubCfg);
                iso.Casper = Casper.Parse(text);
                iso.CasperSafe = Casper.ParseSafe(text);
            }

            // Secure Boot: the stick's menu starts Ubuntu-type and whole-ISO kernels itself (checked by the
            // stick's shim, Canonical's key); everything else starts its own boot file (Microsoft's signature)
            string Rooted(string p) => Path.Combine(root, p.TrimStart('/').Replace('/', Path.DirectorySeparatorChar));
            iso.SecureBoot = iso.WholeImage
                ? (iso.MenuKernel.Length > 0 ? SecureBootCheck.ForKernel(Rooted(iso.MenuKernel)) : SecureBootStatus.Unknown)
                : iso.Casper != null ? SecureBootCheck.ForKernel(Rooted(iso.Casper.Kernel))
                : SecureBootCheck.ForLoader(Path.Combine(root, @"EFI\BOOT\BOOTX64.EFI"));
            if (iso.SecureBoot == SecureBootStatus.NeedsOff)
                log?.Invoke($"    {iso.FileName}: not signed for Secure Boot, so Secure Boot has to be off on the PC to start it.");

            // An install.esd that has to be converted: list its editions so some can be left out
            if (iso.NeedsEsdConvert)
            {
                try
                {
                    iso.Editions = WindowsEditions(esd);
                    iso.KeepEditions = IsoImage.DefaultEditions(iso.Editions);
                }
                catch (Exception ex)
                {
                    // Not fatal: the build reads them again and keeps them all
                    log?.Invoke($"    Couldn't list the Windows editions ({ex.Message}); all editions will be kept.");
                }
            }
        analysed:;
        }
        catch
        {
            try { hashTask.Wait(); } catch { /* the check failed anyway */ }
            throw;
        }
        finally
        {
            if (!wasMounted) Dismount(iso.Path);
        }

        iso.Sha256 = hashTask.GetAwaiter().GetResult();

        var found = HashService.FindExpected(iso.Path);
        if (found != null)
        {
            iso.ExpectedSha256 = found.Value.Hash;
            iso.ExpectedSource = found.Value.Source;
        }
        return iso;
    }

    /// <summary>The editions (image index and name) in a Windows install image.</summary>
    public static List<WindowsEdition> WindowsEditions(string imagePath)
    {
        string text = PowerShellRunner.Run(
            $"Get-WindowsImage -ImagePath {PowerShellRunner.Quote(imagePath)} | ForEach-Object {{ \"$($_.ImageIndex)|$($_.ImageName)\" }}");
        var list = new List<WindowsEdition>();
        foreach (var line in text.Split('\n'))
        {
            var parts = line.Trim().Split('|', 2);
            if (parts.Length == 2 && int.TryParse(parts[0], out int idx)) list.Add(new WindowsEdition(idx, parts[1].Trim()));
        }
        if (list.Count == 0) throw new InvalidOperationException($"Couldn't read the Windows editions in {Path.GetFileName(imagePath)}.");
        return list;
    }

    /// <summary>True when these files boot through Windows' boot manager (installers, WinPE tools).</summary>
    public static bool IsWindowsBased(string root) =>
        File.Exists(Path.Combine(root, "bootmgr"))
        || File.Exists(Path.Combine(root, @"EFI\Microsoft\Boot\bootmgfw.efi"))
        || File.Exists(Path.Combine(root, @"sources\boot.wim"));

    public static string Sha256OfFile(string path)
    {
        // Big reads straight into one buffer: much faster than small buffered reads on multi-GB files
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.SequentialScan);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buf = new byte[4 * 1024 * 1024];
        int read;
        while ((read = fs.Read(buf, 0, buf.Length)) > 0) hash.AppendData(buf, 0, read);
        return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
    }
}
