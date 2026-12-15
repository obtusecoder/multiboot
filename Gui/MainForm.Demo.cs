using MultiBootUSB.Core;

namespace MultiBootUSB.Gui;

/// <summary>
/// Screenshot mode (--ui-screenshot folder): the window with made-up sample data, saved as pictures.
/// Used by the build on GitHub to check the layout; no drive is read or written.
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
        };
        var m = new StickManifest
        {
            StickId = "demo", MenuTitle = "IT support stick", TimeoutSeconds = 10, LastCheckUtc = DateTime.UtcNow.AddDays(-3), LastCheckOk = true,
            Entries =
            {
                new StickEntry { Id = "w", MenuName = "Windows 11 26H2", IsoFileName = "Win11_26H2_EnglishInternational_x64.iso", IsWindows = true, PartitionGuid = "{w}",
                                 PartitionBytes = 7 * GB, ContentBytes = (long)(6.6 * GB), Folder = "Windows", SetupSummary = "local account, no hardware checks, UK",
                                 HashStatus = HashStatus.Verified, IsoSha256 = new string('a', 64) },
                new StickEntry { Id = "u", MenuName = "Ubuntu 26.04", IsoFileName = "ubuntu-26.04.1-desktop-amd64.iso", PartitionGuid = "{u}", PartitionBytes = 6 * GB,
                                 ContentBytes = (long)(5.9 * GB), Casper = casper, CasperSafe = casper with { Args = "nomodeset --- quiet splash" }, CasperLevel = 2,
                                 PersistPartitionGuid = "{p}", PersistBytes = 8 * GB, HashStatus = HashStatus.Verified, IsoSha256 = new string('b', 64) },
                new StickEntry { Id = "s", MenuName = "WinPE Strelec", IsoFileName = "WinPE11_10_8_Sergei_Strelec_x86_x64.iso", PartitionGuid = "{s}", PartitionBytes = 4 * GB,
                                 ContentBytes = (long)(3.8 * GB), Folder = "Tools", IsoSha256 = new string('c', 64) },
            },
        };
        var plan = StickPlan.FromStick(disk, new StickStore.OpenStick(m, parts[0], parts));
        return plan;
    }

    static IsoImage DemoIso(string name, long bytes, bool windows) => new()
    {
        Path = @"C:\Users\Tech\Downloads\" + name, ContentBytes = bytes, IsWindows = windows, Sha256 = new string('d', 64),
        ExpectedSha256 = windows ? null : new string('d', 64), ExpectedSource = "SHA256SUMS",
        Setup = windows ? new WindowsSetupOptions { Enabled = true, SkipHardwareChecks = true, UkRegion = true } : new(),
    };

    public static int Screenshots(string folder)
    {
        Demo = true;
        Theme.Force = false;   // light first, dark at the end
        Theme.Reload();
        Directory.CreateDirectory(folder);
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        using var f = new MainForm { StartPosition = FormStartPosition.Manual, Location = new Point(0, 0) };
        var disk = new UsbDisk { Number = 2, Name = "Samsung Type-C", SizeBytes = 64 * GB };
        f.Show();
        f.loadingUi = true;
        f.diskBox.Items.Add(disk);
        f.diskBox.SelectedIndex = 0;
        f.loadingUi = false;

        void Shot(string name)
        {
            for (int i = 0; i < 5; i++) { Application.DoEvents(); Thread.Sleep(50); }
            using var bmp = new Bitmap(f.Width, f.Height);
            f.DrawToBitmap(bmp, new Rectangle(0, 0, f.Width, f.Height));
            bmp.Save(Path.Combine(folder, name + ".png"), System.Drawing.Imaging.ImageFormat.Png);
        }

        // 1. An existing stick with a few changes, Ubuntu selected
        f.plan = DemoStick(disk);
        var fedora = f.plan.Add(DemoIso("Fedora-Workstation-Live-43-1.6.x86_64.iso", (long)(2.4 * GB), false));
        f.plan.ToolsBytes = 12 * GB;
        f.plan.Entries.First(e => e.Id == "s").MenuName = "Strelec WinPE";
        f.newer = new() { new NewerIso("u", "Ubuntu 26.04", "26.04.1", "26.04.2", "ubuntu-26.04.2-desktop-amd64.iso", "https://example/x.iso", "https://example/") };
        f.RefreshAll(f.plan.Entries.First(e => e.Id == "u"));
        f.Log("MultiBoot stick with 3 ISO(s).");
        Shot("1-existing-stick");

        // 2. A new Windows ISO selected
        var win = f.plan.Add(DemoIso("Win10_22H2_EnglishInternational_x64.iso", (long)(5.8 * GB), true));
        win.Folder = "Windows";
        f.RefreshAll(win);
        Shot("2-windows-selected");

        // 3. A new stick, nothing added yet
        f.plan = StickPlan.NewStick(disk);
        f.newer = new();
        f.RefreshAll();
        Shot("3-new-stick-empty");

        // 4. A new stick being built, details shown
        f.plan.Add(DemoIso("Win11_26H2_EnglishInternational_x64.iso", (long)(6.6 * GB), true));
        f.plan.Add(DemoIso("ubuntu-26.04.1-desktop-amd64.iso", (long)(5.9 * GB), false));
        f.RefreshAll();
        f.ShowLog(true);
        f.Log("Building...");
        f.progress.Value = 42;
        f.ShowStatus(new ProgressInfo("Copying 1 of 2: Win11_26H2_EnglishInternational_x64.iso", @"sources\install.swm", true, 3 * GB, 7 * GB, 3 * GB, 7 * GB));
        Shot("4-building");

        // 4b. The Driver packs window (light)
        {
            var ds = new DriverStore { WindowsUpdate = true, StorageVersion = DriverPacks.RstVersion };
            ds.Packs.Add(new StoredPack { Maker = "Dell", Model = "Latitude 5440", Os = "Windows 11", Bytes = 1800L << 20, IdKind = "SKU", Ids = { "0C0B" }, Folder = @"Dell\Latitude 5440" });
            ds.Packs.Add(new StoredPack { Maker = "HP", Model = "HP EliteBook 840 G8 Notebook PC", Os = "Windows 11", Bytes = 2100L << 20, IdKind = "BOARD", Ids = { "880D" }, Folder = @"HP\HP EliteBook 840 G8 Notebook PC" });
            using var d = new DriverPacksDialog(ds, 9L << 30, new List<StickEntry> { new() { Id = "w", MenuName = "Windows 11 24H2 LTSC", IsWindows = true } })
                { StartPosition = FormStartPosition.Manual, Location = new Point(0, 0) };
            d.Show(f);
            for (int i = 0; i < 5; i++) { Application.DoEvents(); Thread.Sleep(50); }
            using var bmp = new Bitmap(d.Width, d.Height);
            d.DrawToBitmap(bmp, new Rectangle(0, 0, d.Width, d.Height));
            bmp.Save(Path.Combine(folder, "4b-driver-packs.png"), System.Drawing.Imaging.ImageFormat.Png);
            d.Close();
        }

        // 5 and 6. The same in dark mode
        Theme.Force = true;
        Theme.Reload();
        Shot("5-dark-building");
        f.ShowLog(false);
        f.progressCard.Visible = false;
        f.plan = DemoStick(disk);
        f.RefreshAll(f.plan.Entries.First(e => e.Id == "u"));
        Shot("6-dark-existing-stick");

        // 7. A dialog in dark mode
        using (var d = new SetupDialog("Win11_26H2_EnglishInternational_x64.iso", new WindowsSetupOptions { Enabled = true, SkipHardwareChecks = true, UkRegion = true })
               { StartPosition = FormStartPosition.Manual, Location = new Point(0, 0) })
        {
            d.Show(f);
            for (int i = 0; i < 5; i++) { Application.DoEvents(); Thread.Sleep(50); }
            using var bmp = new Bitmap(d.Width, d.Height);
            d.DrawToBitmap(bmp, new Rectangle(0, 0, d.Width, d.Height));
            bmp.Save(Path.Combine(folder, "7-dark-setup-dialog.png"), System.Drawing.Imaging.ImageFormat.Png);
            d.Close();
        }
        f.Close();
        return 0;
    }
}
