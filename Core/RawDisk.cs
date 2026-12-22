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

    /// <summary>
    /// Opens the partition for raw access (the disk directly, or the partition's own volume locked and
    /// dismounted if Windows made one for it) and runs the action with the handle and the partition's start.
    /// </summary>
    static T WithPartition<T>(int disk, PartInfo part, Action<string>? log, Func<SafeFileHandle, long, T> action)
    {
        try
        {
            using var h = Open($@"\\.\PhysicalDrive{disk}");
            return action(h, part.Offset);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or Win32Exception)
        {
            if (DiskService.VolumePath(disk, part.Guid) == null) throw;
            log?.Invoke($"    (Using the partition's own volume: {ex.Message})");
        }
        string path = DiskService.VolumePath(disk, part.Guid)!.TrimEnd('\\').Replace(@"\\?\", @"\\.\");
        using var vh = Open(path);
        if (!DeviceIoControl(vh, FsctlLockVolume, IntPtr.Zero, 0, IntPtr.Zero, 0, out _, IntPtr.Zero))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Couldn't lock the partition");
        DeviceIoControl(vh, FsctlDismountVolume, IntPtr.Zero, 0, IntPtr.Zero, 0, out _, IntPtr.Zero);
        return action(vh, 0);
    }

    /// <summary>
    /// Writes a whole file (an ISO image) to the start of the partition, then reads it back uncached and
    /// returns the SHA-256 of what was read back (lower case). progress gets (done, total) over both passes.
    /// </summary>
    public static string? WriteFile(int disk, PartInfo part, string file, bool verify, Action<long, long>? progress, Action<string>? log, CancellationToken ct)
    {
        long length = new FileInfo(file).Length;
        if (length > part.Size) throw new InvalidOperationException("The partition is smaller than the ISO.");
        return WithPartition<string?>(disk, part, log, (h, start) =>
        {
            WriteStream(h, start, file, length, (d) => progress?.Invoke(d, length * 2), ct);
            // Not read back: null (checked later with Check stick)
            return verify ? HashRange(h, start, length, d => progress?.Invoke(length + d, length * 2), ct) : null;
        });
    }

    /// <summary>SHA-256 of the first `length` bytes of the partition, read uncached (for Check stick).</summary>
    public static string HashPartition(int disk, PartInfo part, long length, Action<long>? progress, Action<string>? log, CancellationToken ct) =>
        WithPartition(disk, part, log, (h, start) => HashRange(h, start, length, progress, ct));

    /// <summary>One file out of a whole ISO written to this partition (null if it isn't there).</summary>
    public static byte[]? ReadIsoFile(int disk, PartInfo part, string path, Action<string>? log) =>
        WithPartition(disk, part, log, (h, start) => Iso9660.ReadFile((at, len) => ReadRange(h, start, at, len), path));

    /// <summary>Uncached reads must start and end on 4 KB boundaries: reads the blocks around the range and cuts it out.</summary>
    static unsafe byte[] ReadRange(SafeFileHandle h, long start, long at, int length)
    {
        var result = new byte[length];
        long from = at & ~4095L;
        void* mem = NativeMemory.AlignedAlloc(Chunk, 4096);
        try
        {
            var buf = new Span<byte>(mem, Chunk);
            int done = 0, skip = (int)(at - from);
            while (done < length)
            {
                int len = (int)Math.Min(Chunk, ((long)skip + length - done + 4095) & ~4095L), got = 0;
                while (got < len)
                {
                    int n = RandomAccess.Read(h, buf[got..len], start + from + got);
                    if (n <= 0) throw new IOException("The USB drive stopped returning data while the ISO on it was being read.");
                    got += n;
                }
                int take = Math.Min(len - skip, length - done);
                buf.Slice(skip, take).CopyTo(result.AsSpan(done));
                done += take;
                from += len;
                skip = 0;
            }
            return result;
        }
        finally { NativeMemory.AlignedFree(mem); }
    }

    static unsafe void WriteStream(SafeFileHandle h, long start, string file, long length, Action<long>? progress, CancellationToken ct)
    {
        void* mem = NativeMemory.AlignedAlloc(Chunk, 4096);
        try
        {
            var buf = new Span<byte>(mem, Chunk);
            using var src = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.SequentialScan);
            long pos = 0;
            while (pos < length)
            {
                ct.ThrowIfCancellationRequested();
                int want = (int)Math.Min(Chunk, length - pos), got = 0;
                while (got < want)
                {
                    int n = src.Read(buf[got..want]);
                    if (n <= 0) throw new IOException("The ISO file ended early while it was being written.");
                    got += n;
                }
                // Uncached writes must be whole 4 KB blocks: the last one is padded with zeros (the partition has room)
                int len = (got + 4095) & ~4095;
                if (len > got) buf[got..len].Clear();
                RandomAccess.Write(h, buf[..len], start + pos);
                pos += got;
                progress?.Invoke(pos);
            }
            RandomAccess.FlushToDisk(h);
        }
        finally { NativeMemory.AlignedFree(mem); }
    }

    static unsafe string HashRange(SafeFileHandle h, long start, long length, Action<long>? progress, CancellationToken ct)
    {
        void* mem = NativeMemory.AlignedAlloc(Chunk, 4096);
        try
        {
            var buf = new Span<byte>(mem, Chunk);
            using var sha = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
            long pos = 0;
            while (pos < length)
            {
                ct.ThrowIfCancellationRequested();
                int want = (int)Math.Min(Chunk, length - pos);
                int len = (want + 4095) & ~4095, got = 0;
                while (got < len)
                {
                    int n = RandomAccess.Read(h, buf[got..len], start + pos + got);
                    if (n <= 0) throw new IOException("The USB drive stopped returning data while it was being read back.");
                    got += n;
                }
                sha.AppendData(buf[..want]);
                pos += want;
                progress?.Invoke(pos);
            }
            return Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
        }
        finally { NativeMemory.AlignedFree(mem); }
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
