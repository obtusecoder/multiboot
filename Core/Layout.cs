namespace MultiBootUSB.Core;

/// <summary>
/// Works out where new partitions go. Free space is found between existing partitions
/// (and after the last one), and each new partition goes in the first gap big enough.
/// Everything is lined up on 1 MiB boundaries, like Windows does itself.
/// </summary>
public static class Layout
{
    const long MiB = Format.MiB;

    public readonly record struct Extent(long Start, long End)
    {
        public long Length => End - Start;
    }

    /// <summary>Space a partition needs for an ISO (its files + a small margin).</summary>
    public static long PartitionBytes(long contentBytes)
    {
        long bytes = (long)(contentBytes * 1.03) + 64 * MiB;
        return RoundUp(bytes);
    }

    public static long RoundUp(long v) => (v + MiB - 1) / MiB * MiB;
    static long RoundDown(long v) => v / MiB * MiB;

    /// <summary>
    /// Free extents on a GPT disk of this size, given the partitions that will stay.
    /// The first and last MiB hold the GPT tables and are never used.
    /// </summary>
    public static List<Extent> FreeExtents(long diskSize, IEnumerable<(long Offset, long Size)> used)
    {
        long first = MiB;
        long last = RoundDown(diskSize - MiB);
        var free = new List<Extent>();
        long pos = first;
        foreach (var (off, size) in used.OrderBy(u => u.Offset))
        {
            long start = RoundUp(pos);
            long end = RoundDown(off);
            if (end - start >= MiB) free.Add(new Extent(start, end));
            pos = Math.Max(pos, off + size);
        }
        long tailStart = RoundUp(pos);
        if (last - tailStart >= MiB) free.Add(new Extent(tailStart, last));
        return free;
    }

    /// <summary>
    /// Takes space for a partition from the first gap that fits. Returns its offset,
    /// or null if no single gap is big enough. The free list is updated.
    /// </summary>
    public static long? Take(List<Extent> free, long size)
    {
        for (int i = 0; i < free.Count; i++)
        {
            if (free[i].Length < size) continue;
            long start = free[i].Start;
            var rest = new Extent(start + size, free[i].End);
            if (rest.Length >= MiB) free[i] = rest; else free.RemoveAt(i);
            return start;
        }
        return null;
    }

    public static long Largest(IEnumerable<Extent> free) => free.Select(f => f.Length).DefaultIfEmpty(0).Max();
}
