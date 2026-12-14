using System.Text.Json;

namespace MultiBootUSB.Core;

/// <summary>Reading and recognising an existing MultiBoot stick.</summary>
public static class StickStore
{
    public const string BootLabel = "MBUSB_BOOT";
    public const string ManifestPath = @"mbusb\stick.json";
    public const string LogsFolder = @"mbusb\logs";

    public static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    /// <summary>A stick that was opened: its contents and its boot partition.</summary>
    public record OpenStick(StickManifest Manifest, PartInfo BootPartition, List<PartInfo> Partitions);

    /// <summary>
    /// Looks for a MultiBoot stick on this disk. Returns null if the disk isn't one
    /// (blank, or made by something else).
    /// </summary>
    public static OpenStick? TryOpen(int disk)
    {
        var parts = DiskService.GetPartitions(disk);
        var boot = parts.FirstOrDefault(p => p.Label.Equals(BootLabel, StringComparison.OrdinalIgnoreCase));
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
        return new OpenStick(m, boot, parts);
    }
}
