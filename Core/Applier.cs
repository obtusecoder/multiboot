using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Text.Json;

namespace MultiBootUSB.Core;

/// <summary>
/// Carries out a StickPlan. Stick layout (GPT, UEFI only, all FAT32):
///
///   MBUSB_BOOT   signed shim + signed GRUB + the menu (EFI\BOOT\grub.cfg),
///                the stick's contents (mbusb\stick.json) and build logs (mbusb\logs)
///   one partition per ISO, holding that ISO's files and a marker file \.mbusb\&lt;entry id&gt;
///
/// Each menu entry finds its partition by the marker and starts that ISO's own signed
/// boot file, so Secure Boot checks every step and can stay switched on.
///
/// When changing an existing stick, only partitions of ISOs being removed, replaced or
/// added are touched. The menu is rewritten after each step, so if something fails
/// halfway the stick still boots everything that's complete.
/// </summary>
public partial class Applier
{
    const int SwmPartMiB = 3800;   // size of each split install.wim part

    public event Action<string>? Log;
    public event Action<int>? Progress;   // 0-100

    /// <summary>What's happening now, for the status line (sent when it changes, and a few times a second while copying).</summary>
    public event Action<ProgressInfo>? Status;

    string activity = "";
    string? detail;
    bool measured;
    long statusWork, statusTotal = 1, itemBase, itemTotal;
    long lastStatusTicks;

    readonly StringBuilder logText = new();
    string step = "starting";

    /// <summary>Where the log file was saved (next to the .exe), once the build has finished or failed.</summary>
    public string? LogFilePath { get; private set; }

    void Say(string msg)
    {
        lock (logText) logText.Append($"[{DateTime.Now:HH:mm:ss}] {msg}\r\n");
        Log?.Invoke(msg);
    }

    /// <summary>Starts a named step: shown in the window and, if something fails, named in the log.</summary>
    bool stickHasPacks;

    /// <summary>
    /// Asked once per build, when the first ISO has been copied: true = read everything back now (as usual),
    /// false = skip it in this build and check later with Check stick. Not set (e.g. the command line) = always check.
    /// </summary>
    public Func<string, bool>? AskCheckNow;
    bool? checkNow;

    bool CheckNow(string context)
    {
        if (checkNow == null)
        {
            checkNow = AskCheckNow?.Invoke(context) ?? true;
            Say(checkNow.Value ? "Reading back: each ISO is checked as it's written."
                               : "Reading back: skipped in this build (chosen). Run Check stick afterwards to check the new ISOs.");
        }
        return checkNow.Value;
    }

    /// <summary>True when the stick's tools partition has driver packs or Windows Update drivers turned on.</summary>
    static bool StickHasDriverPacks(int disk, StickManifest m)
    {
        if (m.ToolsPartitionGuid is not string guid) return false;
        try
        {
            var store = DriverPacks.Load(DiskService.EnsureLetter(disk, guid).Letter + @":\");
            return store.Packs.Count > 0 || store.WindowsUpdate;
        }
        catch { return false; }
    }

    // ---- where the time went (summarised at the end of the log)
    readonly List<(string What, DateTime Start)> stepTimes = new();
    DateTime buildStart = DateTime.Now;

    void Step(string what, bool show = true)
    {
        lock (stepTimes) stepTimes.Add((what, DateTime.Now));
        step = what;
        if (show) Say(what);
        else lock (logText) logText.Append($"[{DateTime.Now:HH:mm:ss}]   step: {what}\r\n");
    }

    /// <summary>The id of the stick being built or changed (set once it's known), so an unfinished build can be continued.</summary>
    public string? StickId { get; private set; }

    public static string ToolVersion =>
        Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.0.0";

    /// <summary>
    /// Rewrites only the stick's boot partition (boot files, menu and its look) with this
    /// version's, keeping every ISO and menu setting as it is. Quick: no ISO is touched.
    /// </summary>
    public void UpdateBootMenu(UsbDisk disk, StickStore.OpenStick stick)
    {
        string? bootRoot = null;
        bool ok = false, autoPlayPaused = false;
        Say($"BootHop {ToolVersion}");
        Say($"Updating the boot menu on {disk} (the ISOs are not touched; Ubuntu ISOs from before 0.4.3 get \"nopersistent\" in their own menu)");
        lock (logText) logText.Append($"---- Details\r\nWindows: {Environment.OSVersion.VersionString}\r\nUSB drive: disk {disk.Number}, {disk.Name}\r\n" +
                                      $"Stick written by version {stick.Manifest.ToolVersion}, {stick.Manifest.Entries.Count} ISO(s)\r\n---- Steps\r\n");
        ToolTrace.Line = line => { lock (logText) logText.Append(line + "\r\n"); };
        try
        {
            // Steps, for the progress bar: check, open, boot files, each ISO from an older version, menu, tidy up
            var plan = StickPlan.FromStick(disk, stick);
            var done = plan.Entries.ToDictionary(e => e.Id, e => e.Existing!);
            int isoSteps = NeedUpgrade(done.Values).Count, total = 5 + isoSteps, at = 0;
            void Next(string what, string detail)
            {
                Progress?.Invoke(100 * at++ / total);
                SetActivity(what, false, $"Step {at} of {total}: {detail}");
            }

            Next("Updating the boot menu", "checking the USB drive is still the one chosen");
            Step("Checking the USB drive is still the one chosen", show: false);
            CheckSameDisk(disk);
            // Partitions get a drive letter for a moment below; no AutoPlay windows for them
            autoPlayPaused = DiskService.PauseAutoPlay();
            Next("Updating the boot menu", "opening the stick's boot partition");
            Step("Opening the stick's boot partition", show: false);
            bootRoot = DiskService.EnsureLetter(disk.Number, stick.BootPartition.Guid).Letter + @":\";

            Next("Updating the boot menu", "writing the boot files (shim, GRUB) and the menu's look");
            Step("Writing the boot files (shim, GRUB) and the menu's look");
            WriteBootFiles(bootRoot);

            if (isoSteps > 0) Say($"Updating {isoSteps} ISO(s) written by an older version (a few seconds each, this time only)");
            UpgradeUbuntuEntries(disk.Number, bootRoot, done.Values,
                (n, count, e) => Next("Updating ISOs written by an older version", $"{GrubConfig.CleanName(e.MenuName)} ({n + 1} of {count})"));

            Next("Updating the boot menu", "writing the menu");
            Step("Writing the boot menu");
            var manifest = Clone(stick.Manifest);
            WriteApprovals(disk.Number, bootRoot, done.Values);
            WriteLegacyBoot(disk.Number, manifest);
            SaveMenu(bootRoot, manifest, plan, done);

            Next("Updating the boot menu", "hiding the stick's partitions from Explorer again");
            HideFromExplorer(disk.Number);
            Progress?.Invoke(100);
            SetActivity("Done", false);
            Say("Done. The boot menu is up to date.");
            ok = true;
        }
        catch (Exception ex)
        {
            Say($"FAILED while: {step}");
            Say("Reason: " + ex.Message);
            WriteFailure(ex);
            throw;
        }
        finally
        {
            ToolTrace.Line = null;
            SaveLog(bootRoot, ok, false);
            if (!ok) HideFromExplorer(disk.Number);   // done as the last step when it worked
            if (autoPlayPaused) DiskService.ResumeAutoPlay();
        }
    }

    /// <summary>Result of Check stick, one line per ISO.</summary>
    public record CheckLine(string MenuName, string Result, bool Ok);

    /// <summary>
    /// Reads every file on the stick back (bypassing Windows' cache) and compares it with the
    /// SHA-256 recorded when it was written. Catches a failing USB drive before it's needed.
    /// </summary>
    public List<CheckLine> CheckStick(UsbDisk disk, StickStore.OpenStick stick, CancellationToken ct = default)
    {
        var results = new List<CheckLine>();
        string? bootRoot = null;
        bool ok = false, cancelled = false, autoPlayPaused = false;
        Say($"BootHop {ToolVersion}");
        Say($"Checking the stick on {disk} (reading everything back)");
        lock (logText) logText.Append($"---- Details\r\nWindows: {Environment.OSVersion.VersionString}\r\nUSB drive: disk {disk.Number}, {disk.Name}\r\n" +
                                      $"Stick written by version {stick.Manifest.ToolVersion}, {stick.Manifest.Entries.Count} ISO(s)\r\n---- Steps\r\n");
        ToolTrace.Line = line => { lock (logText) logText.Append(line + "\r\n"); };
        try
        {
            Step("Checking the USB drive is still the one chosen", show: false);
            CheckSameDisk(disk);
            // Every partition gets a drive letter while it's read; no AutoPlay windows for them
            autoPlayPaused = DiskService.PauseAutoPlay();
            Step("Opening the stick's boot partition", show: false);
            bootRoot = DiskService.EnsureLetter(disk.Number, stick.BootPartition.Guid).Letter + @":\";

            // The boot files are this version's or an earlier one's, so they're checked as readable, plus
            // the signed ones against this version's copies when they match in size
            Step("Checking the boot files");
            SetActivity("Checking the boot files", false);
            var bootFiles = new[] { "BOOTX64.EFI", "grubx64.efi", "mmx64.efi", "grub.cfg" }
                .Select(n => Path.Combine(bootRoot, @"EFI\BOOT", n)).ToList();
            var missing = bootFiles.Where(f => !File.Exists(f)).Select(Path.GetFileName).ToList();
            results.Add(missing.Count == 0
                ? new CheckLine("Boot menu", "Boot files present", true)
                : new CheckLine("Boot menu", $"Missing: {string.Join(", ", missing)}. Use Update boot menu.", false));

            if (stick.Manifest.LegacyBoot)
            {
                bool legacy = LegacyBoot.IsInstalled(disk.Number);
                results.Add(new CheckLine("Legacy BIOS boot", legacy ? "Present"
                    : "Missing, or from another version: legacy PCs may not start the stick. Use Update Boot Menu.", legacy));
            }

            // Work out how much there is to read, for the progress bar
            var lists = new List<(StickEntry Entry, string Root, List<WrittenFile> Files)>();
            var images = new List<(StickEntry Entry, PartInfo Part)>();   // whole-ISO partitions: hashed as a whole
            foreach (var e in stick.Manifest.Entries)
            {
                ct.ThrowIfCancellationRequested();
                var part = stick.Partitions.FirstOrDefault(p => p.Guid.Equals(e.PartitionGuid, StringComparison.OrdinalIgnoreCase));
                if (part == null) { results.Add(new CheckLine(e.MenuName, "Its partition is missing from the stick", false)); continue; }
                if (e.WholeImage) { images.Add((e, part)); continue; }
                string root = DiskService.EnsureLetter(disk.Number, e.PartitionGuid).Letter + @":\";
                var files = StickStore.LoadHashes(bootRoot, e.Id, root);
                if (files == null)
                {
                    results.Add(new CheckLine(e.MenuName, "Can't check: written before version 0.4.0 (no record of its files). Replace it with the same ISO to enable checking.", true));
                    continue;
                }
                lists.Add((e, root, files));
            }

            foreach (var e in stick.Manifest.Entries.Where(x => x.PersistPartitionGuid != null))
                results.Add(stick.Partitions.Any(p => p.Guid.Equals(e.PersistPartitionGuid, StringComparison.OrdinalIgnoreCase))
                    ? new CheckLine(e.MenuName + ": saved files", "Partition present (its contents change each time Ubuntu runs, so they aren't compared)", true)
                    : new CheckLine(e.MenuName + ": saved files", "The saved-files partition is missing. Turn saved files off and on again for this entry.", false));

            long total = Math.Max(1, lists.Sum(l => l.Files.Sum(f => f.Length)) + images.Sum(x => x.Entry.ContentBytes));
            long doneBytes = 0;
            for (int i = 0; i < images.Count; i++)
            {
                var (e, part) = images[i];
                Step($"Checking \"{e.MenuName}\" (the whole ISO, {Format.Size(e.ContentBytes)})");
                itemBase = doneBytes;
                itemTotal = e.ContentBytes;
                SetActivity($"Checking {e.MenuName} (whole ISO)", true);
                long baseBytes = doneBytes;
                string got = RawDisk.HashPartition(disk.Number, part, e.ContentBytes, b => Report(baseBytes + b, total), Say, ct);
                doneBytes += e.ContentBytes;
                bool same = got.Equals(e.IsoSha256, StringComparison.OrdinalIgnoreCase);
                results.Add(same
                    ? new CheckLine(e.MenuName, $"OK (whole ISO, {Format.Size(e.ContentBytes)}, SHA-256 matches)", true)
                    : new CheckLine(e.MenuName, "The ISO on the stick doesn't match what was written (SHA-256 differs). Replace this ISO; if it happens again, the USB drive may be failing.", false));
                Say(same ? "    OK: SHA-256 matches the ISO." : $"    DOESN'T MATCH: read {got}, expected {e.IsoSha256}");
            }
            for (int i = 0; i < lists.Count; i++)
            {
                var (e, root, files) = lists[i];
                Step($"Checking \"{e.MenuName}\" ({files.Count} files)");
                itemBase = doneBytes;
                itemTotal = files.Sum(f => f.Length);
                SetActivity($"Checking {i + 1} of {lists.Count}: {e.MenuName}", true);
                long baseBytes = doneBytes;
                var bad = FileCopier.Verify(files, b => Report(baseBytes + b, total), Say, f => SetDetail(Path.GetRelativePath(root, f)), ct);
                doneBytes += itemTotal;
                if (bad.Count == 0)
                {
                    results.Add(new CheckLine(e.MenuName, $"OK ({files.Count} files, {Format.Size(itemTotal)})", true));
                    Say($"    OK: {files.Count} files match.");
                }
                else
                {
                    results.Add(new CheckLine(e.MenuName, $"{bad.Count} file(s) don't match (first: {Path.GetRelativePath(root, bad[0].Split(" (")[0])}). " +
                                                          "Replace this ISO; if it happens again, the USB drive may be failing.", false));
                    Say($"    {bad.Count} file(s) DON'T MATCH what was written:");
                    foreach (var b in bad.Take(20)) Say("      " + b);
                }
            }

            Progress?.Invoke(100);
            statusWork = statusTotal;
            SetActivity("Done", false);
            int problems = results.Count(r => !r.Ok);
            try
            {
                // Remembered on the stick, for the summary when it's opened and the stick report
                var m = Clone(stick.Manifest);
                var now = DateTime.UtcNow;
                foreach (var e in lists.Select(l => l.Entry).Concat(images.Select(x => x.Entry)))
                {
                    var me = m.Entries.First(x => x.Id == e.Id);
                    me.LastCheckUtc = now;
                    me.LastCheckOk = results.Any(r => r.MenuName == e.MenuName && r.Ok);
                }
                m.LastCheckUtc = now;
                m.LastCheckOk = problems == 0;
                File.WriteAllBytes(Path.Combine(bootRoot, StickStore.ManifestPath), JsonSerializer.SerializeToUtf8Bytes(m, StickStore.Json));
                DiskService.Flush(new[] { bootRoot[..1] });
            }
            catch (Exception ex) { Say("(Couldn't save the check result on the stick: " + ex.Message + ")"); }
            Say(problems == 0 ? "Check finished: everything matches." : $"Check finished: {problems} problem(s) found.");
            ok = problems == 0;
            return results;
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
            Say($"CANCELLED while: {step}");
            throw;
        }
        catch (Exception ex)
        {
            Say($"FAILED while: {step}");
            Say("Reason: " + ex.Message);
            WriteFailure(ex);
            throw;
        }
        finally
        {
            ToolTrace.Line = null;
            SaveLog(null, ok, cancelled, "CHECK");
            try { DiskService.RemoveDriveLetters(disk.Number, stick.Manifest.ToolsPartitionGuid); } catch { /* best effort */ }
            if (autoPlayPaused) DiskService.ResumeAutoPlay();
        }
    }

    public void Apply(StickPlan plan, CancellationToken ct = default)
    {
        string? bootRoot = null;
        bool autoPlayPaused = false;
        bool ok = false;
        bool cancelled = false;
        Say($"BootHop {ToolVersion}");
        Say(plan.Fresh ? $"Building a new stick on {plan.Disk} (everything on it is erased)"
                       : $"Changing the stick on {plan.Disk}");
        WriteLogHeader(plan);
        ToolTrace.Line = line => { lock (logText) logText.Append(line + "\r\n"); };
        try
        {
            Step("Checking the ISOs and free space", show: false);
            var problems = plan.Validate(full: true);
            if (problems.Count > 0) throw new InvalidOperationException(string.Join("\n", problems));
            if (!plan.Fresh && !plan.HasChanges) { Say("Nothing to change."); ok = true; return; }

            ct.ThrowIfCancellationRequested();
            Step("Checking the USB drive is still the one chosen", show: false);
            CheckSameDisk(plan.Disk);
            Step("Pausing AutoPlay (stops \"format this disk?\" pop-ups)", show: false);
            autoPlayPaused = DiskService.PauseAutoPlay();
            Progress?.Invoke(0);

            var manifest = plan.Fresh
                ? new StickManifest { StickId = StickPlan.NewId() }
                : Clone(plan.Opened!.Manifest);
            StickId = manifest.StickId;
            manifest.TimeoutSeconds = plan.TimeoutSeconds;
            manifest.MenuTitle = GrubConfig.CleanTitle(plan.MenuTitle);
            manifest.DefaultEntryId = plan.EffectiveDefault;

            // Entries done so far (untouched ones count as done)
            var done = new Dictionary<string, StickEntry>();
            foreach (var e in plan.Entries.Where(e => !e.NeedsWrite)) done[e.Id] = e.Existing!;
            doneForRestore = done;
            manifestForRestore = manifest;
            planForRestore = plan;

            // ---- 1. Make room
            int disk = plan.Disk.Number;
            if (plan.Fresh)
            {
                ct.ThrowIfCancellationRequested();
                Step("Erasing the USB drive (diskpart: clean, convert gpt)...");
                SetActivity("Erasing the USB drive", false);
                DiskService.WipeToGpt(disk);

                // Plan around whatever Windows left on the erased drive (e.g. a reserved partition)
                Step("Working out where the partitions go", show: false);
                var afterWipe = DiskService.GetPartitions(disk);
                if (afterWipe.Count > 0)
                    Say($"    The erased drive already has {afterWipe.Count} partition(s) made by Windows; the new ones go after them.");
                // Only the boot partition is placed now; each ISO gets its place once its real size is known
                var free = Layout.FreeExtents(plan.Disk.SizeBytes, afterWipe.Select(p => (p.Offset, p.Size)));
                long bootOffset = Layout.Take(free, StickPlan.BootPartitionMiB * Format.MiB)
                    ?? throw new InvalidOperationException("The USB drive is too small.");

                Step("Creating the boot partition (MBUSB_BOOT)", show: false);
                SetActivity("Creating the boot partition", false);
                var boot = DiskService.CreateFat32(disk, bootOffset, StickPlan.BootPartitionMiB * Format.MiB, StickStore.BootLabel);
                bootRoot = boot.Letter + @":\";
                Step("Writing the boot files (shim, GRUB)", show: false);
                WriteBootFiles(bootRoot);

                if (plan.ToolsBytes > 0)
                {
                    Step($"Creating the tools partition ({Format.Size(Layout.RoundUp(plan.ToolsBytes))}, exFAT)");
                    SetActivity("Creating the tools partition", false);
                    var tools = CreateToolsPartition(disk, plan);
                    manifest.ToolsPartitionGuid = tools.Guid;
                    manifest.ToolsBytes = tools.Size;
                }
            }
            else
            {
                Step("Opening the stick's boot partition", show: false);
                SetActivity("Opening the stick", false);
                bootRoot = DiskService.EnsureLetter(disk, plan.Opened!.BootPartition.Guid).Letter + @":\";
                var foreign = plan.RemoveForeign ? plan.ForeignPartitions : new List<PartInfo>();
                foreach (var r in plan.Removed)
                {
                    Step($"Removing \"{r.MenuName}\" ({r.IsoFileName})");
                    SetActivity($"Removing {r.MenuName}", false);
                    DiskService.RemovePartition(disk, r.PartitionGuid);
                    if (r.PersistPartitionGuid != null) DiskService.RemovePartition(disk, r.PersistPartitionGuid);
                    try { File.Delete(StickStore.HashFile(bootRoot, r.Id)); } catch { /* not there */ }
                }
                foreach (var f in foreign)
                {
                    Step($"Removing a partition Ubuntu made by itself ({Format.Size(f.Size)})");
                    SetActivity("Removing the partition Ubuntu made", false);
                    DiskService.RemovePartition(disk, f.Guid);
                }
                foreach (var e in plan.Entries.Where(x => x.DropsPersist))
                {
                    Step($"Removing the saved files of \"{e.MenuName}\"");
                    SetActivity($"Removing the saved files of {e.MenuName}", false);
                    DiskService.RemovePartition(disk, e.Existing!.PersistPartitionGuid!);
                    e.Existing.PersistPartitionGuid = null;
                    e.Existing.PersistBytes = 0;
                }
                // Ubuntu ISOs written by older versions: stop them making partitions by themselves
                UpgradeUbuntuEntries(disk, bootRoot, done.Values);

                if (plan.ToolsChanged)
                    ChangeToolsPartition(disk, plan, manifest, bootRoot, ct);
            }

            // The menu now shows only what's complete, so the stick boots if a later step fails
            Step("Writing the boot menu", show: false);
            SaveMenu(bootRoot, manifest, plan, done);

            // Saved-files partitions for Ubuntu ISOs that stay as they are
            foreach (var e in plan.Entries.Where(x => !x.NeedsWrite && x.MakesPersist))
            {
                ct.ThrowIfCancellationRequested();
                CreatePersist(plan, e, done[e.Id], ct);
                SaveMenu(bootRoot, manifest, plan, done);
            }

            // Does the stick have driver packs (so Windows ISOs need the driver-pack step)?
            stickHasPacks = StickHasDriverPacks(disk, manifest);
            if (plan.Entries.Any(x => x.NeedsWrite && x.NewIso!.IsWindows))
                Say(stickHasPacks ? "Driver packs: on the stick, so new Windows ISOs get the driver-pack step."
                                  : "Driver packs: none on the stick.");

            // ---- 2. Write each new or replacement ISO
            var writes = plan.Entries.Where(e => e.NeedsWrite).ToList();
            totalWork = Math.Max(1, writes.Sum(e => e.NewIso!.OnStickBytes) * 2);   // copy + verify
            workDone = 0;
            var usedLabels = new HashSet<string>(done.Values.Select(v => v.FatLabel), StringComparer.OrdinalIgnoreCase)
                { StickStore.BootLabel };

            for (int i = 0; i < writes.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var e = writes[i];
                var iso = e.NewIso!;
                string label = UniqueLabel(FatLabel(iso), usedLabels);
                usedLabels.Add(label);

                Step($"[{i + 1}/{writes.Count}] \"{GrubConfig.CleanName(e.MenuName)}\" from {iso.FileName}");
                string what = $"{i + 1} of {writes.Count}: {GrubConfig.CleanName(e.MenuName)}";
                Say($"    SHA-256 {iso.Sha256}: {HashLine(iso)}");

                done[e.Id] = WriteOne(plan, e, iso, label, what, bootRoot, ct)!;
                Step($"Adding {iso.FileName} to the boot menu", show: false);
                SaveMenu(bootRoot, manifest, plan, done);
                if (e.PersistBytes > 0)
                {
                    CreatePersist(plan, e, done[e.Id], ct);
                    SaveMenu(bootRoot, manifest, plan, done);
                }
            }

            // ---- 3. Final menu and boot files
            Step("Writing the boot menu...");
            SetActivity("Writing the boot menu", false);
            WriteBootFiles(bootRoot);
            WriteApprovals(disk, bootRoot, done.Values);
            WriteLegacyBoot(disk, manifest);
            SaveMenu(bootRoot, manifest, plan, done);
            Progress?.Invoke(100);
            statusWork = statusTotal;
            SetActivity("Done", false);
            Say("Done. Eject the USB drive safely before removing it.");
            ok = true;
        }
        catch (Exception ex) when (ex is OperationCanceledException)
        {
            cancelled = true;
            Say($"CANCELLED while: {step}");
            SetActivity("Cancelled", false);
            lock (logText) logText.Append("\r\n==================== BUILD CANCELLED ====================\r\n" +
                                          $"Cancelled while: {step}\r\n" +
                                          "ISOs that had finished are on the stick and in its menu; the unfinished one was removed.\r\n" +
                                          "========================================================\r\n");
            throw;
        }
        catch (Exception ex)
        {
            Say($"FAILED while: {step}");
            Say("Reason: " + ex.Message);
            WriteFailure(ex);
            throw;
        }
        finally
        {
            ToolTrace.Line = null;
            if (autoPlayPaused) DiskService.ResumeAutoPlay();
            if (bootRoot != null && restoreOnExit.Count > 0)
            {
                // A replacement that was stopped before its old partition was touched: keep the old ISO in the menu
                try
                {
                    foreach (var (id, entry) in restoreOnExit) doneForRestore![id] = entry;
                    SaveMenu(bootRoot, manifestForRestore!, planForRestore!, doneForRestore!);
                    Say("The ISO that was going to be replaced is still on the stick and in its menu.");
                }
                catch (Exception ex) { Say("(Couldn't put the old ISO back in the menu: " + ex.Message + ")"); }
            }
            lock (logText) logText.Append(TimeSummary());
            SaveLog(bootRoot, ok, cancelled);
            HideFromExplorer(plan.Disk.Number);
        }
    }

    /// <summary>
    /// "Where the time went": how long each kind of step took in this build, and the slowest steps,
    /// so a slow build can be traced to copying, reading back, Windows Setup images, etc.
    /// </summary>
    string TimeSummary()
    {
        List<(string What, DateTime Start)> steps;
        lock (stepTimes) steps = stepTimes.ToList();
        if (steps.Count == 0) return "";
        var end = DateTime.Now;
        var timed = steps.Select((x, i) => (x.What, Took: (i + 1 < steps.Count ? steps[i + 1].Start : end) - x.Start)).ToList();
        static string Kind(string w) =>
            w.StartsWith("Copying") ? "Copying files to the stick"
            : w.StartsWith("Checking what was written") || w.Contains("reading it back") ? "Reading back (checking)"
            : w.Contains("Setup image") || w.StartsWith("Customising") || w.Contains("boot.wim") ? "Windows Setup images (DISM)"
            : w.StartsWith("Splitting") || w.StartsWith("Converting") ? "Converting/splitting Windows images"
            : w.StartsWith("Erasing") || w.StartsWith("Creating") || w.StartsWith("Removing") ? "Making/removing partitions"
            : w.StartsWith("Mounting") ? "Opening ISOs"
            : w.Contains("whole ISO") ? "Writing whole ISOs"
            : "Everything else";
        static string T(TimeSpan t) => t.TotalHours >= 1 ? $"{(int)t.TotalHours}h {t.Minutes:00}m" : t.TotalMinutes >= 1 ? $"{(int)t.TotalMinutes}m {t.Seconds:00}s" : $"{t.TotalSeconds:0.0}s";
        var total = end - buildStart;
        var sb = new StringBuilder("\r\n==================== WHERE THE TIME WENT ====================\r\n");
        sb.Append($"Total: {T(total)}\r\n");
        foreach (var g in timed.GroupBy(x => Kind(x.What)).Select(g => (g.Key, Took: TimeSpan.FromTicks(g.Sum(x => x.Took.Ticks)))).OrderByDescending(g => g.Took))
            sb.Append($"  {g.Key,-38} {T(g.Took),9}  ({100 * g.Took.Ticks / Math.Max(1, total.Ticks)}%)\r\n");
        sb.Append("Slowest steps:\r\n");
        foreach (var x in timed.OrderByDescending(x => x.Took).Take(10))
            sb.Append($"  {T(x.Took),9}  {x.What}\r\n");
        if (bytesWritten > 0 && copyTime > TimeSpan.Zero)
            sb.Append($"Average write speed while copying: {Format.Size((long)(bytesWritten / copyTime.TotalSeconds))}/s\r\n");
        if (bytesRead > 0 && readTime > TimeSpan.Zero)
            sb.Append($"Average read speed while checking: {Format.Size((long)(bytesRead / readTime.TotalSeconds))}/s\r\n");
        sb.Append("=============================================================\r\n");
        return sb.ToString();
    }

    long bytesWritten, bytesRead;
    TimeSpan copyTime, readTime;

    /// <summary>
    /// Keeps the stick out of Explorer. The boot menu partition and ISOs that don't boot through
    /// Windows (Linux etc.) get the GPT "no drive letter" flag, so no PC gives them a letter.
    /// Windows-based ISOs (installers, WinPE tools like Strelec) need a letter at boot, so they keep
    /// theirs elsewhere. On this PC every letter is then removed (Windows remembers that).
    /// </summary>
    void HideFromExplorer(int disk)
    {
        try
        {
            var stick = StickStore.TryOpen(disk);
            if (stick != null)
            {
                var flags = new List<(string Guid, bool NoLetter)> { (stick.BootPartition.Guid, true) };
                // The tools partition is meant to be used in Explorer: it keeps its letter everywhere
                if (stick.Manifest.ToolsPartitionGuid is string tg) flags.Add((tg, false));
                bool learned = false;
                foreach (var e in stick.Manifest.Entries)
                {
                    if (!stick.Partitions.Any(p => p.Guid.Equals(e.PartitionGuid, StringComparison.OrdinalIgnoreCase))) continue;
                    if (e.WholeImage) continue;   // Linux-type partition: Windows never gives it a letter
                    if (e.NeedsDriveLetter == null)
                    {
                        // Stick from before 0.3.4: look at the partition's files to tell
                        var part = DiskService.EnsureLetter(disk, e.PartitionGuid);
                        e.NeedsDriveLetter = IsoService.IsWindowsBased(part.Letter + @":\");
                        learned = true;
                    }
                    flags.Add((e.PartitionGuid, e.NeedsDriveLetter != true));
                }
                DiskService.SetNoDriveLetter(disk, flags);
                if (learned)
                {
                    var boot = DiskService.EnsureLetter(disk, stick.BootPartition.Guid);
                    File.WriteAllBytes(Path.Combine(boot.Letter + @":\", StickStore.ManifestPath),
                        JsonSerializer.SerializeToUtf8Bytes(stick.Manifest, StickStore.Json));
                    DiskService.Flush(new[] { boot.Letter });
                }
                var keep = stick.Manifest.Entries.Where(e => e.NeedsDriveLetter == true).Select(e => e.MenuName).ToList();
                Log?.Invoke("No drive letters on any PC for the boot menu" +
                            (keep.Count < stick.Manifest.Entries.Count ? " and the non-Windows ISOs" : "") + "." +
                            (keep.Count > 0 ? $" Windows-based ISOs keep a letter on other PCs (they need it at boot): {string.Join(", ", keep)}." : ""));
            }
            string? toolsGuid = stick?.Manifest.ToolsPartitionGuid;
            DiskService.RemoveDriveLetters(disk, toolsGuid);
            if (toolsGuid != null)
            {
                var t = DiskService.EnsureLetter(disk, toolsGuid);
                Log?.Invoke($"Drive letters removed on this PC except the tools partition ({t.Letter}:), so only that one shows in Explorer.");
            }
            else Log?.Invoke("Drive letters removed on this PC, so plugging the stick in here opens nothing.");
        }
        catch (Exception ex)
        {
            Log?.Invoke("(Couldn't finish hiding the stick from Explorer: " + ex.Message + ")");
        }
    }

    // Progress across all ISOs being written (copy + read-back), in bytes
    long totalWork = 1, workDone;

    // Used when a replacement is stopped before its old partition was touched
    readonly List<(string Id, StickEntry Entry)> restoreOnExit = new();
    Dictionary<string, StickEntry>? doneForRestore;
    StickManifest? manifestForRestore;
    StickPlan? planForRestore;

    /// <summary>
    /// Writes one ISO: prepares it on this PC (Windows image conversion/splitting), creates its
    /// partition at the size it really needs, copies the files and reads them back.
    /// If it's cancelled or fails, the unfinished partition is removed again.
    /// </summary>
    /// <summary>
    /// A Linux ISO with a file over 4 GB: the ISO image itself is written into a Linux-type partition
    /// (Windows leaves those alone), read back, and its SHA-256 compared with the ISO's.
    /// </summary>
    StickEntry WriteWholeImage(StickPlan plan, PlanEntry e, IsoImage iso, string what, CancellationToken ct)
    {
        int disk = plan.Disk.Number;
        PartInfo? created = null;
        bool complete = false, touchedOld = false;
        try
        {
            long needed = Layout.PartitionBytes(iso.FileBytes);
            Step($"Creating the partition for {iso.FileName} ({Format.Size(needed)}, the whole ISO unchanged)", show: false);
            SetActivity($"Preparing {what}", false, "Creating its partition");
            if (e.IsReplace && DiskService.GetPartitions(disk).FirstOrDefault(p => p.Guid.Equals(e.Existing!.PartitionGuid, StringComparison.OrdinalIgnoreCase)) is PartInfo old)
            {
                touchedOld = true;
                DiskService.RemovePartition(disk, old.Guid);
            }
            var free = Layout.FreeExtents(plan.Disk.SizeBytes, DiskService.GetPartitions(disk).Select(p => (p.Offset, p.Size)));
            long off = Layout.Take(free, needed)
                ?? throw new InvalidOperationException($"Not enough free space on the stick for {iso.FileName}: it needs {Format.Size(needed)}, " +
                                                       $"the largest free space is {Format.Size(Layout.Largest(free))}.");
            var part = DiskService.CreateLinuxPartition(disk, off, needed);
            created = part;

            Say($"    Writing the whole ISO ({Format.Size(iso.FileBytes)}) to its partition, then reading it back...");
            long baseWork = workDone;
            itemBase = baseWork;
            itemTotal = iso.FileBytes;
            SetActivity($"Copying {what}", true);
            bool checking = false;
            bool verify = CheckNow($"{iso.FileName} is ready to be written");
            var copyClock = Stopwatch.StartNew();
            string? readBack = RawDisk.WriteFile(disk, part, iso.Path, verify, (done, total) =>
            {
                if (!checking && done > iso.FileBytes)
                {
                    checking = true;
                    itemBase = baseWork + iso.FileBytes;
                    SetActivity($"Checking {what} (reading it back from the stick)", true);
                }
                Report(baseWork + done, totalWork);
            }, Say, ct);
            workDone += iso.FileBytes * 2;
            copyTime += copyClock.Elapsed;
            bytesWritten += iso.FileBytes;
            if (readBack == null) Say("    Not read back now (you chose to check later): run Check stick to check it.");
            else
            {
                if (!string.IsNullOrEmpty(iso.Sha256) && !readBack.Equals(iso.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException($"{iso.FileName} didn't read back from the USB drive as written (SHA-256 differs). The USB drive may be faulty.");
                Say("    Verified: what's on the stick has the same SHA-256 as the ISO.");
            }

            complete = true;
            return new StickEntry
            {
                Id = e.Id,
                MenuName = GrubConfig.CleanName(e.MenuName),
                IsoFileName = iso.FileName,
                IsoSha256 = iso.Sha256,
                HashStatus = iso.HashStatus,
                HashSource = iso.ExpectedSource,
                OriginalLabel = iso.VolumeLabel,
                PartitionGuid = part.Guid,
                PartitionBytes = part.Size,
                ContentBytes = iso.FileBytes,
                WrittenUtc = DateTime.UtcNow,
                WholeImage = true,
                FsUuid = iso.FsUuid,
                MenuFile = iso.MenuFile,
                MenuKernel = iso.MenuKernel,
                NeedsDriveLetter = false,
                CasperChecked = true,
                CasperLevel = StickEntry.CurrentCasperLevel,
                LoaderHidden = true,
                LoaderLevel = StickEntry.CurrentLoaderLevel,
                SecureBoot = iso.SecureBoot,
                Folder = GrubConfig.CleanName(e.Folder),
            };
        }
        finally
        {
            if (!complete)
            {
                if (created != null)
                {
                    try { DiskService.RemovePartition(disk, created.Guid); Say("    Removed the unfinished partition, so its space is free again."); }
                    catch (Exception ex) { Say("    (Couldn't remove the unfinished partition: " + ex.Message + ")"); }
                }
                if (e.IsReplace && !touchedOld) restoreOnExit.Add((e.Id, e.Existing!));
            }
        }
    }

    StickEntry? WriteOne(StickPlan plan, PlanEntry e, IsoImage iso, string label, string what, string bootRoot, CancellationToken ct)
    {
        if (iso.WholeImage) return WriteWholeImage(plan, e, iso, what, ct);

        int disk = plan.Disk.Number;
        bool touchedOld = false;
        PartInfo? created = null;
        bool complete = false;
        string? temp = null, bootTemp = null;

        Step($"Mounting {iso.FileName}", show: false);
        SetActivity($"Preparing {what}", false, "Opening the ISO");
        var (src, wasMounted) = IsoService.MountForUse(iso.Path);
        try
        {
            // ---- a. Windows image prepared on this PC first, so the partition can be made the size it needs
            string wim = Path.Combine(src, @"sources\install.wim");
            string esd = Path.Combine(src, @"sources\install.esd");
            var extra = new List<string>();   // prepared files that go into \sources on the stick
            long onStick = iso.ContentBytes;
            if (iso.NeedsWimSplit)
            {
                Step($"Splitting install.wim of {iso.FileName}", show: false);
                temp = MakeTemp((long)(iso.WimBytes * 1.05) + Format.MiB * 1024);
                Say($"    Splitting install.wim ({Format.Size(iso.WimBytes)}) into FAT32-sized parts...");
                SetActivity($"Splitting the Windows image ({what})", false, "DISM is splitting install.wim into FAT32-sized parts");
                extra.AddRange(Split(wim, temp, ct));
                onStick = iso.ContentBytes - iso.WimBytes + extra.Sum(f => new FileInfo(f).Length);
            }
            else if (iso.NeedsEsdConvert)
            {
                // An .esd can't be split, so the editions to keep are converted to .wim, then split
                Step($"Converting install.esd of {iso.FileName} to install.wim", show: false);
                // Room for the converted .wim and its split parts at the same time, with a margin
                temp = MakeTemp((long)(iso.EsdBytes * 2.2 * 2) + Format.MiB * 1024);
                string tempWim = Path.Combine(temp, "install.wim");
                if (iso.Editions.Count == 0)
                {
                    // Editions couldn't be read when the ISO was added: read them now and keep them all
                    iso.Editions = IsoService.WindowsEditions(esd);
                    iso.KeepEditions = iso.Editions.Select(x => x.Index).ToHashSet();
                }
                var keep = iso.KeptEditions;
                if (keep.Count == 0) throw new InvalidOperationException($"No Windows editions are chosen for {iso.FileName}. Use Editions... to pick at least one.");
                Say($"    install.esd ({Format.Size(iso.EsdBytes)}) is too big for FAT32 and can't be split, so it is converted " +
                    $"to install.wim first, keeping {keep.Count} of {iso.Editions.Count} editions: {string.Join(", ", keep.Select(k => k.Name))}.");
                for (int n = 0; n < keep.Count; n++)
                {
                    ct.ThrowIfCancellationRequested();
                    Say($"    Converting edition {n + 1} of {keep.Count}: {keep[n].Name}");
                    SetActivity($"Converting the Windows image ({what})", false, $"Edition {n + 1} of {keep.Count}: {keep[n].Name}");
                    RunDism($"/Export-Image /SourceImageFile:\"{esd}\" /SourceIndex:{keep[n].Index} " +
                            $"/DestinationImageFile:\"{tempWim}\" /Compress:fast", ct);
                }
                long wimBytes = new FileInfo(tempWim).Length;
                Say($"    Converted install.wim: {Format.Size(wimBytes)}");
                if (wimBytes >= Format.Fat32MaxFile)
                {
                    Say("    Splitting it into FAT32-sized parts...");
                    SetActivity($"Splitting the Windows image ({what})", false, "DISM is splitting install.wim into FAT32-sized parts");
                    extra.AddRange(Split(tempWim, temp, ct));
                }
                else extra.Add(tempWim);
                onStick = iso.ContentBytes - iso.EsdBytes + extra.Sum(f => new FileInfo(f).Length);
            }

            // Automatic setup and drivers go into this ISO's own Setup image (boot.wim), so only this
            // installer uses them, not another Windows installer on the same stick
            string bootWim = Path.Combine(src, @"sources\boot.wim");
            string? newBootWim = null;
            iso.Setup.UseDriverPacks = iso.IsWindows && iso.Setup.WantsDriverPacks(stickHasPacks);
            if (iso.IsWindows && !iso.Setup.UseDriverPacks && iso.Setup.DriverPacksMode == "Auto")
                Say("    No driver packs on the stick, so Setup's image is left as it is for them (add them later in Driver packs).");
            if (iso.IsWindows && iso.Setup.ChangesBootImage && File.Exists(bootWim))
            {
                long bootBytes = new FileInfo(bootWim).Length;
                bootTemp = MakeTemp(bootBytes * 3 + 512 * Format.MiB);
                newBootWim = CustomizeBootImage(iso, bootWim, bootTemp, what, ct);
                extra.Add(newBootWim);
                onStick += new FileInfo(newBootWim).Length - bootBytes;
            }

            // Your own post-install files go where Windows Setup copies them into the new Windows
            var postFiles = new List<FileInfo>();
            if (iso.IsWindows && iso.Setup.HasPostInstall)
            {
                postFiles = new DirectoryInfo(iso.Setup.PostInstallFolder).EnumerateFiles("*", SearchOption.AllDirectories).ToList();
                if (postFiles.FirstOrDefault(f => f.Length > Format.Fat32MaxFile) is FileInfo big)
                    throw new InvalidOperationException($"{big.Name} in the post-install folder is over 4 GB, too big for FAT32.");
                onStick += postFiles.Sum(f => f.Length);
            }

            // Progress now uses the real size instead of the estimate
            totalWork = Math.Max(1, totalWork + (onStick - iso.OnStickBytes) * 2);
            // Room for the files plus what 32 KB blocks can waste (up to one block per file and folder)
            long blocks = (long)(iso.FileCount + extra.Count + postFiles.Count + 8) * DiskService.IsoCluster;
            long needed = Layout.PartitionBytes(onStick + blocks);
            if (needed > StickPlan.Fat32MaxVolume)
                throw new InvalidOperationException($"{iso.FileName} needs {Format.Size(needed)}, more than the 32 GB a FAT32 partition can be on Windows." +
                    (iso.NeedsEsdConvert ? " Keep fewer Windows editions (Editions...)." : ""));
            ct.ThrowIfCancellationRequested();

            // ---- b. Its partition
            Step($"Creating the partition for {iso.FileName} (label {label}, {Format.Size(needed)})", show: false);
            SetActivity($"Preparing {what}", false, "Creating its partition");
            var old = e.IsReplace
                ? DiskService.GetPartitions(disk).FirstOrDefault(p => p.Guid.Equals(e.Existing!.PartitionGuid, StringComparison.OrdinalIgnoreCase))
                : null;
            PartInfo part;
            if (old != null && old.Size >= needed && !e.Existing!.WholeImage)
            {
                touchedOld = true;
                part = DiskService.Reformat(disk, old.Guid, label, DiskService.ClusterFor(old.Size));
            }
            else
            {
                if (old != null)
                {
                    touchedOld = true;
                    Say("    The new ISO needs more room than the old one had, so the old partition is removed.");
                    DiskService.RemovePartition(disk, old.Guid);
                }
                var free = Layout.FreeExtents(plan.Disk.SizeBytes, DiskService.GetPartitions(disk).Select(p => (p.Offset, p.Size)));
                long off = Layout.Take(free, needed)
                    ?? throw new InvalidOperationException($"Not enough free space on the stick for {iso.FileName}: it needs {Format.Size(needed)}, " +
                                                           $"the largest free space is {Format.Size(Layout.Largest(free))}.");
                part = DiskService.CreateFat32(disk, off, needed, label, DiskService.ClusterFor(needed));
            }
            created = part;
            string target = part.Letter + @":\";

            // ---- c. Copy
            Step($"Copying the files of {iso.FileName} to the stick", show: false);
            var copyClock = Stopwatch.StartNew();
            SetActivity($"Copying {what}", true);
            long baseWork = workDone;
            itemBase = baseWork;
            itemTotal = onStick;
            var copier = new FileCopier();
            copier.Progress += b => Report(baseWork + b, totalWork);
            copier.FileStarted += f => SetDetail(Path.GetRelativePath(target, f));
            int patched = 0;
            bool labelChanged = !string.IsNullOrEmpty(iso.VolumeLabel) && iso.VolumeLabel != label;
            copier.Patch = (file, data) =>
            {
                var r = labelChanged ? FileCopier.ReplaceLabel(file, data, iso.VolumeLabel, label) : null;
                if (r != null) { patched++; Say($"    Updated the volume label in {Path.GetFileName(file)}"); }
                // Ubuntu-type ISOs: its own menu must never make a partition on the stick by itself
                if (!iso.IsWindows && Casper.IsMenuFile(Path.GetRelativePath(src, file)) && Casper.AddNoPersistent(r ?? data) is byte[] c)
                {
                    r = c;
                    Say($"    Added \"nopersistent\" to {Path.GetRelativePath(src, file)} (stops Ubuntu making partitions on the stick by itself)");
                }
                return r;
            };
            foreach (var file in new DirectoryInfo(src).EnumerateFiles("*", SearchOption.AllDirectories))
            {
                // A Windows install image over 4 GB was prepared above instead
                if (iso.NeedsWimSplit && file.FullName.Equals(wim, StringComparison.OrdinalIgnoreCase)) continue;
                if (iso.NeedsEsdConvert && file.FullName.Equals(esd, StringComparison.OrdinalIgnoreCase)) continue;
                if (newBootWim != null && file.FullName.Equals(bootWim, StringComparison.OrdinalIgnoreCase)) continue;
                string rel = Path.GetRelativePath(src, file.FullName);
                // Stored under another name, so the PC's own boot list shows only the stick's menu
                // (except loaders that open themselves by that name, e.g. Acronis)
                if (IsStandardLoader(rel) && !KeepsLoaderName(file.FullName)) rel = GrubConfig.HiddenLoader.Replace('/', Path.DirectorySeparatorChar);
                copier.Copy(file.FullName, Path.Combine(target, rel), ct);
            }
            foreach (var f in extra.OrderBy(f => Path.GetFileName(f).Length).ThenBy(f => f))
                copier.Copy(f, Path.Combine(target, "sources", Path.GetFileName(f)), ct);
            if (postFiles.Count > 0)
            {
                // sources\$OEM$\$1 is copied to C:\ by Windows Setup; the answer file runs the chosen file at first sign-in
                string oem = Path.Combine(target, "sources", "$OEM$", "$1", WindowsSetupOptions.PostInstallTarget);
                foreach (var f in postFiles)
                    copier.Copy(f.FullName, Path.Combine(oem, Path.GetRelativePath(iso.Setup.PostInstallFolder, f.FullName)), ct);
                Say($"    Added {postFiles.Count} post-install file(s); {iso.Setup.PostInstallRun} runs at the first sign-in.");
            }
            // Marker file the boot menu uses to find this partition
            copier.WriteBytes(Path.Combine(target, ".mbusb", e.Id), Encoding.UTF8.GetBytes(GrubConfig.CleanName(e.MenuName)));
            workDone += onStick;

            if (labelChanged)
            {
                Say($"    Volume label: {label} (the ISO's own label \"{iso.VolumeLabel}\" doesn't fit FAT32)");
                if (patched == 0 && !iso.IsWindows)
                    Say("    WARNING: no boot config mentioned the old label. If this ISO looks for its label, it may not boot.");
            }

            DiskService.Flush(new[] { part.Letter });
            copyTime += copyClock.Elapsed;
            bytesWritten += copier.Written.Sum(w => w.Length);

            // ---- d. Read it back (or later, with Check stick, if that was chosen when this step was first reached)
            if (!CheckNow($"{iso.FileName} has been copied"))
            {
                workDone += onStick;
                Say("    Not read back now (you chose to check later): run Check stick to check it.");
                StickStore.SaveHashes(bootRoot, e.Id, target, copier.Written);
                complete = true;
                return MakeEntry();
            }
            Step($"Checking what was written for {iso.FileName} (reading it back from the stick)", show: false);
            var readClock = Stopwatch.StartNew();
            Say("    Checking what was written...");
            SetActivity($"Checking {what}", false, "Saving everything to the stick first");
            long verifyBase = workDone;
            itemBase = verifyBase;
            itemTotal = copier.Written.Sum(w => w.Length);
            SetActivity($"Checking {what} (reading it back from the stick)", true);
            var bad = FileCopier.Verify(copier.Written, b => Report(verifyBase + b, totalWork), Say,
                f => SetDetail(Path.GetRelativePath(target, f)), ct);
            workDone += onStick;
            if (bad.Count > 0)
                throw new InvalidOperationException(
                    $"{bad.Count} file(s) read back from the USB drive don't match what was written " +
                    $"(first: {bad[0]}). The USB drive may be faulty.");
            Say($"    Verified {copier.Written.Count} files.");
            readTime += readClock.Elapsed;
            bytesRead += copier.Written.Sum(w => w.Length);
            // Kept on the stick so Check stick can re-read everything later
            StickStore.SaveHashes(bootRoot, e.Id, target, copier.Written);

            complete = true;
            return MakeEntry();

            StickEntry MakeEntry() => new StickEntry
            {
                Id = e.Id,
                MenuName = GrubConfig.CleanName(e.MenuName),
                IsoFileName = iso.FileName,
                IsoSha256 = iso.Sha256,
                HashStatus = iso.HashStatus,
                HashSource = iso.ExpectedSource,
                IsWindows = iso.IsWindows,
                NeedsDriveLetter = iso.WindowsBased,
                Editions = iso.NeedsEsdConvert ? iso.KeptEditions.Select(k => k.Name).ToList() : new(),
                SetupSummary = iso.IsWindows ? iso.Setup.Summary : "",
                DriverHooks = newBootWim != null && iso.Setup.UseDriverPacks,
                LegacyImage = iso.LegacyImage,
                LegacyFloppy = iso.LegacyFloppy,
                OriginalLabel = iso.VolumeLabel,
                FatLabel = label,
                PartitionGuid = part.Guid,
                PartitionBytes = part.Size,
                ContentBytes = onStick,
                WrittenUtc = DateTime.UtcNow,
                Casper = iso.Casper,
                CasperSafe = iso.CasperSafe,
                CasperChecked = true,
                CasperLevel = StickEntry.CurrentCasperLevel,
                LoaderHidden = true,
                LoaderLevel = StickEntry.CurrentLoaderLevel,
                SecureBoot = iso.SecureBoot,
                Folder = GrubConfig.CleanName(e.Folder),
            };
        }
        finally
        {
            if (!wasMounted) IsoService.Dismount(iso.Path);
            if (temp != null) try { Directory.Delete(temp, true); } catch { /* temp clean-up only */ }
            if (bootTemp != null) try { Directory.Delete(bootTemp, true); } catch { /* temp clean-up only */ }
            if (!complete)
            {
                if (created != null)
                {
                    try
                    {
                        DiskService.RemovePartition(disk, created.Guid);
                        Say("    Removed the unfinished partition, so its space is free again.");
                    }
                    catch (Exception ex) { Say("    (Couldn't remove the unfinished partition: " + ex.Message + ")"); }
                }
                if (e.IsReplace && !touchedOld) restoreOnExit.Add((e.Id, e.Existing!));
            }
        }
    }

    int lastPercent = -1;

    /// <summary>Tells the window the progress: the bar when the percentage changes, the status line a few times a second.</summary>
    void Report(long work, long total)
    {
        statusWork = work;
        statusTotal = total;
        int pct = (int)Math.Clamp(100.0 * work / total, 0, 99);
        if (pct != lastPercent)
        {
            lastPercent = pct;
            Progress?.Invoke(pct);
        }
        SendStatus(force: false);
    }

    /// <summary>A new activity, e.g. "Copying 2 of 4: Ubuntu". Measured = it moves data (speed makes sense).</summary>
    void SetActivity(string what, bool isMeasured, string? newDetail = null)
    {
        activity = what;
        measured = isMeasured;
        detail = newDetail;
        SendStatus(force: true);
    }

    void SetDetail(string? newDetail)
    {
        detail = newDetail;
        SendStatus(force: false);
    }

    void SendStatus(bool force)
    {
        long now = Environment.TickCount64;
        if (!force && now - lastStatusTicks < 250) return;   // at most 4 updates a second
        lastStatusTicks = now;
        long item = Math.Clamp(statusWork - itemBase, 0, Math.Max(itemTotal, 0));
        Status?.Invoke(new ProgressInfo(activity, detail, measured, statusWork, statusTotal, item, itemTotal));
    }

    static void CheckSameDisk(UsbDisk disk)
    {
        // Disk numbers can change if drives are unplugged/replugged, so check the
        // number still points at the same USB drive that was picked.
        var now = DiskService.ListUsbDisks().FirstOrDefault(d => d.Number == disk.Number);
        if (now == null || now.SizeBytes != disk.SizeBytes || now.Name != disk.Name)
            throw new InvalidOperationException("The selected USB drive has changed or been removed. Refresh and try again.");
    }

    static string HashLine(IsoImage iso) => iso.HashStatus switch
    {
        HashStatus.Verified => $"matches {iso.ExpectedSource}",
        HashStatus.Mismatch => $"DOES NOT MATCH {iso.ExpectedSource}",
        _ => "not checked (no expected hash given)",
    };

    /// <summary>Creates the exFAT tools partition at the end of the stick.</summary>
    /// <summary>
    /// Makes the saved-files partition for an Ubuntu entry: a Linux-type partition in the first free
    /// space big enough, with an empty ext4 filesystem labelled "writable" written and read back.
    /// </summary>
    void CreatePersist(StickPlan plan, PlanEntry e, StickEntry target, CancellationToken ct)
    {
        int disk = plan.Disk.Number;
        long size = Layout.RoundUp(e.PersistBytes);
        string name = GrubConfig.CleanName(e.MenuName);
        Step($"Making the saved-files partition for \"{name}\" ({Format.Size(size)}, ext4)");
        SetActivity($"Making the saved-files partition ({name})", false, "Creating the partition");
        var free = Layout.FreeExtents(plan.Disk.SizeBytes, DiskService.GetPartitions(disk).Select(p => (p.Offset, p.Size)));
        long off = Layout.Take(free, size)
            ?? throw new InvalidOperationException($"Not enough free space for the saved files of {name}: they need {Format.Size(size)}, " +
                                                   $"the largest free space is {Format.Size(Layout.Largest(free))}.");
        var part = DiskService.CreateLinuxPartition(disk, off, size);
        try
        {
            var regions = ExtFs.Build(part.Size, Casper.PersistLabel, Guid.NewGuid(), Guid.NewGuid(), (uint)DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            long bytes = regions.Sum(r => r.Length);
            Say($"    Writing an empty ext4 filesystem (label \"{Casper.PersistLabel}\", {Format.Size(bytes)} of it to write and check)...");
            int lastPct = -1;
            RawDisk.WritePartition(disk, part, regions, (done, total) =>
            {
                int pct = (int)(100 * done / Math.Max(1, total));
                if (pct == lastPct) return;
                lastPct = pct;
                SetDetail(done * 2 <= total ? $"Writing the filesystem: {pct * 2}%" : $"Checking it: {(pct - 50) * 2}%");
            }, Say, ct);
            Say("    Saved-files partition ready and checked.");
        }
        catch
        {
            try { DiskService.RemovePartition(disk, part.Guid); Say("    Removed the unfinished saved-files partition."); }
            catch (Exception ex) { Say("    (Couldn't remove the unfinished saved-files partition: " + ex.Message + ")"); }
            throw;
        }
        target.PersistPartitionGuid = part.Guid;
        target.PersistBytes = part.Size;
    }

    /// <summary>
    /// Entries written before 0.4.3: reads whether each non-Windows ISO is Ubuntu-type (so it can keep
    /// files), and adds "nopersistent" to its own menu so it never makes a partition on the stick by
    /// itself. Check stick's record of the changed files is updated to match.
    /// </summary>
    /// <summary>Entries written by older versions that still need updating (see UpgradeUbuntuEntries).</summary>
    static List<StickEntry> NeedUpgrade(IEnumerable<StickEntry> entries) =>
        entries.Where(x => !x.WholeImage && (x.CasperLevel < StickEntry.CurrentCasperLevel && !x.IsWindows || !x.LoaderHidden
                                              || x.LoaderLevel < StickEntry.CurrentLoaderLevel)).ToList();

    void UpgradeUbuntuEntries(int disk, string bootRoot, IEnumerable<StickEntry> entries, Action<int, int, StickEntry>? onEntry = null)
    {
        var todo = NeedUpgrade(entries);
        for (int n = 0; n < todo.Count; n++)
        {
            var e = todo[n];
            onEntry?.Invoke(n, todo.Count, e);
            Step($"Updating \"{e.MenuName}\" for this version", show: false);
            try
            {
                string root = DiskService.EnsureLetter(disk, e.PartitionGuid).Letter + @":\";
                if (!e.LoaderHidden || e.LoaderLevel < StickEntry.CurrentLoaderLevel) HideLoader(e, root, bootRoot);
                string cfg = Path.Combine(root, Casper.GrubCfg.Replace('/', Path.DirectorySeparatorChar));
                if (e.CasperLevel < StickEntry.CurrentCasperLevel && !e.IsWindows && File.Exists(cfg))
                {
                    string text = File.ReadAllText(cfg);
                    e.Casper ??= Casper.Parse(text);
                    e.CasperSafe ??= Casper.ParseSafe(text);
                    var changed = new List<WrittenFile>();
                    foreach (var rel in new[] { Casper.GrubCfg, "boot/grub/loopback.cfg" })
                    {
                        string f = Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar));
                        if (!File.Exists(f) || Casper.AddNoPersistent(File.ReadAllBytes(f)) is not byte[] patched) continue;
                        File.SetAttributes(f, FileAttributes.Normal);
                        File.WriteAllBytes(f, patched);
                        changed.Add(new WrittenFile(f, patched.Length, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(patched)).ToLowerInvariant()));
                    }
                    if (changed.Count > 0)
                    {
                        DiskService.Flush(new[] { root[..1] });
                        if (FileCopier.Verify(changed, null, null).Count > 0)
                            throw new IOException("the changed menu file didn't read back correctly");
                        var list = StickStore.LoadHashes(bootRoot, e.Id, root);
                        if (list != null)
                        {
                            foreach (var c in changed)
                            {
                                int i = list.FindIndex(w => w.Path.Equals(c.Path, StringComparison.OrdinalIgnoreCase));
                                if (i >= 0) list[i] = c;
                            }
                            StickStore.SaveHashes(bootRoot, e.Id, root, list);
                        }
                        Say($"\"{e.MenuName}\": added \"nopersistent\" to its own menu, so it no longer makes a partition on the stick by itself.");
                    }
                }
                e.CasperChecked = true;
                e.CasperLevel = StickEntry.CurrentCasperLevel;
            }
            catch (Exception ex)
            {
                Say($"(Couldn't check \"{e.MenuName}\" for Ubuntu settings: {ex.Message}. It's tried again next time.)");
            }
            finally
            {
                try { DiskService.RemoveDriveLetter(disk, e.PartitionGuid); } catch { /* removed for all partitions at the end anyway */ }
            }
        }
    }

    static bool IsStandardLoader(string relativePath) =>
        relativePath.Replace('\\', '/').TrimStart('/').Equals(GrubConfig.StandardLoader, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Boot loaders that open their own file by its standard name and fail if it's renamed
    /// (Acronis: "Error occurred while opening the file"). Their partition keeps BOOTX64.EFI,
    /// so it shows in the PC's own boot list, but they start.
    /// </summary>
    public static bool KeepsLoaderName(string loaderPath)
    {
        try { return KeepsLoaderName(File.ReadAllBytes(loaderPath)); }
        catch { return false; }
    }

    public static bool KeepsLoaderName(byte[] data)
    {
        foreach (var marker in new[] { "acronis" })
        {
            var m = Encoding.ASCII.GetBytes(marker);
            for (int i = 0; i + m.Length <= data.Length; i++)
            {
                int k = 0;
                while (k < m.Length && (data[i + k] | 0x20) == m[k]) k++;
                if (k == m.Length) return true;
            }
        }
        return false;
    }

    /// <summary>
    /// ISOs written before 0.6.1: renames EFI\BOOT\BOOTX64.EFI to MBUSBX64.EFI so the PC's own boot list
    /// stops showing its partition. A loader that needs its standard name (Acronis) is renamed back
    /// instead (0.6.1 to 0.7.2 renamed those too). Check stick's record is updated to match.
    /// </summary>
    void HideLoader(StickEntry e, string root, string bootRoot)
    {
        string standard = Path.Combine(root, GrubConfig.StandardLoader.Replace('/', Path.DirectorySeparatorChar));
        string hidden = Path.Combine(root, GrubConfig.HiddenLoader.Replace('/', Path.DirectorySeparatorChar));
        string? from = null, to = null;
        if (File.Exists(standard) && !File.Exists(hidden) && !KeepsLoaderName(standard)) (from, to) = (standard, hidden);
        else if (File.Exists(hidden) && !File.Exists(standard) && KeepsLoaderName(hidden)) (from, to) = (hidden, standard);
        if (from != null && to != null)
        {
            File.SetAttributes(from, FileAttributes.Normal);
            File.Move(from, to);
            DiskService.Flush(new[] { root[..1] });
            var list = StickStore.LoadHashes(bootRoot, e.Id, root);
            if (list != null)
            {
                int i = list.FindIndex(w => w.Path.Equals(from, StringComparison.OrdinalIgnoreCase));
                if (i >= 0) { list[i] = list[i] with { Path = to }; StickStore.SaveHashes(bootRoot, e.Id, root, list); }
            }
            Say(to == hidden
                ? $"\"{e.MenuName}\": its boot file is now hidden from the PC's own boot list (only the stick's menu shows there)."
                : $"\"{e.MenuName}\": its boot file has its standard name back (this loader needs it to start).");
        }
        e.LoaderHidden = true;
        e.LoaderLevel = StickEntry.CurrentLoaderLevel;
    }

    PartInfo CreateToolsPartition(int disk, StickPlan plan)
    {
        long size = Layout.RoundUp(plan.ToolsBytes);
        var free = Layout.FreeExtents(plan.Disk.SizeBytes, DiskService.GetPartitions(disk).Select(p => (p.Offset, p.Size)));
        long off = Layout.TakeEnd(free, size, plan.Disk.SizeBytes)
            ?? throw new InvalidOperationException($"Not enough room at the end of the stick for a {Format.Size(size)} tools partition.");
        return DiskService.CreateFormatted(disk, off, size, ToolsLabel, "exFAT");
    }

    public const string ToolsLabel = "TOOLS";

    /// <summary>
    /// Creates, resizes or removes the tools partition. Windows can't resize exFAT, so the files are
    /// copied to this PC, the partition is made again at its new size, and the files are copied back
    /// and read back to check them. If anything goes wrong after the old partition is gone, the copy
    /// on this PC is kept and its folder is named in the log.
    /// </summary>
    void ChangeToolsPartition(int disk, StickPlan plan, StickManifest manifest, string bootRoot, CancellationToken ct)
    {
        var old = plan.ExistingTools;
        string? backup = null;
        bool oldRemoved = false;
        var saved = new List<WrittenFile>();
        try
        {
            if (old != null)
            {
                string oldRoot = DiskService.EnsureLetter(disk, old.Guid).Letter + @":\";
                var files = new DirectoryInfo(oldRoot).EnumerateFiles("*", SearchOption.AllDirectories)
                    .Where(f => !f.FullName.Contains(@"\System Volume Information\", StringComparison.OrdinalIgnoreCase)).ToList();
                if (files.Count > 0 && plan.ToolsBytes > 0)
                {
                    long bytes = files.Sum(f => f.Length);
                    Step($"Copying the tools files ({files.Count} files, {Format.Size(bytes)}) to this PC");
                    backup = MakeTemp(bytes + 512 * Format.MiB);
                    itemBase = statusWork; itemTotal = bytes;
                    SetActivity("Moving the tools files: copying them to this PC", true);
                    var copier = new FileCopier();
                    long baseWork = statusWork;
                    copier.Progress += b => Report(baseWork + b, Math.Max(statusTotal, baseWork + bytes * 4));
                    copier.FileStarted += f => SetDetail(Path.GetRelativePath(backup, f));
                    foreach (var d in new DirectoryInfo(oldRoot).EnumerateDirectories("*", SearchOption.AllDirectories)
                                 .Where(d => !d.FullName.Contains("System Volume Information", StringComparison.OrdinalIgnoreCase)))
                        Directory.CreateDirectory(Path.Combine(backup, Path.GetRelativePath(oldRoot, d.FullName)));
                    foreach (var f in files) copier.Copy(f.FullName, Path.Combine(backup, Path.GetRelativePath(oldRoot, f.FullName)), ct);
                    var bad = FileCopier.Verify(copier.Written, null, Say, null, ct);
                    if (bad.Count > 0) throw new InvalidOperationException($"The tools files didn't copy to this PC correctly (first: {bad[0]}). Nothing on the stick was changed.");
                    saved = copier.Written;
                    Say($"    Copied {saved.Count} tools files to {backup}");
                }
                else if (files.Count > 0)
                {
                    Say($"    Removing the tools partition and its {files.Count} files (as chosen).");
                }
                ct.ThrowIfCancellationRequested();
                Step("Removing the old tools partition");
                SetActivity("Moving the tools files: removing the old partition", false);
                DiskService.RemovePartition(disk, old.Guid);
                oldRemoved = true;
                manifest.ToolsPartitionGuid = null;
                manifest.ToolsBytes = 0;
                SaveMenu(bootRoot, manifest, plan, new Dictionary<string, StickEntry>(plan.Entries.Where(e => !e.NeedsWrite).ToDictionary(e => e.Id, e => e.Existing!)));
            }

            if (plan.ToolsBytes > 0)
            {
                Step($"Creating the tools partition ({Format.Size(Layout.RoundUp(plan.ToolsBytes))}, exFAT)");
                SetActivity("Creating the tools partition", false);
                var tools = CreateToolsPartition(disk, plan);
                manifest.ToolsPartitionGuid = tools.Guid;
                manifest.ToolsBytes = tools.Size;

                if (saved.Count > 0)
                {
                    string newRoot = tools.Letter + @":\";
                    long bytes = saved.Sum(f => f.Length);
                    Step($"Copying the tools files back ({saved.Count} files)");
                    itemBase = statusWork; itemTotal = bytes;
                    SetActivity("Moving the tools files: copying them back to the stick", true);
                    var copier = new FileCopier();
                    long baseWork = statusWork;
                    copier.Progress += b => Report(baseWork + b, Math.Max(statusTotal, baseWork + bytes * 2));
                    copier.FileStarted += f => SetDetail(Path.GetRelativePath(newRoot, f));
                    foreach (var d in new DirectoryInfo(backup!).EnumerateDirectories("*", SearchOption.AllDirectories))
                        Directory.CreateDirectory(Path.Combine(newRoot, Path.GetRelativePath(backup!, d.FullName)));
                    foreach (var f in saved) copier.Copy(f.Path, Path.Combine(newRoot, Path.GetRelativePath(backup!, f.Path)), CancellationToken.None);
                    DiskService.Flush(new[] { tools.Letter });
                    SetActivity("Moving the tools files: checking them on the stick", true);
                    var bad = FileCopier.Verify(copier.Written, null, Say, f => SetDetail(Path.GetRelativePath(newRoot, f)), CancellationToken.None);
                    if (bad.Count > 0)
                        throw new InvalidOperationException($"{bad.Count} tools file(s) didn't copy back correctly. Your files are safe on this PC in {backup}.");
                    Say($"    {saved.Count} tools files are back on the stick and checked.");
                }
            }
            // Done: the copy on this PC is no longer needed
            if (backup != null) { try { Directory.Delete(backup, true); } catch { /* temp only */ } backup = null; }
        }
        catch
        {
            if (backup != null && saved.Count > 0 && oldRemoved)
                Say($"    YOUR TOOLS FILES ARE SAFE ON THIS PC in {backup}. Copy them back to the stick once the problem is sorted.");
            else if (backup != null) try { Directory.Delete(backup, true); } catch { /* temp only; the stick still has them */ }
            throw;
        }
    }

    /// <summary>
    /// Copies the ISO's Setup image (boot.wim) to this PC, opens its Setup part with DISM, adds the
    /// chosen drivers and the answer file (Autounattend.xml), and saves it. Returns the new boot.wim.
    /// If anything fails or the build is cancelled, the opened image is closed without saving.
    /// </summary>
    string CustomizeBootImage(IsoImage iso, string bootWim, string temp, string what, CancellationToken ct)
    {
        string work = Path.Combine(temp, "boot.wim");
        string mount = Path.Combine(temp, "mount");
        Directory.CreateDirectory(mount);
        Step($"Preparing Windows Setup's image for {iso.FileName}", show: false);
        SetActivity($"Customising Windows Setup ({what})", false, "Copying Setup's image to this PC");
        File.Copy(bootWim, work, true);
        File.SetAttributes(work, FileAttributes.Normal);   // files from an ISO are read-only

        var (index, language) = SetupImageInfo(work);
        Say($"    Customising Windows Setup (image {index}, language {language ?? "unknown"}): {iso.Setup.Summary}");
        SetActivity($"Customising Windows Setup ({what})", false, "Opening Setup's image (DISM)");
        RunDism($"/Mount-Image /ImageFile:\"{work}\" /Index:{index} /MountDir:\"{mount}\"", ct);
        bool mounted = true;
        try
        {
            foreach (var folder in iso.Setup.DriverFolders)
            {
                ct.ThrowIfCancellationRequested();
                Say($"    Adding drivers from {folder}");
                SetActivity($"Customising Windows Setup ({what})", false, $"Adding drivers from {Path.GetFileName(folder.TrimEnd('\\'))}");
                RunDism($"/Image:\"{mount}\" /Add-Driver /Driver:\"{folder}\" /Recurse", ct);
            }
            if (UnattendBuilder.For(iso.Setup, language) is string answers)
            {
                Say(iso.Setup.Enabled ? "    Adding the automatic setup answer file" + (iso.Setup.UseDriverPacks ? " (with the driver-pack step)" : "")
                                      : "    Adding the driver-pack step (Setup still asks everything as normal)");
                File.WriteAllText(Path.Combine(mount, "Autounattend.xml"), answers, new UTF8Encoding(false));
            }
            SetActivity($"Customising Windows Setup ({what})", false, "Saving Setup's image (DISM)");
            RunDism($"/Unmount-Image /MountDir:\"{mount}\" /Commit", ct);
            mounted = false;
        }
        finally
        {
            if (mounted)
            {
                // Close it without saving; never leave an image open on this PC
                try { RunDism($"/Unmount-Image /MountDir:\"{mount}\" /Discard", CancellationToken.None); } catch { /* next line tidies up */ }
                try { RunDism("/Cleanup-Mountpoints", CancellationToken.None); } catch { /* best effort */ }
            }
        }
        return work;
    }

    /// <summary>Index of the Setup image inside boot.wim (normally 2) and its language (e.g. en-GB).</summary>
    static (int Index, string? Language) SetupImageInfo(string bootWim)
    {
        string r = PowerShellRunner.Run($@"
$imgs = @(Get-WindowsImage -ImagePath {PowerShellRunner.Quote(bootWim)})
$setup = $imgs | Where-Object {{ $_.ImageName -like '*Setup*' }} | Select-Object -First 1
if (-not $setup) {{ $setup = $imgs | Select-Object -Last 1 }}
$full = Get-WindowsImage -ImagePath {PowerShellRunner.Quote(bootWim)} -Index $setup.ImageIndex
$lang = ''
if ($full.Languages) {{ $lang = @($full.Languages)[[int]$full.DefaultLanguageIndex] }}
""$($setup.ImageIndex)|$lang""");
        var parts = r.Trim().Split('|');
        int idx = int.TryParse(parts[0], out int n) ? n : 2;
        string? lang = parts.Length > 1 && parts[1].Trim().Length > 0 ? parts[1].Trim() : null;
        return (idx, lang);
    }

    /// <summary>A temporary folder on this PC, after checking there's room for the work.</summary>
    static string MakeTemp(long needBytes)
    {
        string baseDir = Path.Combine(Path.GetTempPath(), "BootHop");
        var drive = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(baseDir))!);
        if (drive.AvailableFreeSpace < needBytes)
            throw new InvalidOperationException(
                $"Not enough free space on this PC's {drive.Name} drive to prepare the Windows image: " +
                $"needs about {Format.Size(needBytes)}, has {Format.Size(drive.AvailableFreeSpace)}.");
        string temp = Path.Combine(baseDir, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        return temp;
    }

    /// <summary>Splits a .wim into install.swm, install2.swm, ... in temp and returns their paths.</summary>
    static List<string> Split(string wim, string temp, CancellationToken ct)
    {
        string swmDir = Path.Combine(temp, "swm");
        Directory.CreateDirectory(swmDir);
        RunDism($"/Split-Image /ImageFile:\"{wim}\" /SWMFile:\"{Path.Combine(swmDir, "install.swm")}\" /FileSize:{SwmPartMiB}", ct);
        // A converted .wim is no longer needed once split; free the space
        if (wim.StartsWith(temp, StringComparison.OrdinalIgnoreCase)) File.Delete(wim);
        return Directory.GetFiles(swmDir, "install*.swm").ToList();
    }

    /// <summary>Runs DISM. If the build is cancelled, DISM is stopped and the step ends straight away.</summary>
    static void RunDism(string args, CancellationToken ct)
    {
        var psi = new ProcessStartInfo
        {
            FileName = Path.Combine(Environment.SystemDirectory, "dism.exe"),
            Arguments = args,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        var sw = Stopwatch.StartNew();
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("Could not start DISM.");
        var outTask = p.StandardOutput.ReadToEndAsync();
        var errTask = p.StandardError.ReadToEndAsync();
        while (!p.WaitForExit(500))
        {
            if (!ct.IsCancellationRequested) continue;
            try { p.Kill(entireProcessTree: true); p.WaitForExit(15000); } catch { /* already gone */ }
            ToolTrace.Record("DISM", args + " (stopped: build cancelled)", -1, sw.Elapsed);
            ct.ThrowIfCancellationRequested();
        }
        p.WaitForExit();
        string output = outTask.Result;
        ToolTrace.Record("DISM", args, p.ExitCode, sw.Elapsed);
        if (p.ExitCode != 0)
        {
            string all = (output + "\n" + errTask.Result).Trim();
            string errLine = all.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.StartsWith("Error", StringComparison.OrdinalIgnoreCase)) ?? "";
            throw new StepFailedException($"DISM failed (exit code {p.ExitCode}). {errLine}".Trim(),
                $"Tool: DISM (exit code {p.ExitCode})\r\nCommand: dism.exe {args}\r\nOutput:\r\n{all}\r\n" +
                "(DISM's own log: C:\\Windows\\Logs\\DISM\\dism.log)");
        }
    }

    /// <summary>
    /// FAT32 volume label: the ISO's own label where possible (some Linux ISOs look for it).
    /// FAT32 allows 11 characters, so spaces, dots and other symbols are left out rather than
    /// replaced, to keep as much of the name and version as possible:
    /// "Ubuntu 26.04.1 L" becomes UBUNTU26041. Windows shows FAT32 labels in capitals.
    /// </summary>
    public static string FatLabel(IsoImage iso)
    {
        string src = string.IsNullOrWhiteSpace(iso.VolumeLabel) ? iso.DefaultMenuName : iso.VolumeLabel;
        string label = new string(src.ToUpperInvariant().Where(char.IsAsciiLetterOrDigit).ToArray());
        if (label.Length == 0) label = "ISO";
        return label.Length > 11 ? label[..11] : label;
    }

    /// <summary>Two partitions with the same label would confuse ISOs that look for their label.</summary>
    public static string UniqueLabel(string label, ISet<string> used)
    {
        if (!used.Contains(label)) return label;
        for (int n = 2; n < 100; n++)
        {
            string suffix = "_" + n;
            string candidate = (label.Length + suffix.Length > 11 ? label[..(11 - suffix.Length)] : label) + suffix;
            if (!used.Contains(candidate)) return candidate;
        }
        return label;
    }

    /// <summary>Writes the menu and stick.json, listing only entries that are complete, in menu order.</summary>
    void SaveMenu(string bootRoot, StickManifest manifest, StickPlan plan, Dictionary<string, StickEntry> done)
    {
        manifest.Entries = plan.Entries.Where(e => done.ContainsKey(e.Id))
            .Select(e => { var s = done[e.Id]; s.MenuName = GrubConfig.CleanName(e.MenuName); s.Folder = GrubConfig.CleanName(e.Folder); return s; })
            .ToList();
        if (!manifest.Entries.Any(x => x.Id == manifest.DefaultEntryId))
            manifest.DefaultEntryId = plan.EffectiveDefault != null && done.ContainsKey(plan.EffectiveDefault)
                ? plan.EffectiveDefault : manifest.Entries.FirstOrDefault()?.Id;
        manifest.ToolVersion = ToolVersion;
        manifest.UpdatedUtc = DateTime.UtcNow;

        var copier = new FileCopier();
        copier.WriteBytes(Path.Combine(bootRoot, @"EFI\BOOT\grub.cfg"), new UTF8Encoding(false).GetBytes(GrubConfig.Make(manifest)));
        copier.WriteBytes(Path.Combine(bootRoot, @"EFI\BOOT\theme\theme.txt"), new UTF8Encoding(false).GetBytes(GrubConfig.MakeTheme(manifest)));
        copier.WriteBytes(Path.Combine(bootRoot, @"EFI\BOOT\theme\legacy.txt"), new UTF8Encoding(false).GetBytes(GrubConfig.MakeLegacyTheme(manifest)));
        copier.WriteBytes(Path.Combine(bootRoot, StickStore.ManifestPath), JsonSerializer.SerializeToUtf8Bytes(manifest, StickStore.Json));
        DiskService.Flush(new[] { bootRoot[..1] });
        var bad = FileCopier.Verify(copier.Written, null, null);
        if (bad.Count > 0) throw new InvalidOperationException("The boot menu didn't read back correctly from the USB drive.");
    }

    /// <summary>
    /// Makes the stick start on PCs in legacy BIOS mode too. Done after the partitions are in place, as Windows may
    /// rewrite the first sector when they change. If it can't be done the stick still works on UEFI PCs, so it's only said.
    /// </summary>
    void WriteLegacyBoot(int disk, StickManifest manifest)
    {
        Step("Adding legacy BIOS boot", show: false);
        try
        {
            LegacyBoot.Install(disk);
            manifest.LegacyBoot = true;
            Say("    Legacy BIOS boot: ready (UEFI boot is separate and unchanged).");
        }
        catch (Exception ex)
        {
            manifest.LegacyBoot = false;
            Say($"    WARNING: legacy BIOS boot couldn't be added: {ex.Message}. The stick still starts on UEFI PCs" +
                (manifest.Entries.Any(e => e.LegacyImage) ? ", but its DOS images can't be started." : "."));
        }
    }

    /// <summary>
    /// For each whole ISO whose kernel isn't signed for Secure Boot (Kali): puts a copy of the kernel in the boot
    /// partition's APPROVE folder, for "Approve ... on this PC" in the menu. If that can't be done, the ISO still
    /// starts with Secure Boot off, so it's only said.
    /// </summary>
    void WriteApprovals(int disk, string bootRoot, ICollection<StickEntry> entries)
    {
        string folder = Path.Combine(bootRoot, GrubConfig.ApproveFolder);
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in entries)
        {
            if (!e.WholeImage || e.SecureBoot == SecureBootStatus.Signed || e.MenuKernel.Length == 0) { e.ApproveFile = ""; continue; }
            string name = GrubConfig.ApproveName(e.MenuName, used);
            string file = Path.Combine(folder, name);
            if (e.ApproveFile == name && File.Exists(file)) continue;
            string title = GrubConfig.CleanName(e.MenuName);
            e.ApproveFile = "";
            try
            {
                Step($"Adding \"Approve {title} on this PC\"", show: false);
                var part = DiskService.GetPartitions(disk).FirstOrDefault(p => p.Guid.Equals(e.PartitionGuid, StringComparison.OrdinalIgnoreCase))
                           ?? throw new InvalidOperationException("its partition wasn't found");
                byte[] kernel = RawDisk.ReadIsoFile(disk, part, e.MenuKernel, Say) ?? throw new InvalidOperationException($"{e.MenuKernel} wasn't found in the ISO");
                // Written by an older version that didn't record it: worked out now
                e.SecureBoot = SecureBootCheck.ForKernel(kernel);
                if (e.SecureBoot == SecureBootStatus.Signed) continue;
                if (e.SecureBoot == SecureBootStatus.Unknown) throw new InvalidOperationException($"{e.MenuKernel} isn't a kernel that can be approved");
                if (File.Exists(file)) File.Delete(file);
                var copier = new FileCopier();
                copier.WriteBytes(file, kernel);
                DiskService.Flush(new[] { bootRoot[..1] });
                if (FileCopier.Verify(copier.Written, null, null).Count > 0) throw new InvalidOperationException("it didn't read back correctly");
                e.ApproveFile = name;
                Say($"    {title}: can be approved on a PC with Secure Boot on (in the stick's menu).");
            }
            catch (Exception ex)
            {
                try { if (File.Exists(file)) File.Delete(file); } catch { /* left behind, not in the menu */ }
                Say($"    WARNING: {title} can't be approved for Secure Boot: {ex.Message}. It still starts with Secure Boot off.");
            }
        }
        // Copies of ISOs that were removed or renamed
        if (!Directory.Exists(folder)) return;
        var keep = entries.Select(e => e.ApproveFile).Where(n => n.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var f in Directory.GetFiles(folder))
            if (!keep.Contains(Path.GetFileName(f))) try { File.Delete(f); } catch { /* harmless */ }
        try { if (keep.Count == 0) Directory.Delete(folder); } catch { /* harmless */ }
    }

    void WriteBootFiles(string bootRoot)
    {
        // shim is what the firmware starts (signed by Microsoft); it then starts GRUB.
        // Written every time, so the stick gets the boot files bundled in this version.
        var copier = new FileCopier();
        foreach (var (res, name) in new[] { ("shimx64.efi", "BOOTX64.EFI"), ("grubx64.efi", "grubx64.efi"), ("mmx64.efi", "mmx64.efi") })
            copier.WriteBytes(Path.Combine(bootRoot, @"EFI\BOOT", name), Resource("BootFiles." + res));
        foreach (var (name, data) in LegacyBoot.Files())
            copier.WriteBytes(Path.Combine(bootRoot, @"EFI\BOOT", name), data);
        foreach (var name in GrubConfig.ThemeFiles)
            copier.WriteBytes(Path.Combine(bootRoot, @"EFI\BOOT\theme", name), Resource("BootFiles.theme." + name));
        DiskService.Flush(new[] { bootRoot[..1] });
        var bad = FileCopier.Verify(copier.Written, null, null);
        if (bad.Count > 0) throw new InvalidOperationException("The boot files didn't read back correctly from the USB drive.");
    }

    static byte[] Resource(string name)
    {
        using var res = Assembly.GetExecutingAssembly().GetManifestResourceStream(name)
                        ?? throw new InvalidOperationException($"Bundled file {name} is missing from the .exe.");
        using var ms = new MemoryStream();
        res.CopyTo(ms);
        return ms.ToArray();
    }

    void WriteLogHeader(StickPlan plan)
    {
        var sb = new StringBuilder();
        sb.Append("---- Details\r\n");
        sb.Append($"Windows: {Environment.OSVersion.VersionString} ({(Environment.Is64BitOperatingSystem ? "64-bit" : "32-bit")})\r\n");
        sb.Append($"Program: {Environment.ProcessPath}\r\n");
        sb.Append($"USB drive: disk {plan.Disk.Number}, {plan.Disk.Name}, {plan.Disk.SizeBytes:N0} bytes\r\n");
        sb.Append($"Mode: {(plan.Fresh ? "new stick (erase everything)" : "change existing stick")}\r\n");
        if (!plan.Fresh)
            foreach (var r in plan.Removed) sb.Append($"Remove: {r.MenuName} ({r.IsoFileName}, partition {r.PartitionGuid})\r\n");
        if (plan.RemoveForeign)
            foreach (var f in plan.ForeignPartitions) sb.Append($"Remove partition not made by this app: {f.Guid} ({f.Size:N0} bytes, type {f.GptType})\r\n");
        for (int i = 0; i < plan.Entries.Count; i++)
        {
            var e = plan.Entries[i];
            sb.Append($"Menu {i + 1}: \"{e.MenuName}\" - {(e.IsNew ? "new" : e.IsReplace ? "replace" : "unchanged")}\r\n");
            if (e.PersistChanged || e.PersistBytes > 0)
                sb.Append($"    Saved files: {(e.PersistBytes > 0 ? Format.Size(Layout.RoundUp(e.PersistBytes)) : "none")}" +
                          (e.DropsPersist ? " (current saved-files partition removed)" : "") + (e.MakesPersist ? " (new, empty)" : "") + "\r\n");
            if ((e.NewIso?.Casper ?? e.Existing?.Casper) is CasperBoot cb)
                sb.Append($"    Ubuntu start-up: linux {cb.Kernel} {cb.Args} / initrd {cb.Initrd}\r\n");
            if (e.NewIso is { } iso)
                sb.Append($"    ISO: {iso.Path}\r\n" +
                          $"    {iso.TypeText}, files {iso.ContentBytes:N0} bytes, label \"{iso.VolumeLabel}\"" +
                          (iso.WimBytes > 0 ? $", install.wim {iso.WimBytes:N0}" : "") +
                          (iso.EsdBytes > 0 ? $", install.esd {iso.EsdBytes:N0}" : "") +
                          $", SHA-256 {Format.Hash(iso.HashStatus).ToLowerInvariant()}\r\n" +
                          (iso.IsWindows && iso.Setup.Summary.Length > 0 ? $"    Windows Setup: {iso.Setup.Summary}" +
                              (iso.Setup.DriverFolders.Count > 0 ? $" ({string.Join("; ", iso.Setup.DriverFolders)})" : "") + "\r\n" : "") +
                          (iso.NeedsEsdConvert && iso.Editions.Count > 0
                              ? $"    Windows editions kept ({iso.KeepEditions.Count} of {iso.Editions.Count}): {string.Join(", ", iso.KeptEditions.Select(k => k.Name))}\r\n"
                              : ""));
        }
        try
        {
            var temp = new DriveInfo(Path.GetPathRoot(Path.GetTempPath())!);
            sb.Append($"Temp folder: {Path.GetTempPath()} ({temp.AvailableFreeSpace:N0} bytes free)\r\n");
        }
        catch { /* not essential */ }
        sb.Append("---- Steps (lines starting [PowerShell], [diskpart] or [DISM] are the Windows tools run)\r\n");
        lock (logText) logText.Append(sb);
    }

    void WriteFailure(Exception ex)
    {
        var sb = new StringBuilder();
        sb.Append("\r\n==================== BUILD FAILED ====================\r\n");
        sb.Append($"Failed while: {step}\r\n");
        sb.Append($"Reason: {ex.Message}\r\n");
        sb.Append($"Error type: {ex.GetType().FullName}\r\n");
        if (ex is StepFailedException sf) sb.Append("\r\n---- What Windows reported\r\n").Append(sf.Details).Append("\r\n");
        sb.Append("\r\n---- Technical details\r\n").Append(ex).Append("\r\n");
        sb.Append("======================================================\r\n");
        lock (logText) logText.Append(sb);
    }

    void SaveLog(string? bootRoot, bool ok, bool cancelled, string? kind = null)
    {
        string name = $"BootHop_{DateTime.Now:yyyy-MM-dd_HH-mm-ss}{(kind != null ? "_" + kind : "")}" +
                      $"{(ok ? "" : cancelled ? "_CANCELLED" : kind == "CHECK" ? "_PROBLEMS" : "_FAILED")}.log";
        string text;
        lock (logText) text = logText.ToString();

        // Next to the .exe, so there's always a log, even if the stick couldn't be written
        LogFilePath = LogFiles.Save(name, text);
        Log?.Invoke(LogFilePath != null ? $"Log saved: {LogFilePath}" : "(The log could not be saved next to the program.)");

        // A copy on the stick, when its boot partition exists
        if (bootRoot == null || !Directory.Exists(bootRoot)) return;
        try
        {
            string dir = Path.Combine(bootRoot, StickStore.LogsFolder);
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, name), text, new UTF8Encoding(false));
            DiskService.Flush(new[] { bootRoot[..1] });
        }
        catch (Exception ex)
        {
            Log?.Invoke("(The log could not be copied to the stick: " + ex.Message + ")");
        }
    }

    static StickManifest Clone(StickManifest m) =>
        JsonSerializer.Deserialize<StickManifest>(JsonSerializer.Serialize(m, StickStore.Json), StickStore.Json)!;
}
