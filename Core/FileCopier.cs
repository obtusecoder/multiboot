using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace MultiBootUSB.Core;

/// <summary>A file written to the stick and the SHA-256 of what was written.</summary>
public record WrittenFile(string Path, long Length, string Sha256);

/// <summary>
/// Copies files to the stick while working out each file's SHA-256, then reads them
/// back from the stick to check they match ("verify after writing").
/// </summary>
public class FileCopier
{
    const int Chunk = 8 * 1024 * 1024;
    // Two buffers: one is written to the stick (and hashed) while the next is read from the ISO
    readonly byte[] bufA = new byte[Chunk], bufB = new byte[Chunk];

    public List<WrittenFile> Written { get; } = new();
    public long BytesDone { get; private set; }
    public event Action<long>? Progress;

    /// <summary>The file about to be written (its full path on the stick).</summary>
    public event Action<string>? FileStarted;

    /// <summary>Changes made to a file's contents on the way (used to update volume labels).</summary>
    public Func<string, byte[], byte[]?>? Patch { get; set; }

    /// <summary>Copies one file. If Patch changes it, the changed version is written.</summary>
    public void Copy(string src, string dst, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
        var info = new FileInfo(src);
        FileStarted?.Invoke(dst);

        if (Patch != null && info.Length <= 1024 * 1024 && IsConfigFile(src))
        {
            byte[] data = File.ReadAllBytes(src);
            byte[]? changed = Patch(src, data);
            if (changed != null)
            {
                File.WriteAllBytes(dst, changed);
                Finish(dst, changed.Length, SHA256.HashData(changed), info.Length);
                return;
            }
        }

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long total = 0;
        using (var input = new FileStream(src, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.SequentialScan))
        using (var output = new FileStream(dst, new FileStreamOptions
               {
                   Mode = FileMode.Create, Access = FileAccess.Write, Share = FileShare.None, BufferSize = 0,
                   // Space for the whole file is reserved first, so it's laid out in one piece instead of grown chunk by chunk
                   PreallocationSize = info.Length,
               }))
        {
            // Reading the next chunk, writing this one and adding it to the SHA-256 all happen at once,
            // so the stick (the slow part) is kept busy instead of waiting for the other two
            byte[] cur = bufA, next = bufB;
            int n = input.Read(cur, 0, Chunk);
            while (n > 0)
            {
                ct.ThrowIfCancellationRequested();
                byte[] c = cur, nx = next;
                int len = n;
                var hashing = Task.Run(() => hash.AppendData(c, 0, len));
                var reading = Task.Run(() => input.Read(nx, 0, Chunk));
                try { output.Write(c, 0, len); }
                finally { try { Task.WaitAll(hashing, reading); } catch { /* their own errors are raised just below */ } }
                hashing.GetAwaiter().GetResult();
                int m = reading.GetAwaiter().GetResult();
                total += len;
                BytesDone += len;
                Progress?.Invoke(BytesDone);
                (cur, next) = (next, cur);
                n = m;
            }
        }
        Finish(dst, total, hash.GetHashAndReset(), 0);
    }

    /// <summary>Writes a small file made in memory (menu, marker, settings).</summary>
    public void WriteBytes(string dst, byte[] data)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
        File.WriteAllBytes(dst, data);
        Finish(dst, data.Length, SHA256.HashData(data), 0);
    }

    void Finish(string dst, long length, byte[] sha, long progressBytes)
    {
        // Files on an ISO are read-only; clear that so the stick can be wiped/edited later
        File.SetAttributes(dst, FileAttributes.Normal);
        Written.Add(new WrittenFile(dst, length, Convert.ToHexString(sha).ToLowerInvariant()));
        if (progressBytes > 0)
        {
            BytesDone += progressBytes;
            Progress?.Invoke(BytesDone);
        }
    }

    /// <summary>
    /// Reads every written file back from the stick and compares its SHA-256 with what was
    /// written. Reads bypass Windows' memory cache, so the data really comes from the stick.
    /// Returns the files that don't match (empty = all good).
    /// </summary>
    public static List<string> Verify(IEnumerable<WrittenFile> files, Action<long>? progress, Action<string>? log,
                                      Action<string>? fileStarted = null, CancellationToken ct = default)
    {
        var bad = new List<string>();
        long done = 0;
        bool warnedCache = false;
        foreach (var f in files)
        {
            ct.ThrowIfCancellationRequested();
            fileStarted?.Invoke(f.Path);
            try
            {
                var (len, sha) = ReadBack(f.Path, b => { done += b; progress?.Invoke(done); }, ref warnedCache, log);
                if (len != f.Length || sha != f.Sha256) bad.Add(f.Path);
            }
            catch (Exception ex)
            {
                bad.Add($"{f.Path} ({ex.Message})");
            }
        }
        return bad;
    }

    const FileOptions NoBuffering = (FileOptions)0x20000000;   // FILE_FLAG_NO_BUFFERING

    static unsafe (long, string) ReadBack(string path, Action<long> onBytes, ref bool warnedCache, Action<string>? log)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long total = 0;

        Microsoft.Win32.SafeHandles.SafeFileHandle handle;
        bool direct = true;
        try
        {
            handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read, NoBuffering);
        }
        catch (ArgumentException)
        {
            // Shouldn't happen on Windows, but if uncached reads aren't allowed, fall back
            direct = false;
            handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (!warnedCache)
            {
                log?.Invoke("    (Note: reading back through Windows' cache; the check is less strict.)");
                warnedCache = true;
            }
        }

        // Uncached reads need a buffer lined up on a sector boundary; 4096 suits every drive.
        // Two buffers: the next chunk is read from the stick while this one is added to the SHA-256.
        IntPtr memA = (IntPtr)NativeMemory.AlignedAlloc(Chunk, 4096), memB = (IntPtr)NativeMemory.AlignedAlloc(Chunk, 4096);
        try
        {
            using (handle)
            {
                long length = RandomAccess.GetLength(handle);
                var h = handle;
                int ReadAt(IntPtr mem, long offset) => RandomAccess.Read(h, new Span<byte>((void*)mem, Chunk), offset);
                IntPtr cur = memA, next = memB;
                int read = length > 0 ? ReadAt(cur, 0) : 0;
                while (read > 0 && total < length)
                {
                    int use = (int)Math.Min(read, length - total);
                    bool more = !(read < Chunk && direct) && total + use < length;
                    long nextOffset = total + use;
                    IntPtr nx = next;
                    var reading = more ? Task.Run(() => ReadAt(nx, nextOffset)) : Task.FromResult(0);
                    try { hash.AppendData(new ReadOnlySpan<byte>((void*)cur, use)); }
                    finally { try { reading.Wait(); } catch { /* raised just below */ } }
                    total += use;
                    onBytes(use);
                    read = reading.GetAwaiter().GetResult();
                    (cur, next) = (next, cur);
                }
            }
        }
        finally
        {
            NativeMemory.AlignedFree((void*)memA);
            NativeMemory.AlignedFree((void*)memB);
        }
        return (total, Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant());
    }

    /// <summary>
    /// Some Linux ISOs (Fedora and others) find their files by the ISO's volume label, written
    /// into their boot config files. FAT32 labels are at most 11 characters and upper case, so
    /// the stick's label can differ. This rewrites the old label to the new one in those files.
    /// Returns null when the file doesn't need changing.
    /// </summary>
    /// <summary>Boot config files that may mention the volume label (only these are ever changed).</summary>
    public static bool IsConfigFile(string fileName)
    {
        string ext = Path.GetExtension(fileName);
        return ext.Equals(".cfg", StringComparison.OrdinalIgnoreCase) || ext.Equals(".conf", StringComparison.OrdinalIgnoreCase);
    }

    public static byte[]? ReplaceLabel(string fileName, byte[] data, string oldLabel, string newLabel)
    {
        if (string.IsNullOrEmpty(oldLabel) || oldLabel == newLabel) return null;
        if (!IsConfigFile(fileName)) return null;

        // Latin-1 maps every byte to one character and back, so nothing else in the file changes
        string text = Encoding.Latin1.GetString(data);
        string result = text;
        foreach (var variant in new[] { oldLabel.Replace(" ", "\\x20"), oldLabel.Replace(" ", "\\040"), oldLabel }.Distinct())
            result = result.Replace(variant, newLabel, StringComparison.Ordinal);
        return result == text ? null : Encoding.Latin1.GetBytes(result);
    }
}
