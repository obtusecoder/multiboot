using System.Security.Cryptography;

namespace MultiBootUSB.Core;

public static class IsoService
{
    /// <summary>
    /// Mounts the ISO with Windows' built-in ISO support and returns its drive root,
    /// e.g. "F:\". If the ISO is already mounted, the existing drive letter is used.
    /// </summary>
    public static string Mount(string isoPath)
    {
        string q = PowerShellRunner.Quote(isoPath);
        string letter = PowerShellRunner.Run($@"
$img = Get-DiskImage -ImagePath {q}
if (-not $img.Attached) {{ $img = Mount-DiskImage -ImagePath {q} -StorageType ISO -PassThru }}
# The drive letter can take a moment to appear after mounting
for ($i = 0; $i -lt 20; $i++) {{
    $l = (Get-DiskImage -ImagePath {q} | Get-Volume).DriveLetter
    if ($l) {{ Write-Output $l; exit 0 }}
    Start-Sleep -Milliseconds 500
}}
throw 'The ISO mounted but Windows did not give it a drive letter.'");
        return letter.Trim() + @":\";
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
        string root = Mount(iso.Path);
        try
        {
            iso.VolumeLabel = PowerShellRunner.Run(
                $"(Get-DiskImage -ImagePath {PowerShellRunner.Quote(iso.Path)} | Get-Volume).FileSystemLabel");

            if (!File.Exists(Path.Combine(root, @"EFI\BOOT\BOOTX64.EFI")))
                throw new InvalidOperationException(
                    $"{iso.FileName} has no UEFI boot file (EFI\\BOOT\\BOOTX64.EFI), so it can't boot on UEFI.");

            string wim = Path.Combine(root, @"sources\install.wim");
            string esd = Path.Combine(root, @"sources\install.esd");
            iso.IsWindows = File.Exists(wim) || File.Exists(esd);
            if (File.Exists(wim)) iso.WimBytes = new FileInfo(wim).Length;
            if (File.Exists(esd)) iso.EsdBytes = new FileInfo(esd).Length;

            foreach (var f in new DirectoryInfo(root).EnumerateFiles("*", SearchOption.AllDirectories))
            {
                iso.ContentBytes += f.Length;
                bool isTheWim = f.FullName.Equals(wim, StringComparison.OrdinalIgnoreCase)
                                || f.FullName.Equals(esd, StringComparison.OrdinalIgnoreCase);
                if (f.Length > Format.Fat32MaxFile && !isTheWim)
                    throw new InvalidOperationException(
                        $"{iso.FileName} contains {f.Name} ({Format.Size(f.Length)}), which is too big for FAT32 " +
                        "and can't be split.");
            }
        }
        finally
        {
            Dismount(iso.Path);
        }

        log?.Invoke($"    Working out SHA-256 of {iso.FileName}...");
        iso.Sha256 = Sha256OfFile(iso.Path);

        var found = HashService.FindExpected(iso.Path);
        if (found != null)
        {
            iso.ExpectedSha256 = found.Value.Hash;
            iso.ExpectedSource = found.Value.Source;
        }
        return iso;
    }

    public static string Sha256OfFile(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.SequentialScan);
        return Convert.ToHexString(SHA256.HashData(fs)).ToLowerInvariant();
    }
}
