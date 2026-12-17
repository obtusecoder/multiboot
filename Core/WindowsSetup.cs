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
    /// Optional: a folder copied into the installed Windows (C:\BootHop\PostInstall) and a file in it
    /// run at the first sign-in (.cmd, .bat, .ps1, .exe or .msi). Needs automatic setup.
    /// </summary>
    public string PostInstallFolder { get; set; } = "";
    public string PostInstallRun { get; set; } = "";
    public bool HasPostInstall => Enabled && PostInstallFolder.Length > 0 && PostInstallRun.Length > 0;

    /// <summary>Where the post-install folder ends up on the installed PC.</summary>
    public const string PostInstallTarget = @"BootHop\PostInstall";

    /// <summary>
    /// The driver-pack step (installs the stick's driver pack for the PC being set up, and Windows Update drivers
    /// if they're on): "Auto" = only when the stick has driver packs or Windows Update drivers on (otherwise the
    /// Setup image isn't touched, which saves a minute or two per Windows ISO); "Always"; "Never".
    /// </summary>
    public string DriverPacksMode { get; set; } = "Auto";

    /// <summary>Whether this build adds the driver-pack step (worked out from DriverPacksMode when the ISO is written).</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool UseDriverPacks { get; set; }

    public bool WantsDriverPacks(bool stickHasPacks) =>
        DriverPacksMode == "Always" || (DriverPacksMode != "Never" && stickHasPacks);

    public bool ChangesBootImage => Enabled || DriverFolders.Count > 0 || UseDriverPacks;

    public WindowsSetupOptions Clone() => new()
    {
        Enabled = Enabled, LocalAccount = LocalAccount, AccountName = AccountName, SkipHardwareChecks = SkipHardwareChecks,
        UkRegion = UkRegion, SkipPrivacy = SkipPrivacy, SkipWifi = SkipWifi, NoAutoBitLocker = NoAutoBitLocker,
        ComputerName = ComputerName, Organization = Organization, Edition = Edition, ProductKey = ProductKey,
        DriverFolders = DriverFolders.ToList(), PostInstallFolder = PostInstallFolder, PostInstallRun = PostInstallRun,
        DriverPacksMode = DriverPacksMode, UseDriverPacks = UseDriverPacks,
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

    /// <summary>The answer file for an ISO: automatic setup if on, plus the driver-pack step if on (null = none needed).</summary>
    public static string? For(WindowsSetupOptions o, string? setupLanguage)
    {
        string? xml = o.Enabled ? Build(o, setupLanguage) : null;
        if (o.UseDriverPacks) xml = AddDriverHooks(xml);
        return xml;
    }

    /// <summary>
    /// Adds the driver-pack step to an answer file (or makes one with only that step, which leaves every
    /// Setup question as normal): in the specialize pass, the new Windows runs the stick's driver script.
    /// Nothing is added twice.
    /// </summary>
    public static string AddDriverHooks(string? xml)
    {
        System.Xml.Linq.XNamespace ns = Ns;
        System.Xml.Linq.XNamespace wcm = "http://schemas.microsoft.com/WMIConfig/2002/State";
        System.Xml.Linq.XNamespace xsi = "http://www.w3.org/2001/XMLSchema-instance";
        var doc = string.IsNullOrWhiteSpace(xml)
            ? new System.Xml.Linq.XDocument(new System.Xml.Linq.XDeclaration("1.0", "utf-8", null),
                new System.Xml.Linq.XComment(" Written by BootHop: only installs the stick's driver pack; Setup asks everything as normal. "),
                new System.Xml.Linq.XElement(ns + "unattend"))
            : System.Xml.Linq.XDocument.Parse(xml);
        var root = doc.Root!;
        if (root.ToString().Contains(DriverPacks.Folder + "\\" + DriverPacks.ScriptName, StringComparison.OrdinalIgnoreCase)) return Text(doc);

        var pass = root.Elements(ns + "settings").FirstOrDefault(e => (string?)e.Attribute("pass") == "specialize");
        if (pass == null)
        {
            pass = new System.Xml.Linq.XElement(ns + "settings", new System.Xml.Linq.XAttribute("pass", "specialize"));
            // Passes in Setup's order: windowsPE, offlineServicing, then specialize
            var after = root.Elements(ns + "settings").LastOrDefault(e => (string?)e.Attribute("pass") is "windowsPE" or "offlineServicing");
            if (after != null) after.AddAfterSelf(pass); else root.AddFirst(pass);
        }
        var comp = pass.Elements(ns + "component").FirstOrDefault(c => (string?)c.Attribute("name") == "Microsoft-Windows-Deployment");
        if (comp == null)
        {
            comp = new System.Xml.Linq.XElement(ns + "component",
                new System.Xml.Linq.XAttribute("name", "Microsoft-Windows-Deployment"),
                new System.Xml.Linq.XAttribute("processorArchitecture", "amd64"),
                new System.Xml.Linq.XAttribute("publicKeyToken", "31bf3856ad364e35"),
                new System.Xml.Linq.XAttribute("language", "neutral"),
                new System.Xml.Linq.XAttribute("versionScope", "nonSxS"),
                new System.Xml.Linq.XAttribute(System.Xml.Linq.XNamespace.Xmlns + "wcm", wcm.NamespaceName),
                new System.Xml.Linq.XAttribute(System.Xml.Linq.XNamespace.Xmlns + "xsi", xsi.NamespaceName));
            pass.Add(comp);
        }
        var run = comp.Element(ns + "RunSynchronous");
        if (run == null) { run = new System.Xml.Linq.XElement(ns + "RunSynchronous"); comp.Add(run); }
        int order = run.Elements(ns + "RunSynchronousCommand").Select(c => int.TryParse((string?)c.Element(ns + "Order"), out int n) ? n : 0).DefaultIfEmpty(0).Max() + 1;
        run.Add(new System.Xml.Linq.XElement(ns + "RunSynchronousCommand",
            new System.Xml.Linq.XAttribute(wcm + "action", "add"),
            new System.Xml.Linq.XElement(ns + "Order", order),
            new System.Xml.Linq.XElement(ns + "Description", "Install the stick's driver pack for this PC (BootHop)"),
            new System.Xml.Linq.XElement(ns + "Path", DriverPacks.SpecializeCommand)));
        return Text(doc);
    }

    static string Text(System.Xml.Linq.XDocument doc)
    {
        var sb = new StringBuilder();
        using (var w = System.Xml.XmlWriter.Create(sb, new System.Xml.XmlWriterSettings { Indent = true, Encoding = new UTF8Encoding(false) }))
            doc.Save(w);
        // StringBuilder output says utf-16; the file is written as UTF-8
        return sb.ToString().Replace("encoding=\"utf-16\"", "encoding=\"utf-8\"") + "\n";
    }

    /// <param name="setupLanguage">The Setup image's own language (e.g. en-GB), so the language screen can be skipped.</param>
    public static string Build(WindowsSetupOptions o, string? setupLanguage)
    {
        var sb = new StringBuilder();
        sb.Append("<?xml version=\"1.0\" encoding=\"utf-8\"?>\n");
        sb.Append("<!-- Written by BootHop. You still choose the disk, so it's a clean install where you pick. -->\n");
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
