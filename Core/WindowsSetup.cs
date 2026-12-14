using System.Security;
using System.Text;

namespace MultiBootUSB.Core;

/// <summary>Which edition Setup installs without asking (uses Microsoft's published generic install keys).</summary>
public enum SetupEdition { Ask, Home, Pro }

/// <summary>
/// Automatic setup choices for one Windows installer on the stick. They're written as an answer
/// file (Autounattend.xml) into that ISO's own Setup image (boot.wim), so only that installer
/// uses them - not another Windows installer on the same stick.
/// You still choose the disk in Setup, so it's always a clean install where you pick.
/// </summary>
public class WindowsSetupOptions
{
    public bool Enabled { get; set; }

    /// <summary>No Microsoft account: Setup offers a local account (and works without internet).</summary>
    public bool LocalAccount { get; set; } = true;

    /// <summary>
    /// Optional: create this local account (an administrator) during setup. It starts with no password
    /// and Windows asks for a new one at the first sign-in, so no password is stored on the stick.
    /// Empty = Windows' own local account screen asks for the name and password.
    /// </summary>
    public string AccountName { get; set; } = "";

    /// <summary>Install on PCs without TPM 2.0, Secure Boot, enough RAM or a supported CPU.</summary>
    public bool SkipHardwareChecks { get; set; } = true;

    /// <summary>English (UK) formats, UK keyboard and UK time zone.</summary>
    public bool UkRegion { get; set; } = true;

    /// <summary>Answers the privacy questions with the most private choices and skips them.</summary>
    public bool SkipPrivacy { get; set; } = true;

    /// <summary>Skips the Wi-Fi screen during setup.</summary>
    public bool SkipWifi { get; set; }

    /// <summary>Stops Windows turning BitLocker device encryption on by itself.</summary>
    public bool NoAutoBitLocker { get; set; } = true;

    /// <summary>Empty = Windows picks a name.</summary>
    public string ComputerName { get; set; } = "";

    public string Organization { get; set; } = "";

    public SetupEdition Edition { get; set; } = SetupEdition.Ask;

    /// <summary>Optional product key (overrides Edition).</summary>
    public string ProductKey { get; set; } = "";

    /// <summary>Folders of drivers (.inf) added to Setup, e.g. Intel RST/VMD storage drivers.</summary>
    public List<string> DriverFolders { get; set; } = new();

    /// <summary>
    /// Optional: a folder copied into the installed Windows (C:\MultiBootUSB\PostInstall) and a file in it
    /// run at the first sign-in (.cmd, .bat, .ps1, .exe or .msi). Needs automatic setup.
    /// </summary>
    public string PostInstallFolder { get; set; } = "";
    public string PostInstallRun { get; set; } = "";
    public bool HasPostInstall => Enabled && PostInstallFolder.Length > 0 && PostInstallRun.Length > 0;

    /// <summary>Where the post-install folder ends up on the installed PC.</summary>
    public const string PostInstallTarget = @"MultiBootUSB\PostInstall";

    public bool ChangesBootImage => Enabled || DriverFolders.Count > 0;

    public WindowsSetupOptions Clone() => new()
    {
        Enabled = Enabled, LocalAccount = LocalAccount, AccountName = AccountName, SkipHardwareChecks = SkipHardwareChecks,
        UkRegion = UkRegion, SkipPrivacy = SkipPrivacy, SkipWifi = SkipWifi, NoAutoBitLocker = NoAutoBitLocker,
        ComputerName = ComputerName, Organization = Organization, Edition = Edition, ProductKey = ProductKey,
        DriverFolders = DriverFolders.ToList(), PostInstallFolder = PostInstallFolder, PostInstallRun = PostInstallRun,
    };

    /// <summary>Short description for the list and logs.</summary>
    public string Summary
    {
        get
        {
            var parts = new List<string>();
            if (Enabled) parts.Add("automatic setup");
            if (DriverFolders.Count > 0) parts.Add(DriverFolders.Count == 1 ? "1 driver folder" : $"{DriverFolders.Count} driver folders");
            if (HasPostInstall) parts.Add("runs " + PostInstallRun);
            return string.Join(", ", parts);
        }
    }

    /// <summary>Problems with what was typed. Empty = fine.</summary>
    public List<string> Validate()
    {
        var p = new List<string>();
        if (!Enabled)
        {
            if (PostInstallFolder.Length > 0) p.Add("Running your own files after install needs automatic setup turned on.");
            return p;
        }
        if (PostInstallFolder.Length > 0 || PostInstallRun.Length > 0)
        {
            if (!Directory.Exists(PostInstallFolder)) p.Add($"The post-install folder wasn't found: {PostInstallFolder}");
            else if (PostInstallRun.Length == 0 || !File.Exists(Path.Combine(PostInstallFolder, PostInstallRun)))
                p.Add("Choose the file to run from the post-install folder.");
            else if (!new[] { ".cmd", ".bat", ".ps1", ".exe", ".msi" }.Contains(Path.GetExtension(PostInstallRun).ToLowerInvariant()))
                p.Add("The file to run after install must be a .cmd, .bat, .ps1, .exe or .msi.");
        }
        if (AccountName.Length > 20 || AccountName.IndexOfAny("\"/\\[]:;|=,+*?<>@".ToCharArray()) >= 0)
            p.Add("The account name can be up to 20 characters and can't contain \" / \\ [ ] : ; | = , + * ? < > @");
        if (ComputerName.Length > 0 && !System.Text.RegularExpressions.Regex.IsMatch(ComputerName, "^[A-Za-z0-9-]{1,15}$"))
            p.Add("The computer name can be up to 15 letters, numbers or hyphens.");
        if (ComputerName.Length > 0 && ComputerName.All(char.IsDigit))
            p.Add("The computer name can't be only numbers.");
        if (ProductKey.Length > 0 && !System.Text.RegularExpressions.Regex.IsMatch(ProductKey.ToUpperInvariant(), "^([A-Z0-9]{5}-){4}[A-Z0-9]{5}$"))
            p.Add("The product key should look like XXXXX-XXXXX-XXXXX-XXXXX-XXXXX.");
        return p;
    }
}

/// <summary>Writes the Autounattend.xml answer file for WindowsSetupOptions.</summary>
public static class UnattendBuilder
{
    // Microsoft's published generic keys: they choose the edition to install, they don't activate Windows
    const string HomeKey = "YTMG3-N6DKC-DKB77-7M9GH-8HVX7";
    const string ProKey = "VK7JG-NPHTM-C97JM-9MPGT-3V66T";

    const string Ns = "urn:schemas-microsoft-com:unattend";
    const string Comp = "processorArchitecture=\"amd64\" publicKeyToken=\"31bf3856ad364e35\" language=\"neutral\" versionScope=\"nonSxS\" " +
                        "xmlns:wcm=\"http://schemas.microsoft.com/WMIConfig/2002/State\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"";

    static string X(string s) => SecurityElement.Escape(s) ?? "";

    /// <param name="setupLanguage">The Setup image's own language (e.g. en-GB), so the language screen can be skipped.</param>
    public static string Build(WindowsSetupOptions o, string? setupLanguage)
    {
        var sb = new StringBuilder();
        sb.Append("<?xml version=\"1.0\" encoding=\"utf-8\"?>\n");
        sb.Append("<!-- Written by MultiBoot USB Builder. You still choose the disk, so it's a clean install where you pick. -->\n");
        sb.Append($"<unattend xmlns=\"{Ns}\">\n");

        // ---------------- windowsPE: Setup itself
        sb.Append("  <settings pass=\"windowsPE\">\n");
        if (o.UkRegion && !string.IsNullOrEmpty(setupLanguage))
        {
            sb.Append($"    <component name=\"Microsoft-Windows-International-Core-WinPE\" {Comp}>\n");
            sb.Append($"      <SetupUILanguage><UILanguage>{X(setupLanguage)}</UILanguage></SetupUILanguage>\n");
            sb.Append("      <InputLocale>0809:00000809</InputLocale>\n");
            sb.Append("      <SystemLocale>en-GB</SystemLocale>\n");
            sb.Append($"      <UILanguage>{X(setupLanguage)}</UILanguage>\n");
            sb.Append("      <UserLocale>en-GB</UserLocale>\n");
            sb.Append("    </component>\n");
        }
        sb.Append($"    <component name=\"Microsoft-Windows-Setup\" {Comp}>\n");
        if (o.SkipHardwareChecks)
        {
            sb.Append("      <RunSynchronous>\n");
            int order = 1;
            foreach (var value in new[] { "BypassTPMCheck", "BypassSecureBootCheck", "BypassRAMCheck", "BypassStorageCheck", "BypassCPUCheck" })
            {
                sb.Append("        <RunSynchronousCommand wcm:action=\"add\">\n");
                sb.Append($"          <Order>{order++}</Order>\n");
                sb.Append($"          <Path>reg add HKLM\\SYSTEM\\Setup\\LabConfig /v {value} /t REG_DWORD /d 1 /f</Path>\n");
                sb.Append("        </RunSynchronousCommand>\n");
            }
            sb.Append("      </RunSynchronous>\n");
        }
        string key = o.ProductKey.Length > 0 ? o.ProductKey.ToUpperInvariant()
            : o.Edition == SetupEdition.Home ? HomeKey : o.Edition == SetupEdition.Pro ? ProKey : "";
        sb.Append("      <UserData>\n");
        sb.Append("        <AcceptEula>true</AcceptEula>\n");
        if (key.Length > 0)
            sb.Append($"        <ProductKey><Key>{X(key)}</Key><WillShowUI>OnError</WillShowUI></ProductKey>\n");
        if (o.Organization.Length > 0) sb.Append($"        <Organization>{X(o.Organization)}</Organization>\n");
        sb.Append("      </UserData>\n");
        sb.Append("    </component>\n");
        sb.Append("  </settings>\n");

        // ---------------- specialize: settings applied to the new Windows
        sb.Append("  <settings pass=\"specialize\">\n");
        sb.Append($"    <component name=\"Microsoft-Windows-Shell-Setup\" {Comp}>\n");
        sb.Append($"      <ComputerName>{(o.ComputerName.Length > 0 ? X(o.ComputerName.ToUpperInvariant()) : "*")}</ComputerName>\n");
        if (o.Organization.Length > 0) sb.Append($"      <RegisteredOrganization>{X(o.Organization)}</RegisteredOrganization>\n");
        if (o.UkRegion) sb.Append("      <TimeZone>GMT Standard Time</TimeZone>\n");
        sb.Append("    </component>\n");
        var cmds = new List<string>();
        if (o.LocalAccount) cmds.Add(@"reg add HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\OOBE /v BypassNRO /t REG_DWORD /d 1 /f");
        if (o.NoAutoBitLocker) cmds.Add(@"reg add HKLM\SYSTEM\CurrentControlSet\Control\BitLocker /v PreventDeviceEncryption /t REG_DWORD /d 1 /f");
        if (cmds.Count > 0)
        {
            sb.Append($"    <component name=\"Microsoft-Windows-Deployment\" {Comp}>\n");
            sb.Append("      <RunSynchronous>\n");
            for (int i = 0; i < cmds.Count; i++)
            {
                sb.Append("        <RunSynchronousCommand wcm:action=\"add\">\n");
                sb.Append($"          <Order>{i + 1}</Order>\n");
                sb.Append($"          <Path>{X(cmds[i])}</Path>\n");
                sb.Append("        </RunSynchronousCommand>\n");
            }
            sb.Append("      </RunSynchronous>\n");
            sb.Append("    </component>\n");
        }
        sb.Append("  </settings>\n");

        // ---------------- oobeSystem: the first-start screens
        sb.Append("  <settings pass=\"oobeSystem\">\n");
        if (o.UkRegion)
        {
            sb.Append($"    <component name=\"Microsoft-Windows-International-Core\" {Comp}>\n");
            sb.Append("      <InputLocale>0809:00000809</InputLocale>\n");
            sb.Append("      <SystemLocale>en-GB</SystemLocale>\n");
            if (!string.IsNullOrEmpty(setupLanguage)) sb.Append($"      <UILanguage>{X(setupLanguage)}</UILanguage>\n");
            sb.Append("      <UserLocale>en-GB</UserLocale>\n");
            sb.Append("    </component>\n");
        }
        sb.Append($"    <component name=\"Microsoft-Windows-Shell-Setup\" {Comp}>\n");
        sb.Append("      <OOBE>\n");
        sb.Append("        <HideEULAPage>true</HideEULAPage>\n");
        sb.Append("        <HideOEMRegistrationScreen>true</HideOEMRegistrationScreen>\n");
        if (o.LocalAccount) sb.Append("        <HideOnlineAccountScreens>true</HideOnlineAccountScreens>\n");
        if (o.SkipWifi) sb.Append("        <HideWirelessSetupInOOBE>true</HideWirelessSetupInOOBE>\n");
        if (o.SkipPrivacy) sb.Append("        <ProtectYourPC>3</ProtectYourPC>\n");
        if (o.AccountName.Length > 0) sb.Append("        <HideLocalAccountScreen>true</HideLocalAccountScreen>\n");
        sb.Append("      </OOBE>\n");
        if (o.UkRegion) sb.Append("      <TimeZone>GMT Standard Time</TimeZone>\n");
        var logon = new List<(string Cmd, string What)>();
        if (o.HasPostInstall)
        {
            string dir = @"%SystemDrive%\" + WindowsSetupOptions.PostInstallTarget;
            string file = dir + "\\" + o.PostInstallRun;
            string run = Path.GetExtension(o.PostInstallRun).ToLowerInvariant() switch
            {
                ".ps1" => $"powershell.exe -NoProfile -ExecutionPolicy Bypass -File \"{file}\"",
                ".msi" => $"msiexec.exe /i \"{file}\" /qb",
                ".exe" => $"\"{file}\"",
                _ => $"call \"{file}\"",
            };
            // Its output goes to run.log next to it, to look at if something didn't install
            logon.Add(($"cmd.exe /c \"cd /d \"{dir}\" && {run} > \"{dir}\\run.log\" 2>&1\"", "Your own post-install files"));
        }
        if (o.AccountName.Length > 0)
        {
            logon.Add(($"net user \"{o.AccountName}\" /logonpasswordchg:yes", "Ask for a new password at the next sign-in"));
            logon.Add(("shutdown /l /f", "Sign out so the new password is set now"));
        }
        if (o.AccountName.Length > 0)
        {
            // Created with an empty password; the first sign-in signs straight out again and Windows
            // asks for a new password before the next one, so no password is ever stored on the stick
            sb.Append("      <UserAccounts>\n");
            sb.Append("        <LocalAccounts>\n");
            sb.Append("          <LocalAccount wcm:action=\"add\">\n");
            sb.Append($"            <Name>{X(o.AccountName)}</Name>\n");
            sb.Append($"            <DisplayName>{X(o.AccountName)}</DisplayName>\n");
            sb.Append("            <Group>Administrators</Group>\n");
            sb.Append("            <Password><Value></Value><PlainText>true</PlainText></Password>\n");
            sb.Append("          </LocalAccount>\n");
            sb.Append("        </LocalAccounts>\n");
            sb.Append("      </UserAccounts>\n");
        }
        if (logon.Count > 0)
        {
            // Run at the first sign-in, in this order: your own files first, then the password step (which signs out)
            sb.Append("      <FirstLogonCommands>\n");
            for (int i = 0; i < logon.Count; i++)
            {
                sb.Append("        <SynchronousCommand wcm:action=\"add\">\n");
                sb.Append($"          <Order>{i + 1}</Order>\n");
                sb.Append($"          <CommandLine>{X(logon[i].Cmd)}</CommandLine>\n");
                sb.Append($"          <Description>{X(logon[i].What)}</Description>\n");
                sb.Append("        </SynchronousCommand>\n");
            }
            sb.Append("      </FirstLogonCommands>\n");
        }
        sb.Append("    </component>\n");
        sb.Append("  </settings>\n");
        sb.Append("</unattend>\n");
        return sb.ToString();
    }
}
