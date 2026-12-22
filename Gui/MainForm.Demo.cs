using MultiBootUSB.Core;

namespace MultiBootUSB.Gui;

/// <summary>
/// Screenshot mode (--ui-screenshot folder): every page of the window with made-up sample data, in light and dark,
/// saved as pictures. Used by the build on GitHub to check the layout; no drive is read or written.
/// </summary>
public partial class MainForm
{
    const long GB = 1024L * 1024 * 1024, MB = 1024L * 1024;

    static StickPlan DemoStick(UsbDisk disk)
    {
        var casper = new CasperBoot("/casper/vmlinuz", "/casper/initrd", "--- quiet splash");
        var parts = new List<PartInfo>
        {
            new() { Number = 1, Guid = "{b}", Offset = MB, Size = 64 * MB, Label = "MBUSB_BOOT" },
            new() { Number = 2, Guid = "{w}", Offset = 65 * MB, Size = 7 * GB },
            new() { Number = 3, Guid = "{u}", Offset = 65 * MB + 7 * GB, Size = 6 * GB },
            new() { Number = 4, Guid = "{p}", Offset = 65 * MB + 13 * GB, Size = 8 * GB, GptType = Casper.LinuxGptType },
            new() { Number = 5, Guid = "{s}", Offset = 65 * MB + 21 * GB, Size = 4 * GB },
            new() { Number = 6, Guid = "{k}", Offset = 65 * MB + 25 * GB, Size = (long)(4.6 * GB), GptType = Casper.LinuxGptType },
            new() { Number = 7, Guid = "{t}", Offset = 64 * GB - 12 * GB, Size = 12 * GB, Label = "TOOLS" },
        };
        var checkedAt = DateTime.UtcNow.AddDays(-3);
        var m = new StickManifest
        {
            StickId = "demo", MenuTitle = "IT support stick", TimeoutSeconds = 10, LastCheckUtc = checkedAt, LastCheckOk = true,
            ToolsPartitionGuid = "{t}", ToolsBytes = 12 * GB,
            Entries =
            {
                new StickEntry { Id = "u", MenuName = "Ubuntu 26.04", IsoFileName = "ubuntu-26.04.1-desktop-amd64.iso", PartitionGuid = "{u}", PartitionBytes = 6 * GB,
                                 ContentBytes = (long)(5.9 * GB), Casper = casper, CasperSafe = casper with { Args = "nomodeset --- quiet splash" }, CasperLevel = 2,
                                 PersistPartitionGuid = "{p}", PersistBytes = 8 * GB, HashStatus = HashStatus.Verified, IsoSha256 = new string('b', 64),
                                 SecureBoot = SecureBootStatus.Signed, LastCheckUtc = checkedAt, LastCheckOk = true },
                new StickEntry { Id = "w", MenuName = "Windows 11 26H2", IsoFileName = "Win11_26H2_EnglishInternational_x64.iso", IsWindows = true, PartitionGuid = "{w}",
                                 PartitionBytes = 7 * GB, ContentBytes = (long)(6.1 * GB), Folder = "Windows", SetupSummary = "local account, no hardware checks, UK",
                                 HashStatus = HashStatus.Verified, IsoSha256 = new string('a', 64), SecureBoot = SecureBootStatus.Signed, LastCheckUtc = checkedAt, LastCheckOk = true, DriverHooks = true },
                new StickEntry { Id = "s", MenuName = "WinPE Strelec", IsoFileName = "WinPE11_10_8_Sergei_Strelec_x86_x64.iso", PartitionGuid = "{s}", PartitionBytes = 4 * GB,
                                 ContentBytes = (long)(4.2 * GB), Folder = "Tools", IsoSha256 = new string('c', 64), SecureBoot = SecureBootStatus.Signed, LastCheckUtc = checkedAt, LastCheckOk = true },
                new StickEntry { Id = "k", MenuName = "Kali 2026.2", IsoFileName = "kali-linux-2026.2-live-amd64.iso", PartitionGuid = "{k}", PartitionBytes = (long)(4.6 * GB),
                                 ContentBytes = (long)(4.5 * GB), Folder = "Tools", WholeImage = true, IsoSha256 = new string('e', 64), HashStatus = HashStatus.Verified,
                                 SecureBoot = SecureBootStatus.NeedsOff, LastCheckUtc = checkedAt, LastCheckOk = true },
            },
        };
        var plan = StickPlan.FromStick(disk, new StickStore.OpenStick(m, parts[0], parts) { ToolsUsedBytes = (long)(4.6 * GB) });
        return plan;
    }

    static IsoImage DemoIso(string name, long bytes, bool windows) => new()
    {
        Path = @"C:\Users\Tech\Downloads\" + name, ContentBytes = bytes, IsWindows = windows, Sha256 = new string('d', 64),
        ExpectedSha256 = new string('d', 64), ExpectedSource = windows ? "the hash you entered" : "CHECKSUM",
        Setup = windows ? new WindowsSetupOptions { Enabled = true, LocalAccount = true, SkipHardwareChecks = true, UkRegion = true, SkipPrivacy = true, NoAutoBitLocker = true,
                                                    DriverFolders = { @"C:\Drivers\IRST 20.4", @"C:\Drivers\Realtek LAN" } } : new(),
        SecureBoot = SecureBootStatus.Signed,
    };

    public static int Screenshots(string folder)
    {
        Demo = true;
        Theme.Force = false;   // light first, then dark
        Theme.Reload();
        Directory.CreateDirectory(folder);
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        using var f = new MainForm { StartPosition = FormStartPosition.Manual, Location = new Point(0, 0), Size = new Size(1400, 900) };
        var disk = new UsbDisk { Number = 2, Name = "Samsung", SizeBytes = 64_000_000_000 };
        var other = new UsbDisk { Number = 3, Name = "SanDisk", SizeBytes = 32_000_000_000 };
        f.Show();
        f.loadingUi = true;
        f.diskBox.Items.Add(disk);
        f.diskBox.Items.Add(other);
        f.diskBox.SelectedIndex = 0;
        f.loadingUi = false;

        void Pump() { for (int i = 0; i < 6; i++) { Application.DoEvents(); Thread.Sleep(40); } }
        void Save(Control c, string name)
        {
            Pump();
            using var bmp = new Bitmap(c.Width, c.Height);
            c.DrawToBitmap(bmp, new Rectangle(0, 0, c.Width, c.Height));
            bmp.Save(Path.Combine(folder, name + ".png"), System.Drawing.Imaging.ImageFormat.Png);
        }

        PlanEntry win = null!;
        void Setup()
        {
            f.plan = DemoStick(disk);
            var fedora = f.plan.Add(DemoIso("Fedora-Workstation-Live-43-1.6.x86_64.iso", (long)(2.6 * GB), false));
            fedora.MenuName = "Fedora Workstation 43";
            f.plan.Entries.First(e => e.Id == "s").MenuName = "Strelec WinPE";
            f.plan.Move(fedora, -3);
            var winIso = DemoIso("Win11_26H2_EnglishInternational_x64.iso", (long)(6.6 * GB), true);
            winIso.EsdBytes = 5 * GB;
            winIso.Editions = new() { new(1, "Windows 11 Home"), new(2, "Windows 11 Home N"), new(3, "Windows 11 Education"), new(4, "Windows 11 Education N"),
                                      new(5, "Windows 11 Pro"), new(6, "Windows 11 Pro N"), new(7, "Windows 11 Pro for Workstations") };
            winIso.KeepEditions = new() { 1, 5 };
            win = f.plan.Add(winIso);
            win.MenuName = "Windows 11 26H2 (new)";
            win.Folder = "Windows";
            f.plan.Remove(win);   // added for the Windows tabs only
            f.newer = new() { new NewerIso("u", "Ubuntu 26.04", "26.04.1", "26.04.2", "ubuntu-26.04.2-desktop-amd64.iso", "https://example/x.iso", "https://example/") };
            f.driverStore = new DriverStore { WindowsUpdate = true, StorageVersion = DriverPacks.RstVersion };
            f.driverStore.Packs.Add(new StoredPack { Maker = "Dell", Model = "Latitude 5440", Os = "Windows 11", Bytes = 1800L << 20, IdKind = "SKU", Ids = { "0C0B" }, Folder = @"Dell\Latitude 5440" });
            f.driverStore.Packs.Add(new StoredPack { Maker = "HP", Model = "HP EliteBook 840 G8 Notebook PC", Os = "Windows 11", Bytes = 2100L << 20, IdKind = "BOARD", Ids = { "880D" }, Folder = @"HP\EliteBook 840 G8" });
            f.driverFree = (long)(7.5 * GB);
            f.driverChanges = new();
            f.toolsContents = new() { ("MBUSB-Drivers", (long)(3.9 * GB)), ("Portable Apps", 640 * MB), ("Scripts", 18 * MB), ("$WinPEDriver$", 12 * MB) };
            f.RefreshAll(f.plan.Entries.First(e => e.Id == "u"));
        }

        void Page(string key, string name)
        {
            f.ShowPage(key);
            Save(f, name);
        }

        void All(string mode)
        {
            Setup();
            Page("Stick", $"01-stick-{mode}");
            Page("ISOs", $"02-isos-{mode}");

            // The Windows tabs: a new Windows installer selected
            f.plan!.Entries.Add(win);
            f.RefreshAll(win);
            foreach (var (tab, n) in new[] { ("Setup", "03-windows-setup"), ("Drivers", "04-windows-drivers"), ("Editions", "05-windows-editions") })
            {
                f.detailsTab = tab;
                f.ShowDetails(force: true);
                Page("ISOs", $"{n}-{mode}");
            }
            f.plan.Remove(win);
            f.RefreshAll(f.plan.Entries.First(e => e.Id == "u"));

            Page("Boot Menu", $"06-boot-menu-{mode}");
            // Drivers, Check and Copy work on the stick as it is (nothing waiting to apply)
            var withChanges = f.plan;
            f.plan = DemoStick(disk);
            f.RefreshAll(f.plan.Entries.First(e => e.Id == "u"));
            f.searchBox.Text = "thinkpad t14";
            f.resultsList.Items.Clear();
            foreach (var (model, os, size) in new[] { ("ThinkPad T14 Gen 5", "Windows 11 24H2", "1.5 GB"), ("ThinkPad T14 Gen 4", "Windows 11 23H2", "1.4 GB"), ("ThinkPad T14s Gen 5", "Windows 11 24H2", "1.2 GB") })
                f.resultsList.Items.Add(new ListViewItem(new[] { model, "Lenovo", os, "Mar 2026", size }));
            f.searchStatus.Text = "3 models";
            Page("Drivers", $"07-drivers-{mode}");
            Page("Tools", $"08-tools-{mode}");
            f.lastCheck = f.plan.Opened!.Manifest.Entries.Select(e => new Applier.CheckLine(e.MenuName, e.WholeImage ? "Whole ISO, SHA-256 matches" : "All files match", true)).ToList();
            f.lastCheckTime = DateTime.Now.AddDays(-3);
            Page("Check", $"09-check-{mode}");
            Page("Copy & Test", $"10-copy-test-{mode}");
            f.plan = withChanges;
            f.RefreshAll(f.plan.Entries.First(e => e.Id == "u"));

            // A build in progress
            f.jobTitle = "Applying changes";
            f.steps.Clear();
            f.steps.Add(new Step("Renaming Strelec") { Done = true, Took = TimeSpan.FromSeconds(1) });
            f.steps.Add(new Step("Writing Fedora Workstation 43"));
            f.lastStatus = new ProgressInfo("Writing Fedora Workstation 43", "LiveOS\\squashfs.img", true, (long)(1.7 * GB), (long)(2.6 * GB), (long)(1.7 * GB), (long)(2.6 * GB));
            f.progressValue = 64;
            f.cancelSource = new CancellationTokenSource();
            f.changesBar.Running = true;
            f.changesBar.Progress.Value = 64;
            f.changesBar.SetRunText("Writing Fedora Workstation 43");
            f.rail.Badges["Activity"] = "64%";
            f.buildClock.Restart();
            Page("Activity", $"11-activity-{mode}");
            f.cancelSource = null;
            f.changesBar.Running = false;
            f.rail.Badges["Activity"] = "";

            // A new, empty stick
            var keep = f.plan;
            f.plan = StickPlan.NewStick(other);
            f.newer = new();
            f.RefreshAll();
            Page("ISOs", $"12-new-stick-{mode}");
            f.plan = keep;
            f.RefreshAll(f.plan.Entries.First(e => e.Id == "u"));
            Page("Settings", $"13-settings-{mode}");

            // The menu shrunk to icons
            f.rail.Narrow = true;
            Page("ISOs", $"14-icons-only-{mode}");
            f.rail.Narrow = false;
            Pump();

            // Typing the size before a drive is erased
            using var c = new ConfirmErase("Erase and build on", other, "Add Windows 11 26H2\nAdd Ubuntu 26.04") { StartPosition = FormStartPosition.Manual, Location = new Point(0, 0) };
            c.Show(f);
            Save(c, $"15-confirm-erase-{mode}");
            c.Close();
            using var d = new DownloadDialog(new()
            {
                new("Ubuntu Desktop", "26.04.1", "ubuntu-26.04.1-desktop-amd64.iso", "", ""), new("Linux Mint Cinnamon", "22.3", "linuxmint-22.3-cinnamon-64bit.iso", "", ""),
                new("Debian Installer", "13.2.0", "debian-13.2.0-amd64-netinst.iso", "", ""), new("Fedora Workstation", "43", "Fedora-Workstation-Live-43-1.6.x86_64.iso", "", ""),
                new("Memtest86+", "9.20", "mt86plus_9.20_x86_64.iso", "", ""),
            }) { StartPosition = FormStartPosition.Manual, Location = new Point(0, 0) };
            d.Show(f);
            Save(d, $"16-download-iso-{mode}");
            d.Close();
        }

        All("light");
        Theme.Force = true;
        Theme.Reload();
        All("dark");
        f.Close();
        return 0;
    }
}
