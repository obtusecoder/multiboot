using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MultiBootUSB.Core;

/// <summary>Copying a whole stick to another USB drive (a clone), optionally leaving some ISOs out.</summary>
public partial class Applier
{
    /// <summary>What a copy needs on the new drive: every partition kept, in order, plus the GPT margins.</summary>
    public static long CloneNeededBytes(StickStore.OpenStick stick, ICollection<string> leaveOut)
    {
        long total = 2 * Format.MiB + Layout.RoundUp(stick.BootPartition.Size);
        if (stick.Manifest.ToolsPartitionGuid is string tg && stick.Partitions.FirstOrDefault(p => Same(p.Guid, tg)) is PartInfo tp)
            total += tp.Size;
        foreach (var e in stick.Manifest.Entries.Where(e => !leaveOut.Contains(e.Id)))
        {
            if (stick.Partitions.FirstOrDefault(p => Same(p.Guid, e.PartitionGuid)) is PartInfo ep) total += ep.Size;
            if (e.PersistPartitionGuid != null && stick.Partitions.FirstOrDefault(p => Same(p.Guid, e.PersistPartitionGuid)) is PartInfo pp) total += pp.Size;
        }
        return total;
    }

    static bool Same(string a, string? b) => b != null && a.Equals(b, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Makes the target drive a copy of the stick: same boot menu, ISOs, tools files and Ubuntu saved
    /// files, everything read back to check it. The target is erased first. ISOs in leaveOut are skipped.
    /// </summary>
    public void CloneStick(UsbDisk source, StickStore.OpenStick stick, UsbDisk target, ICollection<string> leaveOut, CancellationToken ct = default)
    {
        bool ok = false, cancelled = false, autoPlayPaused = false;
        string? bootRoot = null;
        Say($"BootHop {ToolVersion}");
        Say($"Copying the stick on {source} to {target} (everything on {target} is erased)");
        lock (logText) logText.Append($"---- Details\r\nWindows: {Environment.OSVersion.VersionString}\r\nFrom: disk {source.Number}, {source.Name}\r\n" +
                                      $"To: disk {target.Number}, {target.Name}, {target.SizeBytes:N0} bytes\r\n" +
                                      $"Left out: {(leaveOut.Count == 0 ? "nothing" : string.Join(", ", stick.Manifest.Entries.Where(e => leaveOut.Contains(e.Id)).Select(e => e.MenuName)))}\r\n---- Steps\r\n");
        ToolTrace.Line = line => { lock (logText) logText.Append(line + "\r\n"); };
        try
        {
            if (source.Number == target.Number) throw new InvalidOperationException("Pick a different USB drive to copy to.");
            long need = CloneNeededBytes(stick, leaveOut);
            if (need > target.SizeBytes)
                throw new InvalidOperationException($"The copy needs {Format.Size(need)} but {target} holds {Format.Size(target.SizeBytes)}. Leave some ISOs out.");
            Step("Checking both USB drives are still the ones chosen", show: false);
            CheckSameDisk(source);
            CheckSameDisk(target);
            autoPlayPaused = DiskService.PauseAutoPlay();

            // Work out how much is copied, for the progress bar
            var parts = stick.Partitions;
            var keep = stick.Manifest.Entries.Where(e => !leaveOut.Contains(e.Id)).ToList();
            var tools = stick.Manifest.ToolsPartitionGuid is string tg0 ? parts.FirstOrDefault(p => Same(p.Guid, tg0)) : null;
            totalWork = Math.Max(1, 2 * (stick.BootPartition.Size / 64 + keep.Sum(e => e.ContentBytes) + stick.ToolsUsedBytes +
                                         keep.Where(e => e.PersistPartitionGuid != null).Sum(e => e.PersistBytes)));
            workDone = 0;

            Step($"Erasing {target}");
            SetActivity("Erasing the USB drive to copy to", false);
            DiskService.WipeToGpt(target.Number);
            var free = Layout.FreeExtents(target.SizeBytes, DiskService.GetPartitions(target.Number).Select(p => (p.Offset, p.Size)));

            var manifest = Clone(stick.Manifest);
            manifest.StickId = StickPlan.NewId();
            manifest.Entries = new();
            manifest.ToolsPartitionGuid = null;
            manifest.ToolsBytes = 0;
            manifest.LastCheckUtc = null;          // the copy hasn't been checked yet
            manifest.LastCheckOk = null;

            // ---- boot partition: its files as they are (menu, logs, check records); boot files and menu rewritten at the end
            Step("Copying the boot menu partition");
            SetActivity("Copying the boot menu partition", true);
            long bootOff = Layout.Take(free, StickPlan.BootPartitionMiB * Format.MiB) ?? throw new InvalidOperationException("The USB drive is too small.");
            var boot = DiskService.CreateFat32(target.Number, bootOff, StickPlan.BootPartitionMiB * Format.MiB, StickStore.BootLabel);
            bootRoot = boot.Letter + @":\";
            CopyFiles(DiskService.EnsureLetter(source.Number, stick.BootPartition.Guid).Letter + @":\", bootRoot, "boot menu", ct);
            DiskService.RemoveDriveLetter(source.Number, stick.BootPartition.Guid);
            foreach (var e in stick.Manifest.Entries.Where(e => leaveOut.Contains(e.Id)))
                try { File.Delete(StickStore.HashFile(bootRoot, e.Id)); } catch { /* not there */ }

            // ---- tools partition at the end, as on the stick
            if (tools != null)
            {
                Step($"Copying the tools partition ({Format.Size(tools.Size)})");
                SetActivity("Copying the tools partition", true);
                long off = Layout.TakeEnd(free, tools.Size, target.SizeBytes) ?? throw new InvalidOperationException("No room for the tools partition.");
                var t = DiskService.CreateFormatted(target.Number, off, tools.Size, ToolsLabel, "exFAT");
                CopyFiles(DiskService.EnsureLetter(source.Number, tools.Guid).Letter + @":\", t.Letter + @":\", "tools", ct);
                manifest.ToolsPartitionGuid = t.Guid;
                manifest.ToolsBytes = t.Size;
            }

            // ---- each ISO, then its saved files
            for (int i = 0; i < keep.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var e = keep[i];
                var src = parts.FirstOrDefault(p => Same(p.Guid, e.PartitionGuid)) ?? throw new InvalidOperationException($"The partition of \"{e.MenuName}\" is missing from the stick.");
                Step($"[{i + 1}/{keep.Count}] Copying \"{e.MenuName}\"");
                SetActivity($"Copying {i + 1} of {keep.Count}: {e.MenuName}", true);
                long off = Layout.Take(free, src.Size) ?? throw new InvalidOperationException($"No room for \"{e.MenuName}\".");
                PartInfo p;
                if (e.WholeImage)
                {
                    // The whole ISO image: copied as it is, block for block
                    p = DiskService.CreateLinuxPartition(target.Number, off, src.Size);
                    RawCopy(source.Number, src.Offset, target.Number, p, src.Size, ct);
                }
                else
                {
                    p = DiskService.CreateFat32(target.Number, off, src.Size, string.IsNullOrEmpty(e.FatLabel) ? "MBUSB" : e.FatLabel, DiskService.ClusterFor(src.Size));
                    string srcRoot = DiskService.EnsureLetter(source.Number, e.PartitionGuid).Letter + @":\";
                    CopyFiles(srcRoot, p.Letter + @":\", e.MenuName, ct);
                    DiskService.RemoveDriveLetter(source.Number, e.PartitionGuid);
                }
                var copy = JsonSerializer.Deserialize<StickEntry>(JsonSerializer.Serialize(e))!;
                copy.PartitionGuid = p.Guid;
                copy.PartitionBytes = p.Size;
                copy.PersistPartitionGuid = null;
                copy.PersistBytes = 0;
                copy.LastCheckUtc = null;
                copy.LastCheckOk = null;

                if (e.PersistPartitionGuid != null && parts.FirstOrDefault(x => Same(x.Guid, e.PersistPartitionGuid)) is PartInfo sp)
                {
                    Step($"Copying the saved files of \"{e.MenuName}\" ({Format.Size(sp.Size)})");
                    SetActivity($"Copying the saved files of {e.MenuName}", true);
                    long poff = Layout.Take(free, sp.Size) ?? throw new InvalidOperationException($"No room for the saved files of \"{e.MenuName}\".");
                    var np = DiskService.CreateLinuxPartition(target.Number, poff, sp.Size);
                    RawCopy(source.Number, sp.Offset, target.Number, np, sp.Size, ct);
                    copy.PersistPartitionGuid = np.Guid;
                    copy.PersistBytes = np.Size;
                }
                manifest.Entries.Add(copy);
            }

            if (!manifest.Entries.Any(x => x.Id == manifest.DefaultEntryId)) manifest.DefaultEntryId = manifest.Entries.FirstOrDefault()?.Id;
            Step("Writing the boot files and menu on the copy");
            SetActivity("Writing the boot menu", false);
            WriteBootFiles(bootRoot);
            var plan = new StickPlan { Disk = target, Fresh = true };
            foreach (var e in manifest.Entries) plan.Entries.Add(new PlanEntry { Id = e.Id, MenuName = e.MenuName, Folder = e.Folder, Existing = e });
            plan.DefaultEntryId = manifest.DefaultEntryId;
            WriteApprovals(target.Number, bootRoot, manifest.Entries);
            WriteLegacyBoot(target.Number, manifest);
            SaveMenu(bootRoot, manifest, plan, manifest.Entries.ToDictionary(x => x.Id, x => x));
            Progress?.Invoke(100);
            SetActivity("Done", false);
            Say($"Done. {target} is a copy of the stick ({manifest.Entries.Count} ISO(s)).");
            ok = true;
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
            Say($"CANCELLED while: {step}. The drive being copied to is incomplete; copy again or erase it.");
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
            SaveLog(bootRoot, ok, cancelled, "COPY");
            try { DiskService.RemoveDriveLetters(source.Number, stick.Manifest.ToolsPartitionGuid); } catch { /* best effort */ }
            HideFromExplorer(target.Number);
            if (autoPlayPaused) DiskService.ResumeAutoPlay();
        }
    }

    // Copies every file (not "System Volume Information") and reads the copies back to check them
    void CopyFiles(string fromRoot, string toRoot, string what, CancellationToken ct)
    {
        var copier = new FileCopier();
        long baseWork = workDone;
        copier.Progress += b => Report(baseWork + b, totalWork);
        copier.FileStarted += f => SetDetail(Path.GetRelativePath(toRoot, f));
        var files = new DirectoryInfo(fromRoot).EnumerateFiles("*", SearchOption.AllDirectories)
            .Where(f => !f.FullName.Contains(@"\System Volume Information\", StringComparison.OrdinalIgnoreCase)).ToList();
        foreach (var d in new DirectoryInfo(fromRoot).EnumerateDirectories("*", SearchOption.AllDirectories)
                     .Where(d => !d.FullName.Contains("System Volume Information", StringComparison.OrdinalIgnoreCase)))
            Directory.CreateDirectory(Path.Combine(toRoot, Path.GetRelativePath(fromRoot, d.FullName)));
        foreach (var f in files) copier.Copy(f.FullName, Path.Combine(toRoot, Path.GetRelativePath(fromRoot, f.FullName)), ct);
        workDone += copier.Written.Sum(w => w.Length);
        DiskService.Flush(new[] { toRoot[..1] });
        long verifyBase = workDone;
        var bad = FileCopier.Verify(copier.Written, b => Report(verifyBase + b, totalWork), Say, f => SetDetail(Path.GetRelativePath(toRoot, f)), ct);
        workDone += copier.Written.Sum(w => w.Length);
        if (bad.Count > 0) throw new InvalidOperationException($"{bad.Count} file(s) of {what} didn't read back correctly on the new drive (first: {bad[0]}).");
        Say($"    Copied and checked {copier.Written.Count} files ({Format.Size(copier.Written.Sum(w => w.Length))}).");
    }

    // Saved files are ext4, which Windows can't read as files: copied block by block, then read back and compared
    unsafe void RawCopy(int fromDisk, long fromOffset, int toDisk, PartInfo to, long bytes, CancellationToken ct)
    {
        const int chunk = 4 * 1024 * 1024;
        void* mem = NativeMemory.AlignedAlloc(chunk, 4096);
        void* mem2 = NativeMemory.AlignedAlloc(chunk, 4096);
        try
        {
            var buf = new Span<byte>(mem, chunk);
            var buf2 = new Span<byte>(mem2, chunk);
            using var src = RawDisk.Open($@"\\.\PhysicalDrive{fromDisk}");
            using var dst = RawDisk.Open($@"\\.\PhysicalDrive{toDisk}");
            var hashes = new List<byte[]>();
            long baseWork = workDone;
            for (long pos = 0; pos < bytes; pos += chunk)
            {
                ct.ThrowIfCancellationRequested();
                int n = (int)Math.Min(chunk, bytes - pos);
                ReadFully(src, buf[..n], fromOffset + pos);
                RandomAccess.Write(dst, buf[..n], to.Offset + pos);
                hashes.Add(SHA256.HashData(buf[..n]));
                Report(baseWork + pos + n, totalWork);
            }
            RandomAccess.FlushToDisk(dst);
            workDone += bytes;
            baseWork = workDone;
            int i = 0;
            for (long pos = 0; pos < bytes; pos += chunk, i++)
            {
                ct.ThrowIfCancellationRequested();
                int n = (int)Math.Min(chunk, bytes - pos);
                ReadFully(dst, buf2[..n], to.Offset + pos);
                if (!SHA256.HashData(buf2[..n]).AsSpan().SequenceEqual(hashes[i]))
                    throw new IOException($"The saved files didn't read back correctly on the new drive (at {pos:N0} bytes in).");
                Report(baseWork + pos + n, totalWork);
            }
            workDone += bytes;
            Say($"    Copied and checked the saved files ({Format.Size(bytes)}).");
        }
        finally
        {
            NativeMemory.AlignedFree(mem);
            NativeMemory.AlignedFree(mem2);
        }
    }

    static void ReadFully(Microsoft.Win32.SafeHandles.SafeFileHandle h, Span<byte> buf, long offset)
    {
        int got = 0;
        while (got < buf.Length)
        {
            int r = RandomAccess.Read(h, buf[got..], offset + got);
            if (r <= 0) throw new IOException("The USB drive stopped returning data.");
            got += r;
        }
    }
}
