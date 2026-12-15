using System.Text.Json;

namespace MultiBootUSB.Core;

/// <summary>Disk and partition work, using Windows' built-in Storage cmdlets.</summary>
public static class DiskService
{
    static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    /// <summary>
    /// Lists USB disks only. Disks that Windows is running from (boot/system) are
    /// always left out, so the tool can't be pointed at the PC's own drive.
    /// </summary>
    public static List<UsbDisk> ListUsbDisks()
    {
        string json = PowerShellRunner.Run(@"
$d = @(Get-Disk | Where-Object { $_.BusType -eq 'USB' -and -not $_.IsBoot -and -not $_.IsSystem } |
       Select-Object Number, @{n='Name';e={$_.FriendlyName}}, @{n='SizeBytes';e={[long]$_.Size}})
ConvertTo-Json -InputObject $d -Compress");
        return JsonSerializer.Deserialize<List<UsbDisk>>(json, Json) ?? new();
    }

    public static List<PartInfo> GetPartitions(int disk)
    {
        string json = PowerShellRunner.Run($@"
$p = @(Get-Partition -DiskNumber {disk} -ErrorAction SilentlyContinue | ForEach-Object {{
    $letter = if ($_.DriveLetter -and [char]::IsLetter($_.DriveLetter)) {{ [string]$_.DriveLetter }} else {{ '' }}
    $label = ''
    if ($_.Type -eq 'Basic') {{ $v = $_ | Get-Volume -ErrorAction SilentlyContinue; if ($v) {{ $label = [string]$v.FileSystemLabel }} }}
    [pscustomobject]@{{ Number = $_.PartitionNumber; Offset = [long]$_.Offset; Size = [long]$_.Size;
                        Guid = [string]$_.Guid; Letter = $letter; Label = $label; GptType = [string]$_.GptType }}
}})
ConvertTo-Json -InputObject $p -Compress");
        return JsonSerializer.Deserialize<List<PartInfo>>(json, Json) ?? new();
    }

    /// <summary>Which disk each drive letter is on (one PowerShell call for any number of paths).</summary>
    public static Dictionary<char, int> DiskNumbersByLetter()
    {
        string r = PowerShellRunner.Run(
            "Get-Partition -ErrorAction SilentlyContinue | Where-Object { $_.DriveLetter -and [char]::IsLetter($_.DriveLetter) } | " +
            "ForEach-Object { \"$($_.DriveLetter)|$($_.DiskNumber)\" }");
        var map = new Dictionary<char, int>();
        foreach (var line in r.Split('\n'))
        {
            var p = line.Trim().Split('|');
            if (p.Length == 2 && p[0].Length == 1 && int.TryParse(p[1], out int n)) map[char.ToUpperInvariant(p[0][0])] = n;
        }
        return map;
    }

    /// <summary>The disk a path is on, using a map from DiskNumbersByLetter. Null for network paths.</summary>
    public static int? DiskOf(string path, Dictionary<char, int> map)
    {
        string root = Path.GetPathRoot(Path.GetFullPath(path)) ?? "";
        if (root.Length < 2 || root[1] != ':') return null;
        return map.TryGetValue(char.ToUpperInvariant(root[0]), out int n) ? n : null;
    }


    /// <summary>
    /// Erases the disk and sets it up as an empty GPT disk. Uses diskpart's "clean" and
    /// "convert gpt", which work whatever state Windows leaves a USB drive in.
    /// </summary>
    public static void WipeToGpt(int disk)
    {
        PowerShellRunner.Run($@"
$d = Get-Disk -Number {disk}
if ($d.IsOffline)  {{ Set-Disk -Number {disk} -IsOffline $false }}
if ($d.IsReadOnly) {{ Set-Disk -Number {disk} -IsReadOnly $false }}");

        // If "convert gpt" adds a Microsoft Reserved partition (on drives Windows treats as fixed
        // disks), it's left alone: new partitions are placed after whatever is already there.
        RunDiskpart($"select disk {disk}\nclean\nconvert gpt\nrescan\n");

        // Only reads: confirm the result
        string style = PowerShellRunner.Run($"(Get-Disk -Number {disk}).PartitionStyle");
        if (!style.Trim().Equals("GPT", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"The USB drive could not be set up as GPT (Windows reports it as {style.Trim()}).");
    }

    static void RunDiskpart(string script)
    {
        string file = Path.Combine(Path.GetTempPath(), $"mbusb-diskpart-{Guid.NewGuid():N}.txt");
        File.WriteAllText(file, script);
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo
            {
                FileName = Path.Combine(Environment.SystemDirectory, "diskpart.exe"),
                Arguments = $"/s \"{file}\"",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            var sw = System.Diagnostics.Stopwatch.StartNew();
            using var p = System.Diagnostics.Process.Start(psi) ?? throw new InvalidOperationException("Could not start diskpart.");
            var errTask = p.StandardError.ReadToEndAsync();
            string output = p.StandardOutput.ReadToEnd();
            p.WaitForExit();
            ToolTrace.Record("diskpart", script.Replace("\n", "; ").Trim(' ', ';'), p.ExitCode, sw.Elapsed);
            if (p.ExitCode != 0)
            {
                // diskpart's useful line is "DiskPart has encountered an error: ..." or a VDS error
                var lines = (output + "\n" + errTask.Result).Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
                var useful = lines.Where(l => l.Contains("error", StringComparison.OrdinalIgnoreCase)).ToList();
                string msg = string.Join(" ", (useful.Count > 0 ? useful : lines.TakeLast(3)));
                throw new StepFailedException($"diskpart couldn't erase the USB drive (exit code {p.ExitCode}): {msg}",
                    $"Tool: diskpart (exit code {p.ExitCode})\r\nScript:\r\n    {script.Replace("\n", "\r\n    ").TrimEnd()}\r\n" +
                    $"Output:\r\n{output}\r\nError output:\r\n{errTask.Result}");
            }
        }
        finally
        {
            try { File.Delete(file); } catch { /* temp file only */ }
        }
    }

    /// <summary>
    /// Creates a FAT32 partition at an exact place. It is formatted BEFORE it gets a drive
    /// letter, so Windows never sees a blank drive and never asks "format this disk?".
    /// Returns the new partition (with its drive letter).
    /// </summary>
    public static PartInfo CreateFat32(int disk, long offset, long size, string label, int cluster = 0) =>
        CreateFormatted(disk, offset, size, label, "FAT32", cluster);

    /// <summary>Block size for an ISO's FAT32 partition: 32 KB (less bookkeeping per GB written) once it's 4 GB or more.</summary>
    public const int IsoCluster = 32 * 1024;
    public static int ClusterFor(long partitionBytes) => partitionBytes >= 4L * 1024 * 1024 * 1024 ? IsoCluster : 0;

    static string Unit(int cluster) => cluster > 0 ? $" -AllocationUnitSize {cluster}" : "";

    /// <summary>Creates a partition at an exact place and formats it (FAT32 or exFAT) before it gets a letter. Cluster 0 = Windows' choice.</summary>
    public static PartInfo CreateFormatted(int disk, long offset, long size, string label, string fileSystem, int cluster = 0)
    {
        string json = PowerShellRunner.Run($@"
$p = New-Partition -DiskNumber {disk} -Offset {offset} -Size {size}
Format-Volume -Partition $p -FileSystem {fileSystem}{Unit(cluster)} -NewFileSystemLabel {PowerShellRunner.Quote(label)} -Confirm:$false -Force | Out-Null
$p = Get-Partition -DiskNumber {disk} -PartitionNumber $p.PartitionNumber
if (-not ($p.DriveLetter -and [char]::IsLetter($p.DriveLetter))) {{
    Add-PartitionAccessPath -DiskNumber {disk} -PartitionNumber $p.PartitionNumber -AssignDriveLetter
    $p = Get-Partition -DiskNumber {disk} -PartitionNumber $p.PartitionNumber
}}
if (-not ($p.DriveLetter -and [char]::IsLetter($p.DriveLetter))) {{ throw 'Windows did not give the new partition a drive letter.' }}
ConvertTo-Json -Compress -InputObject ([pscustomobject]@{{ Number = $p.PartitionNumber; Offset = [long]$p.Offset;
    Size = [long]$p.Size; Guid = [string]$p.Guid; Letter = [string]$p.DriveLetter; Label = {PowerShellRunner.Quote(label)} }})");
        return JsonSerializer.Deserialize<PartInfo>(json, Json)
               ?? throw new InvalidOperationException("Could not read the new partition's details.");
    }

    /// <summary>
    /// Creates an empty partition of the Linux filesystem type (for Ubuntu's saved files). Windows
    /// gives it no drive letter and doesn't offer to format it; the filesystem is written by ExtFs.
    /// </summary>
    public static PartInfo CreateLinuxPartition(int disk, long offset, long size)
    {
        string json = PowerShellRunner.Run($@"
$p = New-Partition -DiskNumber {disk} -Offset {offset} -Size {size} -GptType {PowerShellRunner.Quote(Casper.LinuxGptType)}
ConvertTo-Json -Compress -InputObject ([pscustomobject]@{{ Number = $p.PartitionNumber; Offset = [long]$p.Offset;
    Size = [long]$p.Size; Guid = [string]$p.Guid; Letter = ''; Label = ''; GptType = [string]$p.GptType }})");
        var part = JsonSerializer.Deserialize<PartInfo>(json, Json)
                   ?? throw new InvalidOperationException("Could not read the new partition's details.");
        if (part.Offset != offset) throw new InvalidOperationException($"Windows put the partition at {part.Offset}, not {offset}.");
        return part;
    }

    /// <summary>The volume path Windows uses for a partition (\\?\Volume{...}\), if it made one.</summary>
    public static string? VolumePath(int disk, string guid)
    {
        string r = PowerShellRunner.Run($@"
$p = Get-Partition -DiskNumber {disk} | Where-Object {{ $_.Guid -eq {PowerShellRunner.Quote(guid)} }}
if ($p) {{ @($p.AccessPaths) | Where-Object {{ $_ -like '\\?\Volume*' }} | Select-Object -First 1 }}");
        return r.Trim().Length > 0 ? r.Trim() : null;
    }

    /// <summary>Wipes one partition by formatting it again (it keeps its place and size).</summary>
    public static PartInfo Reformat(int disk, string guid, string label, int cluster = 0)
    {
        PowerShellRunner.Run($@"
$p = Get-Partition -DiskNumber {disk} | Where-Object {{ $_.Guid -eq {PowerShellRunner.Quote(guid)} }}
if (-not $p) {{ throw 'The partition to replace was not found on the USB drive.' }}
Format-Volume -Partition $p -FileSystem FAT32{Unit(cluster)} -NewFileSystemLabel {PowerShellRunner.Quote(label)} -Confirm:$false -Force | Out-Null");
        return EnsureLetter(disk, guid);
    }

    public static void RemovePartition(int disk, string guid)
    {
        PowerShellRunner.Run($@"
$p = Get-Partition -DiskNumber {disk} | Where-Object {{ $_.Guid -eq {PowerShellRunner.Quote(guid)} }}
if ($p) {{ $p | Remove-Partition -Confirm:$false }}");
    }

    /// <summary>Makes sure a partition has a drive letter and returns its details.</summary>
    public static PartInfo EnsureLetter(int disk, string guid)
    {
        var p = GetPartitions(disk).FirstOrDefault(x => x.Guid.Equals(guid, StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidOperationException("A partition on the USB drive has gone missing.");
        if (p.Letter.Length > 0) return p;
        PowerShellRunner.Run($"Add-PartitionAccessPath -DiskNumber {disk} -PartitionNumber {p.Number} -AssignDriveLetter");
        p = GetPartitions(disk).First(x => x.Guid.Equals(guid, StringComparison.OrdinalIgnoreCase));
        if (p.Letter.Length == 0) throw new InvalidOperationException("Windows did not give a partition a drive letter.");
        return p;
    }

    /// <summary>
    /// Removes the drive letters of every partition on the stick, so Windows doesn't open an
    /// Explorer window for each one when it's plugged in. Windows remembers this on this PC.
    /// (The GPT "no drive letter" flag isn't used: Windows Setup and WinPE tools on the stick
    /// would honour it too and couldn't find their own files.)
    /// </summary>
    public static void RemoveDriveLetters(int disk, string? exceptGuid = null)
    {
        string except = exceptGuid != null ? $" -and $_.Guid -ne {PowerShellRunner.Quote(exceptGuid)}" : "";
        PowerShellRunner.Run($@"
Get-Partition -DiskNumber {disk} -ErrorAction SilentlyContinue |
    Where-Object {{ $_.DriveLetter -and [char]::IsLetter($_.DriveLetter){except} }} |
    ForEach-Object {{ Remove-PartitionAccessPath -DiskNumber {disk} -PartitionNumber $_.PartitionNumber -AccessPath ""$($_.DriveLetter):"" }}");
    }

    /// <summary>
    /// Sets or clears the GPT "no drive letter" flag, which every Windows PC honours: with it set,
    /// Windows doesn't give the partition a letter when the stick is plugged in.
    /// Pairs of (partition GUID, keep letter-free) - one PowerShell call for all of them.
    /// </summary>
    public static void SetNoDriveLetter(int disk, IEnumerable<(string Guid, bool NoLetter)> parts)
    {
        var lines = parts.Select(p =>
            $"Get-Partition -DiskNumber {disk} | Where-Object {{ $_.Guid -eq {PowerShellRunner.Quote(p.Guid)} }} | " +
            $"Set-Partition -NoDefaultDriveLetter ${(p.NoLetter ? "true" : "false")}").ToList();
        if (lines.Count > 0) PowerShellRunner.Run(string.Join("\n", lines));
    }

    /// <summary>Removes one partition's drive letter (after reading from it).</summary>
    public static void RemoveDriveLetter(int disk, string guid)
    {
        PowerShellRunner.Run($@"
$p = Get-Partition -DiskNumber {disk} | Where-Object {{ $_.Guid -eq {PowerShellRunner.Quote(guid)} }}
if ($p -and $p.DriveLetter -and [char]::IsLetter($p.DriveLetter)) {{
    Remove-PartitionAccessPath -DiskNumber {disk} -PartitionNumber $p.PartitionNumber -AccessPath ""$($p.DriveLetter):""
}}");
    }

    /// <summary>Writes everything Windows is holding in memory for these drives to the stick.</summary>
    public static void Flush(IEnumerable<string> letters)
    {
        var l = letters.Where(x => x.Length > 0).Select(x => x[0]).Distinct().ToList();
        if (l.Count == 0) return;
        PowerShellRunner.Run(string.Join("\n", l.Select(c => $"Write-VolumeCache -DriveLetter {c}")));
    }

    /// <summary>
    /// The "format this disk?" pop-up and AutoPlay windows come from the Shell Hardware
    /// Detection service. It is paused while partitions are created and started again after.
    /// Returns true if it was running (so it should be restarted).
    /// </summary>
    public static bool PauseAutoPlay()
    {
        try
        {
            string r = PowerShellRunner.Run(@"
$s = Get-Service ShellHWDetection -ErrorAction SilentlyContinue
if ($s -and $s.Status -eq 'Running') { Stop-Service ShellHWDetection -Force; 'stopped' }");
            return r.Contains("stopped");
        }
        catch { return false; }
    }

    public static void ResumeAutoPlay()
    {
        try { PowerShellRunner.Run("Start-Service ShellHWDetection -ErrorAction SilentlyContinue"); }
        catch { /* nothing more we can do; Windows starts it again on the next restart */ }
    }
}
