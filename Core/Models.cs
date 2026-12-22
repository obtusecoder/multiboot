using System.Text.Json.Serialization;

namespace MultiBootUSB.Core;

/// <summary>A USB disk that can be used as the target.</summary>
public class UsbDisk
{
    public int Number { get; set; }
    public string Name { get; set; } = "";
    public long SizeBytes { get; set; }

    public override string ToString() =>
        $"Disk {Number}: {Name} ({Format.Size(SizeBytes)})";
}

/// <summary>One partition on the USB disk, as Windows reports it.</summary>
public class PartInfo
{
    public int Number { get; set; }
    public long Offset { get; set; }
    public long Size { get; set; }
    public string Guid { get; set; } = "";
    public string Letter { get; set; } = "";   // "" when it has no drive letter
    public string Label { get; set; } = "";
    /// <summary>GPT partition type, e.g. {ebd0a0a2-...} for normal Windows partitions.</summary>
    public string GptType { get; set; } = "";

    public bool IsLinuxType => GptType.Trim('{', '}').Equals(Casper.LinuxGptType.Trim('{', '}'), StringComparison.OrdinalIgnoreCase);
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum HashStatus { NotChecked, Verified, Mismatch }

/// <summary>One edition inside a Windows install image (e.g. index 6, "Windows 11 Pro").</summary>
public record WindowsEdition(int Index, string Name);

/// <summary>An ISO file the user has picked, plus what was found inside it.</summary>
public class IsoImage
{
    public string Path { get; set; } = "";
    public string FileName => System.IO.Path.GetFileName(Path);
    public string DefaultMenuName => System.IO.Path.GetFileNameWithoutExtension(Path);

    public string VolumeLabel { get; set; } = "";
    public long ContentBytes { get; set; }
    public bool IsWindows { get; set; }

    /// <summary>
    /// Boots Windows' own boot manager (Windows installers, WinPE tools such as Strelec). These need
    /// a drive letter at boot to find their files; everything else on the stick is kept letter-free.
    /// </summary>
    public bool WindowsBased { get; set; }

    /// <summary>Automatic setup and drivers (Windows installers only).</summary>
    public WindowsSetupOptions Setup { get; set; } = new();

    /// <summary>Windows install.wim over 4 GB, which gets split into .swm parts for FAT32.</summary>
    public long WimBytes { get; set; }
    public bool NeedsWimSplit => IsWindows && WimBytes >= Format.Fat32MaxFile;

    /// <summary>
    /// Windows install.esd over 4 GB (newer Windows 11 ISOs). An .esd can't be split, so it is
    /// converted to .wim with DISM first, then split into .swm parts.
    /// </summary>
    public long EsdBytes { get; set; }
    public bool NeedsEsdConvert => IsWindows && EsdBytes >= Format.Fat32MaxFile;

    /// <summary>
    /// A .wim made from an .esd is bigger (fast compression instead of the .esd's very strong one).
    /// This estimate is only used to check there's room; the partition is made the real size after converting.
    /// </summary>
    public const double EsdToWimGrowth = 1.6;

    /// <summary>The Windows editions in install.esd (read when it needs converting).</summary>
    public List<WindowsEdition> Editions { get; set; } = new();

    /// <summary>Image indexes of the editions to keep; the rest are left out of the converted image.</summary>
    public HashSet<int> KeepEditions { get; set; } = new();

    public List<WindowsEdition> KeptEditions => Editions.Where(e => KeepEditions.Contains(e.Index)).ToList();

    /// <summary>"2 of 11 editions" for the list; empty when editions don't apply.</summary>
    public string EditionsText => NeedsEsdConvert && Editions.Count > 0 ? $"{KeepEditions.Count} of {Editions.Count} editions" : "";

    /// <summary>Home and Pro to start with (not N, Education, Workstations...); all if neither is there.</summary>
    public static HashSet<int> DefaultEditions(List<WindowsEdition> editions)
    {
        var pick = editions.Where(e => System.Text.RegularExpressions.Regex.IsMatch(e.Name.Trim(), @"^Windows \d+ (Home|Pro)$",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            .Select(e => e.Index).ToHashSet();
        return pick.Count > 0 ? pick : editions.Select(e => e.Index).ToHashSet();
    }

    /// <summary>Files and folders in the ISO (each takes at least one block of the partition).</summary>
    public int FileCount { get; set; }

    /// <summary>Most the partition's 32 KB blocks can waste: up to one block per file and folder.</summary>
    public long BlockSlackBytes => WholeImage ? 0 : (long)FileCount * DiskService.IsoCluster;

    /// <summary>
    /// A Linux ISO with a file too big for FAT32 (e.g. Kali's 4.3 GB filesystem.squashfs): written to
    /// the stick unchanged, as the whole ISO image in a partition of its own. The stick's menu opens the
    /// ISO's own GRUB menu from it, and the live system finds its files there by itself.
    /// </summary>
    public bool WholeImage { get; set; }
    /// <summary>Size of the ISO file (what a whole-image partition holds).</summary>
    public long FileBytes { get; set; }
    /// <summary>The ISO's filesystem id as GRUB shows it ("2026-11-20-14-03-12-00"), used to find its partition.</summary>
    public string FsUuid { get; set; } = "";
    /// <summary>The ISO's own GRUB menu file, e.g. "/boot/grub/grub.cfg".</summary>
    public string MenuFile { get; set; } = "";
    /// <summary>Kernel of its first menu line (for Check this PC), e.g. "/live/vmlinuz"; empty if none was found.</summary>
    public string MenuKernel { get; set; } = "";

    /// <summary>Space the ISO's files will take on the stick (plus any post-install files).</summary>
    public long OnStickBytes => WholeImage ? FileBytes : (NeedsEsdConvert
        ? ContentBytes - EsdBytes + (long)(EsdBytes * EsdToWimGrowth)
        : ContentBytes) + PostInstallBytes;

    string? postFolder;
    long postBytes;
    /// <summary>Size of the Windows post-install folder (worked out once per folder).</summary>
    public long PostInstallBytes
    {
        get
        {
            if (!IsWindows || !Setup.HasPostInstall) return 0;
            if (postFolder != Setup.PostInstallFolder)
            {
                postFolder = Setup.PostInstallFolder;
                try { postBytes = new DirectoryInfo(postFolder).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length); }
                catch { postBytes = 0; }
            }
            return postBytes;
        }
    }

    /// <summary>SHA-256 of the ISO file itself, worked out when it was added.</summary>
    public string Sha256 { get; set; } = "";

    /// <summary>The SHA-256 it should have: pasted by the user or read from a checksum file.</summary>
    public string? ExpectedSha256 { get; set; }
    public string ExpectedSource { get; set; } = "";

    public HashStatus HashStatus =>
        string.IsNullOrEmpty(ExpectedSha256) ? HashStatus.NotChecked
        : string.Equals(ExpectedSha256, Sha256, StringComparison.OrdinalIgnoreCase) ? HashStatus.Verified
        : HashStatus.Mismatch;

    /// <summary>Ubuntu-type live system (casper) whose start-up can be copied into the menu; null otherwise.</summary>
    public CasperBoot? Casper { get; set; }
    /// <summary>The ISO's "safe graphics" start-up (nomodeset), if it has one.</summary>
    public CasperBoot? CasperSafe { get; set; }

    /// <summary>Whether it can start with Secure Boot on (from who signed its boot file or kernel).</summary>
    public SecureBootStatus SecureBoot { get; set; }

    /// <summary>A disk image (.img, .bin, .vhd, .vhdx): its EFI partition's files are used (see DiskImage).</summary>
    public bool IsDiskImage { get; set; }
    /// <summary>A DOS disk image (floppy or small hard disk) with no UEFI boot files: starts in legacy BIOS mode only.</summary>
    public bool LegacyImage { get; set; }
    public bool LegacyFloppy { get; set; }
    public string TypeText => LegacyImage ? (LegacyFloppy ? "DOS floppy image (legacy BIOS only)" : "DOS disk image (legacy BIOS only)") : IsDiskImage ? "Disk image (UEFI)" : IsWindows ? "Windows" : WholeImage ? "Linux, whole ISO (has a file over 4 GB)" : Casper != null ? "Ubuntu-type live system" : "Other (UEFI)";
}

/// <summary>
/// What's on a stick. Saved as \mbusb\stick.json on the boot partition, so a stick
/// can be opened again later and changed without rebuilding it.
/// </summary>
public class StickManifest
{
    public int Version { get; set; } = 1;
    public string StickId { get; set; } = "";
    public string ToolVersion { get; set; } = "";
    public DateTime UpdatedUtc { get; set; }

    /// <summary>Seconds before the default entry starts; null = wait until something is picked.</summary>
    public int? TimeoutSeconds { get; set; }

    /// <summary>The exFAT tools partition (drivers, scripts, portable apps), if the stick has one.</summary>
    public string? ToolsPartitionGuid { get; set; }
    public long ToolsBytes { get; set; }

    /// <summary>Title shown at the top of the boot menu.</summary>
    public string MenuTitle { get; set; } = DefaultMenuTitle;
    public const string DefaultMenuTitle = "BootHop";
    public string? DefaultEntryId { get; set; }

    /// <summary>When Check stick last ran on the whole stick, and whether everything matched.</summary>
    public DateTime? LastCheckUtc { get; set; }
    public bool? LastCheckOk { get; set; }

    /// <summary>The stick also starts on PCs in legacy BIOS mode (1.1.0 and later; see LegacyBoot).</summary>
    public bool LegacyBoot { get; set; }

    /// <summary>In boot menu order.</summary>
    public List<StickEntry> Entries { get; set; } = new();
}

public class StickEntry
{
    public string Id { get; set; } = "";
    public string MenuName { get; set; } = "";
    public string IsoFileName { get; set; } = "";
    public string IsoSha256 { get; set; } = "";
    public HashStatus HashStatus { get; set; }
    public string HashSource { get; set; } = "";
    public bool IsWindows { get; set; }
    /// <summary>Needs a drive letter at boot (Windows/WinPE based). Null on sticks from before 0.3.4: worked out from its files.</summary>
    public bool? NeedsDriveLetter { get; set; }
    /// <summary>Windows editions kept when install.esd was converted (empty = all, or not applicable).</summary>
    public List<string> Editions { get; set; } = new();
    /// <summary>"automatic setup, 1 driver folder" when Setup was customised; empty otherwise.</summary>
    public string SetupSummary { get; set; } = "";
    public string OriginalLabel { get; set; } = "";
    public string FatLabel { get; set; } = "";
    public string PartitionGuid { get; set; } = "";
    public long PartitionBytes { get; set; }
    public long ContentBytes { get; set; }
    public DateTime WrittenUtc { get; set; }

    /// <summary>Ubuntu-type ISO: how its live system starts (for the "keeps your files" entry). Null otherwise.</summary>
    public CasperBoot? Casper { get; set; }
    /// <summary>
    /// True once its menu files have "nopersistent" (or it was found not to be Ubuntu-type).
    /// Null/false on entries written before 0.4.3: checked when the stick is next changed or its menu updated.
    /// </summary>
    public bool? CasperChecked { get; set; }

    /// <summary>The ISO's "safe graphics" start-up, if it has one (shown as an extra line).</summary>
    public CasperBoot? CasperSafe { get; set; }
    /// <summary>
    /// How far its Ubuntu settings have been read: 0 = not yet (before 0.4.3), 1 = main start-up (0.4.3),
    /// 2 = also safe graphics (0.5.0). Entries below 2 are read again when the stick is next changed.
    /// </summary>
    public int CasperLevel { get; set; }
    public const int CurrentCasperLevel = 2;

    /// <summary>True once its boot file is stored as EFI\BOOT\MBUSBX64.EFI (hidden from the PC's own boot list).</summary>
    public bool LoaderHidden { get; set; }
    /// <summary>1 = checked for loaders that must keep their standard name (0.7.3). Below that, checked at the next change or menu update.</summary>
    public int LoaderLevel { get; set; }
    public const int CurrentLoaderLevel = 1;

    /// <summary>Boot menu folder this entry is in ("" = top level).</summary>
    public string Folder { get; set; } = "";

    /// <summary>Last Check stick of this entry: when, and whether everything matched (null = never checked).</summary>
    public DateTime? LastCheckUtc { get; set; }
    public bool? LastCheckOk { get; set; }

    /// <summary>A Windows installer whose Setup runs the stick's driver-pack step (0.8.0 and later, or added in Driver packs).</summary>
    public bool DriverHooks { get; set; }

    /// <summary>Whether it can start with Secure Boot on (Unknown on entries written before 0.7.4).</summary>
    public SecureBootStatus SecureBoot { get; set; }

    /// <summary>A DOS disk image, started from memory in legacy BIOS mode (see DiskImage); floppy or hard disk.</summary>
    public bool LegacyImage { get; set; }
    public bool LegacyFloppy { get; set; }

    /// <summary>Written as the whole ISO image (see IsoImage.WholeImage): no files, no FAT32.</summary>
    public bool WholeImage { get; set; }
    public string FsUuid { get; set; } = "";
    public string MenuFile { get; set; } = "";
    public string MenuKernel { get; set; } = "";

    /// <summary>
    /// A copy of its (unsigned) kernel in the boot partition's APPROVE folder, so it can be approved on a PC with
    /// Secure Boot on: that PC's approval screen can only open files on FAT partitions. Empty = none.
    /// </summary>
    public string ApproveFile { get; set; } = "";

    /// <summary>Ubuntu's saved-files partition (ext4, label "writable"), if this entry has one.</summary>
    public string? PersistPartitionGuid { get; set; }
    public long PersistBytes { get; set; }
}

public static class Format
{
    public const long MiB = 1024 * 1024;

    /// <summary>Largest file FAT32 can store (4 GiB - 1 byte).</summary>
    public const long Fat32MaxFile = 4L * 1024 * 1024 * 1024 - 1;

    public static string Size(long bytes)
    {
        double gb = bytes / 1024.0 / 1024 / 1024;
        if (gb >= 1) return $"{gb:0.0} GB";
        return $"{bytes / 1024.0 / 1024:0} MB";
    }

    public static string Hash(HashStatus s) => s switch
    {
        HashStatus.Verified => "Verified",
        HashStatus.Mismatch => "MISMATCH",
        _ => "Not checked",
    };
}
