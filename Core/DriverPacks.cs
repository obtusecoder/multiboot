using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MultiBootUSB.Core;

/// <summary>A driver pack stored on the stick's tools partition.</summary>
public class StoredPack
{
    public string Maker { get; set; } = "";
    public string Model { get; set; } = "";
    public string IdKind { get; set; } = "";
    public List<string> Ids { get; set; } = new();
    public string Folder { get; set; } = "";     // relative to MBUSB-Drivers, e.g. "Dell\Latitude 5420"
    public string Version { get; set; } = "";
    public string Os { get; set; } = "";
    public long Bytes { get; set; }
    public DateTime AddedUtc { get; set; }
    public string Display => $"{Maker} {Model}";
}

/// <summary>What's in MBUSB-Drivers on the tools partition.</summary>
public class DriverStore
{
    public List<StoredPack> Packs { get; set; } = new();
    /// <summary>After install, Windows Update is searched for drivers this PC is still missing.</summary>
    public bool WindowsUpdate { get; set; }
    /// <summary>Version of the Intel storage drivers in $WinPEDriver$ ("" = none).</summary>
    public string StorageVersion { get; set; } = "";
}

/// <summary>Changes to the stick's driver packs, chosen in the Driver packs window and applied in one go.</summary>
public class DriverChanges
{
    public List<DriverPackInfo> Add { get; } = new();
    public List<StoredPack> Remove { get; } = new();
    public bool? Storage { get; set; }          // null = unchanged
    public bool? WindowsUpdate { get; set; }    // null = unchanged
    /// <summary>Windows installers already on the stick that get driver support (their Setup image is updated).</summary>
    public List<string> HookEntryIds { get; } = new();
    public bool Any => Add.Count > 0 || Remove.Count > 0 || Storage != null || WindowsUpdate != null || HookEntryIds.Count > 0;
}

/// <summary>
/// Driver packs on the stick. Layout of the tools partition:
///   MBUSB-Drivers\store.json        what's here (for the app)
///   MBUSB-Drivers\index.txt         MAKER|IDKIND|ID|folder lines (for the install script)
///   MBUSB-Drivers\mbusb-drivers.cmd run by Windows Setup (specialize): installs the pack matching this PC
///   MBUSB-Drivers\mbusb-wu.ps1      copied into Windows when Windows Update drivers are on
///   MBUSB-Drivers\Dell\..., HP\..., Lenovo\...   unpacked packs
///   $WinPEDriver$\IntelRST\...      Intel storage drivers: Windows Setup loads these by itself (so it can see
///                                   the disk with Intel VMD/RST on) and adds them to the new Windows
/// </summary>
public static class DriverPacks
{
    public const string Folder = "MBUSB-Drivers";
    public const string StorageFolder = "$WinPEDriver$";
    public const string ScriptName = "mbusb-drivers.cmd";

    /// <summary>Intel RST/VMD for 12th to 15th Gen (Intel's download). A file that isn't exactly this one is used if it's newer and signed by Intel.</summary>
    public const string RstVersion = "20.4.0.1009";
    public const string RstUrl = "https://downloadmirror.intel.com/930430/SetupRST.exe";
    public const string RstSha512 = "01170457af548a04c0bb4dbec04a9cbbd95d313205b0ffb4d72e8d354312d5399cba835b812611803b7091ffbf7e02acd0c4cb6216a3182c47eab15474977b1b";

    static Version Ver(string v) => System.Version.TryParse(string.Join('.', v.Split('.').Take(4)), out var r) ? r : new Version(0, 0);

    /// <summary>True when the stick's Intel drivers are this version or a newer one.</summary>
    public static bool StorageIsCurrent(string onStick) => onStick.Length > 0 && Ver(onStick) >= Ver(RstVersion);

    /// <summary>
    /// Checks Intel's download and returns its version: the known file by its SHA-512, or, as Intel replaces the file at
    /// the same address, a newer one by its digital signature (Windows must find it valid, and Intel must be the signer).
    /// </summary>
    public static string CheckIntel(string file)
    {
        using (var fs = File.OpenRead(file))
            if (Convert.ToHexString(SHA512.HashData(fs)).Equals(RstSha512, StringComparison.OrdinalIgnoreCase)) return RstVersion;
        return CheckIntelSignature(file);
    }

    public static string CheckIntelSignature(string file)
    {
        var parts = PowerShellRunner.Run($"$s = Get-AuthenticodeSignature -LiteralPath {PowerShellRunner.Quote(file)}\n" +
            "if ($s.SignerCertificate) { \"$($s.Status)|$($s.SignerCertificate.GetNameInfo('SimpleName', $false))|$($s.SignerCertificate.Subject)\" } else { 'NotSigned' }").Trim().Split('|', 3);
        if (parts.Length < 3 || parts[0] != "Valid" || parts[1] != "Intel Corporation" || !Regex.IsMatch(parts[2], @"(^|, )O=Intel Corporation(,|$)"))
            throw new InvalidOperationException($"{Path.GetFileName(file)} isn't the file Intel published and isn't signed by Intel, so it wasn't used. Try again later.");
        string v = Ver(System.Diagnostics.FileVersionInfo.GetVersionInfo(file).ProductVersion ?? "").ToString();
        if (Ver(v) < Ver(RstVersion))
            throw new InvalidOperationException($"{Path.GetFileName(file)} is signed by Intel but is an older version ({v}), so it wasn't used. Try again later.");
        return v;
    }

    public static string StoreRoot(string toolsRoot) => Path.Combine(toolsRoot, Folder);

    public static DriverStore Load(string toolsRoot)
    {
        try
        {
            string f = Path.Combine(StoreRoot(toolsRoot), "store.json");
            if (File.Exists(f)) return JsonSerializer.Deserialize<DriverStore>(File.ReadAllText(f)) ?? new();
        }
        catch { /* unreadable: start again */ }
        return new();
    }

    /// <summary>Writes store.json, index.txt and the scripts (they're small, so they're always rewritten).</summary>
    public static void Save(string toolsRoot, DriverStore store)
    {
        string root = StoreRoot(toolsRoot);
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "store.json"), JsonSerializer.Serialize(store, StickStore.Json));
        File.WriteAllText(Path.Combine(root, "index.txt"), Index(store), Encoding.ASCII);
        File.WriteAllText(Path.Combine(root, ScriptName), InstallScript.Replace("\r\n", "\n").Replace("\n", "\r\n"), Encoding.ASCII);
        File.WriteAllText(Path.Combine(root, "mbusb-wu.ps1"), WindowsUpdateScript.Replace("\r\n", "\n").Replace("\n", "\r\n"), new UTF8Encoding(true));
        string wu = Path.Combine(root, "windows-update.txt");
        if (store.WindowsUpdate) File.WriteAllText(wu, "Windows Update drivers are on (BootHop).\r\n");
        else if (File.Exists(wu)) File.Delete(wu);
    }

    /// <summary>The lines the install script matches against: MAKER|IDKIND|ID|folder.</summary>
    public static string Index(DriverStore store)
    {
        var sb = new StringBuilder("# MAKER|ID kind|ID|folder - written by BootHop\r\n");
        foreach (var p in store.Packs)
            foreach (var id in p.Ids)
                sb.Append($"{p.Maker.ToUpperInvariant()}|{p.IdKind}|{id}|{p.Folder}\r\n");
        return sb.ToString();
    }

    /// <summary>A folder name that's safe on exFAT and in the script ("HP EliteBook 840 G8" -> "EliteBook 840 G8").</summary>
    public static string SafeName(string s)
    {
        string n = Regex.Replace(s, @"[^A-Za-z0-9 ._+-]", " ");
        n = Regex.Replace(n, " {2,}", " ").Trim(' ', '.');
        return n.Length == 0 ? "Pack" : n.Length > 60 ? n[..60].Trim() : n;
    }

    /// <summary>
    /// Unpacks a downloaded pack with its maker's own (signed) program, into an empty folder.
    /// Dell .exe: /s /e=dir; Dell .cab: expand; HP SoftPaq: /s /e /f dir; Lenovo: Inno Setup /VERYSILENT /DIR= /EXTRACT=YES.
    /// </summary>
    public static void Extract(string maker, string file, string dir, CancellationToken ct)
    {
        // HP's and Lenovo's unpackers make the folder themselves (Lenovo's stops if it already exists)
        if (maker is "HP" or "Lenovo") { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
        else Directory.CreateDirectory(dir);
        var limit = TimeSpan.FromMinutes(45);
        if (file.EndsWith(".cab", StringComparison.OrdinalIgnoreCase))
            DriverCatalog.RunTool(Path.Combine(Environment.SystemDirectory, "expand.exe"), $"\"{file}\" -F:* \"{dir}\"", limit, ct);
        else if (file.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            System.IO.Compression.ZipFile.ExtractToDirectory(file, dir, true);
        else switch (maker)
        {
            case "Dell": DriverCatalog.RunTool(file, $"/s /e=\"{dir}\"", limit, ct, checkExit: false); break;
            case "HP": DriverCatalog.RunTool(file, $"/s /e /f \"{dir}\"", limit, ct, checkExit: false); break;
            case "Lenovo": DriverCatalog.RunTool(file, $"/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /DIR=\"{dir}\"", limit, ct, checkExit: false); break;
            case "Intel": DriverCatalog.RunTool(file, $"-extractdrivers \"{dir}\"", limit, ct, checkExit: false); break;
            default: throw new InvalidOperationException($"Don't know how to unpack {Path.GetFileName(file)}.");
        }
        if (!Directory.Exists(dir) || !Directory.EnumerateFiles(dir, "*.inf", SearchOption.AllDirectories).Any())
            throw new InvalidOperationException($"{Path.GetFileName(file)} didn't unpack into any drivers (.inf files).");
    }

    /// <summary>True for a driver that runs a disk controller (Setup needs these to see the disk).</summary>
    public static bool IsStorageInf(string infPath)
    {
        try
        {
            foreach (var line in File.ReadLines(infPath).Take(400))
                if (Regex.IsMatch(line, @"^\s*Class\s*=\s*(SCSIAdapter|HDC)\b", RegexOptions.IgnoreCase)) return true;
        }
        catch { /* unreadable */ }
        return false;
    }

    /// <summary>Checks a download against the catalog's hash (SHA-256, SHA-512 or MD5, whichever it gives).</summary>
    public static void CheckHash(string file, string md5, string sha256, string sha512 = "")
    {
        string? want = sha512.Length > 0 ? sha512 : sha256.Length > 0 ? sha256 : md5.Length > 0 ? md5 : null;
        if (want == null) return;
        using var fs = File.OpenRead(file);
        using HashAlgorithm h = sha512.Length > 0 ? SHA512.Create() : sha256.Length > 0 ? SHA256.Create() : MD5.Create();
        string got = Convert.ToHexString(h.ComputeHash(fs)).ToLowerInvariant();
        if (!got.Equals(want, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"{Path.GetFileName(file)} doesn't match the maker's published checksum, so it wasn't used. Try again later.");
    }

    /// <summary>Downloads a file with progress (bytes done, total or 0 if unknown).</summary>
    public static async Task Download(HttpClient http, string url, string file, Action<long, long>? progress, CancellationToken ct)
    {
        using var resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        resp.EnsureSuccessStatusCode();
        long total = resp.Content.Headers.ContentLength ?? 0, done = 0;
        await using var src = await resp.Content.ReadAsStreamAsync(ct);
        await using var dst = File.Create(file);
        var buf = new byte[1 << 20];
        int n;
        while ((n = await src.ReadAsync(buf, ct)) > 0)
        {
            await dst.WriteAsync(buf.AsMemory(0, n), ct);
            done += n;
            progress?.Invoke(done, total);
        }
    }

    // ------------------------------------------------------------ scripts that run on the PC being installed

    /// <summary>
    /// The command Windows Setup runs in the new Windows (specialize pass, before the first-start screens):
    /// finds the stick's tools partition by this script and runs it.
    /// </summary>
    public const string SpecializeCommand =
        @"cmd.exe /c for %d in (C D E F G H I J K L M N O P Q R S T U V W Y Z) do @if exist %d:\" + Folder + @"\" + ScriptName + @" call %d:\" + Folder + @"\" + ScriptName;

    /// <summary>Installs the pack matching this PC (by its BIOS IDs), and schedules Windows Update drivers if chosen.</summary>
    public const string InstallScript = """
@echo off
setlocal EnableExtensions EnableDelayedExpansion
rem Written by BootHop. Windows Setup runs this from the stick's tools partition
rem (specialize pass): it installs the driver pack that matches this PC, and if chosen,
rem schedules a search of Windows Update for any drivers still missing.
set "ROOT=%~dp0"
if not exist "%WINDIR%\Setup\Scripts" mkdir "%WINDIR%\Setup\Scripts"
set "LOG=%WINDIR%\Setup\Scripts\BootHop-drivers.log"
call :log "Driver packs found on %ROOT%"
call :reg SystemManufacturer MAKER
call :reg SystemProductName PRODUCT
call :reg SystemSKU SKU
call :reg BaseBoardProduct BOARD
set "TYPE=!PRODUCT:~0,4!"
set "MK=OTHER"
echo(!MAKER!| findstr /i "dell" >nul && set "MK=DELL"
echo(!MAKER!| findstr /i /r /c:"^HP" /c:"hewlett" >nul && set "MK=HP"
echo(!MAKER!| findstr /i "lenovo" >nul && set "MK=LENOVO"
call :log "This PC: !MAKER! !PRODUCT! (SKU !SKU!, board !BOARD!)"
set "PACK="
for /f "usebackq eol=# tokens=1-4 delims=|" %%a in ("%ROOT%index.txt") do (
    if not defined PACK if /i "%%a"=="!MK!" (
        if /i "%%b"=="SKU" if /i "%%c"=="!SKU!" set "PACK=%%d"
        if /i "%%b"=="BOARD" if /i "%%c"=="!BOARD!" set "PACK=%%d"
        if /i "%%b"=="TYPE" if /i "%%c"=="!TYPE!" set "PACK=%%d"
    )
)
if defined PACK (
    call :log "Installing the driver pack !PACK!"
    pnputil.exe /add-driver "%ROOT%!PACK!\*.inf" /subdirs /install >> "%LOG%" 2>&1
    call :log "pnputil finished, exit code !errorlevel!"
) else (
    call :log "No driver pack on the stick matches this PC, so Windows' own drivers are used."
)
if exist "%ROOT%windows-update.txt" (
    copy /y "%ROOT%mbusb-wu.ps1" "%WINDIR%\Setup\Scripts\BootHop-wu.ps1" >nul
    schtasks.exe /create /f /ru SYSTEM /rl HIGHEST /sc ONSTART /delay 0001:00 /tn "BootHop driver updates" /tr "powershell.exe -NoProfile -ExecutionPolicy Bypass -File %WINDIR%\Setup\Scripts\BootHop-wu.ps1" >> "%LOG%" 2>&1
    call :log "Windows Update driver search scheduled: it runs after each start-up until it has worked once."
)
exit /b 0

:reg
set "%2="
for /f "tokens=2,*" %%x in ('reg query "HKLM\HARDWARE\DESCRIPTION\System\BIOS" /v %1 2^>nul ^| findstr /i /c:"%1"') do set "%2=%%y"
exit /b 0

:log
>> "%LOG%" echo [%date% %time%] %~1
exit /b 0
""";

    /// <summary>Runs as a scheduled task after start-up: installs drivers this PC is missing from Windows Update, then removes itself.</summary>
    public const string WindowsUpdateScript = """
# Written by BootHop: installs drivers this PC is still missing from Windows Update
# (matched by Microsoft to its exact hardware), then removes its own scheduled task.
$log = Join-Path $env:WINDIR 'Setup\Scripts\BootHop-drivers.log'
function Write-Log($m) { Add-Content -Path $log -Value ("[{0}] {1}" -f (Get-Date -Format s), $m) }
try {
    $session = New-Object -ComObject Microsoft.Update.Session
    $searcher = $session.CreateUpdateSearcher()
    Write-Log 'Searching Windows Update for drivers this PC is missing...'
    $result = $searcher.Search("IsInstalled=0 and Type='Driver' and IsHidden=0")
    $list = New-Object -ComObject Microsoft.Update.UpdateColl
    foreach ($u in $result.Updates) {
        if (-not $u.EulaAccepted) { $u.AcceptEula() }
        [void]$list.Add($u)
        Write-Log ("  Found: " + $u.Title)
    }
    if ($list.Count -gt 0) {
        $downloader = $session.CreateUpdateDownloader()
        $downloader.Updates = $list
        [void]$downloader.Download()
        $installer = $session.CreateUpdateInstaller()
        $installer.Updates = $list
        $r = $installer.Install()
        Write-Log ("Installed {0} driver(s), result code {1}{2}" -f $list.Count, $r.ResultCode, $(if ($r.RebootRequired) { ', restart needed' } else { '' }))
    } else {
        Write-Log 'No missing drivers on Windows Update.'
    }
    schtasks.exe /delete /tn 'BootHop driver updates' /f | Out-Null
    Write-Log 'Done; the scheduled search has been removed.'
} catch {
    Write-Log ("Windows Update search didn't work this time ({0}); it tries again after the next start-up." -f $_.Exception.Message)
}
""";
}
