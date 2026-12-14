namespace MultiBootUSB.Core;

/// <summary>One line of the boot menu in a plan: an ISO already on the stick, a new one, or a replacement.</summary>
public class PlanEntry
{
    public string Id { get; set; } = "";
    public string MenuName { get; set; } = "";

    /// <summary>What's on the stick now (null for a new ISO).</summary>
    public StickEntry? Existing { get; set; }

    /// <summary>The ISO to write (a new one, or the replacement for an existing one).</summary>
    public IsoImage? NewIso { get; set; }

    public bool IsNew => Existing == null;
    public bool IsReplace => Existing != null && NewIso != null;
    public bool NeedsWrite => NewIso != null;

    public long NeededBytes => NewIso != null ? Layout.PartitionBytes(NewIso.OnStickBytes) : Existing!.PartitionBytes;

    public string StatusText => IsNew ? "New" : IsReplace ? "Replace" : "On stick";
    public string HashText => Format.Hash(NewIso?.HashStatus ?? Existing!.HashStatus);
    public string SizeText => Format.Size(NewIso?.ContentBytes ?? Existing!.ContentBytes);
    public string FileText => NewIso?.Path ?? Existing!.IsoFileName;
}

/// <summary>Where new partitions will go, worked out before anything is changed.</summary>
public class SpacePlan
{
    public long? BootOffset { get; set; }
    public long? ToolsOffset { get; set; }   // set when a tools partition is created or recreated
    public Dictionary<string, long> NewOffsets { get; } = new();   // entry id -> offset
    public HashSet<string> InPlace { get; } = new();               // replaced inside their current partition
    public List<string> Errors { get; } = new();
    public List<Layout.Extent> FreeAfter { get; set; } = new();
}

/// <summary>
/// Everything that will happen to a stick: a fresh build (the whole drive is erased) or
/// changes to an existing stick (only the ISOs that change are touched).
/// </summary>
public class StickPlan
{
    public const int BootPartitionMiB = 64;
    public const long Fat32MaxVolume = 32L * 1024 * Format.MiB;   // Windows won't format FAT32 above 32 GB
    const int MaxEntries = 20;                             // each needs a drive letter while writing

    public UsbDisk Disk { get; init; } = new();
    public bool Fresh { get; init; }
    public StickStore.OpenStick? Opened { get; init; }

    public List<PlanEntry> Entries { get; } = new();
    public List<StickEntry> Removed { get; } = new();
    public int? TimeoutSeconds { get; set; }
    public string MenuTitle { get; set; } = StickManifest.DefaultMenuTitle;

    /// <summary>Wanted size of the tools partition; 0 = none.</summary>
    public long ToolsBytes { get; set; }

    /// <summary>The tools partition on the stick now (null if none).</summary>
    public PartInfo? ExistingTools =>
        Opened?.Manifest.ToolsPartitionGuid is string g
            ? Opened.Partitions.FirstOrDefault(p => p.Guid.Equals(g, StringComparison.OrdinalIgnoreCase))
            : null;

    /// <summary>Space the files on the existing tools partition use (0 if none).</summary>
    public long ToolsUsedBytes => Opened?.ToolsUsedBytes ?? 0;

    /// <summary>True when the tools partition is being created, resized or removed.</summary>
    public bool ToolsChanged => Layout.RoundUp(ToolsBytes) != (ExistingTools?.Size ?? 0);

    public const long MinToolsBytes = 512 * Format.MiB;
    public string? DefaultEntryId { get; set; }

    public static StickPlan NewStick(UsbDisk disk) => new() { Disk = disk, Fresh = true };

    public static StickPlan FromStick(UsbDisk disk, StickStore.OpenStick stick)
    {
        var plan = new StickPlan { Disk = disk, Fresh = false, Opened = stick };
        foreach (var e in stick.Manifest.Entries)
            plan.Entries.Add(new PlanEntry { Id = e.Id, MenuName = e.MenuName, Existing = e });
        plan.TimeoutSeconds = stick.Manifest.TimeoutSeconds;
        plan.MenuTitle = string.IsNullOrWhiteSpace(stick.Manifest.MenuTitle) ? StickManifest.DefaultMenuTitle : stick.Manifest.MenuTitle;
        plan.ToolsBytes = plan.ExistingTools?.Size ?? 0;
        plan.DefaultEntryId = stick.Manifest.DefaultEntryId;
        return plan;
    }

    public static string NewId() => Guid.NewGuid().ToString("N")[..16];

    public PlanEntry Add(IsoImage iso)
    {
        var e = new PlanEntry { Id = NewId(), MenuName = iso.DefaultMenuName, NewIso = iso };
        Entries.Add(e);
        return e;
    }

    public void Remove(PlanEntry e)
    {
        Entries.Remove(e);
        if (e.Existing != null) Removed.Add(e.Existing);
        if (DefaultEntryId == e.Id) DefaultEntryId = null;
    }

    /// <summary>
    /// Swaps in a newer ISO. A menu name the user typed is kept; a name that was just the
    /// old ISO's file name becomes the new ISO's file name.
    /// </summary>
    public void Replace(PlanEntry e, IsoImage iso)
    {
        string oldFileName = e.NewIso?.DefaultMenuName
            ?? Path.GetFileNameWithoutExtension(e.Existing?.IsoFileName ?? "");
        if (e.MenuName == oldFileName) e.MenuName = iso.DefaultMenuName;
        e.NewIso = iso;
    }

    /// <summary>Undoes a pending replacement, keeping what's on the stick.</summary>
    public void CancelReplace(PlanEntry e)
    {
        if (!e.IsReplace) return;
        if (e.MenuName == e.NewIso!.DefaultMenuName) e.MenuName = e.Existing!.MenuName;
        e.NewIso = null;
    }

    public void Move(PlanEntry e, int delta)
    {
        int i = Entries.IndexOf(e);
        int j = Math.Clamp(i + delta, 0, Entries.Count - 1);
        if (i < 0 || i == j) return;
        Entries.RemoveAt(i);
        Entries.Insert(j, e);
    }

    /// <summary>True when applying would change something on an existing stick.</summary>
    public bool HasChanges
    {
        get
        {
            if (Fresh) return Entries.Count > 0 || ToolsBytes > 0;
            var m = Opened!.Manifest;
            if (Removed.Count > 0 || Entries.Any(e => e.NeedsWrite)) return true;
            if (!Entries.Select(e => e.Id).SequenceEqual(m.Entries.Select(e => e.Id))) return true;
            if (Entries.Any(e => e.MenuName != e.Existing!.MenuName)) return true;
            if (GrubConfig.CleanTitle(MenuTitle) != GrubConfig.CleanTitle(m.MenuTitle)) return true;
            if (ToolsChanged) return true;
            return TimeoutSeconds != m.TimeoutSeconds || EffectiveDefault != (m.DefaultEntryId ?? m.Entries.FirstOrDefault()?.Id);
        }
    }

    /// <summary>The entry that starts by default: the chosen one, or the first.</summary>
    public string? EffectiveDefault =>
        Entries.Any(e => e.Id == DefaultEntryId) ? DefaultEntryId : Entries.FirstOrDefault()?.Id;

    /// <summary>
    /// Works out where every new or moved partition goes. Partitions that stay are never
    /// moved. A replacement goes into its current partition if it fits; otherwise that
    /// partition is removed and the new one goes in the first gap big enough.
    /// </summary>
    public SpacePlan PlanSpace(List<PartInfo>? currentPartitions = null)
    {
        var sp = new SpacePlan();
        // The real layout when given (e.g. straight after erasing); otherwise what the plan knows
        var parts = currentPartitions ?? (Fresh ? new List<PartInfo>() : Opened!.Partitions);
        var dropping = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in Removed) dropping.Add(r.PartitionGuid);

        var requests = new List<PlanEntry>();
        foreach (var e in Entries.Where(e => e.NeedsWrite))
        {
            if (e.IsReplace)
            {
                var part = parts.FirstOrDefault(p => p.Guid.Equals(e.Existing!.PartitionGuid, StringComparison.OrdinalIgnoreCase));
                if (part != null && part.Size >= e.NeededBytes)
                {
                    sp.InPlace.Add(e.Id);
                    continue;
                }
                dropping.Add(e.Existing!.PartitionGuid);
            }
            requests.Add(e);
        }

        // A tools partition that changes size is recreated at the end (its files are moved via this PC)
        if (!Fresh && ExistingTools != null && ToolsChanged) dropping.Add(ExistingTools.Guid);

        var stay = parts.Where(p => !dropping.Contains(p.Guid)).Select(p => (p.Offset, p.Size));
        var free = Layout.FreeExtents(Disk.SizeBytes, stay);

        if (Fresh)
        {
            sp.BootOffset = Layout.Take(free, BootPartitionMiB * Format.MiB);
            if (sp.BootOffset == null) sp.Errors.Add("The USB drive is too small.");
        }

        // Tools partition first, at the very end, so the ISOs fill from the start
        long tools = Layout.RoundUp(ToolsBytes);
        if (tools > 0 && (Fresh || ToolsChanged))
        {
            sp.ToolsOffset = Layout.TakeEnd(free, tools, Disk.SizeBytes);
            if (sp.ToolsOffset == null)
                sp.Errors.Add($"Not enough room at the end of the stick for a {Format.Size(tools)} tools partition " +
                              $"(there's {Format.Size(Layout.TailFree(free, Disk.SizeBytes))}). Make it smaller.");
        }

        foreach (var e in requests)
        {
            long? off = Layout.Take(free, e.NeededBytes);
            if (off == null)
                sp.Errors.Add($"Not enough free space for \"{e.MenuName}\": it needs {Format.Size(e.NeededBytes)}, " +
                              $"the largest free space is {Format.Size(Layout.Largest(free))}.");
            else
                sp.NewOffsets[e.Id] = off.Value;
        }
        sp.FreeAfter = free;
        return sp;
    }

    /// <summary>
    /// The biggest tools partition possible with the ISOs in this plan (they fill from the start,
    /// the tools partition takes what's left at the end).
    /// </summary>
    public long MaxToolsBytes()
    {
        long keep = ToolsBytes;
        ToolsBytes = 0;
        try
        {
            var sp = PlanSpace();
            // An existing tools partition is dropped when ToolsBytes = 0; its space counts as free
            return Math.Max(0, Layout.TailFree(sp.FreeAfter, Disk.SizeBytes) / Format.MiB * Format.MiB);
        }
        finally { ToolsBytes = keep; }
    }

    /// <summary>One coloured block of the partition map: the stick as it will be after the changes.</summary>
    public record MapBlock(long Offset, long Size, string Name, string Kind);   // Kind: boot, iso, new, tools, free, other

    public List<MapBlock> Preview()
    {
        var sp = PlanSpace();
        var blocks = new List<MapBlock>();
        var parts = Fresh ? new List<PartInfo>() : Opened!.Partitions;
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!Fresh)
        {
            names[Opened!.BootPartition.Guid] = "Boot menu";
            foreach (var e in Entries.Where(e => e.Existing != null)) names[e.Existing!.PartitionGuid] = GrubConfig.CleanName(e.MenuName);
        }
        var dropping = new HashSet<string>(Removed.Select(r => r.PartitionGuid), StringComparer.OrdinalIgnoreCase);
        foreach (var e in Entries.Where(e => e.IsReplace && !sp.InPlace.Contains(e.Id))) dropping.Add(e.Existing!.PartitionGuid);
        if (!Fresh && ExistingTools != null && ToolsChanged) dropping.Add(ExistingTools.Guid);

        foreach (var p in parts.Where(p => !dropping.Contains(p.Guid)))
        {
            bool isTools = ExistingTools != null && p.Guid.Equals(ExistingTools.Guid, StringComparison.OrdinalIgnoreCase);
            bool isBoot = !Fresh && p.Guid.Equals(Opened!.BootPartition.Guid, StringComparison.OrdinalIgnoreCase);
            var inPlace = Entries.FirstOrDefault(e => e.IsReplace && sp.InPlace.Contains(e.Id) && e.Existing!.PartitionGuid.Equals(p.Guid, StringComparison.OrdinalIgnoreCase));
            string kind = isBoot ? "boot" : isTools ? "tools" : inPlace != null ? "new" : names.ContainsKey(p.Guid) ? "iso" : "other";
            string name = isTools ? "Tools" : inPlace != null ? GrubConfig.CleanName(inPlace.MenuName) : names.TryGetValue(p.Guid, out var n) ? n : "Windows partition";
            blocks.Add(new MapBlock(p.Offset, p.Size, name, kind));
        }
        if (sp.BootOffset is long b) blocks.Add(new MapBlock(b, BootPartitionMiB * Format.MiB, "Boot menu", "boot"));
        foreach (var e in Entries.Where(e => sp.NewOffsets.ContainsKey(e.Id)))
            blocks.Add(new MapBlock(sp.NewOffsets[e.Id], e.NeededBytes, GrubConfig.CleanName(e.MenuName), "new"));
        if (sp.ToolsOffset is long t) blocks.Add(new MapBlock(t, Layout.RoundUp(ToolsBytes), "Tools", "tools"));
        foreach (var f in sp.FreeAfter) blocks.Add(new MapBlock(f.Start, f.Length, "Free", "free"));
        return blocks.OrderBy(x => x.Offset).ToList();
    }

    /// <summary>
    /// Checks the plan before anything is touched. With full = true it also checks where
    /// the ISO files are stored (slower; done before building).
    /// </summary>
    public List<string> Validate(bool full)
    {
        var problems = new List<string>();
        if (Fresh && Entries.Count == 0) problems.Add("Add at least one ISO.");
        if (Entries.Count > MaxEntries) problems.Add($"Too many ISOs (the most is {MaxEntries}).");

        foreach (var e in Entries)
        {
            if (GrubConfig.CleanName(e.MenuName).Length == 0)
                problems.Add("Every menu entry needs a name.");
            if (e.NewIso is { } iso)
            {
                if (iso.HashStatus == HashStatus.Mismatch)
                    problems.Add($"{iso.FileName} does not match its expected SHA-256 ({iso.ExpectedSource}). " +
                                 "The file may be damaged or not the real one. Download it again, or correct the hash.");
                foreach (var problem in iso.Setup.Validate()) problems.Add($"{iso.FileName}: {problem}");
                foreach (var folder in iso.Setup.DriverFolders)
                    if (!Directory.Exists(folder))
                        problems.Add($"{iso.FileName}: driver folder not found: {folder}");
                    else if (!Directory.EnumerateFiles(folder, "*.inf", SearchOption.AllDirectories).Any())
                        problems.Add($"{iso.FileName}: no drivers (.inf files) in {folder}");
                if (e.NeededBytes > Fat32MaxVolume)
                    problems.Add($"{iso.FileName} is too large for a single FAT32 partition (over 32 GB).");
            }
        }

        var dupes = Entries.Where(e => e.NewIso != null)
            .GroupBy(e => e.NewIso!.Path, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1);
        foreach (var d in dupes) problems.Add($"{Path.GetFileName(d.Key)} has been added more than once.");

        if (!Fresh)
        {
            foreach (var e in Entries.Where(e => !e.NeedsWrite))
                if (!Opened!.Partitions.Any(p => p.Guid.Equals(e.Existing!.PartitionGuid, StringComparison.OrdinalIgnoreCase)))
                    problems.Add($"The partition for \"{e.MenuName}\" is missing from the stick. Remove that entry or replace its ISO.");
        }

        if (ToolsBytes > 0 && ToolsBytes < MinToolsBytes) problems.Add($"The tools partition must be at least {Format.Size(MinToolsBytes)}.");
        if (!Fresh && ExistingTools != null && ToolsChanged && ToolsBytes > 0 && ToolsBytes < ToolsUsedBytes + 256 * Format.MiB)
            problems.Add($"The files on the tools partition use {Format.Size(ToolsUsedBytes)}, so it can't be made smaller than " +
                         $"{Format.Size(Layout.RoundUp(ToolsUsedBytes + 256 * Format.MiB))}.");
        problems.AddRange(PlanSpace().Errors);

        var newIsos = Entries.Where(e => e.NewIso != null).Select(e => e.NewIso!).ToList();
        if (full && newIsos.Count > 0)
        {
            var map = DiskService.DiskNumbersByLetter();
            foreach (var iso in newIsos)
            {
                if (DiskService.DiskOf(iso.Path, map) == Disk.Number)
                    problems.Add($"{iso.FileName} is stored on the USB drive being written to. " +
                                 "Copy it to this PC first.");
            }
        }
        return problems.Distinct().ToList();
    }
}
