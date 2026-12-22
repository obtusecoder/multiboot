using System.Diagnostics;
using MultiBootUSB.Core;

namespace MultiBootUSB.Cli;

/// <summary>
/// --selftest: checks the parts that only work on Windows (the shared PowerShell session, overlapped
/// copying and uncached read-back, partitioning and legacy boot on a virtual disk of its own) without touching any drive. Run by the build on GitHub.
/// </summary>
public static class SelfTest
{
    public static int Run()
    {
        int failed = 0;
        void Check(bool ok, string what)
        {
            Console.WriteLine((ok ? "PASS " : "FAIL ") + what);
            if (!ok) failed++;
        }
        string Ps(string s) { try { return PowerShellRunner.Run(s); } catch (Exception ex) { return "EXCEPTION: " + ex.Message; } }

        var sw = Stopwatch.StartNew();
        Check(Ps("Write-Output 'hello'") == "hello", "session: simple output");
        Console.WriteLine($"     first command (starts the session): {sw.ElapsedMilliseconds} ms");
        Check(Ps("Write-Output 'café ü €'") == "café ü €", "session: accented characters");
        string err = Ps("throw 'boom'");
        Check(err.Contains("boom"), "session: an error is reported (" + err + ")");
        Check(Ps("Write-Output 2") == "2", "session: still works after an error");
        Check(Ps("ConvertTo-Json -Compress -InputObject ([pscustomobject]@{ a = 1; b = 'x' })") == "{\"a\":1,\"b\":\"x\"}", "session: JSON output");
        Ps("$leftover = 5");
        Check(Ps("Write-Output ([bool]$leftover)") == "False", "session: nothing carries over between commands");
        Check(Ps("for ($i = 0; $i -lt 3; $i++) { if ($i -eq 1) { Write-Output 'one'; return } }") == "one", "session: return ends just that command");
        Check(Ps("Write-Output 'still here'") == "still here", "session: alive after a return");
        Check(Ps("Write-Error 'side note' -ErrorAction Continue; Write-Output 'ok'") == "ok", "session: a non-stopping error doesn't mix into the output");
        Check(int.TryParse(Ps("(Get-Disk | Measure-Object).Count"), out int disks) && disks >= 1, $"session: Storage cmdlets work ({disks} disk(s))");
        string big = Ps("1..3000 | ForEach-Object { \"line $_\" }");
        Check(big.Split('\n').Length == 3000 && big.TrimEnd().EndsWith("line 3000"), "session: long output complete");
        Check(Ps("Write-Output 'MBUSB-DONE-fake'") == "MBUSB-DONE-fake", "session: output that looks like a marker");
        string multi = Ps("$a = 1\n$b = 2\nif ($a -lt $b) {\n  Write-Output ($a + $b)\n}");
        Check(multi == "3", "session: multi-line script");

        sw.Restart();
        for (int i = 0; i < 10; i++) Ps("Get-Partition -DiskNumber 0 -ErrorAction SilentlyContinue | Out-Null; Write-Output $i");
        long shared = sw.ElapsedMilliseconds;
        PowerShellRunner.UseSession = false;
        sw.Restart();
        for (int i = 0; i < 3; i++) Ps("Get-Partition -DiskNumber 0 -ErrorAction SilentlyContinue | Out-Null; Write-Output $i");
        long single = sw.ElapsedMilliseconds;
        Check(Ps("Write-Output 'old way'") == "old way" && Ps("throw 'boom2'").Contains("boom2"), "one PowerShell per command still works");
        PowerShellRunner.UseSession = true;
        Console.WriteLine($"     Get-Partition: {shared / 10} ms per command shared, {single / 3} ms per command one at a time");

        // Overlapped copy and uncached read-back on this PC's disk
        string dir = Path.Combine(Path.GetTempPath(), "mbusb-selftest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var data = new byte[50 * 1024 * 1024 + 4321];
            new Random(3).NextBytes(data);
            File.WriteAllBytes(Path.Combine(dir, "src.bin"), data);
            var copier = new FileCopier();
            sw.Restart();
            copier.Copy(Path.Combine(dir, "src.bin"), Path.Combine(dir, "out", "dst.bin"));
            Console.WriteLine($"     copy of 50 MB: {sw.ElapsedMilliseconds} ms");
            Check(File.ReadAllBytes(Path.Combine(dir, "out", "dst.bin")).AsSpan().SequenceEqual(data), "copy: identical");
            var notes = new List<string>();
            Check(FileCopier.Verify(copier.Written, null, notes.Add).Count == 0 && notes.Count == 0, "read-back (uncached): matches" + (notes.Count > 0 ? " - " + notes[0] : ""));
        }
        finally { try { Directory.Delete(dir, true); } catch { } }

        foreach (string ext in new[] { ".vhdx", ".vhd" })
            try { VirtualDisk(ext, Check); }
            catch (Exception ex) { Check(false, $"virtual disk {ext}: {ex.Message}"); }

        Console.WriteLine(failed == 0 ? "SELFTEST PASSED" : $"SELFTEST: {failed} FAILED");
        return failed == 0 ? 0 : 1;
    }

    /// <summary>A minimal ISO 9660 image with one file, /LIVE/KERNEL.</summary>
    static byte[] SmallIso(byte[] file)
    {
        var b = new byte[(21 + (file.Length + 2047) / 2048) * 2048];
        void Record(int at, string name, int sector, int size, bool dir)
        {
            int len = 33 + name.Length + (name.Length % 2 == 0 ? 1 : 0);
            b[at] = (byte)len;
            BitConverter.GetBytes(sector).CopyTo(b, at + 2);
            BitConverter.GetBytes(size).CopyTo(b, at + 10);
            b[at + 25] = (byte)(dir ? 2 : 0);
            b[at + 32] = (byte)name.Length;
            System.Text.Encoding.ASCII.GetBytes(name).CopyTo(b, at + 33);
        }
        b[16 * 2048] = 1;
        System.Text.Encoding.ASCII.GetBytes("CD001").CopyTo(b, 16 * 2048 + 1);
        Record(16 * 2048 + 156, "\0", 18, 2048, true);
        Record(18 * 2048, "LIVE", 19, 2048, true);
        Record(19 * 2048, "KERNEL.;1", 21, file.Length, false);
        file.CopyTo(b, 21 * 2048);
        return b;
    }

    /// <summary>Sets up a virtual disk like a stick, adds legacy boot, then opens it as a disk image.</summary>
    static void VirtualDisk(string ext, Action<bool, string> check)
    {
        string dir = Path.Combine(Path.GetTempPath(), "mbusb-selftest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string file = Path.Combine(dir, "disk" + ext), q = PowerShellRunner.Quote(file);
        var loader = new byte[300_000];
        new Random(5).NextBytes(loader);
        try
        {
            string script = Path.Combine(dir, "create.txt");
            File.WriteAllText(script, $"create vdisk file=\"{file}\" maximum=600 type=expandable\nattach vdisk\n");
            using (var p = Process.Start(new ProcessStartInfo("diskpart.exe", $"/s \"{script}\"") { UseShellExecute = false })!) p.WaitForExit();
            int disk = int.Parse(PowerShellRunner.Run($@"
for ($i = 0; $i -lt 20; $i++) {{
    $d = Get-DiskImage -ImagePath {q} | Get-Disk -ErrorAction SilentlyContinue
    if ($d -and $d.BusType -eq 'File Backed Virtual') {{ Write-Output $d.Number; return }}
    Start-Sleep -Milliseconds 500
}}
throw 'the virtual disk did not attach'").Trim());

            DiskService.WipeToGpt(disk);
            var before = DiskService.GetPartitions(disk);
            Console.WriteLine($"     {ext}: partitions Windows made itself: " + string.Join(", ", before.Select(p => $"{p.GptType} at {p.Offset}")));
            long at = Math.Max(1L << 20, Layout.RoundUp(before.Select(p => p.Offset + p.Size).DefaultIfEmpty(0).Max()));
            var one = DiskService.CreateFat32(disk, at, 100L << 20, "TESTBOOT");
            Directory.CreateDirectory(one.Letter + @":\EFI\BOOT");
            File.WriteAllBytes(one.Letter + @":\EFI\BOOT\BOOTX64.EFI", loader);

            check(!LegacyBoot.IsInstalled(disk), $"{ext}: no legacy boot on a new disk");
            LegacyBoot.Install(disk);
            check(LegacyBoot.IsInstalled(disk), $"{ext}: legacy boot written and read back with a partition in use");
            DiskService.CreateFat32(disk, at + (100L << 20), 100L << 20, "TESTTWO");
            Console.WriteLine($"     {ext}: legacy boot still there after Windows added a partition: {LegacyBoot.IsInstalled(disk)}");
            LegacyBoot.Install(disk);
            PowerShellRunner.Run($"Update-Disk -Number {disk}");
            var after = DiskService.GetPartitions(disk);
            check(LegacyBoot.IsInstalled(disk) && after.Count == before.Count + 2, $"{ext}: legacy boot written again, all {after.Count} partitions still there");
            check(File.ReadAllBytes(one.Letter + @":\EFI\BOOT\BOOTX64.EFI").AsSpan().SequenceEqual(loader), $"{ext}: files on the stick unchanged");

            // A whole ISO on a Linux-type partition (like Kali): its kernel can be read back out
            var iso = SmallIso(loader);
            string isoFile = Path.Combine(dir, "small.iso");
            File.WriteAllBytes(isoFile, iso);
            var raw = DiskService.CreateLinuxPartition(disk, at + (200L << 20), 16L << 20);
            RawDisk.WriteFile(disk, raw, isoFile, true, null, null, CancellationToken.None);
            var kernel = RawDisk.ReadIsoFile(disk, raw, "/live/kernel", Console.WriteLine);
            check(kernel != null && kernel.AsSpan().SequenceEqual(loader), $"{ext}: kernel read out of an ISO on a Linux partition");

            PowerShellRunner.Run($"Write-VolumeCache -DriveLetter {one.Letter}; Dismount-DiskImage -ImagePath {q} | Out-Null");

            var (root, label) = DiskImage.Extract(file);
            check(label == "TESTBOOT" && File.ReadAllBytes(Path.Combine(root, "EFI", "BOOT", "BOOTX64.EFI")).AsSpan().SequenceEqual(loader), $"{ext}: opened as a disk image, EFI files copied out");
            DiskImage.Release(file);
            check(PowerShellRunner.Run($"(Get-DiskImage -ImagePath {q}).Attached").Trim() == "False", $"{ext}: detached afterwards");
        }
        finally
        {
            try { PowerShellRunner.Run($"Dismount-DiskImage -ImagePath {q} -ErrorAction SilentlyContinue | Out-Null"); } catch { }
            try { Directory.Delete(dir, true); } catch { }
        }
    }
}
