using System.Diagnostics;
using System.Text;

namespace MultiBootUSB.Core;

/// <summary>
/// Disk images (.img, .bin, .vhd, .vhdx) such as MemTest86's USB image: a whole USB drive in one file, with an
/// EFI system partition holding the UEFI boot files. The files of that partition are copied out to a folder
/// next to the temp files, and from then on the image is handled like an ISO with those files (one FAT32
/// partition on the stick, started with its own EFI\BOOT\BOOTX64.EFI). A .img or .bin that is really a CD image
/// (ISO 9660) is mounted like an ISO instead.
/// </summary>
public static class DiskImage
{
    public static readonly string[] Extensions = { ".iso", ".img", ".bin", ".vhd", ".vhdx" };

    public static bool IsSupportedFile(string path) => Extensions.Contains(Path.GetExtension(path).ToLowerInvariant());

    /// <summary>True for a disk image (not a CD image): everything but .iso, and .img/.bin files that aren't ISO 9660.</summary>
    public static bool IsDiskImage(string path)
    {
        string ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext is ".vhd" or ".vhdx") return true;
        if (ext is not (".img" or ".bin")) return false;
        return !IsIso9660(path);
    }

    static bool IsIso9660(string path)
    {
        try
        {
            using var f = File.OpenRead(path);
            var buf = new byte[5];
            if (f.Length < 0x8006) return false;
            f.Position = 0x8001;
            f.ReadExactly(buf);
            return Encoding.ASCII.GetString(buf) == "CD001";
        }
        catch { return false; }
    }

    /// <summary>A CD image with 2352-byte raw sectors (.bin of a .bin/.cue pair): it would need converting to an ISO first.</summary>
    static bool IsRawCdImage(Stream s)
    {
        if (s.Length < 16 * 2352 + 24 + 6) return false;
        var buf = new byte[6];
        foreach (int skip in new[] { 16, 24 })   // mode 1 and mode 2 raw sectors
        {
            s.Position = 16L * 2352 + skip;
            s.ReadExactly(buf);
            if (Encoding.ASCII.GetString(buf, 1, 5) == "CD001") return true;
        }
        return false;
    }

    static string WorkFolder(string path)
    {
        var fi = new FileInfo(path);
        string key = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            Encoding.UTF8.GetBytes($"{fi.FullName.ToLowerInvariant()}|{fi.Length}|{fi.LastWriteTimeUtc.Ticks}")))[..16];
        return Path.Combine(Path.GetTempPath(), "BootHop", "image-" + key);
    }

    /// <summary>
    /// Copies the files of the image's EFI system partition to a folder and returns it with the partition's label.
    /// Throws with a plain reason when the image can't start on a UEFI PC.
    /// </summary>
    public static (string Root, string Label) Extract(string path, Action<string>? log = null)
    {
        string folder = WorkFolder(path);
        string done = folder + ".done";
        if (Directory.Exists(folder) && File.Exists(done))
            return (folder + Path.DirectorySeparatorChar, File.ReadAllText(done).Trim());
        if (Directory.Exists(folder)) Directory.Delete(folder, true);
        Directory.CreateDirectory(Path.GetDirectoryName(folder)!);
        File.Delete(done);

        using var src = Open(path);
        if (IsRawCdImage(src.Stream))
            throw new InvalidOperationException($"{Path.GetFileName(path)} is a CD image with raw sectors (the .bin of a .bin/.cue pair). Convert it to an .iso first.");
        FatVolume? fat;
        int others = 0;
        var legacy = LegacyKind(src.Stream);
        if (legacy != null) fat = null;
        else (fat, others) = FindEfiPartition(src.Stream, Path.GetFileName(path));
        Directory.CreateDirectory(folder);
        try
        {
            if (fat != null) fat.ExtractTo(folder);
            else
            {
                // A DOS image goes on the stick as one file, started from memory
                using var o = File.Create(Path.Combine(folder, LegacyFile));
                src.Stream.Position = 0;
                src.Stream.CopyTo(o);
            }
        }
        catch
        {
            try { Directory.Delete(folder, true); } catch { }
            throw;
        }
        if (others > 0)
            log?.Invoke($"    {Path.GetFileName(path)} has {others} other partition(s) besides its EFI one; only the EFI partition is used " +
                        "(enough for tools like MemTest86; an image that needs the others won't start).");
        File.WriteAllText(done, fat?.Label ?? "");
        return (folder + Path.DirectorySeparatorChar, fat?.Label ?? "");
    }

    /// <summary>Removes the copied-out files (after the image was checked or written).</summary>
    public static void Release(string path)
    {
        string folder = WorkFolder(path);
        try { if (Directory.Exists(folder)) Directory.Delete(folder, true); File.Delete(folder + ".done"); } catch { /* temp files: left for Windows' clean-up */ }
    }

    // ---------------------------------------------------------------- opening the image

    public sealed class Source : IDisposable
    {
        public Stream Stream = null!;
        public Action? Close;
        public void Dispose() { Stream.Dispose(); Close?.Invoke(); }
    }

    /// <summary>The image as a stream of the disk's bytes. A fixed .vhd is read directly; other virtual disks are attached read-only.</summary>
    public static Source Open(string path)
    {
        string ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext == ".vhd")
        {
            var f = File.OpenRead(path);
            var footer = new byte[512];
            f.Position = f.Length - 512;
            f.ReadExactly(footer);
            int diskType = (footer[60] << 24) | (footer[61] << 16) | (footer[62] << 8) | footer[63];
            if (Encoding.ASCII.GetString(footer, 0, 8) == "conectix" && diskType == 2)
                return new Source { Stream = new Window(f, 0, f.Length - 512) };   // fixed: the disk, then a 512-byte footer
            f.Dispose();
        }
        if (ext is ".vhd" or ".vhdx")
        {
            if (!OperatingSystem.IsWindows()) throw new InvalidOperationException("Virtual disks can only be opened on Windows.");
            string q = PowerShellRunner.Quote(path);
            string n = PowerShellRunner.Run($@"
$img = Mount-DiskImage -ImagePath {q} -Access ReadOnly -NoDriveLetter -PassThru
for ($i = 0; $i -lt 20; $i++) {{
    $d = Get-DiskImage -ImagePath {q} | Get-Disk -ErrorAction SilentlyContinue
    if ($d) {{ Write-Output $d.Number; return }}
    Start-Sleep -Milliseconds 500
}}
throw 'The virtual disk attached but Windows did not show it as a disk.'").Trim();
            void Detach() { try { PowerShellRunner.Run($"Dismount-DiskImage -ImagePath {q} | Out-Null"); } catch { } }
            try
            {
                var raw = new FileStream($@"\\.\PhysicalDrive{int.Parse(n)}", FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                long size = long.Parse(PowerShellRunner.Run($"(Get-Disk -Number {int.Parse(n)}).Size").Trim());
                return new Source { Stream = new Window(new Aligned(raw), 0, size), Close = Detach };
            }
            catch { Detach(); throw; }
        }
        return new Source { Stream = File.OpenRead(path) };
    }

    // ---------------------------------------------------------------- DOS images (legacy BIOS boot)

    /// <summary>Name of a DOS image on its partition of the stick.</summary>
    public const string LegacyFile = "dosimage.img";
    const long LargestFloppy = 2880 * 1024, LargestLegacyDisk = 512L << 20;   // the whole image is loaded into memory

    /// <summary>
    /// "floppy" or "harddisk" for a DOS image that starts in legacy BIOS mode: it has a boot sector but no UEFI
    /// boot files, and is a floppy, or a small disk whose partitions are all FAT. Null for anything else.
    /// </summary>
    public static string? LegacyKind(Stream s)
    {
        if (s.Length < 512 || s.Length > LargestLegacyDisk) return null;
        var b = new byte[512];
        s.Position = 0;
        s.ReadExactly(b);
        if (b[510] != 0x55 || b[511] != 0xAA) return null;
        var parts = Partitions(s);
        if (parts.Any(p => FatVolume.TryOpen(s, p.Offset, p.Length)?.Find("EFI/BOOT/BOOTX64.EFI") != null)) return null;
        if (s.Length <= LargestFloppy && s.Length >= 160 * 1024 && (LooksLikeFatBootSector(b) || parts.All(p => p.Offset == 0))) return "floppy";
        bool dos = parts.Count > 0 && parts.All(p => p.Offset > 0 && FatVolume.TryOpen(s, p.Offset, p.Length) != null)
                   && b.Take(440).Any(x => x != 0) && Enumerable.Range(0, 4).Any(i => b[446 + i * 16] == 0x80);
        return dos ? "harddisk" : null;
    }

    public static string? LegacyKind(string path)
    {
        using var s = Open(path);
        return LegacyKind(s.Stream);
    }

    // ---------------------------------------------------------------- partitions

    static readonly Guid EspType = new("C12A7328-F81F-11D2-BA4B-00A0C93EC93B");
    static readonly Guid BasicData = new("EBD0A0A2-B9E5-4433-87C0-68B6B72699C7");
    static readonly Guid MsReserved = new("E3C9E316-0B5C-4DB8-817D-F92DF00215AE");

    /// <summary>The FAT partition with EFI\BOOT\BOOTX64.EFI, and how many other partitions with data the image has.</summary>
    public static (FatVolume Fat, int Others) FindEfiPartition(Stream s, string name)
    {
        var parts = Partitions(s);   // (offset, length, preferred)
        bool anyFat = false, floppy = false;
        foreach (var (offset, length, _) in parts.OrderByDescending(p => p.Esp))
        {
            var fat = FatVolume.TryOpen(s, offset, length);
            if (fat == null) continue;
            anyFat = true;
            floppy |= fat.IsFat12 && offset == 0;
            if (fat.Find("EFI/BOOT/BOOTX64.EFI") != null)
                return (fat, parts.Count(p => p.Offset != offset && p.Length > 4L << 20));
        }
        if (floppy || anyFat && parts.Count == 1 && parts[0].Length <= 3L << 20)
            throw new InvalidOperationException($"{name} is a floppy image without a boot sector, so it can't be started. " +
                                                "Copy its files to the tools partition if you only need the files.");
        throw new InvalidOperationException($"{name} has no UEFI boot file (EFI\\BOOT\\BOOTX64.EFI on a FAT partition), so it can't boot on UEFI." +
                                            (anyFat ? "" : " No FAT partition was found in it."));
    }

    static List<(long Offset, long Length, bool Esp)> Partitions(Stream s)
    {
        var list = new List<(long, long, bool)>();
        var mbr = new byte[512];
        s.Position = 0;
        s.ReadExactly(mbr);
        // GPT (512 or 4096-byte sectors)
        foreach (int sector in new[] { 512, 4096 })
        {
            if (s.Length < sector * 3) continue;
            var hdr = new byte[92];
            s.Position = sector;
            s.ReadExactly(hdr);
            if (Encoding.ASCII.GetString(hdr, 0, 8) != "EFI PART") continue;
            long entriesLba = BitConverter.ToInt64(hdr, 72);
            int count = Math.Min(BitConverter.ToInt32(hdr, 80), 256), size = BitConverter.ToInt32(hdr, 84);
            if (size < 128 || size > 1024) continue;
            var entries = new byte[count * size];
            s.Position = entriesLba * sector;
            s.ReadExactly(entries);
            for (int i = 0; i < count; i++)
            {
                var type = new Guid(entries.AsSpan(i * size, 16));
                if (type == Guid.Empty || type == MsReserved) continue;
                long first = BitConverter.ToInt64(entries, i * size + 32), last = BitConverter.ToInt64(entries, i * size + 40);
                if (last < first) continue;
                list.Add((first * sector, (last - first + 1) * sector, type == EspType));
            }
            return list;
        }
        // MBR
        if (mbr[510] == 0x55 && mbr[511] == 0xAA && !LooksLikeFatBootSector(mbr))
        {
            for (int i = 0; i < 4; i++)
            {
                int o = 446 + i * 16;
                byte type = mbr[o + 4];
                long lba = BitConverter.ToUInt32(mbr, o + 8), count = BitConverter.ToUInt32(mbr, o + 12);
                if (type == 0 || count == 0 || type == 0xEE) continue;
                list.Add((lba * 512, count * 512, type == 0xEF));
            }
            if (list.Count > 0) return list;
        }
        // No partition table: the whole image is one filesystem
        list.Add((0, s.Length, true));
        return list;
    }

    static bool LooksLikeFatBootSector(byte[] b) =>
        (b[0] == 0xEB || b[0] == 0xE9) && BitConverter.ToUInt16(b, 11) is 512 or 1024 or 2048 or 4096 && b[13] != 0 && b[16] is 1 or 2;

    // ---------------------------------------------------------------- streams

    /// <summary>A part of another stream.</summary>
    sealed class Window : Stream
    {
        readonly Stream inner;
        readonly long start, length;
        long pos;
        public Window(Stream inner, long start, long length) { this.inner = inner; this.start = start; this.length = length; }
        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => length;
        public override long Position { get => pos; set => pos = value; }
        public override int Read(byte[] buffer, int offset, int count)
        {
            count = (int)Math.Max(0, Math.Min(count, length - pos));
            if (count == 0) return 0;
            inner.Position = start + pos;
            int n = inner.Read(buffer, offset, count);
            pos += n;
            return n;
        }
        public override long Seek(long offset, SeekOrigin origin) => pos = origin switch { SeekOrigin.Begin => offset, SeekOrigin.Current => pos + offset, _ => length + offset };
        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing) { if (disposing) inner.Dispose(); base.Dispose(disposing); }
    }

    /// <summary>Reads a disk device in whole 4 KB blocks (raw disks only allow sector-aligned reads).</summary>
    sealed class Aligned : Stream
    {
        readonly Stream inner;
        long pos;
        const int Block = 4096;
        public Aligned(Stream inner) => this.inner = inner;
        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => long.MaxValue;
        public override long Position { get => pos; set => pos = value; }
        public override int Read(byte[] buffer, int offset, int count)
        {
            long first = pos / Block * Block;
            long end = (pos + count + Block - 1) / Block * Block;
            var tmp = new byte[end - first];
            inner.Position = first;
            int got = 0;
            while (got < tmp.Length)
            {
                int n = inner.Read(tmp, got, tmp.Length - got);
                if (n <= 0) break;
                got += n;
            }
            int skip = (int)(pos - first);
            int copy = Math.Max(0, Math.Min(count, got - skip));
            Array.Copy(tmp, skip, buffer, offset, copy);
            pos += copy;
            return copy;
        }
        public override long Seek(long offset, SeekOrigin origin) => pos = origin == SeekOrigin.Begin ? offset : pos + offset;
        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing) { if (disposing) inner.Dispose(); base.Dispose(disposing); }
    }
}

/// <summary>Reads a FAT12, FAT16 or FAT32 filesystem (with long file names) from part of a stream.</summary>
public sealed class FatVolume
{
    readonly Stream s;
    readonly long offset;
    readonly int bytesPerSector, sectorsPerCluster, fatBits;
    readonly long fatStart, rootDirStart, dataStart;
    readonly int rootEntries;
    readonly uint rootCluster;
    readonly byte[] fat;
    readonly long clusterCount;
    public string Label { get; }
    public bool IsFat12 => fatBits == 12;
    int ClusterBytes => bytesPerSector * sectorsPerCluster;

    public record Entry(string Name, bool IsDir, uint Cluster, long Size);

    FatVolume(Stream s, long offset, byte[] bs)
    {
        this.s = s;
        this.offset = offset;
        bytesPerSector = BitConverter.ToUInt16(bs, 11);
        sectorsPerCluster = bs[13];
        int reserved = BitConverter.ToUInt16(bs, 14);
        int fats = bs[16];
        rootEntries = BitConverter.ToUInt16(bs, 17);
        long totalSectors = BitConverter.ToUInt16(bs, 19) is var t16 && t16 != 0 ? t16 : BitConverter.ToUInt32(bs, 32);
        long fatSize = BitConverter.ToUInt16(bs, 22) is var f16 && f16 != 0 ? f16 : BitConverter.ToUInt32(bs, 36);
        long rootDirSectors = (rootEntries * 32L + bytesPerSector - 1) / bytesPerSector;
        fatStart = reserved;
        rootDirStart = reserved + fats * fatSize;
        dataStart = rootDirStart + rootDirSectors;
        clusterCount = (totalSectors - dataStart) / sectorsPerCluster;
        fatBits = clusterCount < 4085 ? 12 : clusterCount < 65525 ? 16 : 32;
        rootCluster = fatBits == 32 ? BitConverter.ToUInt32(bs, 44) : 0;
        int labelAt = fatBits == 32 ? 71 : 43;
        string label = Encoding.ASCII.GetString(bs, labelAt, 11).Trim();
        Label = label is "NO NAME" ? "" : label;
        fat = new byte[fatSize * bytesPerSector];
        s.Position = offset + fatStart * bytesPerSector;
        s.ReadExactly(fat);
        // The label in the root folder is the one Windows shows, when there is one
        foreach (var raw in RawEntries(fatBits == 32 ? rootCluster : 0))
            if ((raw[11] & 0x08) != 0 && raw[11] != 0x0F && raw[0] != 0xE5) { Label = Encoding.ASCII.GetString(raw, 0, 11).Trim(); break; }
    }

    public static FatVolume? TryOpen(Stream s, long offset, long length)
    {
        try
        {
            if (length < 64 * 1024) return null;
            var bs = new byte[512];
            s.Position = offset;
            s.ReadExactly(bs);
            int bps = BitConverter.ToUInt16(bs, 11);
            if (bs[510] != 0x55 || bs[511] != 0xAA) return null;
            if (bps is not (512 or 1024 or 2048 or 4096) || bs[13] == 0 || (bs[13] & (bs[13] - 1)) != 0 || bs[16] is 0 or > 4) return null;
            if (BitConverter.ToUInt16(bs, 14) == 0) return null;
            return new FatVolume(s, offset, bs);
        }
        catch { return null; }
    }

    uint Next(uint cluster)
    {
        switch (fatBits)
        {
            case 12:
            {
                int i = (int)(cluster + cluster / 2);
                int v = fat[i] | (fat[i + 1] << 8);
                v = (cluster & 1) != 0 ? v >> 4 : v & 0xFFF;
                return v >= 0xFF8 ? uint.MaxValue : (uint)v;
            }
            case 16:
            {
                int v = BitConverter.ToUInt16(fat, (int)cluster * 2);
                return v >= 0xFFF8 ? uint.MaxValue : (uint)v;
            }
            default:
            {
                uint v = BitConverter.ToUInt32(fat, (int)cluster * 4) & 0x0FFFFFFF;
                return v >= 0x0FFFFFF8 ? uint.MaxValue : v;
            }
        }
    }

    IEnumerable<uint> Chain(uint first)
    {
        var seen = new HashSet<uint>();
        for (uint c = first; c >= 2 && c < clusterCount + 2 && seen.Add(c); c = Next(c)) yield return c;
    }

    long ClusterOffset(uint c) => offset + (dataStart + (long)(c - 2) * sectorsPerCluster) * bytesPerSector;

    /// <summary>The 32-byte entries of a folder (cluster 0 = the FAT12/16 root folder).</summary>
    IEnumerable<byte[]> RawEntries(uint cluster)
    {
        IEnumerable<(long Pos, int Len)> regions = cluster == 0
            ? new[] { (offset + rootDirStart * bytesPerSector, rootEntries * 32) }
            : Chain(cluster).Select(c => (ClusterOffset(c), ClusterBytes));
        foreach (var (pos, len) in regions)
        {
            var buf = new byte[len];
            s.Position = pos;
            s.ReadExactly(buf);
            for (int i = 0; i + 32 <= len; i += 32)
            {
                if (buf[i] == 0) yield break;
                yield return buf.AsSpan(i, 32).ToArray();
            }
        }
    }

    public List<Entry> List(uint cluster)
    {
        var list = new List<Entry>();
        var lfn = new SortedDictionary<int, string>();
        foreach (var e in RawEntries(cluster))
        {
            byte attr = e[11];
            if (e[0] == 0xE5) { lfn.Clear(); continue; }
            if (attr == 0x0F)
            {
                int seq = e[0] & 0x1F;
                var chars = new byte[26];
                Array.Copy(e, 1, chars, 0, 10);
                Array.Copy(e, 14, chars, 10, 12);
                Array.Copy(e, 28, chars, 22, 4);
                string part = Encoding.Unicode.GetString(chars);
                int end = part.IndexOf('\0');
                if (end >= 0) part = part[..end];
                lfn[seq] = part.Replace("\uFFFF", "");
                continue;
            }
            if ((attr & 0x08) != 0) { lfn.Clear(); continue; }   // volume label
            string name;
            if (lfn.Count > 0) name = string.Concat(lfn.Values);
            else
            {
                string bas = Encoding.ASCII.GetString(e, 0, 8).TrimEnd(), ext = Encoding.ASCII.GetString(e, 8, 3).TrimEnd();
                if ((e[12] & 0x08) != 0) bas = bas.ToLowerInvariant();
                if ((e[12] & 0x10) != 0) ext = ext.ToLowerInvariant();
                if (e[0] == 0x05) bas = "\u00E5" + bas[1..];
                name = ext.Length > 0 ? bas + "." + ext : bas;
            }
            lfn.Clear();
            if (name is "." or "..") continue;
            uint first = (uint)(BitConverter.ToUInt16(e, 26) | (fatBits == 32 ? BitConverter.ToUInt16(e, 20) << 16 : 0));
            list.Add(new Entry(name, (attr & 0x10) != 0, first, BitConverter.ToUInt32(e, 28)));
        }
        return list;
    }

    uint RootCluster => fatBits == 32 ? rootCluster : 0;

    /// <summary>A file or folder by path ("EFI/BOOT/BOOTX64.EFI"), ignoring case; null if it isn't there.</summary>
    public Entry? Find(string path)
    {
        uint dir = RootCluster;
        Entry? found = null;
        foreach (var part in path.Split('/', '\\', StringSplitOptions.RemoveEmptyEntries))
        {
            if (found is { IsDir: false }) return null;
            found = List(dir).FirstOrDefault(x => x.Name.Equals(part, StringComparison.OrdinalIgnoreCase));
            if (found == null) return null;
            dir = found.Cluster;
        }
        return found;
    }

    public void ExtractTo(string folder) => Extract(RootCluster, folder, 0);

    void Extract(uint dir, string folder, int depth)
    {
        if (depth > 32) return;
        foreach (var e in List(dir))
        {
            string name = string.Concat(e.Name.Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch));
            string target = Path.Combine(folder, name);
            if (e.IsDir)
            {
                Directory.CreateDirectory(target);
                if (e.Cluster >= 2) Extract(e.Cluster, target, depth + 1);
                continue;
            }
            using var o = File.Create(target);
            long left = e.Size;
            var buf = new byte[ClusterBytes];
            foreach (var c in Chain(e.Cluster))
            {
                if (left <= 0) break;
                s.Position = ClusterOffset(c);
                int n = (int)Math.Min(left, ClusterBytes);
                s.ReadExactly(buf, 0, n);
                o.Write(buf, 0, n);
                left -= n;
            }
            if (left > 0) throw new InvalidDataException($"{name} is cut short in the image (the image may be damaged).");
        }
    }

    /// <summary>The bytes of a file (for small files such as a boot loader).</summary>
    public byte[] Read(Entry e)
    {
        using var ms = new MemoryStream();
        long left = e.Size;
        var buf = new byte[ClusterBytes];
        foreach (var c in Chain(e.Cluster))
        {
            if (left <= 0) break;
            s.Position = ClusterOffset(c);
            int n = (int)Math.Min(left, ClusterBytes);
            s.ReadExactly(buf, 0, n);
            ms.Write(buf, 0, n);
            left -= n;
        }
        return ms.ToArray();
    }
}
