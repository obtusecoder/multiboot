using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace MultiBootUSB.Core;

/// <summary>
/// Checks a USB drive really holds what it claims (fake drives report e.g. 128 GB but keep only
/// 16 GB, then silently lose data). The whole drive is erased, filled with data that is different
/// at every position, and read back. Like H2testw, but for the whole drive at once.
/// </summary>
public class CapacityTest
{
    public record Result(bool Ok, long TestedBytes, long GoodBytes, long? FirstBadOffset, double WriteMBps, double ReadMBps, string Summary);

    const int Chunk = 4 * 1024 * 1024;
    public event Action<string>? Log;
    /// <summary>Phase ("Writing"/"Reading"), bytes done, bytes in total.</summary>
    public event Action<string, long, long>? Progress;

    /// <summary>The test data for one chunk: depends on its position and this run, so a drive that
    /// wraps round (stores position X at position Y) or keeps old data is caught.</summary>
    public static void Fill(Span<ulong> words, long offset, ulong run)
    {
        ulong x = (ulong)offset ^ run ^ 0x9E3779B97F4A7C15UL;
        for (int i = 0; i < words.Length; i++)
        {
            // splitmix64: fast and different for every 8 bytes
            x += 0x9E3779B97F4A7C15UL;
            ulong z = x;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            words[i] = z ^ (z >> 31);
        }
    }

    /// <summary>Erases the drive, writes it all, reads it all back. The drive is left empty (GPT, no partitions).</summary>
    public unsafe Result Run(UsbDisk disk, CancellationToken ct)
    {
        Log?.Invoke($"Testing {disk}: the whole drive is erased, written and read back.");
        DiskService.WipeToGpt(disk.Number);
        long size = disk.SizeBytes / Chunk * Chunk;
        ulong run = (ulong)Random.Shared.NextInt64();
        void* mem = NativeMemory.AlignedAlloc(Chunk, 4096);
        void* want = NativeMemory.AlignedAlloc(Chunk, 4096);
        long written = 0, good = 0;
        long? bad = null;
        double wSpeed = 0, rSpeed = 0;
        try
        {
            using SafeFileHandle h = RawDisk.Open($@"\\.\PhysicalDrive{disk.Number}");
            var buf = new Span<byte>(mem, Chunk);
            var sw = Stopwatch.StartNew();
            try
            {
                for (long pos = 0; pos < size; pos += Chunk)
                {
                    ct.ThrowIfCancellationRequested();
                    Fill(MemoryMarshal.Cast<byte, ulong>(buf), pos, run);
                    RandomAccess.Write(h, buf, pos);
                    written = pos + Chunk;
                    Progress?.Invoke("Writing", written, size);
                }
                RandomAccess.FlushToDisk(h);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log?.Invoke($"    Writing stopped at {Format.Size(written)}: {ex.Message}");
            }
            wSpeed = written / 1048576.0 / Math.Max(0.001, sw.Elapsed.TotalSeconds);
            Log?.Invoke($"    Written {Format.Size(written)} at {wSpeed:0.0} MB/s. Reading it back...");

            sw.Restart();
            var expect = new Span<byte>(want, Chunk);
            for (long pos = 0; pos < written; pos += Chunk)
            {
                ct.ThrowIfCancellationRequested();
                int got;
                try { got = RandomAccess.Read(h, buf, pos); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Log?.Invoke($"    Reading failed at {Format.Size(pos)}: {ex.Message}");
                    bad ??= pos;
                    break;
                }
                Fill(MemoryMarshal.Cast<byte, ulong>(expect), pos, run);
                if (got != Chunk || !buf.SequenceEqual(expect))
                {
                    bad ??= pos;
                    // Keep counting the good parts after it, so a damaged spot shows as such rather than as a fake size
                }
                else good += Chunk;
                Progress?.Invoke("Reading", pos + Chunk, written);
            }
            rSpeed = written / 1048576.0 / Math.Max(0.001, sw.Elapsed.TotalSeconds);
        }
        finally
        {
            NativeMemory.AlignedFree(mem);
            NativeMemory.AlignedFree(want);
            try { DiskService.WipeToGpt(disk.Number); } catch (Exception ex) { Log?.Invoke("(Couldn't clear the test data: " + ex.Message + ")"); }
        }

        bool ok = bad == null && written == size;
        string summary = ok
            ? $"OK: all {Format.Size(size)} stored and read back correctly. Writes {wSpeed:0} MB/s, reads {rSpeed:0} MB/s."
            : bad is long b && good <= b + Chunk
                ? $"FAKE OR FAULTY: only the first {Format.Size(b)} of the claimed {Format.Size(disk.SizeBytes)} hold data. Don't use this drive."
                : $"FAULTY: {Format.Size(size - good)} of {Format.Size(size)} didn't read back correctly (first at {Format.Size(bad ?? written)}). Don't use this drive.";
        Log?.Invoke(summary);
        return new Result(ok, size, good, bad, wSpeed, rSpeed, summary);
    }
}
