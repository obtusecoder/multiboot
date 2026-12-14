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
public class Applier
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
    void Step(string what, bool show = true)
    {
        step = what;
        if (show) Say(what);
        else lock (logText) logText.Append($"[{DateTime.Now:HH:mm:ss}]   step: {what}\r\n");
    }

    public static string ToolVersion =>
        Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.0.0";

    public void Apply(StickPlan plan)
    {
        string? bootRoot = null;
        bool autoPlayPaused = false;
        bool ok = false;
        Say($"MultiBoot USB Builder {ToolVersion}");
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

            Step("Checking the USB drive is still the one chosen", show: false);
            CheckSameDisk(plan.Disk);
            Step("Pausing AutoPlay (stops \"format this disk?\" pop-ups)", show: false);
            autoPlayPaused = DiskService.PauseAutoPlay();
            Progress?.Invoke(0);

            var manifest = plan.Fresh
                ? new StickManifest { StickId = StickPlan.NewId() }
                : Clone(plan.Opened!.Manifest);
            manifest.TimeoutSeconds = plan.TimeoutSeconds;
            manifest.DefaultEntryId = plan.EffectiveDefault;

            // Entries done so far (untouched ones count as done)
            var done = new Dictionary<string, StickEntry>();
            foreach (var e in plan.Entries.Where(e => !e.NeedsWrite)) done[e.Id] = e.Existing!;

            // ---- 1. Make room
            int disk = plan.Disk.Number;
            SpacePlan space;
            if (plan.Fresh)
            {
                Step("Erasing the USB drive (diskpart: clean, convert gpt)...");
                SetActivity("Erasing the USB drive", false);
                DiskService.WipeToGpt(disk);

                // Plan around whatever Windows left on the erased drive (e.g. a reserved partition)
                Step("Working out where the partitions go", show: false);
                var afterWipe = DiskService.GetPartitions(disk);
                if (afterWipe.Count > 0)
                    Say($"    The erased drive already has {afterWipe.Count} partition(s) made by Windows; the new ones go after them.");
                space = plan.PlanSpace(afterWipe);
                if (space.Errors.Count > 0) throw new InvalidOperationException(string.Join("\n", space.Errors));

                Step("Creating the boot partition (MBUSB_BOOT)", show: false);
                SetActivity("Creating the boot partition", false);
                var boot = DiskService.CreateFat32(disk, space.BootOffset!.Value, StickPlan.BootPartitionMiB * Format.MiB, StickStore.BootLabel);
                bootRoot = boot.Letter + @":\";
                Step("Writing the boot files (shim, GRUB)", show: false);
                WriteBootFiles(bootRoot);
            }
            else
            {
                Step("Opening the stick's boot partition", show: false);
                SetActivity("Opening the stick", false);
                bootRoot = DiskService.EnsureLetter(disk, plan.Opened!.BootPartition.Guid).Letter + @":\";
                foreach (var r in plan.Removed)
                {
                    Step($"Removing \"{r.MenuName}\" ({r.IsoFileName})");
                    SetActivity($"Removing {r.MenuName}", false);
                    DiskService.RemovePartition(disk, r.PartitionGuid);
                }
                Step("Working out where the new partitions go", show: false);
                space = plan.PlanSpace(DiskService.GetPartitions(disk));
                if (space.Errors.Count > 0) throw new InvalidOperationException(string.Join("\n", space.Errors));
            }

            foreach (var e in plan.Entries.Where(e => e.IsReplace && !space.InPlace.Contains(e.Id)))
            {
                Step($"Removing the old partition of \"{e.Existing!.MenuName}\" (the new ISO needs more room)");
                DiskService.RemovePartition(disk, e.Existing.PartitionGuid);
            }

            // The menu now shows only what's complete, so the stick boots if a later step fails
            Step("Writing the boot menu", show: false);
            SaveMenu(bootRoot, manifest, plan, done);

            // ---- 2. Write each new or replacement ISO
            var writes = plan.Entries.Where(e => e.NeedsWrite).ToList();
            long totalWork = Math.Max(1, writes.Sum(e => e.NewIso!.OnStickBytes) * 2);   // copy + verify
            long workDone = 0;
            var usedLabels = new HashSet<string>(done.Values.Select(v => v.FatLabel), StringComparer.OrdinalIgnoreCase)
                { StickStore.BootLabel };

            for (int i = 0; i < writes.Count; i++)
            {
                var e = writes[i];
                var iso = e.NewIso!;
                string label = UniqueLabel(FatLabel(iso), usedLabels);
                usedLabels.Add(label);

                Step($"[{i + 1}/{writes.Count}] \"{GrubConfig.CleanName(e.MenuName)}\" from {iso.FileName}");
                string what = $"{i + 1} of {writes.Count}: {GrubConfig.CleanName(e.MenuName)}";
                Say($"    SHA-256 {iso.Sha256}: {HashLine(iso)}");

                Step($"Creating the partition for {iso.FileName} (label {label})", show: false);
                SetActivity($"Preparing {what}", false, "Creating its partition");
                PartInfo part = space.InPlace.Contains(e.Id)
                    ? DiskService.Reformat(disk, e.Existing!.PartitionGuid, label)
                    : DiskService.CreateFat32(disk, space.NewOffsets[e.Id], e.NeededBytes, label);
                string target = part.Letter + @":\";

                long baseWork = workDone;
                itemBase = baseWork;
                itemTotal = iso.OnStickBytes;
                var written = WriteIso(e, iso, target, label, what, b => Report(baseWork + b, totalWork));
                workDone += iso.OnStickBytes;

                Step($"Checking what was written for {iso.FileName} (reading it back from the stick)", show: false);
                Say("    Checking what was written...");
                SetActivity($"Checking {what}", false, "Saving everything to the stick first");
                DiskService.Flush(new[] { part.Letter });
                long verifyBase = workDone;
                itemBase = verifyBase;
                itemTotal = written.Sum(w => w.Length);
                SetActivity($"Checking {what} (reading it back from the stick)", true);
                var bad = FileCopier.Verify(written, b => Report(verifyBase + b, totalWork), Say,
                    f => SetDetail(Path.GetRelativePath(target, f)));
                workDone += iso.OnStickBytes;
                if (bad.Count > 0)
                    throw new InvalidOperationException(
                        $"{bad.Count} file(s) read back from the USB drive don't match what was written " +
                        $"(first: {bad[0]}). The USB drive may be faulty.");
                Say($"    Verified {written.Count} files.");

                done[e.Id] = new StickEntry
                {
                    Id = e.Id,
                    MenuName = GrubConfig.CleanName(e.MenuName),
                    IsoFileName = iso.FileName,
                    IsoSha256 = iso.Sha256,
                    HashStatus = iso.HashStatus,
                    HashSource = iso.ExpectedSource,
                    IsWindows = iso.IsWindows,
                    OriginalLabel = iso.VolumeLabel,
                    FatLabel = label,
                    PartitionGuid = part.Guid,
                    PartitionBytes = part.Size,
                    ContentBytes = iso.ContentBytes,
                    WrittenUtc = DateTime.UtcNow,
                };
                Step($"Adding {iso.FileName} to the boot menu", show: false);
                SaveMenu(bootRoot, manifest, plan, done);
            }

            // ---- 3. Final menu and boot files
            Step("Writing the boot menu...");
            SetActivity("Writing the boot menu", false);
            WriteBootFiles(bootRoot);
            SaveMenu(bootRoot, manifest, plan, done);
            Progress?.Invoke(100);
            statusWork = statusTotal;
            SetActivity("Done", false);
            Say("Done. Eject the USB drive safely before removing it.");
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
            if (autoPlayPaused) DiskService.ResumeAutoPlay();
            SaveLog(bootRoot, ok);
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

    List<WrittenFile> WriteIso(PlanEntry e, IsoImage iso, string target, string label, string what, Action<long> progress)
    {
        var copier = new FileCopier();
        copier.Progress += progress;
        copier.FileStarted += f => SetDetail(Path.GetRelativePath(target, f));
        int patched = 0;
        bool labelChanged = !string.IsNullOrEmpty(iso.VolumeLabel) && iso.VolumeLabel != label;
        if (labelChanged)
        {
            copier.Patch = (src, data) =>
            {
                var r = FileCopier.ReplaceLabel(src, data, iso.VolumeLabel, label);
                if (r != null)
                {
                    patched++;
                    Say($"    Updated the volume label in {Path.GetFileName(src)}");
                }
                return r;
            };
        }

        Step($"Mounting {iso.FileName}", show: false);
        SetActivity($"Preparing {what}", false, "Opening the ISO");
        string src = IsoService.Mount(iso.Path);
        string? temp = null;
        try
        {
            string wim = Path.Combine(src, @"sources\install.wim");
            string esd = Path.Combine(src, @"sources\install.esd");
            Step($"Copying the files of {iso.FileName} to the stick", show: false);
            SetActivity($"Copying {what}", true);
            foreach (var file in new DirectoryInfo(src).EnumerateFiles("*", SearchOption.AllDirectories))
            {
                // A Windows install image over 4 GB is handled below instead of copied
                if (iso.NeedsWimSplit && file.FullName.Equals(wim, StringComparison.OrdinalIgnoreCase)) continue;
                if (iso.NeedsEsdConvert && file.FullName.Equals(esd, StringComparison.OrdinalIgnoreCase)) continue;
                copier.Copy(file.FullName, Path.Combine(target, Path.GetRelativePath(src, file.FullName)));
            }

            // Everything is prepared on this PC first, then copied like any other file, so it gets verified too
            if (iso.NeedsWimSplit)
            {
                Step($"Splitting install.wim of {iso.FileName}", show: false);
                temp = MakeTemp((long)(iso.WimBytes * 1.05) + Format.MiB * 1024);
                Say($"    Splitting install.wim ({Format.Size(iso.WimBytes)}) into FAT32-sized parts...");
                SetActivity($"Splitting the Windows image ({what})", false, "DISM is splitting install.wim into FAT32-sized parts");
                CopySplit(copier, wim, temp, target, () => SetActivity($"Copying {what}", true));
            }
            else if (iso.NeedsEsdConvert)
            {
                // An .esd can't be split, so convert it to .wim (every edition in it), then split that
                Step($"Converting install.esd of {iso.FileName} to install.wim", show: false);
                temp = MakeTemp((long)(iso.EsdBytes * IsoImage.EsdToWimGrowth * 2) + Format.MiB * 1024);
                string tempWim = Path.Combine(temp, "install.wim");
                var editions = WindowsEditions(esd);
                Say($"    install.esd ({Format.Size(iso.EsdBytes)}) is too big for FAT32 and can't be split, so it is " +
                    $"converted to install.wim first ({editions.Count} editions). This can take 10-30 minutes.");
                for (int n = 0; n < editions.Count; n++)
                {
                    Say($"    Converting edition {n + 1} of {editions.Count}: {editions[n].Name}");
                    SetActivity($"Converting the Windows image ({what})", false,
                        $"Edition {n + 1} of {editions.Count}: {editions[n].Name}");
                    RunDism($"/Export-Image /SourceImageFile:\"{esd}\" /SourceIndex:{editions[n].Index} " +
                            $"/DestinationImageFile:\"{tempWim}\" /Compress:max");
                }
                long wimBytes = new FileInfo(tempWim).Length;
                if (wimBytes >= Format.Fat32MaxFile)
                {
                    Say($"    Splitting the converted install.wim ({Format.Size(wimBytes)}) into FAT32-sized parts...");
                    SetActivity($"Splitting the Windows image ({what})", false, "DISM is splitting install.wim into FAT32-sized parts");
                    CopySplit(copier, tempWim, temp, target, () => SetActivity($"Copying {what}", true));
                }
                else
                {
                    SetActivity($"Copying {what}", true);
                    copier.Copy(tempWim, Path.Combine(target, "sources", "install.wim"));
                }
            }
        }
        finally
        {
            IsoService.Dismount(iso.Path);
            if (temp != null) try { Directory.Delete(temp, true); } catch { /* temp clean-up only */ }
        }

        // Marker file the boot menu uses to find this partition
        copier.WriteBytes(Path.Combine(target, ".mbusb", e.Id), Encoding.UTF8.GetBytes(GrubConfig.CleanName(e.MenuName)));

        if (labelChanged)
        {
            Say($"    Volume label: {label} (the ISO's own label \"{iso.VolumeLabel}\" doesn't fit FAT32)");
            if (patched == 0 && !iso.IsWindows)
                Say("    WARNING: no boot config mentioned the old label. If this ISO looks for its label, it may not boot.");
        }
        return copier.Written;
    }

    /// <summary>A temporary folder on this PC, after checking there's room for the work.</summary>
    static string MakeTemp(long needBytes)
    {
        string baseDir = Path.Combine(Path.GetTempPath(), "MultiBootUSB");
        var drive = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(baseDir))!);
        if (drive.AvailableFreeSpace < needBytes)
            throw new InvalidOperationException(
                $"Not enough free space on this PC's {drive.Name} drive to prepare the Windows image: " +
                $"needs about {Format.Size(needBytes)}, has {Format.Size(drive.AvailableFreeSpace)}.");
        string temp = Path.Combine(baseDir, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        return temp;
    }

    /// <summary>Splits a .wim into install.swm, install2.swm, ... in temp, then copies them to the stick.</summary>
    static void CopySplit(FileCopier copier, string wim, string temp, string target, Action beforeCopy)
    {
        string swmDir = Path.Combine(temp, "swm");
        Directory.CreateDirectory(swmDir);
        RunDism($"/Split-Image /ImageFile:\"{wim}\" /SWMFile:\"{Path.Combine(swmDir, "install.swm")}\" /FileSize:{SwmPartMiB}");
        // A converted .wim is no longer needed once split; free the space before copying
        if (wim.StartsWith(temp, StringComparison.OrdinalIgnoreCase)) File.Delete(wim);
        beforeCopy();
        foreach (var part in Directory.GetFiles(swmDir, "install*.swm").OrderBy(p => p.Length).ThenBy(p => p))
            copier.Copy(part, Path.Combine(target, "sources", Path.GetFileName(part)));
    }

    /// <summary>The editions (image index and name) in a Windows install image.</summary>
    static List<(int Index, string Name)> WindowsEditions(string imagePath)
    {
        string text = PowerShellRunner.Run(
            $"Get-WindowsImage -ImagePath {PowerShellRunner.Quote(imagePath)} | ForEach-Object {{ \"$($_.ImageIndex)|$($_.ImageName)\" }}");
        var list = new List<(int, string)>();
        foreach (var line in text.Split('\n'))
        {
            var parts = line.Trim().Split('|', 2);
            if (parts.Length == 2 && int.TryParse(parts[0], out int idx)) list.Add((idx, parts[1]));
        }
        if (list.Count == 0) throw new InvalidOperationException("Couldn't read the editions in install.esd.");
        return list;
    }

    static void RunDism(string args)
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
        var errTask = p.StandardError.ReadToEndAsync();
        string output = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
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
            .Select(e => { var s = done[e.Id]; s.MenuName = GrubConfig.CleanName(e.MenuName); return s; })
            .ToList();
        if (!manifest.Entries.Any(x => x.Id == manifest.DefaultEntryId))
            manifest.DefaultEntryId = plan.EffectiveDefault != null && done.ContainsKey(plan.EffectiveDefault)
                ? plan.EffectiveDefault : manifest.Entries.FirstOrDefault()?.Id;
        manifest.ToolVersion = ToolVersion;
        manifest.UpdatedUtc = DateTime.UtcNow;

        var copier = new FileCopier();
        copier.WriteBytes(Path.Combine(bootRoot, @"EFI\BOOT\grub.cfg"), new UTF8Encoding(false).GetBytes(GrubConfig.Make(manifest)));
        copier.WriteBytes(Path.Combine(bootRoot, StickStore.ManifestPath), JsonSerializer.SerializeToUtf8Bytes(manifest, StickStore.Json));
        DiskService.Flush(new[] { bootRoot[..1] });
        var bad = FileCopier.Verify(copier.Written, null, null);
        if (bad.Count > 0) throw new InvalidOperationException("The boot menu didn't read back correctly from the USB drive.");
    }

    void WriteBootFiles(string bootRoot)
    {
        // shim is what the firmware starts (signed by Microsoft); it then starts GRUB.
        // Written every time, so the stick gets the boot files bundled in this version.
        var copier = new FileCopier();
        foreach (var (res, name) in new[] { ("shimx64.efi", "BOOTX64.EFI"), ("grubx64.efi", "grubx64.efi"), ("mmx64.efi", "mmx64.efi") })
            copier.WriteBytes(Path.Combine(bootRoot, @"EFI\BOOT", name), Resource("BootFiles." + res));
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
        for (int i = 0; i < plan.Entries.Count; i++)
        {
            var e = plan.Entries[i];
            sb.Append($"Menu {i + 1}: \"{e.MenuName}\" - {(e.IsNew ? "new" : e.IsReplace ? "replace" : "unchanged")}\r\n");
            if (e.NewIso is { } iso)
                sb.Append($"    ISO: {iso.Path}\r\n" +
                          $"    {iso.TypeText}, files {iso.ContentBytes:N0} bytes, label \"{iso.VolumeLabel}\"" +
                          (iso.WimBytes > 0 ? $", install.wim {iso.WimBytes:N0}" : "") +
                          (iso.EsdBytes > 0 ? $", install.esd {iso.EsdBytes:N0}" : "") +
                          $", SHA-256 {Format.Hash(iso.HashStatus).ToLowerInvariant()}\r\n");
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

    void SaveLog(string? bootRoot, bool ok)
    {
        string name = $"MultiBootUSB_{DateTime.Now:yyyy-MM-dd_HH-mm-ss}{(ok ? "" : "_FAILED")}.log";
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
