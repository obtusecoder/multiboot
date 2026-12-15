using System.Diagnostics;
using MultiBootUSB.Core;

namespace MultiBootUSB.Cli;

/// <summary>
/// --selftest: checks the parts that only work on Windows (the shared PowerShell session, overlapped
/// copying and uncached read-back) without touching any drive. Run by the build on GitHub.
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

        Console.WriteLine(failed == 0 ? "SELFTEST PASSED" : $"SELFTEST: {failed} FAILED");
        return failed == 0 ? 0 : 1;
    }
}
