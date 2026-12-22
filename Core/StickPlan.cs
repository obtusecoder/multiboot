namespace MultiBootUSB.Core;

/// <summary>One line of the boot menu in a plan: an ISO already on the stick, a new one, or a replacement.</summary>
public class PlanEntry
{
    public string Id { get; set; } = "";
    public string MenuName { get; set; } = "";

    /// <summary>Boot menu folder ("" = top level).</summary>
    public string Folder { get; set; } = "";

    /// <summary>What's on the stick now (null for a new ISO).</summary>
    public StickEntry? Existing { get; set; }

    /// <summary>The ISO to write (a new one, or the replacement for an existing one).</summary>
    public IsoImage? NewIso { get; set; }

    public bool IsNew => Existing == null;
    public bool IsReplace => Existing != null && NewIso != null;
    public bool NeedsWrite => NewIso != null;

    public long NeededBytes => NewIso != null ? Layout.PartitionBytes(NewIso.OnStickBytes + NewIso.BlockSlackBytes) : Existing!.PartitionBytes;

    public string StatusText => IsNew ? "New" : IsReplace ? "Replace" : "On stick";
    public SecureBootStatus SecureBoot => NewIso?.SecureBoot ?? Existing!.SecureBoot;
    /// <summary>A DOS disk image: starts in legacy BIOS mode only.</summary>
    public bool WholeImage => NewIso?.WholeImage ?? Existing!.WholeImage;
    public bool LegacyImage => NewIso?.LegacyImage ?? Existing!.LegacyImage;
    public string SecureBootText => LegacyImage ? "legacy BIOS only" : SecureBoot switch
    {
        SecureBootStatus.NeedsOff => "does not support Secure Boot",
        SecureBootStatus.Signed => "Secure Boot OK",
        _ => "",
    };
    public string HashText => Format.Hash(NewIso?.HashStatus ?? Existing!.HashStatus);
    public string SizeText => Format.Size(NewIso?.ContentBytes ?? Existing!.ContentBytes);
    public string FileText => NewIso?.Path ?? Existing!.IsoFileName;

    // ---- Ubuntu saved files ("persistence")

    /// <summary>Wanted size of the saved-files partition; 0 = none.</summary>
    public long PersistBytes { get; set; }

    /// <summary>How this entry's live system starts, if it's Ubuntu-type (from the new ISO, or recorded on the stick).</summary>
    public CasperBoot? Casper => NewIso != null ? NewIso.Casper : Existing!.Casper;
    public bool CanPersist => Casper != null;

    /// <summary>Size of the saved-files partition on the stick now (0 if none).</summary>
    public long ExistingPersistBytes => Existing?.PersistPartitionGuid != null ? Existing.PersistBytes : 0;

    /// <summary>The current saved-files partition goes: turned off, resized, or the ISO is rewritten (old saved files don't suit a new ISO).</summary>
    public bool DropsPersist => Existing?.PersistPartitionGuid != null && (NeedsWrite || Layout.RoundUp(PersistBytes) != Existing.PersistBytes);

    /// <summary>A new, empty saved-files partition is made.</summary>
    public bool MakesPersist => PersistBytes > 0 && (NeedsWrite || Existing?.PersistPartitionGuid == null || Layout.RoundUp(PersistBytes) != Existing.PersistBytes);

    public bool PersistChanged => DropsPersist || MakesPersist;

    public string PersistText => PersistBytes <= 0 ? "" : $"keeps files ({Format.Size(Layout.RoundUp(PersistBytes))})";
}

/// <summary>Where new partitions will go, worked out before anything is changed.</summary>
public class SpacePlan
{
    public long? BootOffset { get; set; }
    public long? ToolsOffset { get; set; }   // set when a tools partition is created or recreated
    public Dictionary<string, long> NewOffsets { get; } = new();   // entry id -> offset
    public Dictionary<string, long> PersistOffsets { get; } = new();   // entry id -> offset of its new saved-files partition
    public HashSet<string> Dropping { get; } = new(StringComparer.OrdinalIgnoreCase);   // partitions removed by the plan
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
    public const long MinPersistBytes = 1024 * Format.MiB;

    /// <summary>Remove partitions on the stick this app didn't make (Ubuntu makes one by itself; see Casper).</summary>
    public bool RemoveForeign { get; set; }

    /// <summary>
    /// Linux partitions on the stick that this app didn't make: Ubuntu, started from the stick by
    /// versions before 0.4.3, makes one in the free space by itself.
    /// </summary>
    public List<PartInfo> ForeignPartitions
    {
        get
        {
            if (Fresh || Opened == null) return new();
            var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Opened.BootPartition.Guid };
            if (Opened.Manifest.ToolsPartitionGuid is string tg) known.Add(tg);
            foreach (var e in Opened.Manifest.Entries)
            {
                known.Add(e.PartitionGuid);
                if (e.PersistPartitionGuid != null) known.Add(e.PersistPartitionGuid);
            }
            return Opened.Partitions.Where(p => p.IsLinuxType && !known.Contains(p.Guid)).ToList();
        }
    }
    public string? DefaultEntryId { get; set; }

    public static StickPlan NewStick(UsbDisk disk) => new() { Disk = disk, Fresh = true };

    public static StickPlan FromStick(UsbDisk disk, StickStore.OpenStick stick)
    {
        var plan = new StickPlan { Disk = disk, Fresh = false, Opened = stick };
        foreach (var e in stick.Manifest.Entries)
        {
            // A saved-files partition that has gone missing counts as none (its record is cleared on the next change)
            bool hasPersist = e.PersistPartitionGuid != null &&
                              stick.Partitions.Any(p => p.Guid.Equals(e.PersistPartitionGuid, StringComparison.OrdinalIgnoreCase));
            plan.Entries.Add(new PlanEntry { Id = e.Id, MenuName = e.MenuName, Folder = e.Folder ?? "", Existing = e, PersistBytes = hasPersist ? e.PersistBytes : 0 });
        }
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
        if (iso.Casper == null) e.PersistBytes = 0;   // saved files only work with Ubuntu-type ISOs
    }

    /// <summary>Undoes a pending replacement, keeping what's on the stick.</summary>
    public void CancelReplace(PlanEntry e)
    {
        if (!e.IsReplace) return;
        if (e.MenuName == e.NewIso!.DefaultMenuName) e.MenuName = e.Existing!.MenuName;
        e.NewIso = null;
        e.PersistBytes = e.ExistingPersistBytes;
    }

    public void Move(PlanEntry e, int delta)
    {
        int i = Entries.IndexOf(e);
        int j = Math.Clamp(i + delta, 0, Entries.Count - 1);
        if (i < 0 || i == j) return;
        Entries.RemoveAt(i);
        Entries.Insert(j, e);
    }

    /// <summary>Puts back an ISO that was removed in this plan, where it was on the stick.</summary>
    public PlanEntry Restore(StickEntry removed)
    {
        Removed.Remove(removed);
        bool hasPersist = removed.PersistPartitionGuid != null &&
                          Opened?.Partitions.Any(p => p.Guid.Equals(removed.PersistPartitionGuid, StringComparison.OrdinalIgnoreCase)) == true;
        var e = new PlanEntry { Id = removed.Id, MenuName = removed.MenuName, Folder = removed.Folder ?? "", Existing = removed,
                                PersistBytes = hasPersist ? removed.PersistBytes : 0 };
        int was = Opened?.Manifest.Entries.FindIndex(x => x.Id == removed.Id) ?? -1;
        Entries.Insert(Math.Clamp(was < 0 ? Entries.Count : was, 0, Entries.Count), e);
        return e;
    }

    /// <summary>One pending change, in words, with a way to undo just that change.</summary>
    public record Change(string Text, Action Undo, bool Erases = false);

    /// <summary>
    /// Everything applying would change, one line each, so it can be listed (and undone one at a
    /// time) before anything is written. A new stick starts with "erase the drive".
    /// </summary>
    public List<Change> Changes()
    {
        var list = new List<Change>();
        string N(string s) => GrubConfig.CleanName(s);
        if (Fresh)
        {
            if (Entries.Count > 0 || ToolsBytes > 0)
                list.Add(new Change($"Erase everything on {Disk.Name} and build a new stick", () => { }, Erases: true));
            foreach (var e in Entries.ToList())
                list.Add(new Change($"Add {N(e.MenuName)}" + (e.PersistBytes > 0 ? $", keeping files ({Format.Size(Layout.RoundUp(e.PersistBytes))})" : ""),
                                    () => Remove(e)));
            if (ToolsBytes > 0) list.Add(new Change($"Tools partition, {Format.Size(Layout.RoundUp(ToolsBytes))}", () => ToolsBytes = 0));
            return list;
        }

        var m = Opened!.Manifest;
        foreach (var r in Removed.ToList())
            list.Add(new Change($"Remove {N(r.MenuName)}" + (r.PersistPartitionGuid != null ? " and its saved files" : ""), () => Restore(r), Erases: true));
        foreach (var e in Entries.ToList())
        {
            if (e.IsNew) list.Add(new Change($"Add {N(e.MenuName)}", () => Remove(e)));
            else if (e.IsReplace) list.Add(new Change($"Replace {N(e.Existing!.MenuName)} with {e.NewIso!.FileName}", () => CancelReplace(e)));
            if (e.Existing == null) continue;
            if (e.MenuName != e.Existing.MenuName && !(e.IsReplace && e.MenuName == e.NewIso!.DefaultMenuName))
                list.Add(new Change($"Rename {N(e.Existing.MenuName)} to {N(e.MenuName)}", () => e.MenuName = e.Existing.MenuName));
            if (N(e.Folder) != N(e.Existing.Folder))
                list.Add(new Change(N(e.Folder).Length > 0 ? $"Put {N(e.MenuName)} in folder {N(e.Folder)}" : $"Take {N(e.MenuName)} out of its folder",
                                    () => e.Folder = e.Existing.Folder ?? ""));
            if (e.PersistChanged && !e.NeedsWrite)
            {
                long was = e.ExistingPersistBytes;
                list.Add(new Change(e.PersistBytes == 0 ? $"Turn off saved files for {N(e.MenuName)} (deletes them)"
                                  : was > 0 ? $"New saved files for {N(e.MenuName)}, {Format.Size(Layout.RoundUp(e.PersistBytes))} (deletes the current ones)"
                                  : $"Saved files for {N(e.MenuName)}, {Format.Size(Layout.RoundUp(e.PersistBytes))}",
                                    () => e.PersistBytes = was, Erases: was > 0));
            }
            else if (e.PersistBytes > 0 && e.IsNew)
                list.Add(new Change($"Saved files for {N(e.MenuName)}, {Format.Size(Layout.RoundUp(e.PersistBytes))}", () => e.PersistBytes = 0));
        }
        var stay = Entries.Where(e => e.Existing != null).Select(e => e.Id).ToList();
        var was0 = m.Entries.Where(x => stay.Contains(x.Id)).Select(x => x.Id).ToList();
        if (!stay.SequenceEqual(was0))
            list.Add(new Change("New boot menu order", () =>
            {
                // Back to the stick's order; new ISOs keep their place after the one before them
                var order = m.Entries.Select(x => x.Id).ToList();
                var sorted = Entries.Where(e => e.Existing != null).OrderBy(e => order.IndexOf(e.Id)).ToList();
                int k = 0;
                for (int i = 0; i < Entries.Count; i++)
                    if (Entries[i].Existing != null) Entries[i] = sorted[k++];
            }));
        string? oldDefault = m.DefaultEntryId ?? m.Entries.FirstOrDefault()?.Id;
        if (EffectiveDefault != oldDefault && Entries.Any(e => e.Id == oldDefault))
            list.Add(new Change($"Start {N(Entries.FirstOrDefault(e => e.Id == EffectiveDefault)?.MenuName ?? "")} by default", () => DefaultEntryId = oldDefault));
        if (TimeoutSeconds != m.TimeoutSeconds)
        {
            int? old = m.TimeoutSeconds;
            list.Add(new Change(TimeoutSeconds is int t ? $"Start the default after {t} seconds" : "Wait for a choice (no countdown)", () => TimeoutSeconds = old));
        }
        if (GrubConfig.CleanTitle(MenuTitle) != GrubConfig.CleanTitle(m.MenuTitle))
            list.Add(new Change($"Menu title: {GrubConfig.CleanTitle(MenuTitle)}", () => MenuTitle = m.MenuTitle));
        if (ToolsChanged)
        {
            long old = ExistingTools?.Size ?? 0;
            list.Add(new Change(ToolsBytes == 0 ? $"Remove the tools partition and its files ({Format.Size(ToolsUsedBytes)})"
                              : old > 0 ? $"Resize the tools partition to {Format.Size(Layout.RoundUp(ToolsBytes))} (files kept)"
                              : $"Add a tools partition, {Format.Size(Layout.RoundUp(ToolsBytes))}",
                                () => ToolsBytes = old, Erases: ToolsBytes == 0 && old > 0));
        }
        if (RemoveForeign && ForeignPartitions.Count > 0)
            list.Add(new Change($"Remove the partition Ubuntu made by itself ({Format.Size(ForeignPartitions.Sum(f => f.Size))})", () => RemoveForeign = false));
        return list;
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
            if (Entries.Any(e => GrubConfig.CleanName(e.Folder) != GrubConfig.CleanName(e.Existing!.Folder))) return true;
            if (GrubConfig.CleanTitle(MenuTitle) != GrubConfig.CleanTitle(m.MenuTitle)) return true;
            if (ToolsChanged) return true;
            if (Entries.Any(e => e.PersistChanged)) return true;
            if (RemoveForeign && ForeignPartitions.Count > 0) return true;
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
        var dropping = sp.Dropping;
        foreach (var r in Removed)
        {
            dropping.Add(r.PartitionGuid);
            if (r.PersistPartitionGuid != null) dropping.Add(r.PersistPartitionGuid);
        }
        foreach (var e in Entries.Where(e => e.DropsPersist)) dropping.Add(e.Existing!.PersistPartitionGuid!);
        if (RemoveForeign) foreach (var f in ForeignPartitions) dropping.Add(f.Guid);

        var requests = new List<PlanEntry>();
        foreach (var e in Entries.Where(e => e.NeedsWrite))
        {
            if (e.IsReplace)
            {
                var part = parts.FirstOrDefault(p => p.Guid.Equals(e.Existing!.PartitionGuid, StringComparison.OrdinalIgnoreCase));
                // A whole-image ISO (or one replacing it) always gets a new partition: it isn't FAT32
                if (part != null && part.Size >= e.NeededBytes && !e.NewIso!.WholeImage && !e.Existing!.WholeImage)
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

        // Same order as the build: saved-files partitions of ISOs that stay, then each ISO written followed by its own
        void TakePersist(PlanEntry e)
        {
            long size = Layout.RoundUp(e.PersistBytes);
            long? off = Layout.Take(free, size);
            if (off == null)
                sp.Errors.Add($"Not enough free space for the saved files of \"{e.MenuName}\": they need {Format.Size(size)}, " +
                              $"the largest free space is {Format.Size(Layout.Largest(free))}.");
            else sp.PersistOffsets[e.Id] = off.Value;
        }
        foreach (var e in Entries.Where(e => !e.NeedsWrite && e.MakesPersist)) TakePersist(e);

        foreach (var e in Entries.Where(e => e.NeedsWrite))
        {
            if (requests.Contains(e))
            {
                long? off = Layout.Take(free, e.NeededBytes);
                if (off == null)
                    sp.Errors.Add($"Not enough free space for \"{e.MenuName}\": it needs {Format.Size(e.NeededBytes)}, " +
                                  $"the largest free space is {Format.Size(Layout.Largest(free))}.");
                else
                    sp.NewOffsets[e.Id] = off.Value;
            }
            if (e.MakesPersist) TakePersist(e);
        }
        sp.FreeAfter = free;
        return sp;
    }

    /// <summary>The biggest saved-files partition this entry could have (the largest free space, counting its current one as free).</summary>
    public long MaxPersistBytes(PlanEntry e)
    {
        long keep = e.PersistBytes;
        e.PersistBytes = 0;
        try
        {
            // With it off, its current partition (if any) counts as free space too
            return Layout.Largest(PlanSpace().FreeAfter) / Format.MiB * Format.MiB;
        }
        finally { e.PersistBytes = keep; }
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
    /// <summary>One block of the partition map. Kind: boot, iso, new, persist, tools, free, other. EntryId: the ISO it belongs to.</summary>
    public record MapBlock(long Offset, long Size, string Name, string Kind, string? EntryId = null);

    public List<MapBlock> Preview()
    {
        var sp = PlanSpace();
        var blocks = new List<MapBlock>();
        var parts = Fresh ? new List<PartInfo>() : Opened!.Partitions;
        var names = new Dictionary<string, (string Name, string Kind, string? Id)>(StringComparer.OrdinalIgnoreCase);
        if (!Fresh)
        {
            names[Opened!.BootPartition.Guid] = ("Boot menu", "boot", null);
            if (ExistingTools != null) names[ExistingTools.Guid] = ("Tools", "tools", null);
            foreach (var e in Entries.Where(e => e.Existing != null))
            {
                names[e.Existing!.PartitionGuid] = (GrubConfig.CleanName(e.MenuName), "iso", e.Id);
                if (e.Existing.PersistPartitionGuid != null)
                    names[e.Existing.PersistPartitionGuid] = ($"{GrubConfig.CleanName(e.MenuName)}: saved files", "persist", e.Id);
            }
            foreach (var f in ForeignPartitions) names[f.Guid] = ("Made by Ubuntu", "other", null);
        }

        foreach (var p in parts.Where(p => !sp.Dropping.Contains(p.Guid)))
        {
            var inPlace = Entries.FirstOrDefault(e => e.IsReplace && sp.InPlace.Contains(e.Id) && e.Existing!.PartitionGuid.Equals(p.Guid, StringComparison.OrdinalIgnoreCase));
            var (name, kind, id) = inPlace != null ? (GrubConfig.CleanName(inPlace.MenuName), "new", inPlace.Id)
                : names.TryGetValue(p.Guid, out var n) ? n : ("Windows partition", "other", (string?)null);
            blocks.Add(new MapBlock(p.Offset, p.Size, name, kind, id));
        }
        if (sp.BootOffset is long b) blocks.Add(new MapBlock(b, BootPartitionMiB * Format.MiB, "Boot menu", "boot"));
        foreach (var e in Entries)
        {
            if (sp.NewOffsets.TryGetValue(e.Id, out long o)) blocks.Add(new MapBlock(o, e.NeededBytes, GrubConfig.CleanName(e.MenuName), "new", e.Id));
            if (sp.PersistOffsets.TryGetValue(e.Id, out long po))
                blocks.Add(new MapBlock(po, Layout.RoundUp(e.PersistBytes), $"{GrubConfig.CleanName(e.MenuName)}: saved files", "persist", e.Id));
        }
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
                if (e.NeededBytes > Fat32MaxVolume && !iso.WholeImage)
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

        var keeping = Entries.Where(e => e.PersistBytes > 0).ToList();
        foreach (var e in keeping)
        {
            if (!e.CanPersist)
                problems.Add($"\"{e.MenuName}\" can't keep files: that only works with Ubuntu-type ISOs whose start-up could be read.");
            if (e.PersistBytes < MinPersistBytes)
                problems.Add($"The saved files of \"{e.MenuName}\" need at least {Format.Size(MinPersistBytes)}.");
        }
        if (keeping.Count > 1)
            problems.Add("Only one Ubuntu entry can keep files: Ubuntu finds its saved files by a fixed name, so two would share them. " +
                         $"Turn it off for all but one ({string.Join(", ", keeping.Select(e => e.MenuName))}).");
        if (keeping.Any(e => e.MakesPersist) && ForeignPartitions.Count > 0 && !RemoveForeign)
            problems.Add("The stick has a partition Ubuntu made by itself. Remove it first (you're asked when the stick is opened, " +
                         "or use --remove-other), otherwise Ubuntu could use it instead of the saved-files partition.");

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
