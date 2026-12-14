using System.Buffers.Binary;
using System.Text;

namespace MultiBootUSB.Core;

/// <summary>
/// Makes an empty ext4 filesystem (Windows can't), for Ubuntu's saved files. Only what Ubuntu
/// needs: 4 KiB blocks, a journal (so a stick pulled out without shutting down stays safe),
/// extents, a root folder and lost+found. Returns the areas to write; everything else in the
/// partition is left as it is (it's free space to the filesystem).
/// </summary>
public static class ExtFs
{
    /// <summary>An area to write, relative to the start of the partition. Data null = zeros.</summary>
    public record Region(long Offset, long Length, byte[]? Data);

    public const int BlockSize = 4096;
    const int BlocksPerGroup = 32768;          // one block bitmap block
    const int InodeSize = 256;
    const int InodesPerGroup = 2048;           // one inode per 64 KiB, like mke2fs's "largefile" setting
    const int InodeTableBlocks = InodesPerGroup * InodeSize / BlockSize;
    const int RootIno = 2, JournalIno = 8, LostFoundIno = 11, FirstIno = 11;
    public const long MinBytes = 256 * Format.MiB;

    static bool HasSuper(long g)
    {
        if (g <= 1) return true;
        foreach (int b in new[] { 3, 5, 7 })
        {
            long n = g;
            while (n % b == 0) n /= b;
            if (n == 1) return true;
        }
        return false;
    }

    public static List<Region> Build(long partitionBytes, string label, Guid uuid, Guid hashSeed, uint now)
    {
        if (partitionBytes < MinBytes) throw new ArgumentException($"The partition must be at least {Format.Size(MinBytes)}.");
        long blocks = partitionBytes / BlockSize;
        int groups = (int)((blocks + BlocksPerGroup - 1) / BlocksPerGroup);
        int gdtBlocks = (groups * 32 + BlockSize - 1) / BlockSize;

        // A last group too small for its own bookkeeping is left out (as mke2fs does)
        long lastLen = blocks - (long)(groups - 1) * BlocksPerGroup;
        int lastOverhead = (HasSuper(groups - 1) ? 1 + gdtBlocks : 0) + 2 + InodeTableBlocks;
        if (groups > 1 && lastLen < lastOverhead + 64)
        {
            blocks -= lastLen;
            groups--;
            gdtBlocks = (groups * 32 + BlockSize - 1) / BlockSize;
        }

        long GroupStart(int g) => (long)g * BlocksPerGroup;
        long GroupLen(int g) => Math.Min(BlocksPerGroup, blocks - GroupStart(g));
        long MetaStart(int g) => GroupStart(g) + (HasSuper(g) ? 1 + gdtBlocks : 0);
        long BlockBitmap(int g) => MetaStart(g);
        long InodeBitmap(int g) => MetaStart(g) + 1;
        long InodeTable(int g) => MetaStart(g) + 2;
        long DataStart(int g) => InodeTable(g) + InodeTableBlocks;

        // Group 0's data: root folder, lost+found, then the journal
        long rootBlock = DataStart(0), lfBlock = rootBlock + 1, journalStart = rootBlock + 2;
        long room0 = GroupLen(0) - (journalStart - GroupStart(0)) - 16;
        int journalBlocks = (int)Math.Clamp(blocks / 64, 1024, 16384);
        journalBlocks = (int)Math.Min(journalBlocks, room0);
        if (journalBlocks < 1024) throw new ArgumentException("The partition is too small for a journal.");

        long usedBlocks = 0;
        var freeBlocks = new long[groups];
        for (int g = 0; g < groups; g++)
        {
            long used = DataStart(g) - GroupStart(g);
            if (g == 0) used += 2 + journalBlocks;
            freeBlocks[g] = GroupLen(g) - used;
            usedBlocks += used;
        }
        long totalFree = blocks - usedBlocks;
        long inodes = (long)InodesPerGroup * groups;

        // ---- inodes
        byte[] journalExtents = ExtentRoot(journalStart, journalBlocks);
        var itable0 = new byte[InodeTableBlocks * BlockSize];
        WriteInode(itable0.AsSpan((RootIno - 1) * InodeSize, InodeSize), 0x41ED, 3, BlockSize, 1, ExtentRoot(rootBlock, 1), now);
        WriteInode(itable0.AsSpan((LostFoundIno - 1) * InodeSize, InodeSize), 0x41C0, 2, BlockSize, 1, ExtentRoot(lfBlock, 1), now);
        WriteInode(itable0.AsSpan((JournalIno - 1) * InodeSize, InodeSize), 0x8180, 1, (long)journalBlocks * BlockSize, journalBlocks, journalExtents, now);

        // ---- superblock and group descriptors
        byte[] SuperBlock(int groupNr)
        {
            var s = new byte[1024];
            void U32(int o, uint v) => BinaryPrimitives.WriteUInt32LittleEndian(s.AsSpan(o), v);
            void U16(int o, ushort v) => BinaryPrimitives.WriteUInt16LittleEndian(s.AsSpan(o), v);
            U32(0, (uint)inodes);
            U32(4, (uint)blocks);
            U32(8, 0);                                  // no blocks kept back for root
            U32(12, (uint)totalFree);
            U32(16, (uint)(inodes - FirstIno));
            U32(20, 0);                                 // first data block (0 with 4 KiB blocks)
            U32(24, 2); U32(28, 2);                     // 4 KiB blocks and clusters
            U32(32, BlocksPerGroup); U32(36, BlocksPerGroup);
            U32(40, InodesPerGroup);
            U32(48, now);                               // last written
            U16(54, 0xFFFF);                            // no forced check by mount count
            U16(56, 0xEF53);                            // magic
            U16(58, 1);                                 // clean
            U16(60, 1);                                 // on errors: continue
            U32(64, now);                               // last checked
            U32(76, 1);                                 // dynamic revision
            U32(84, FirstIno);
            U16(88, InodeSize);
            U16(90, (ushort)groupNr);
            U32(92, 0x4 | 0x8 | 0x20);                  // has_journal, ext_attr, dir_index
            U32(96, 0x2 | 0x40);                        // filetype, extents
            U32(100, 0x1 | 0x2 | 0x40);                 // sparse_super, large_file, extra_isize
            uuid.ToByteArray().CopyTo(s, 104);
            var name = Encoding.ASCII.GetBytes(label);
            Array.Copy(name, 0, s, 120, Math.Min(16, name.Length));
            U32(224, JournalIno);
            hashSeed.ToByteArray().CopyTo(s, 236);
            s[252] = 1;                                 // half_md4 directory hashes
            s[253] = 1;                                 // journal inode's block map is backed up below
            U32(256, 0x4 | 0x8);                        // default mount options: user_xattr, acl
            U32(264, now);                              // made
            for (int i = 0; i < 15; i++) U32(268 + i * 4, BinaryPrimitives.ReadUInt32LittleEndian(journalExtents.AsSpan(i * 4)));
            U32(268 + 15 * 4, 0);
            U32(268 + 16 * 4, (uint)((long)journalBlocks * BlockSize));
            U16(348, 32); U16(350, 32);                 // extra inode size
            U32(352, 1);                                // signed directory hashes (as on x86)
            return s;
        }

        var gdt = new byte[gdtBlocks * BlockSize];
        for (int g = 0; g < groups; g++)
        {
            var d = gdt.AsSpan(g * 32, 32);
            BinaryPrimitives.WriteUInt32LittleEndian(d, (uint)BlockBitmap(g));
            BinaryPrimitives.WriteUInt32LittleEndian(d[4..], (uint)InodeBitmap(g));
            BinaryPrimitives.WriteUInt32LittleEndian(d[8..], (uint)InodeTable(g));
            BinaryPrimitives.WriteUInt16LittleEndian(d[12..], (ushort)freeBlocks[g]);
            BinaryPrimitives.WriteUInt16LittleEndian(d[14..], (ushort)(g == 0 ? InodesPerGroup - FirstIno : InodesPerGroup));
            BinaryPrimitives.WriteUInt16LittleEndian(d[16..], (ushort)(g == 0 ? 2 : 0));
        }

        var regions = new List<Region>();
        for (int g = 0; g < groups; g++)
        {
            long start = GroupStart(g);
            if (HasSuper(g))
            {
                var first = new byte[BlockSize];
                SuperBlock(g).CopyTo(first, g == 0 ? 1024 : 0);   // the main copy sits 1 KiB in
                regions.Add(new Region(start * BlockSize, BlockSize, first));
                regions.Add(new Region((start + 1) * BlockSize, gdt.Length, gdt));
            }

            // Block bitmap: metadata (and in group 0 the folders and journal) in use; past the end of the disk counts as used
            var bb = new byte[BlockSize];
            long used = DataStart(g) - start + (g == 0 ? 2 + journalBlocks : 0);
            SetBits(bb, 0, used);
            SetBits(bb, GroupLen(g), BlocksPerGroup);
            regions.Add(new Region(BlockBitmap(g) * BlockSize, BlockSize, bb));

            var ib = new byte[BlockSize];
            if (g == 0) SetBits(ib, 0, FirstIno);
            SetBits(ib, InodesPerGroup, BlockSize * 8);
            regions.Add(new Region(InodeBitmap(g) * BlockSize, BlockSize, ib));

            regions.Add(new Region(InodeTable(g) * BlockSize, (long)InodeTableBlocks * BlockSize, g == 0 ? itable0 : null));
        }

        regions.Add(new Region(rootBlock * BlockSize, BlockSize, DirBlock(RootIno, RootIno, ("lost+found", LostFoundIno))));
        regions.Add(new Region(lfBlock * BlockSize, BlockSize, DirBlock(LostFoundIno, RootIno)));

        // Journal: its superblock (big-endian), then zeros so nothing old is ever replayed
        var jsb = new byte[BlockSize];
        var j = jsb.AsSpan();
        BinaryPrimitives.WriteUInt32BigEndian(j, 0xC03B3998);
        BinaryPrimitives.WriteUInt32BigEndian(j[4..], 4);              // superblock v2
        BinaryPrimitives.WriteUInt32BigEndian(j[12..], BlockSize);
        BinaryPrimitives.WriteUInt32BigEndian(j[16..], (uint)journalBlocks);
        BinaryPrimitives.WriteUInt32BigEndian(j[20..], 1);             // first log block
        BinaryPrimitives.WriteUInt32BigEndian(j[24..], 1);             // first sequence
        uuid.ToByteArray().CopyTo(jsb, 48);
        BinaryPrimitives.WriteUInt32BigEndian(j[64..], 1);             // one user (this filesystem)
        regions.Add(new Region(journalStart * BlockSize, BlockSize, jsb));
        regions.Add(new Region((journalStart + 1) * BlockSize, (long)(journalBlocks - 1) * BlockSize, null));

        // Wipe the end of the partition too, so no older filesystem is recognised there
        long tail = Math.Max(0, (partitionBytes / BlockSize * BlockSize) - Format.MiB);
        regions.Add(new Region(tail, partitionBytes / BlockSize * BlockSize - tail, null));
        return regions.OrderBy(r => r.Offset).ToList();
    }

    static void SetBits(byte[] map, long from, long to)
    {
        for (long i = from; i < to; i++) map[i >> 3] |= (byte)(1 << (int)(i & 7));
    }

    // Extent header + one extent, as stored in an inode's i_block (60 bytes)
    static byte[] ExtentRoot(long start, int count)
    {
        var b = new byte[60];
        var s = b.AsSpan();
        BinaryPrimitives.WriteUInt16LittleEndian(s, 0xF30A);
        BinaryPrimitives.WriteUInt16LittleEndian(s[2..], 1);       // entries
        BinaryPrimitives.WriteUInt16LittleEndian(s[4..], 4);       // room for 4
        BinaryPrimitives.WriteUInt16LittleEndian(s[6..], 0);       // depth 0: leaf
        BinaryPrimitives.WriteUInt32LittleEndian(s[12..], 0);      // first file block
        BinaryPrimitives.WriteUInt16LittleEndian(s[16..], (ushort)count);
        BinaryPrimitives.WriteUInt16LittleEndian(s[18..], (ushort)(start >> 32));
        BinaryPrimitives.WriteUInt32LittleEndian(s[20..], (uint)start);
        return b;
    }

    static void WriteInode(Span<byte> d, ushort mode, ushort links, long size, long blockCount, byte[] iblock, uint now)
    {
        BinaryPrimitives.WriteUInt16LittleEndian(d, mode);
        BinaryPrimitives.WriteUInt32LittleEndian(d[4..], (uint)size);
        BinaryPrimitives.WriteUInt32LittleEndian(d[8..], now);
        BinaryPrimitives.WriteUInt32LittleEndian(d[12..], now);
        BinaryPrimitives.WriteUInt32LittleEndian(d[16..], now);
        BinaryPrimitives.WriteUInt16LittleEndian(d[26..], links);
        BinaryPrimitives.WriteUInt32LittleEndian(d[28..], (uint)(blockCount * (BlockSize / 512)));
        BinaryPrimitives.WriteUInt32LittleEndian(d[32..], 0x80000);   // uses extents
        iblock.CopyTo(d[40..]);
        BinaryPrimitives.WriteUInt32LittleEndian(d[108..], (uint)(size >> 32));
        BinaryPrimitives.WriteUInt16LittleEndian(d[128..], 32);       // extra inode size
        BinaryPrimitives.WriteUInt32LittleEndian(d[144..], now);      // created
    }

    // A folder's one block: ".", "..", then any entries (all folders here)
    static byte[] DirBlock(int self, int parent, params (string Name, int Ino)[] more)
    {
        var b = new byte[BlockSize];
        var list = new List<(string Name, int Ino)> { (".", self), ("..", parent) };
        list.AddRange(more);
        int pos = 0;
        for (int i = 0; i < list.Count; i++)
        {
            var name = Encoding.ASCII.GetBytes(list[i].Name);
            int len = i == list.Count - 1 ? BlockSize - pos : (8 + name.Length + 3) / 4 * 4;
            var s = b.AsSpan(pos);
            BinaryPrimitives.WriteUInt32LittleEndian(s, (uint)list[i].Ino);
            BinaryPrimitives.WriteUInt16LittleEndian(s[4..], (ushort)len);
            s[6] = (byte)name.Length;
            s[7] = 2;                                              // folder
            name.CopyTo(s[8..]);
            pos += len;
        }
        return b;
    }
}
