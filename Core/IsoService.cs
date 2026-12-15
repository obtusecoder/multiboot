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
        try { PowerShellRunner.Run($"Dismount-DiskImage -ImagePath {PowerShellRunner.Quote(isoPath)} | Out-Null"); }
        catch { /* not mounted any more - nothing to do */ }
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
        try
        {
            wasMounted = PowerShellRunner.Run($"(Get-DiskImage -ImagePath {PowerShellRunner.Quote(iso.Path)}).Attached")
                .Trim().Equals("True", StringComparison.OrdinalIgnoreCase);
        }
        catch { /* treat as not mounted */ }
        var (root, label) = MountWithLabel(iso.Path);
        try
        {
            iso.VolumeLabel = label;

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
            foreach (var f in new DirectoryInfo(root).EnumerateFiles("*", SearchOption.AllDirectories))
            {
                iso.FileCount++;
                iso.ContentBytes += f.Length;
                bool isTheWim = f.FullName.Equals(wim, StringComparison.OrdinalIgnoreCase)
                                || f.FullName.Equals(esd, StringComparison.OrdinalIgnoreCase);
                if (f.Length > Format.Fat32MaxFile && !isTheWim)
                    throw new InvalidOperationException(
                        $"{iso.FileName} contains {f.Name} ({Format.Size(f.Length)}), which is too big for FAT32 " +
                        "and can't be split.");
            }

            // Ubuntu-type live system: how it starts, so a "keeps your files" entry can be offered
            string grubCfg = Path.Combine(root, Casper.GrubCfg.Replace('/', Path.DirectorySeparatorChar));
            if (!iso.IsWindows && File.Exists(grubCfg))
            {
                string text = File.ReadAllText(grubCfg);
                iso.Casper = Casper.Parse(text);
                iso.CasperSafe = Casper.ParseSafe(text);
            }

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
