using System.Runtime.InteropServices;
using System.Text;

namespace MultiBootUSB.Core;

/// <summary>
/// Lets old-style BIOS (legacy, CSM) PCs start the stick too: GRUB's BIOS boot sector goes in the first
/// sector's boot code area and GRUB itself in the unused space between the partition table and the first
/// partition (which starts at 1 MB). No partition is added or moved, the partition table isn't changed,
/// and UEFI PCs never look at either. The files are Ubuntu's (see BootFiles/legacy/build.sh).
/// </summary>
public static class LegacyBoot
{
    const int Sector = 512, CoreSector = 40, Area = 1024 * 1024;

    static byte[] Resource(string name)
    {
        using var s = typeof(LegacyBoot).Assembly.GetManifestResourceStream("BootFiles.legacy." + name)
                      ?? throw new InvalidOperationException($"{name} is missing from the program.");
        var b = new byte[s.Length];
        s.ReadExactly(b);
        return b;
    }

    /// <summary>Boot sector and GRUB, set up for where they go on the disk.</summary>
    static (byte[] BootCode, byte[] Core) Prepare(byte[] boot, byte[] core)
    {
        boot = (byte[])boot.Clone();
        core = core.Concat(new byte[(Sector - core.Length % Sector) % Sector]).ToArray();
        BitConverter.GetBytes((long)CoreSector).CopyTo(boot, 0x5C);        // where GRUB starts
        boot[0x66] = boot[0x67] = 0x90;                                    // hard disk: trust the BIOS's drive number
        BitConverter.GetBytes((long)CoreSector + 1).CopyTo(core, 500);     // where the rest of GRUB is
        return (boot[..440], core);
    }

    /// <summary>Puts legacy boot into the first MB of a disk. Throws, changing nothing, when it doesn't fit.</summary>
    public static int Patch(byte[] first, long firstPartition, byte[] boot, byte[] core)
    {
        if (first[510] != 0x55 || first[511] != 0xAA || Encoding.ASCII.GetString(first, Sector, 8) != "EFI PART")
            throw new InvalidOperationException("the drive doesn't have a GPT partition table with 512-byte sectors");
        long tableEnd = BitConverter.ToInt64(first, Sector + 72) * Sector + (long)BitConverter.ToInt32(first, Sector + 80) * BitConverter.ToInt32(first, Sector + 84);
        var (code, body) = Prepare(boot, core);
        if (tableEnd > CoreSector * Sector || CoreSector * Sector + body.Length > Math.Min(firstPartition, first.Length))
            throw new InvalidOperationException("there isn't enough unused space before the first partition");
        code.CopyTo(first, 0);
        body.CopyTo(first, CoreSector * Sector);
        return body.Length;
    }

    /// <summary>True when the first MB has this version's boot sector and GRUB.</summary>
    public static bool IsPresent(byte[] first)
    {
        var (code, body) = Prepare(Resource("boot.img"), Resource("core.img"));
        return first.AsSpan(0, code.Length).SequenceEqual(code) && first.AsSpan(CoreSector * Sector, body.Length).SequenceEqual(body);
    }

    /// <summary>
    /// Where the first partition with data starts. Windows puts an empty "reserved" partition before the 1 MB mark on
    /// USB drives it treats as fixed disks; nothing is ever stored in it, so GRUB can use its start.
    /// </summary>
    public static long FirstPartition(IEnumerable<PartInfo> parts) =>
        parts.Where(p => !p.GptType.Contains("e3c9e316-0b5c-4db8-817d-f92df00215ae", StringComparison.OrdinalIgnoreCase))
             .Select(p => p.Offset).DefaultIfEmpty(Area).Min();

    /// <summary>Writes legacy boot to the USB drive and reads it back.</summary>
    public static void Install(int disk) => Install(disk, FirstPartition(DiskService.GetPartitions(disk)));

    static void Install(int disk, long firstPartition)
    {
        using var h = RawDisk.Open($@"\\.\PhysicalDrive{disk}");
        var first = ReadStart(h);
        if (IsPresent(first)) return;
        int length = Patch(first, firstPartition, Resource("boot.img"), Resource("core.img"));
        // GRUB first, the boot sector that points to it last
        Write(h, first, CoreSector * Sector, length);
        RandomAccess.FlushToDisk(h);
        Write(h, first, 0, Sector);
        RandomAccess.FlushToDisk(h);
        if (!ReadStart(h).AsSpan().SequenceEqual(first)) throw new IOException("it didn't read back from the USB drive as written");
    }

    public static bool IsInstalled(int disk)
    {
        using var h = RawDisk.Open($@"\\.\PhysicalDrive{disk}");
        return IsPresent(ReadStart(h));
    }

    /// <summary>The files on the boot partition: memdisk (starts disk images) and the menu's letters.</summary>
    public static IEnumerable<(string Name, byte[] Data)> Files()
    {
        yield return ("memdisk", Resource("memdisk"));
        yield return ("ascii.pf2", Resource("ascii.pf2"));
    }

    static unsafe byte[] ReadStart(Microsoft.Win32.SafeHandles.SafeFileHandle h)
    {
        void* mem = NativeMemory.AlignedAlloc(Area, 4096);
        try
        {
            var buf = new Span<byte>(mem, Area);
            for (int got = 0; got < Area;)
            {
                int n = RandomAccess.Read(h, buf[got..], got);
                if (n <= 0) throw new IOException("the USB drive stopped returning data");
                got += n;
            }
            return buf.ToArray();
        }
        finally { NativeMemory.AlignedFree(mem); }
    }

    static unsafe void Write(Microsoft.Win32.SafeHandles.SafeFileHandle h, byte[] data, int offset, int length)
    {
        void* mem = NativeMemory.AlignedAlloc((nuint)length, 4096);
        try
        {
            var buf = new Span<byte>(mem, length);
            data.AsSpan(offset, length).CopyTo(buf);
            RandomAccess.Write(h, buf, offset);
        }
        finally { NativeMemory.AlignedFree(mem); }
    }
}
