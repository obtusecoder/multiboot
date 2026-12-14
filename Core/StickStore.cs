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

        boot = DiskService.EnsureLetter(disk, boot.Guid);
        string path = Path.Combine(boot.Letter + @":\", ManifestPath);
        if (!File.Exists(path)) return null;

        var m = JsonSerializer.Deserialize<StickManifest>(File.ReadAllText(path), Json);
        if (m == null) return null;
        return new OpenStick(m, boot, DiskService.GetPartitions(disk));
    }
}
