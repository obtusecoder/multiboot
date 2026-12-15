using System.Text.Json;

namespace MultiBootUSB.Core;

/// <summary>Reading and recognising an existing MultiBoot stick.</summary>
public static class StickStore
{
    public const string BootLabel = "MBUSB_BOOT";
    public const string ManifestPath = @"mbusb\stick.json";
    public const string LogsFolder = @"mbusb\logs";

    /// <summary>Per-ISO list of every file written and its SHA-256, used by Check stick.</summary>
    public const string HashesFolder = @"mbusb\hashes";
    public static string HashFile(string bootRoot, string entryId) => Path.Combine(bootRoot, HashesFolder, entryId + ".sha256");

    /// <summary>Saves "sha256 size relative/path" lines (paths relative to the ISO's partition).</summary>
    public static void SaveHashes(string bootRoot, string entryId, string partitionRoot, IEnumerable<WrittenFile> files)
    {
        var lines = files.Select(f => $"{f.Sha256} {f.Length} {Path.GetRelativePath(partitionRoot, f.Path).Replace(Path.DirectorySeparatorChar, '/')}");
        string path = HashFile(bootRoot, entryId);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllLines(path, lines);
    }

    /// <summary>Reads a hash list back as files on the partition. Null if this ISO has none (written before 0.4.0).</summary>
    public static List<WrittenFile>? LoadHashes(string bootRoot, string entryId, string partitionRoot)
    {
        string path = HashFile(bootRoot, entryId);
        if (!File.Exists(path)) return null;
        var list = new List<WrittenFile>();
        foreach (var line in File.ReadAllLines(path))
        {
            var parts = line.Split(' ', 3);
            if (parts.Length == 3 && long.TryParse(parts[1], out long len))
                list.Add(new WrittenFile(Path.Combine(partitionRoot, parts[2].Replace('/', Path.DirectorySeparatorChar)), len, parts[0]));
        }
        return list;
    }

    public static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    /// <summary>A stick that was opened: its contents and its boot partition.</summary>
    public record OpenStick(StickManifest Manifest, PartInfo BootPartition, List<PartInfo> Partitions)
    {
        /// <summary>Space used by files on the tools partition (0 if none or unreadable).</summary>
        public long ToolsUsedBytes { get; init; }
    }

    /// <summary>
    /// Looks for a MultiBoot stick on this disk. Returns null if the disk isn't one
    /// (blank, or made by something else).
    /// </summary>
    static bool HasManifest(int disk, PartInfo p)
    {
        bool borrowed = p.Letter.Length == 0;
        try
        {
            var withLetter = borrowed ? DiskService.EnsureLetter(disk, p.Guid) : p;
            return File.Exists(Path.Combine(withLetter.Letter + @":\", ManifestPath));
        }
        catch { return false; }
        finally
        {
            if (borrowed) try { DiskService.RemoveDriveLetter(disk, p.Guid); } catch { /* harmless */ }
        }
    }

    public static OpenStick? TryOpen(int disk)
    {
        var parts = DiskService.GetPartitions(disk);
        var boot = parts.FirstOrDefault(p => p.Label.Equals(BootLabel, StringComparison.OrdinalIgnoreCase));
        // Straight after a build Windows may not report the label yet: look inside small partitions for the stick's record
        boot ??= parts.Where(p => p.Size <= 256 * Format.MiB && !p.IsLinuxType).OrderBy(p => p.Offset)
                      .FirstOrDefault(p => HasManifest(disk, p));
        if (boot == null) return null;

        bool borrowed = boot.Letter.Length == 0;
        if (borrowed) boot = DiskService.EnsureLetter(disk, boot.Guid);
        StickManifest? m;
        try
        {
            string path = Path.Combine(boot.Letter + @":\", ManifestPath);
            if (!File.Exists(path)) return null;
            try { m = JsonSerializer.Deserialize<StickManifest>(File.ReadAllText(path), Json); }
            catch (JsonException) { return null; }   // damaged: treat as not a MultiBoot stick
        }
        finally
        {
            // The stick's partitions are kept without drive letters (see DiskService.RemoveDriveLetters)
            if (borrowed) try { DiskService.RemoveDriveLetter(disk, boot.Guid); } catch { /* harmless */ }
        }
        if (borrowed) boot = new PartInfo { Number = boot.Number, Offset = boot.Offset, Size = boot.Size, Guid = boot.Guid, Label = boot.Label };
        if (m == null) return null;
        m.Entries ??= new();
        long toolsUsed = 0;
        if (m.ToolsPartitionGuid is string tg && parts.FirstOrDefault(p => p.Guid.Equals(tg, StringComparison.OrdinalIgnoreCase)) is PartInfo tp)
        {
            try
            {
                var t = tp.Letter.Length > 0 ? tp : DiskService.EnsureLetter(disk, tg);
                var di = new DriveInfo(t.Letter);
                toolsUsed = di.TotalSize - di.TotalFreeSpace;
            }
            catch { /* unreadable: treated as empty for the size check, the move itself copies what's there */ }
        }
        return new OpenStick(m, boot, parts) { ToolsUsedBytes = toolsUsed };
    }
}
