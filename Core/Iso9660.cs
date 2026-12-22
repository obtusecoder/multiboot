using System.Text;

namespace MultiBootUSB.Core;

/// <summary>
/// Reads one file out of an ISO image by its path, using the long names Linux ISOs carry (Rock Ridge).
/// Used for a whole ISO written to a partition: Windows can't open that partition, so its kernel is read this way.
/// </summary>
public static class Iso9660
{
    const int Sector = 2048;
    const long LargestFile = 200L << 20;

    /// <summary>The file's contents, or null if it isn't there (or isn't a plain file). read(offset, length) reads the image.</summary>
    public static byte[]? ReadFile(Func<long, int, byte[]> read, string path)
    {
        byte[] pvd = read(16 * Sector, Sector);
        if (pvd[0] != 1 || Encoding.ASCII.GetString(pvd, 1, 5) != "CD001") return null;
        var (at, size, dir) = Extent(pvd, 156);
        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        foreach (var part in parts)
        {
            if (!dir || Find(read, at, size, part) is not { } next) return null;
            (at, size, dir) = next;
        }
        if (dir || size <= 0 || size > LargestFile) return null;
        return read(at, (int)size);
    }

    static (long At, long Size, bool Dir) Extent(byte[] b, int o) =>
        (BitConverter.ToUInt32(b, o + 2) * (long)Sector, BitConverter.ToUInt32(b, o + 10), (b[o + 25] & 2) != 0);

    static (long, long, bool)? Find(Func<long, int, byte[]> read, long at, long size, string name)
    {
        if (size <= 0 || size > 16 << 20) return null;
        byte[] d = read(at, (int)size);
        (long, long, bool)? plain = null;
        for (int o = 0; o < d.Length;)
        {
            int len = d[o];
            if (len == 0) { o = (o / Sector + 1) * Sector; continue; }   // records never cross a sector
            if (len < 34 || o + len > d.Length) return null;
            int nameLen = d[o + 32];
            string iso = Encoding.ASCII.GetString(d, o + 33, Math.Min(nameLen, len - 33));
            int extra = o + 33 + nameLen + (nameLen % 2 == 0 ? 1 : 0);
            string? longName = RockRidgeName(read, d, extra, o + len);
            if (longName != null ? longName == name : iso.Split(';')[0].TrimEnd('.').Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                if (longName != null) return Extent(d, o);
                plain ??= Extent(d, o);
            }
            o += len;
        }
        return plain;
    }

    /// <summary>The "NM" name in a directory record's extra area, following "CE" to where it continues.</summary>
    static string? RockRidgeName(Func<long, int, byte[]> read, byte[] b, int from, int to)
    {
        var name = new StringBuilder();
        bool found = false;
        for (int hop = 0; hop < 8; hop++)
        {
            (long At, int Len)? more = null;
            for (int o = from; o + 4 <= to;)
            {
                int len = b[o + 2];
                if (len < 4 || o + len > to) break;
                if (b[o] == 'N' && b[o + 1] == 'M' && len >= 5 && (b[o + 4] & 6) == 0) { name.Append(Encoding.UTF8.GetString(b, o + 5, len - 5)); found = true; }
                else if (b[o] == 'C' && b[o + 1] == 'E' && len >= 28)
                    more = (BitConverter.ToUInt32(b, o + 4) * (long)Sector + BitConverter.ToUInt32(b, o + 12), BitConverter.ToInt32(b, o + 20));
                o += len;
            }
            if (more is not { } m || m.Len <= 0 || m.Len > Sector * 4) break;
            b = read(m.At, m.Len);
            from = 0;
            to = b.Length;
        }
        return found ? name.ToString() : null;
    }
}
