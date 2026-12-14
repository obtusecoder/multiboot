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

/// <summary>An ISO the user has added, plus what was found inside it.</summary>
public class IsoImage
{
    public string Path { get; set; } = "";
    public string FileName => System.IO.Path.GetFileName(Path);

    /// <summary>Text shown in the boot menu (the ISO file name without .iso).</summary>
    public string MenuName => System.IO.Path.GetFileNameWithoutExtension(Path);

    public string VolumeLabel { get; set; } = "";
    public long ContentBytes { get; set; }
    public bool IsWindows { get; set; }

    /// <summary>Windows install.wim over 4 GB, which gets split into .swm parts for FAT32.</summary>
    public long WimBytes { get; set; }
    public bool NeedsWimSplit => IsWindows && WimBytes >= Format.Fat32MaxFile;

    public string TypeText => IsWindows ? "Windows" : "Other (UEFI)";
}

public static class Format
{
    /// <summary>Largest file FAT32 can store (4 GiB - 1 byte).</summary>
    public const long Fat32MaxFile = 4L * 1024 * 1024 * 1024 - 1;

    public static string Size(long bytes)
    {
        double gb = bytes / 1024.0 / 1024 / 1024;
        if (gb >= 1) return $"{gb:0.0} GB";
        return $"{bytes / 1024.0 / 1024:0} MB";
    }
}
