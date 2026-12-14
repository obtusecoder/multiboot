using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace MultiBootUSB.Core;

/// <summary>
/// Writes a filesystem made by ExtFs straight onto a partition (Windows has no ext4 support,
/// so there's no drive letter to copy files to), then reads it all back to check it.
/// </summary>
public static class RawDisk
{
    const uint GenericRead = 0x80000000, GenericWrite = 0x40000000;
    const uint ShareReadWrite = 3, OpenExisting = 3;
    const uint NoBuffering = 0x20000000, WriteThrough = 0x80000000;
    const uint FsctlLockVolume = 0x00090018, FsctlDismountVolume = 0x00090020;
    const int Chunk = 4 * 1024 * 1024;

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool DeviceIoControl(SafeFileHandle h, uint code, IntPtr inBuf, uint inSize, IntPtr outBuf, uint outSize, out uint returned, IntPtr overlapped);

    public static SafeFileHandle Open(string path)
    {
        var h = CreateFileW(path, GenericRead | GenericWrite, ShareReadWrite, IntPtr.Zero, OpenExisting, NoBuffering | WriteThrough, IntPtr.Zero);
        if (h.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error(), $"Couldn't open {path}");
        return h;
    }

    /// <summary>
    /// Writes the regions into the partition. The partition has the Linux type, so normally no Windows
    /// volume covers it and the disk can be written directly; if Windows did make a volume for it,
    /// that volume is locked and dismounted and written through instead.
    /// </summary>
    public static void WritePartition(int disk, PartInfo part, List<ExtFs.Region> regions, Action<long, long>? progress, Action<string>? log, CancellationToken ct)
    {
        try
        {
            using var h = Open($@"\\.\PhysicalDrive{disk}");
            WriteAndVerify(h, part.Offset, regions, progress, ct);
            return;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or Win32Exception)
        {
            string? vol = DiskService.VolumePath(disk, part.Guid);
            if (vol == null) throw;
            log?.Invoke($"    (Writing through the partition's own volume: {ex.Message})");
        }

        string path = DiskService.VolumePath(disk, part.Guid)!.TrimEnd('\\').Replace(@"\\?\", @"\\.\");
        using var vh = Open(path);
        if (!DeviceIoControl(vh, FsctlLockVolume, IntPtr.Zero, 0, IntPtr.Zero, 0, out _, IntPtr.Zero))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Couldn't lock the new partition for writing");
        DeviceIoControl(vh, FsctlDismountVolume, IntPtr.Zero, 0, IntPtr.Zero, 0, out _, IntPtr.Zero);
        WriteAndVerify(vh, 0, regions, progress, ct);
    }

    /// <summary>Writes every region at baseOffset + its offset, then reads them all back and compares.</summary>
    public static unsafe void WriteAndVerify(SafeFileHandle h, long baseOffset, List<ExtFs.Region> regions, Action<long, long>? progress, CancellationToken ct)
    {
        long total = regions.Sum(r => r.Length) * 2, done = 0;
        void* mem = NativeMemory.AlignedAlloc(Chunk, 4096);
        try
        {
            var buf = new Span<byte>(mem, Chunk);
            foreach (var r in regions)
            {
                for (long pos = 0; pos < r.Length; pos += Chunk)
                {
                    ct.ThrowIfCancellationRequested();
                    int n = (int)Math.Min(Chunk, r.Length - pos);
                    if (r.Data != null) r.Data.AsSpan((int)pos, n).CopyTo(buf);
                    else buf[..n].Clear();
                    RandomAccess.Write(h, buf[..n], baseOffset + r.Offset + pos);
                    done += n;
                    progress?.Invoke(done, total);
                }
            }
            RandomAccess.FlushToDisk(h);

            // Read back (uncached) and compare
            foreach (var r in regions)
            {
                for (long pos = 0; pos < r.Length; pos += Chunk)
                {
                    ct.ThrowIfCancellationRequested();
                    int n = (int)Math.Min(Chunk, r.Length - pos);
                    int got = 0;
                    while (got < n)
                    {
                        int read = RandomAccess.Read(h, buf[got..n], baseOffset + r.Offset + pos + got);
                        if (read <= 0) throw new IOException("The USB drive stopped returning data while checking the saved-files partition.");
                        got += read;
                    }
                    bool same = r.Data != null ? buf[..n].SequenceEqual(r.Data.AsSpan((int)pos, n)) : !buf[..n].ContainsAnyExcept((byte)0);
                    if (!same)
                        throw new IOException($"The saved-files partition didn't read back as written (at {r.Offset + pos:N0} bytes in). The USB drive may be faulty.");
                    done += n;
                    progress?.Invoke(done, total);
                }
            }
        }
        finally
        {
            NativeMemory.AlignedFree(mem);
        }
    }
}
