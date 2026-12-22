using System.Text;
using System.Text.Json;

namespace MultiBootUSB.Core;

public partial class Applier
{
    /// <summary>
    /// Applies the changes chosen in the Driver packs window: removes and adds model packs (downloaded from the
    /// maker, checked against the catalog's checksum and unpacked on this PC, then copied to the tools partition
    /// and read back), turns the Intel storage drivers and Windows Update drivers on or off, and gives Windows
    /// installers already on the stick the driver-pack step (their Setup image is updated on this PC and copied back).
    /// </summary>
    public void ApplyDrivers(UsbDisk disk, StickStore.OpenStick stick, DriverChanges ch, CancellationToken ct)
    {
        string? bootRoot = null;
        bool ok = false, autoPlayPaused = false;
        var temps = new List<string>();
        Say($"BootHop {ToolVersion}");
        Say($"Changing the driver packs on {disk}");
        ToolTrace.Line = line => { lock (logText) logText.Append(line + "\r\n"); };
        try
        {
            using var http = DriverCatalog.MakeHttp();
            CheckSameDisk(disk);
            autoPlayPaused = DiskService.PauseAutoPlay();
            bootRoot = DiskService.EnsureLetter(disk.Number, stick.BootPartition.Guid).Letter + @":\";
            string toolsGuid = stick.Manifest.ToolsPartitionGuid
                ?? throw new InvalidOperationException("This stick has no tools partition. Make one first (Tools partition): driver packs are kept there.");
            string toolsRoot = DiskService.EnsureLetter(disk.Number, toolsGuid).Letter + @":\";
            var store = DriverPacks.Load(toolsRoot);
            int steps = ch.Remove.Count + ch.Add.Count * 3 + (ch.Storage == true ? 2 : ch.Storage == false ? 1 : 0) + ch.HookEntryIds.Count + 1, at = 0;
            void Next(string what, string? detail = null)
            {
                Progress?.Invoke(Math.Min(99, 100 * at++ / Math.Max(1, steps)));
                SetActivity(what, false, detail);
            }

            // ---- removed packs
            foreach (var r in ch.Remove)
            {
                ct.ThrowIfCancellationRequested();
                Next($"Removing {r.Display}");
                Step($"Removing the driver pack {r.Display}");
                string dir = Path.Combine(DriverPacks.StoreRoot(toolsRoot), r.Folder);
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
                store.Packs.RemoveAll(p => p.Folder.Equals(r.Folder, StringComparison.OrdinalIgnoreCase));
                DriverPacks.Save(toolsRoot, store);
            }

            // ---- Intel storage drivers ($WinPEDriver$: Windows Setup loads them by itself)
            string rstDir = Path.Combine(toolsRoot, DriverPacks.StorageFolder, "IntelRST");
            if (ch.Storage == false)
            {
                Next("Removing the Intel storage drivers");
                Step("Removing the Intel storage drivers");
                if (Directory.Exists(rstDir)) Directory.Delete(rstDir, true);
                string winpe = Path.Combine(toolsRoot, DriverPacks.StorageFolder);
                if (Directory.Exists(winpe) && !Directory.EnumerateFileSystemEntries(winpe).Any()) Directory.Delete(winpe);
                store.StorageVersion = "";
                DriverPacks.Save(toolsRoot, store);
            }
            else if (ch.Storage == true && !DriverPacks.StorageIsCurrent(store.StorageVersion))
            {
                string temp = MakeTemp(600 * Format.MiB);
                temps.Add(temp);
                Next("Downloading Intel's storage drivers (RST/VMD)", $"Version {DriverPacks.RstVersion} or newer, from Intel");
                Step($"Downloading Intel RST/VMD {DriverPacks.RstVersion} from {DriverPacks.RstUrl}");
                string exe = Path.Combine(temp, "SetupRST.exe");
                DriverPacks.Download(http, DriverPacks.RstUrl, exe, (d, t) => SetDetail(t > 0 ? $"{Format.Size(d)} of {Format.Size(t)}" : Format.Size(d)), ct).GetAwaiter().GetResult();
                string version = DriverPacks.CheckIntel(exe);
                Say(version == DriverPacks.RstVersion ? "    Matches Intel's published SHA-512." : $"    A newer version ({version}), signed by Intel.");
                Next("Unpacking Intel's storage drivers");
                string unpacked = Path.Combine(temp, "x");
                DriverPacks.Extract("Intel", exe, unpacked, ct);
                // Only the disk-controller drivers: the rest of Intel's package isn't needed by Setup
                var folders = Directory.EnumerateFiles(unpacked, "*.inf", SearchOption.AllDirectories)
                    .Where(DriverPacks.IsStorageInf).Select(f => Path.GetDirectoryName(f)!).Distinct().ToList();
                if (folders.Count == 0) throw new InvalidOperationException("Intel's package had no disk-controller drivers in it.");
                if (Directory.Exists(rstDir)) Directory.Delete(rstDir, true);
                var copier = new FileCopier();
                int n = 0;
                foreach (var f in folders)
                {
                    string target = Path.Combine(rstDir, (++n).ToString());
                    foreach (var file in Directory.EnumerateFiles(f)) copier.Copy(file, Path.Combine(target, Path.GetFileName(file)), ct);
                }
                DiskService.Flush(new[] { toolsRoot[..1] });
                if (FileCopier.Verify(copier.Written, null, Say, null, ct) is { Count: > 0 } bad)
                    throw new InvalidOperationException($"The Intel storage drivers didn't read back correctly from the stick (first: {bad[0]}).");
                store.StorageVersion = version;
                DriverPacks.Save(toolsRoot, store);
                Say($"    Intel storage drivers {version} added ({folders.Count} driver folder(s)). Windows Setup loads them by itself.");
            }

            // ---- model packs
            foreach (var p in ch.Add)
            {
                ct.ThrowIfCancellationRequested();
                string folder = Path.Combine(p.Maker, DriverPacks.SafeName(p.Model));
                if (store.Packs.Any(x => x.Folder.Equals(folder, StringComparison.OrdinalIgnoreCase)))
                {
                    Say($"{p.Display} is already on the stick.");
                    at += 3;
                    continue;
                }
                long size = p.Size > 0 ? p.Size : 3L * 1024 * Format.MiB;
                string temp = MakeTemp(size * 4 + 1024 * Format.MiB);
                temps.Add(temp);
                Next($"Downloading {p.Display}", p.Size > 0 ? Format.Size(p.Size) : null);
                Step($"Downloading the {p.Display} driver pack ({p.Os}, version {p.Version}) from {p.Url}");
                string file = Path.Combine(temp, p.FileName);
                DriverPacks.Download(http, p.Url, file, (d, t) =>
                {
                    SetDetail(t > 0 ? $"{Format.Size(d)} of {Format.Size(t)}" : Format.Size(d));
                    if (t > 0) Progress?.Invoke(Math.Min(99, (int)(100.0 * (at - 1 + (double)d / t) / steps)));
                }, ct).GetAwaiter().GetResult();
                DriverPacks.CheckHash(file, p.Md5, p.Sha256);
                Say(p.Sha256.Length > 0 || p.Md5.Length > 0 ? "    Matches the maker's published checksum." : "    (The catalog gives no checksum for this pack.)");

                Next($"Unpacking {p.Display}");
                Step($"Unpacking {p.FileName} (with the maker's own program)");
                string unpacked = Path.Combine(temp, "x");
                DriverPacks.Extract(p.Maker, file, unpacked, ct);
                try { File.Delete(file); } catch { /* temp */ }
                var files = Directory.EnumerateFiles(unpacked, "*", SearchOption.AllDirectories).ToList();
                long bytes = files.Sum(f => new FileInfo(f).Length);
                var drive = new DriveInfo(toolsRoot);
                if (bytes + 64 * Format.MiB > drive.AvailableFreeSpace)
                    throw new InvalidOperationException($"The {p.Display} pack needs {Format.Size(bytes)} but the tools partition has {Format.Size(drive.AvailableFreeSpace)} free. " +
                                                        "Make the tools partition bigger, or remove a pack.");

                Next($"Copying {p.Display} to the stick", $"{files.Count} files, {Format.Size(bytes)}");
                Step($"Copying the {p.Display} pack to the stick ({files.Count} files, {Format.Size(bytes)})");
                string dest = Path.Combine(DriverPacks.StoreRoot(toolsRoot), folder);
                var copier = new FileCopier();
                long baseWork = 0;
                itemBase = 0; itemTotal = bytes;
                SetActivity($"Copying {p.Display} to the stick", true);
                copier.Progress += b => Report(baseWork + b, Math.Max(1, bytes * 2));
                foreach (var f in files) copier.Copy(f, Path.Combine(dest, Path.GetRelativePath(unpacked, f)), ct);
                DiskService.Flush(new[] { toolsRoot[..1] });
                SetActivity($"Checking {p.Display} on the stick", true);
                var bad = FileCopier.Verify(copier.Written, b => Report(bytes + b, Math.Max(1, bytes * 2)), Say, null, ct);
                if (bad.Count > 0)
                {
                    try { Directory.Delete(dest, true); } catch { /* best effort */ }
                    throw new InvalidOperationException($"{bad.Count} file(s) of the {p.Display} pack didn't read back correctly (first: {bad[0]}). The USB drive may be faulty.");
                }
                store.Packs.Add(new StoredPack
                {
                    Maker = p.Maker, Model = p.Model, IdKind = p.IdKind, Ids = p.Ids, Folder = folder, Version = p.Version,
                    Os = p.Os, Bytes = bytes, AddedUtc = DateTime.UtcNow,
                });
                DriverPacks.Save(toolsRoot, store);
                Say($"    {p.Display} added ({Format.Size(bytes)}), used on PCs with {(p.IdKind switch { "SKU" => "system ID", "BOARD" => "platform ID", _ => "machine type" })} {string.Join(", ", p.Ids)}.");
                try { Directory.Delete(temp, true); temps.Remove(temp); } catch { /* cleaned up at the end */ }
            }

            if (ch.WindowsUpdate != null) store.WindowsUpdate = ch.WindowsUpdate.Value;
            DriverPacks.Save(toolsRoot, store);

            // ---- Windows installers already on the stick: add the driver-pack step to their Setup image
            if (ch.HookEntryIds.Count > 0)
            {
                var manifest = Clone(stick.Manifest);
                foreach (var id in ch.HookEntryIds)
                {
                    ct.ThrowIfCancellationRequested();
                    var e = manifest.Entries.FirstOrDefault(x => x.Id == id);
                    if (e == null || !e.IsWindows || e.DriverHooks) continue;
                    Next($"Adding driver support to {e.MenuName}", "Updating its Setup image (DISM)");
                    AddHooksToEntry(disk.Number, bootRoot, e, ct);
                    e.DriverHooks = true;
                    File.WriteAllBytes(Path.Combine(bootRoot, StickStore.ManifestPath), JsonSerializer.SerializeToUtf8Bytes(manifest, StickStore.Json));
                }
            }

            Next("Finishing");
            DiskService.Flush(new[] { bootRoot[..1], toolsRoot[..1] });
            HideFromExplorer(disk.Number);
            Progress?.Invoke(100);
            SetActivity("Done", false);
            Say($"Done. Driver packs on the stick: {store.Packs.Count}" +
                (store.StorageVersion.Length > 0 ? $"; Intel storage drivers {store.StorageVersion}" : "") +
                (store.WindowsUpdate ? "; Windows Update drivers on." : "."));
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
            foreach (var t in temps) try { Directory.Delete(t, true); } catch { /* temp only */ }
            SaveLog(bootRoot, ok, false);
            if (!ok) HideFromExplorer(disk.Number);
            if (autoPlayPaused) DiskService.ResumeAutoPlay();
        }
    }

    /// <summary>
    /// A Windows installer already on the stick: its Setup image (sources\boot.wim) is copied to this PC, the
    /// driver-pack step is added to its answer file (made if it has none), and it's copied back and read back.
    /// </summary>
    void AddHooksToEntry(int disk, string bootRoot, StickEntry e, CancellationToken ct)
    {
        Step($"Adding the driver-pack step to {e.MenuName}'s Setup image");
        string root = DiskService.EnsureLetter(disk, e.PartitionGuid).Letter + @":\";
        string onStick = Path.Combine(root, "sources", "boot.wim");
        if (!File.Exists(onStick)) throw new InvalidOperationException($"{e.MenuName} has no Setup image (sources\\boot.wim).");
        long bytes = new FileInfo(onStick).Length;
        string temp = MakeTemp(bytes * 3 + 512 * Format.MiB);
        try
        {
            string work = Path.Combine(temp, "boot.wim");
            string mount = Path.Combine(temp, "mount");
            Directory.CreateDirectory(mount);
            File.Copy(onStick, work, true);
            File.SetAttributes(work, FileAttributes.Normal);
            var (index, _) = SetupImageInfo(work);
            RunDism($"/Mount-Image /ImageFile:\"{work}\" /Index:{index} /MountDir:\"{mount}\"", ct);
            bool mounted = true;
            try
            {
                string answers = Path.Combine(mount, "Autounattend.xml");
                string? old = File.Exists(answers) ? File.ReadAllText(answers) : null;
                File.WriteAllText(answers, UnattendBuilder.AddDriverHooks(old), new UTF8Encoding(false));
                Say(old == null ? "    Added an answer file with only the driver-pack step (Setup still asks everything as normal)."
                                : "    Added the driver-pack step to its automatic setup answer file.");
                RunDism($"/Unmount-Image /MountDir:\"{mount}\" /Commit", ct);
                mounted = false;
            }
            finally
            {
                if (mounted)
                {
                    try { RunDism($"/Unmount-Image /MountDir:\"{mount}\" /Discard", CancellationToken.None); } catch { /* tidied below */ }
                    try { RunDism("/Cleanup-Mountpoints", CancellationToken.None); } catch { /* best effort */ }
                }
            }

            File.SetAttributes(onStick, FileAttributes.Normal);
            var copier = new FileCopier();
            copier.Copy(work, onStick, ct);
            DiskService.Flush(new[] { root[..1] });
            if (FileCopier.Verify(copier.Written, null, Say, null, ct).Count > 0)
                throw new InvalidOperationException($"{e.MenuName}'s updated Setup image didn't read back correctly. Replace this ISO to repair it.");
            var list = StickStore.LoadHashes(bootRoot, e.Id, root);
            if (list != null)
            {
                int i = list.FindIndex(w => w.Path.Equals(onStick, StringComparison.OrdinalIgnoreCase));
                if (i >= 0) list[i] = copier.Written[0];
                StickStore.SaveHashes(bootRoot, e.Id, root, list);
            }
        }
        finally
        {
            try { Directory.Delete(temp, true); } catch { /* temp only */ }
            try { DiskService.RemoveDriveLetter(disk, e.PartitionGuid); } catch { /* removed for all at the end */ }
        }
    }
}
