using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Text.Json;

namespace MultiBootUSB.Core;

/// <summary>
/// Builds the multi-boot stick. Layout (GPT, UEFI only):
///
///   Partition 1  MBUSB_BOOT  FAT32  signed shim + signed GRUB + the boot menu
///   Partition 2  (ISO 1)     FAT32  files copied from the first ISO
///   Partition 3  (ISO 2)     FAT32  files copied from the second ISO ...
///
/// Each menu entry finds its partition by a marker file and hands over to that ISO's
/// own signed boot file, so Secure Boot checks every step and can stay switched on.
/// </summary>
public class Builder
{
    const long MiB = 1024 * 1024;
    const int BootPartitionMiB = 64;
    const long Fat32MaxVolume = 32L * 1024 * MiB;   // Windows won't format FAT32 above 32 GB
    const int SwmPartMiB = 3800;                    // size of each split install.wim part

    public event Action<string>? Log;
    public event Action<int>? Progress;             // 0-100

    void Say(string msg) => Log?.Invoke(msg);

    /// <summary>Space the ISO needs on its own partition (files + a small margin).</summary>
    public static long PartitionBytes(IsoImage iso)
    {
        long bytes = (long)(iso.ContentBytes * 1.03) + 64 * MiB;
        return (bytes + MiB - 1) / MiB * MiB;   // round up to whole MiB
    }

    /// <summary>Total space needed on the USB drive for these ISOs.</summary>
    public static long RequiredBytes(IEnumerable<IsoImage> isos) =>
        BootPartitionMiB * MiB + isos.Sum(PartitionBytes) + 2 * MiB;   // 2 MiB for GPT tables

    /// <summary>Checks the plan before anything is touched. Returns problems, or an empty list.</summary>
    public static List<string> Validate(UsbDisk disk, IList<IsoImage> isos)
    {
        var problems = new List<string>();
        if (isos.Count == 0) problems.Add("Add at least one ISO.");
        if (isos.Count > 20) problems.Add("Too many ISOs: each one needs a drive letter while the stick is built (max 20).");

        foreach (var iso in isos)
            if (PartitionBytes(iso) > Fat32MaxVolume)
                problems.Add($"{iso.FileName} is too large for a single FAT32 partition (over 32 GB).");

        long need = RequiredBytes(isos);
        if (need > disk.SizeBytes)
            problems.Add($"Not enough space: these ISOs need {Format.Size(need)} but the USB drive is {Format.Size(disk.SizeBytes)}.");

        var dupes = isos.GroupBy(i => i.Path, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1);
        foreach (var d in dupes) problems.Add($"{Path.GetFileName(d.Key)} has been added more than once.");
        return problems;
    }

    /// <summary>Wipes the USB disk and builds the stick. Everything on the disk is erased.</summary>
    public void Build(UsbDisk disk, IList<IsoImage> isos)
    {
        var problems = Validate(disk, isos);
        if (problems.Count > 0) throw new InvalidOperationException(string.Join("\n", problems));

        // Disk numbers can change if drives are unplugged/replugged, so check the
        // number still points at the same USB drive the user picked.
        var now = DiskService.ListUsbDisks().FirstOrDefault(d => d.Number == disk.Number);
        if (now == null || now.SizeBytes != disk.SizeBytes || now.Name != disk.Name)
            throw new InvalidOperationException("The selected USB drive has changed or been removed. Refresh the drive list and try again.");

        string buildId = Guid.NewGuid().ToString("N")[..12];
        Progress?.Invoke(0);

        // 1. Wipe and partition
        Say($"Wiping {disk} and creating {isos.Count + 1} partitions...");
        var letters = CreatePartitions(disk, isos);
        Progress?.Invoke(5);

        // 2. Copy each ISO onto its partition
        long totalBytes = isos.Sum(i => i.ContentBytes);
        long doneBytes = 0;
        for (int i = 0; i < isos.Count; i++)
        {
            var iso = isos[i];
            string target = letters[i + 1];
            Say($"[{i + 1}/{isos.Count}] {iso.FileName} -> {target}");

            string src = IsoService.Mount(iso.Path);
            try
            {
                long baseDone = doneBytes;
                CopyIso(iso, src, target, copied =>
                {
                    Progress?.Invoke(5 + (int)(90.0 * (baseDone + copied) / Math.Max(1, totalBytes)));
                });
                doneBytes += iso.ContentBytes;
            }
            finally
            {
                IsoService.Dismount(iso.Path);
            }

            // Marker file the boot menu uses to find this partition
            string markerDir = Path.Combine(target, ".mbusb");
            Directory.CreateDirectory(markerDir);
            File.WriteAllText(Path.Combine(markerDir, Marker(buildId, i)), iso.MenuName);
        }

        // 3. Boot partition: signed shim + GRUB + menu
        Say("Writing the boot menu...");
        WriteBootPartition(letters[0], isos, buildId);
        Progress?.Invoke(97);

        // 4. Make sure everything is actually written to the stick
        Say("Flushing data to the USB drive...");
        string flush = string.Join("\n", letters.Select(l =>
            $"Write-VolumeCache -DriveLetter {l[0]}"));
        PowerShellRunner.Run(flush);
        Progress?.Invoke(100);
        Say("Done. Eject the USB drive safely before removing it.");
    }

    static string Marker(string buildId, int index) => $"{buildId}-{index + 1}";

    /// <summary>Returns drive roots ("E:\") in partition order: boot first, then one per ISO.</summary>
    List<string> CreatePartitions(UsbDisk disk, IList<IsoImage> isos)
    {
        var sb = new StringBuilder();
        int n = disk.Number;
        sb.AppendLine($@"
$d = Get-Disk -Number {n}
if ($d.IsOffline)  {{ Set-Disk -Number {n} -IsOffline $false }}
if ($d.IsReadOnly) {{ Set-Disk -Number {n} -IsReadOnly $false }}
if ($d.PartitionStyle -ne 'RAW') {{ Clear-Disk -Number {n} -RemoveData -RemoveOEM -Confirm:$false }}
Initialize-Disk -Number {n} -PartitionStyle GPT
# Windows can add a reserved partition on its own; remove it so the boot partition is first
Get-Partition -DiskNumber {n} -ErrorAction SilentlyContinue | Remove-Partition -Confirm:$false
$letters = @()
function Add-Fat32([long]$mb, [string]$label) {{
    $p = New-Partition -DiskNumber {n} -Size ($mb * 1MB) -AssignDriveLetter
    $p | Format-Volume -FileSystem FAT32 -NewFileSystemLabel $label -Confirm:$false -Force | Out-Null
    $l = (Get-Partition -DiskNumber {n} -PartitionNumber $p.PartitionNumber).DriveLetter
    if (-not $l) {{ throw ""Windows did not assign a drive letter to partition $($p.PartitionNumber)."" }}
    return [string]$l
}}");
        sb.AppendLine($"$letters += Add-Fat32 {BootPartitionMiB} 'MBUSB_BOOT'");
        foreach (var iso in isos)
            sb.AppendLine($"$letters += Add-Fat32 {PartitionBytes(iso) / MiB} {PowerShellRunner.Quote(FatLabel(iso))}");
        sb.AppendLine("ConvertTo-Json -InputObject $letters -Compress");

        string json = PowerShellRunner.Run(sb.ToString());
        var letters = JsonSerializer.Deserialize<List<string>>(json)
                      ?? throw new InvalidOperationException("Could not read the new drive letters.");
        return letters.Select(l => l.Trim() + @":\").ToList();
    }

    /// <summary>
    /// FAT32 volume label: the ISO's own label where possible (some Linux ISOs look for it),
    /// cut to the 11-character FAT limit.
    /// </summary>
    static string FatLabel(IsoImage iso)
    {
        string src = string.IsNullOrWhiteSpace(iso.VolumeLabel) ? iso.MenuName : iso.VolumeLabel;
        var chars = src.ToUpperInvariant()
            .Select(c => char.IsAsciiLetterOrDigit(c) || c == '_' || c == '-' ? c : '_')
            .ToArray();
        string label = new string(chars);
        return label.Length > 11 ? label[..11] : label;
    }

    void CopyIso(IsoImage iso, string srcRoot, string dstRoot, Action<long> onProgress)
    {
        string wimPath = Path.Combine(srcRoot, @"sources\install.wim");
        long copied = 0;
        var buffer = new byte[4 * MiB];

        foreach (var file in new DirectoryInfo(srcRoot).EnumerateFiles("*", SearchOption.AllDirectories))
        {
            // install.wim over 4 GB is split with DISM below instead of copied
            if (iso.NeedsWimSplit && file.FullName.Equals(wimPath, StringComparison.OrdinalIgnoreCase))
                continue;

            string rel = Path.GetRelativePath(srcRoot, file.FullName);
            string dst = Path.Combine(dstRoot, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(dst)!);

            using (var input = file.OpenRead())
            using (var output = new FileStream(dst, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20))
            {
                int read;
                while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                {
                    output.Write(buffer, 0, read);
                    copied += read;
                    onProgress(copied);
                }
            }
            // Files on an ISO are read-only; clear that so the stick can be wiped/edited later
            File.SetAttributes(dst, FileAttributes.Normal);
        }

        if (iso.NeedsWimSplit)
        {
            Say($"    Splitting install.wim ({Format.Size(iso.WimBytes)}) into FAT32-sized parts with DISM...");
            string swm = Path.Combine(dstRoot, @"sources\install.swm");
            RunDism($"/Split-Image /ImageFile:\"{wimPath}\" /SWMFile:\"{swm}\" /FileSize:{SwmPartMiB}");
            onProgress(copied + iso.WimBytes);
        }
    }

    static void RunDism(string args)
    {
        var psi = new ProcessStartInfo
        {
            FileName = Path.Combine(Environment.SystemDirectory, "dism.exe"),
            Arguments = args,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("Could not start DISM.");
        string output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
        p.WaitForExit();
        if (p.ExitCode != 0)
            throw new InvalidOperationException($"DISM failed (exit code {p.ExitCode}):\n{output.Trim()}");
    }

    void WriteBootPartition(string root, IList<IsoImage> isos, string buildId)
    {
        string efiBoot = Path.Combine(root, @"EFI\BOOT");
        Directory.CreateDirectory(efiBoot);

        // shim is what the firmware starts (signed by Microsoft); it then starts GRUB
        ExtractResource("BootFiles.shimx64.efi", Path.Combine(efiBoot, "BOOTX64.EFI"));
        ExtractResource("BootFiles.grubx64.efi", Path.Combine(efiBoot, "grubx64.efi"));
        ExtractResource("BootFiles.mmx64.efi", Path.Combine(efiBoot, "mmx64.efi"));

        // GRUB reads grub.cfg from the folder it was started from
        File.WriteAllText(Path.Combine(efiBoot, "grub.cfg"), MakeGrubConfig(isos, buildId),
                          new UTF8Encoding(false));
    }

    static string MakeGrubConfig(IList<IsoImage> isos, string buildId)
    {
        var sb = new StringBuilder();
        sb.Append("# Created by MultiBoot USB Builder\n");
        for (int i = 0; i < isos.Count; i++)
        {
            sb.Append($"menuentry \"{GrubEscape(isos[i].MenuName)}\" {{\n");
            sb.Append($"    search --no-floppy --file --set=root /.mbusb/{Marker(buildId, i)}\n");
            sb.Append("    chainloader /EFI/BOOT/BOOTX64.EFI\n");
            sb.Append("}\n");
        }
        return sb.ToString();
    }

    static string GrubEscape(string s) =>
        s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("$", "\\$");

    static void ExtractResource(string name, string dest)
    {
        using var res = Assembly.GetExecutingAssembly().GetManifestResourceStream(name)
                        ?? throw new InvalidOperationException($"Bundled boot file {name} is missing from the .exe.");
        using var fs = File.Create(dest);
        res.CopyTo(fs);
    }
}
