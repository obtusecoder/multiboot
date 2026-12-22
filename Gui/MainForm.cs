using System.Diagnostics;
using Microsoft.Win32;
using MultiBootUSB.Core;
using MultiBootUSB.Updates;

namespace MultiBootUSB.Gui;

/// <summary>
/// The main window (1.0): a menu down the left (that can shrink to icons), one page at a time on the right, and the
/// changes bar along the bottom of every page. The pages are built in MainForm.Pages.cs.
/// </summary>
public partial class MainForm : Form
{
    // --- drives (the list behind the drive card; never shown itself)
    readonly ComboBox diskBox = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    readonly ToolTip tips = new();
    List<NewerIso> newer = new();
    int newerCheckFor = -1;   // disk number the newer-ISO check ran for

    // --- shell
    readonly NavRail rail = new();
    readonly Panel pageHost = new() { Dock = DockStyle.Fill };
    readonly ChangesBar changesBar = new() { Dock = DockStyle.Bottom };
    readonly Dictionary<string, Panel> pages = new();
    string currentPage = "Stick";


    WindowsSetupOptions? lastSetup;   // reused for the next Windows ISO added in this session
    CancellationTokenSource? cancelSource;
    bool closeWhenStopped;   // the window was closed during a build: close once it has stopped
    bool checkingStick;
    bool canStop;

    // --- progress
    readonly System.Windows.Forms.Timer statusTimer = new() { Interval = 1000 };
    readonly SpeedMeter speed = new();
    readonly Stopwatch buildClock = new();
    readonly Stopwatch activityClock = new();
    ProgressInfo? lastStatus;
    int progressValue;
    readonly TextBox logBox = new()
    {
        Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill,
        Font = new Font("Consolas", 9f),
    };
    Form? logWindow;

    // --- what's been happening, for the Activity page
    record Step(string Text) { public TimeSpan Took; public bool Done; public Stopwatch Clock = Stopwatch.StartNew(); }
    readonly List<Step> steps = new();
    string jobTitle = "", jobResult = "";

    // --- updates
    readonly System.Windows.Forms.Timer updateTimer = new() { Interval = 60_000 };

    // --- USB drives plugged in or out
    readonly System.Windows.Forms.Timer plugTimer = new() { Interval = 1500 };
    IntPtr deviceNotify;

    StickPlan? plan;
    // Counts jobs in progress (reading a drive, checking ISOs, building...). Several can
    // overlap, e.g. Refresh then opening the drive, so a single true/false isn't enough.
    int busyCount;
    bool busy => busyCount > 0;
    bool loadingUi;
    readonly AppSettings settings = AppSettings.Load();
    UpdateInfo? update;
    DateTime? lastCheckAt;
    bool lastCheckOk = true;
    DateTime lastGoodCheck = DateTime.MinValue;
    bool installing;

    /// <summary>Screenshot mode (--ui-screenshot): sample data, no drive is touched.</summary>
    public static bool Demo;

    public MainForm()
    {
        Text = "BootHop";
        Font = Theme.Body;
        MinimumSize = new Size(1000, 700);
        // A wide rectangle (about 16:10), made smaller to fit small screens
        var work = Screen.FromPoint(Cursor.Position).WorkingArea;
        Size = new Size(Math.Min(1400, (int)(work.Width * 0.95)), Math.Min(960, (int)(work.Height * 0.95)));
        StartPosition = FormStartPosition.CenterScreen;
        AllowDrop = true;
        KeyPreview = true;

        if (!Demo && settings.Theme is "Light" or "Dark")
        {
            Theme.Force = settings.Theme == "Dark";
            Theme.Reload();
        }

        // ---- the menu
        rail.Items.AddRange(new NavRail.Item[]
        {
            new("Stick", "Stick", "stick"), new("ISOs", "ISOs", "disc"), new("Boot Menu", "Boot Menu", "menu"), new("Drivers", "Drivers", "chip"),
            new("Tools", "Tools", "wrench"), new("Check", "Check", "shield"), new("Copy & Test", "Copy & Test", "copy"), new("Activity", "Activity", "pulse"),
        });
        rail.BottomItems.AddRange(new NavRail.Item[] { new("#cli", "Command Line", "terminal"), new("Settings", "Settings", "gear"), new("#help", "Help", "help") });
        rail.Narrow = settings.NarrowMenu;
        rail.ItemClicked += key =>
        {
            if (key == "#cli") OpenCommandLine();
            else if (key == "#help") ShowHelpMenu();
            else ShowPage(key);
        };
        rail.ToggleClicked += () => { rail.Narrow = !rail.Narrow; settings.NarrowMenu = rail.Narrow; settings.Save(); };
        rail.DriveClicked += ShowDriveMenu;
        rail.NoticeClicked += async () => await InstallUpdate();

        // ---- pages and the changes bar
        var right = new Panel { Dock = DockStyle.Fill, Padding = new Padding(22, 14, 22, 14) };
        right.Controls.Add(pageHost);
        right.Controls.Add(new Panel { Dock = DockStyle.Bottom, Height = 12 });   // gap above the bar
        right.Controls.Add(changesBar);
        Controls.Add(right);
        Controls.Add(rail);
        BuildPages();
        ShowPage(currentPage);

        changesBar.Review.Click += (_, _) => ShowReview();
        changesBar.Log.Click += (_, _) => ShowLog(logWindow?.Visible != true);
        changesBar.Apply.Click += (_, _) => Apply();
        changesBar.Stop.Click += (_, _) => CancelBuild();

        ApplyTheme();
        Theme.Changed += ApplyTheme;
        Disposed += (_, _) => Theme.Changed -= ApplyTheme;

        // ---- events
        statusTimer.Tick += (_, _) => RenderStatus();   // keeps the clocks moving during long steps
        diskBox.SelectedIndexChanged += (_, _) => { if (!loadingUi) OpenSelectedDisk(); };
        foreach (Control c in new Control[] { this, isoList, dropZone })
        {
            c.DragEnter += OnDragEnter;
            c.DragOver += OnDragOver;
            c.DragDrop += OnDragDrop;
        }
        plugTimer.Tick += (_, _) => DrivesChanged();

        FormClosing += (_, e) =>
        {
            if (closeWhenStopped || installing) return;
            if (cancelSource != null)
            {
                // A build is running: stop it cleanly first, then close
                e.Cancel = true;
                if (MessageBox.Show(this,
                        "A build is running. Stop it and close?\n\nISOs that have finished stay on the stick. " +
                        "The one in progress is stopped and its partition removed, then the window closes.",
                        "Stop and close?", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                    return;
                closeWhenStopped = true;
                if (!cancelSource.IsCancellationRequested) cancelSource.Cancel();
                changesBar.Stop.Enabled = false;
                changesBar.Stop.Text = "Stopping...";
                Log("Stopping the build, then closing...");
                return;
            }
            if (busy && MessageBox.Show(this,
                    "BootHop is still busy (reading a drive or checking an ISO). Close anyway?",
                    Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                e.Cancel = true;
        };
        FormClosed += (_, _) => SystemEvents.PowerModeChanged -= OnPowerModeChanged;

        Shown += (_, _) =>
        {
            if (Demo) return;
            LoadDisks();
            AfterStartup();
        };
        RefreshAll();
    }

    // ================================================================= navigation

    void ShowPage(string key)
    {
        // A new stick with nothing on it yet: its first page is the "drop ISOs here" one
        if (!pages.ContainsKey(key)) key = "ISOs";
        currentPage = key;
        rail.Active = key;
        foreach (var (k, p) in pages) p.Visible = k == key;
        pages[key].BringToFront();
        pages[key].PerformLayout();
        FitLists(pages[key]);
        RefreshPage(key);
    }

    void ShowDriveMenu(Point screen)
    {
        var menu = new ContextMenuStrip { Renderer = new Theme.Renderer(), ShowImageMargin = false, Font = Font };
        foreach (UsbDisk d in diskBox.Items)
        {
            var item = new ToolStripMenuItem($"{d.Name} ({ConfirmErase.SizeWord(d)} GB) · Disk {d.Number}") { Checked = diskBox.SelectedItem == d, Enabled = !busy };
            var disk = d;
            item.Click += (_, _) => diskBox.SelectedItem = disk;
            menu.Items.Add(item);
        }
        if (diskBox.Items.Count == 0) menu.Items.Add(new ToolStripMenuItem("No USB drives found") { Enabled = false });
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripMenuItem("Look Again", null, (_, _) => LoadDisks()) { Enabled = !busy, ShortcutKeyDisplayString = "F5" });
        menu.Closed += (_, _) => BeginInvoke(new Action(menu.Dispose));
        menu.Show(screen);
    }

    void ShowHelpMenu()
    {
        var menu = new ContextMenuStrip { Renderer = new Theme.Renderer(), ShowImageMargin = false, Font = Font };
        menu.Items.Add("Keyboard Shortcuts", null, (_, _) => ShowShortcuts());
        menu.Items.Add("Check for Updates Now", null, async (_, _) => await CheckForUpdates(manual: true));
        menu.Items.Add("What's New", null, (_, _) => ShowWhatsNew(Changelog.Load(), "What's new"));
        menu.Items.Add("Copy Diagnostics", null, (_, _) => CopyDiagnostics());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Releases Page", null, (_, _) => OpenUrl(UpdateService.ReleasesPage));
        menu.Closed += (_, _) => BeginInvoke(new Action(menu.Dispose));
        var p = rail.PointToScreen(new Point(rail.Width - LogicalToDeviceUnits(4), rail.Height - LogicalToDeviceUnits(40)));
        menu.Show(p, ToolStripDropDownDirection.AboveRight);
    }

    /// <summary>The list of changes with Undo links, popping up above the bar.</summary>
    void ShowReview()
    {
        var changesPanel = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, Padding = new Padding(10) };
        changesPanel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        changesPanel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        ShowChanges(changesPanel);
        var host = new ToolStripControlHost(changesPanel) { AutoSize = true, Margin = Padding.Empty, Padding = Padding.Empty };
        var drop = new ToolStripDropDown { Padding = Padding.Empty, Renderer = new Theme.Renderer() };
        drop.Items.Add(host);
        drop.Closed += (_, _) => BeginInvoke(new Action(drop.Dispose));
        var size = changesPanel.GetPreferredSize(Size.Empty);
        var at = changesBar.PointToScreen(new Point(changesBar.Review.Left, 0));
        drop.Show(new Point(Math.Max(0, at.X + changesBar.Review.Width - size.Width), at.Y - size.Height - 8));
    }

    /// <summary>Shows that something is happening when there's no amount to measure (reading a drive, checking an ISO).</summary>
    void ShowWorking(string what, string detail = "")
    {
        if (cancelSource != null) return;   // a job is showing its own progress
        changesBar.Progress.Style = ProgressBarStyle.Marquee;
        changesBar.Running = true;
        changesBar.Stop.Visible = false;
        changesBar.SetRunText(what);
        tips.SetToolTip(changesBar, detail);
    }

    void HideWorking()
    {
        if (cancelSource != null) return;
        changesBar.Progress.Style = ProgressBarStyle.Blocks;
        changesBar.Running = false;
        UpdateButtons();
    }

    // ================================================================= keyboard, drag and drop, plugging in

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        bool typing = ActiveControl is TextBoxBase or NumericUpDown or ComboBox || (ActiveControl as ContainerControl)?.ActiveControl is TextBoxBase;
        switch (keyData)
        {
            case Keys.Control | Keys.O: AddIsos(); return true;
            case Keys.F5: if (!busy) LoadDisks(); return true;
            case Keys.Control | Keys.Up when !typing: MoveSelected(-1); return true;
            case Keys.Control | Keys.Down when !typing: MoveSelected(+1); return true;
            case Keys.Delete when !typing && isoList.Focused: RemoveSelected(); return true;
            case Keys.F2 when Selected != null: FocusName(); return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    /// <summary>
    /// A partition on the stick that BootHop didn't make (a Linux one, not in the stick's records): almost always
    /// the one Ubuntu makes by itself in free space. Asks, in plain words, whether to remove it at the next Apply.
    /// </summary>
    bool AskRemoveForeign(UsbDisk disk, List<PartInfo> foreign)
    {
        long bytes = foreign.Sum(f => f.Size);
        string what = foreign.Count == 1 ? $"a {Format.Size(bytes)} partition" : $"{foreign.Count} partitions ({Format.Size(bytes)} in all)";
        var remove = new TaskDialogButton("Remove it when I apply changes");
        var keep = new TaskDialogButton("Keep it");
        var page = new TaskDialogPage
        {
            Caption = Text,
            Icon = TaskDialogIcon.Information,
            Heading = $"{disk.Name} has {what} that BootHop didn't make",
            Text = "It's almost certainly one Ubuntu made by itself: Ubuntu sticks written by older versions of this app (0.4.2 or earlier) " +
                   "let Ubuntu use the stick's free space to save its settings and logs.\n\n" +
                   "Removing it gives that space back for more ISOs. Nothing is removed now: it goes when you click Apply, " +
                   "and you can undo it from Review before then.\n\n" +
                   "Keep it if you made it yourself or it holds files you want.",
            Buttons = { remove, keep },
            DefaultButton = keep,
            Expander = new TaskDialogExpander
            {
                Text = "The Ubuntu ISOs on this stick are also updated so Ubuntu doesn't make it again. " +
                       string.Join(" ", foreign.Select(f => $"Partition: {Format.Size(f.Size)} at {Format.Size(f.Offset)} from the start of the stick.")),
                CollapsedButtonText = "More details",
            },
        };
        return TaskDialog.ShowDialog(this, page) == remove;
    }

    /// <summary>Colours that depend on light or dark mode; runs at start and when the mode changes.</summary>
    void ApplyTheme()
    {
        Theme.ApplyWindow(this);
        foreach (var bar in commandBars) bar.Restyle();
        logBox.BackColor = Theme.Surface;
        if (logWindow != null) Theme.ApplyWindow(logWindow);
        RefreshAll(Selected);
        Invalidate(true);
    }

    void ShowShortcuts() => MessageBox.Show(this,
        "Ctrl+O\tAdd images (.iso, .img, .bin, .vhd, .vhdx)\nDelete\tRemove the selected ISO (in the list)\nF2\tRename the selected ISO\n" +
        "Ctrl+Up / Ctrl+Down\tMove the selected ISO up or down\nF5\tLook for USB drives again\n\n" +
        "You can also drag image files onto the window to add them, and drag ISOs in the list to reorder them.",
        "Keyboard shortcuts", MessageBoxButtons.OK, MessageBoxIcon.Information);

    static string[] DroppedIsos(DragEventArgs e) =>
        e.Data?.GetData(DataFormats.FileDrop) is string[] files
            ? files.Where(f => DiskImage.IsSupportedFile(f) && File.Exists(f)).ToArray()
            : Array.Empty<string>();

    void OnDragEnter(object? sender, DragEventArgs e) => OnDragOver(sender, e);

    void OnDragOver(object? sender, DragEventArgs e)
    {
        if (busy || plan == null) { e.Effect = DragDropEffects.None; return; }
        if (IsoList.DraggedEntry(e) != null) e.Effect = DragDropEffects.Move;
        else e.Effect = DroppedIsos(e).Length > 0 ? DragDropEffects.Copy : DragDropEffects.None;
    }

    async void OnDragDrop(object? sender, DragEventArgs e)
    {
        if (busy || plan == null || IsoList.DraggedEntry(e) != null) return;
        var isos = DroppedIsos(e);
        if (isos.Length > 0)
        {
            if (currentPage != "ISOs") ShowPage("ISOs");
            await AddIsoPaths(isos);
        }
    }

    /// <summary>A card was dragged onto another: it takes that one's place (and joins its boot menu folder).</summary>
    void Reorder(PlanEntry moving, PlanEntry target)
    {
        if (plan == null || busy) return;
        moving.Folder = target.Folder;
        plan.Move(moving, plan.Entries.IndexOf(target) - plan.Entries.IndexOf(moving));
        RefreshAll(moving);
    }

    const int WM_DEVICECHANGE = 0x0219, DBT_DEVICEARRIVAL = 0x8000, DBT_DEVICEREMOVECOMPLETE = 0x8004, DBT_DEVTYP_DEVICEINTERFACE = 5;

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct DevBroadcastInterface
    {
        public int Size, DeviceType, Reserved;
        public Guid ClassGuid;
        public short Name;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
    static extern IntPtr RegisterDeviceNotification(IntPtr recipient, ref DevBroadcastInterface filter, int flags);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool UnregisterDeviceNotification(IntPtr handle);

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        // Told when a disk (not just a volume) comes or goes, so a blank stick is noticed too
        var filter = new DevBroadcastInterface
        {
            Size = System.Runtime.InteropServices.Marshal.SizeOf<DevBroadcastInterface>(),
            DeviceType = DBT_DEVTYP_DEVICEINTERFACE,
            ClassGuid = new Guid("53F56307-B6BF-11D0-94F2-00A0C91EFB8B"),   // GUID_DEVINTERFACE_DISK
        };
        try { deviceNotify = RegisterDeviceNotification(Handle, ref filter, 0); } catch { /* then F5 only */ }
    }

    protected override void OnHandleDestroyed(EventArgs e)
    {
        if (deviceNotify != IntPtr.Zero) try { UnregisterDeviceNotification(deviceNotify); } catch { }
        deviceNotify = IntPtr.Zero;
        base.OnHandleDestroyed(e);
    }

    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);
        if (m.Msg != WM_DEVICECHANGE || (int)m.WParam is not (DBT_DEVICEARRIVAL or DBT_DEVICEREMOVECOMPLETE) || m.LParam == IntPtr.Zero) return;
        // Only whole disks: drive letters coming and going (this app does that itself) are ignored
        if (System.Runtime.InteropServices.Marshal.ReadInt32(m.LParam, 4) != DBT_DEVTYP_DEVICEINTERFACE) return;
        plugTimer.Stop();
        plugTimer.Start();   // wait for Windows to settle (and for several events to arrive)
    }

    async void DrivesChanged()
    {
        plugTimer.Stop();
        if (Demo) return;
        if (busy) { plugTimer.Start(); return; }   // look again once the current job is done
        List<UsbDisk> disks;
        try { disks = await Task.Run(DiskService.ListUsbDisks); }
        catch { return; }
        var now = diskBox.Items.Cast<UsbDisk>().ToList();
        if (disks.Select(d => (d.Number, d.SizeBytes)).SequenceEqual(now.Select(d => (d.Number, d.SizeBytes)))) return;
        foreach (var d in disks.Where(d => now.All(n => n.Number != d.Number))) Log($"USB drive plugged in: {d}");
        foreach (var d in now.Where(n => disks.All(x => x.Number != n.Number))) Log($"USB drive removed: {d}");
        if (plan != null && plan.HasChanges && disks.Any(d => d.Number == plan.Disk.Number))
        {
            // Keep working on the chosen drive; just update the list around it
            loadingUi = true;
            diskBox.Items.Clear();
            foreach (var d in disks) diskBox.Items.Add(d);
            diskBox.SelectedItem = diskBox.Items.Cast<UsbDisk>().First(d => d.Number == plan.Disk.Number);
            loadingUi = false;
            RefreshPage(currentPage);
            return;
        }
        LoadDisks();
    }

    // ================================================================= changes and log

    void ShowChanges(TableLayoutPanel changesPanel)
    {
        changesPanel.SuspendLayout();
        foreach (Control c in changesPanel.Controls.Cast<Control>().ToList()) c.Dispose();
        changesPanel.Controls.Clear();
        changesPanel.RowStyles.Clear();
        var changes = plan?.Changes() ?? new();
        changesPanel.Controls.Add(new Label { Text = changes.Count == 0 ? "No changes yet." : "Changes to Apply", AutoSize = true, Font = Theme.Strong, Margin = new Padding(2, 2, 2, 8) }, 0, 0);
        int row = 1;
        foreach (var c in changes)
        {
            var text = new Label { Text = (c.Erases ? "⚠ " : "• ") + c.Text, AutoSize = true, MaximumSize = new Size(560, 0),
                                   ForeColor = c.Erases ? Theme.Danger : Theme.Text, Margin = new Padding(2, 3, 12, 3) };
            changesPanel.Controls.Add(text, 0, row);
            bool canUndo = !(plan!.Fresh && row == 1 && c.Erases);
            if (canUndo)
            {
                var undo = new LinkLabel { Text = "Undo", AutoSize = true, Margin = new Padding(2, 3, 2, 3), Enabled = !busy };
                undo.LinkClicked += (_, _) => { c.Undo(); RefreshAll(); ShowChanges(changesPanel); };
                changesPanel.Controls.Add(undo, 1, row);
            }
            row++;
        }
        Theme.Apply(changesPanel);
        changesPanel.BackColor = Theme.Surface;
        changesPanel.ResumeLayout();
    }

    /// <summary>The log in a window of its own beside the main one; closing it just hides it.</summary>
    void ShowLog(bool show)
    {
        if (logWindow == null)
        {
            logWindow = new Form
            {
                Text = "BootHop log", ShowInTaskbar = false, StartPosition = FormStartPosition.Manual,
                Size = new Size(760, 420), MinimumSize = new Size(420, 220), Icon = Icon, Font = Theme.Body,
            };
            logBox.Dock = DockStyle.Fill;
            logWindow.Padding = new Padding(8);
            logWindow.Controls.Add(logBox);
            logWindow.FormClosing += (_, e) =>
            {
                if (e.CloseReason != CloseReason.UserClosing) return;
                e.Cancel = true;
                ShowLog(false);
            };
            Theme.ApplyWindow(logWindow);
            logWindow.Owner = this;
        }
        if (show)
        {
            if (!logWindow.Visible)
            {
                // Beside the main window when there's room, otherwise over its lower right corner
                var work = Screen.FromControl(this).WorkingArea;
                int x = Right + 8 + logWindow.Width <= work.Right ? Right + 8 : Math.Max(work.Left, Right - logWindow.Width - 16);
                int y = Math.Min(Math.Max(work.Top, Bottom - logWindow.Height), work.Bottom - logWindow.Height);
                logWindow.Location = new Point(x, y);
                logWindow.Show();
            }
            logWindow.Activate();
            logBox.SelectionStart = logBox.TextLength;
            logBox.ScrollToCaret();
        }
        else logWindow.Hide();
    }

    void Log(string msg)
    {
        if (InvokeRequired) { Ui(() => Log(msg)); return; }
        if (IsDisposed) return;
        logBox.AppendText($"[{DateTime.Now:HH:mm:ss}] {msg}{Environment.NewLine}");
    }

    /// <summary>
    /// Runs something on the window's thread. If the window is closing or gone, it's skipped:
    /// a status update must never make the build itself fail.
    /// </summary>
    void Ui(Action a)
    {
        try
        {
            if (IsDisposed || Disposing || !IsHandleCreated) return;
            BeginInvoke(a);
        }
        catch (InvalidOperationException) { /* window closed in the meantime */ }
    }

    // ================================================================= drives

    async void LoadDisks()
    {
        SetBusy(true);
        try
        {
            var current = (diskBox.SelectedItem as UsbDisk)?.Number;
            var disks = await Task.Run(DiskService.ListUsbDisks);
            loadingUi = true;
            diskBox.Items.Clear();
            foreach (var d in disks) diskBox.Items.Add(d);
            loadingUi = false;
            if (disks.Count == 0)
            {
                plan = null;
                Log("No USB drives found. Plug one in (it's noticed by itself) or press F5.");
            }
            else
            {
                int i = disks.FindIndex(d => d.Number == current);
                diskBox.SelectedIndex = i >= 0 ? i : 0;   // opens the drive
            }
        }
        catch (Exception ex) { Log("Could not list drives: " + ex.Message); }
        finally
        {
            loadingUi = false;
            SetBusy(false);
            RefreshAll();
        }
    }

    /// <param name="expectStick">
    /// True straight after this app wrote to the drive: Windows can take a few seconds to show the new
    /// partitions, so reading is retried before deciding it isn't a BootHop stick.
    /// </param>
    async void OpenSelectedDisk(bool expectStick = false)
    {
        if (diskBox.SelectedItem is not UsbDisk disk) { plan = null; RefreshAll(); return; }
        if (plan != null && plan.HasChanges && plan.Disk.Number != disk.Number &&
            MessageBox.Show(this, "Discard the changes you haven't applied yet?", Text,
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
        {
            loadingUi = true;
            diskBox.SelectedItem = diskBox.Items.Cast<UsbDisk>().FirstOrDefault(d => d.Number == plan.Disk.Number);
            loadingUi = false;
            return;
        }

        if (plan?.Disk.Number != disk.Number) lastCheck = null;   // results of a check belong to that stick
        SetBusy(true);
        try
        {
            ShowWorking($"Reading {disk.Name}...", "Looking at its partitions and boot menu");
            var stick = await Task.Run(() => StickStore.TryOpen(disk.Number));
            for (int attempt = 1; stick == null && expectStick && attempt <= 6; attempt++)
            {
                Log("    Waiting for Windows to show the stick's partitions...");
                ShowWorking($"Reading {disk.Name}... (try {attempt} of 6)");
                await Task.Delay(2000);
                stick = await Task.Run(() => StickStore.TryOpen(disk.Number));
            }
            plan = stick != null ? StickPlan.FromStick(disk, stick) : StickPlan.NewStick(disk);
            if (plan.Fresh && currentPage == "Stick") ShowPage("ISOs");   // a blank drive: start with adding ISOs
            driverStore = null;   // read again when the Drivers page is opened
            toolsContents = null;
            Log(stick != null
                ? $"{disk}: BootHop stick with {stick.Manifest.Entries.Count} ISO(s)."
                : $"{disk}: not a BootHop stick yet.");
            if (stick != null)
            {
                newer = new();
                newerCheckFor = -1;
                _ = CheckNewer(disk, stick);
                if (RegistryStore.LoadResume(stick.Manifest.StickId) is { Count: > 0 } resume)
                    resumeOffer = resume;
            }
            HideWorking();
            var foreign = plan.ForeignPartitions;
            if (foreign.Count > 0)
            {
                long bytes = foreign.Sum(f => f.Size);
                Log($"    {foreign.Count} partition(s) on the stick weren't made by this app ({Format.Size(bytes)}): Ubuntu makes one by itself.");
                plan.RemoveForeign = AskRemoveForeign(disk, foreign);
            }
        }
        catch (Exception ex)
        {
            HideWorking();
            // Never fall back to "new stick" here: that would offer to erase a stick that's only unreadable for a moment
            Log($"Could not read {disk}: {ex.Message}");
            plan = null;
            MessageBox.Show(this, $"Couldn't read {disk}:\n\n{ex.Message}\n\nPick the drive again from the drive card to retry. Nothing was changed.",
                Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally
        {
            SetBusy(false);
            RefreshAll();
        }
        if (resumeOffer is { } items && plan is { Opened: not null } rp)
        {
            resumeOffer = null;
            string names = string.Join("\n", items.OrderBy(i => i.Position).Select(i => "  " + i.MenuName));
            if (MessageBox.Show(this,
                    $"The last build of this stick didn't finish. Not written yet:\n\n{names}\n\n" +
                    "Continue it? They're checked again with the same choices (editions, setup, saved files, folder); then click Apply.",
                    "Continue the last build?", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                await ResumeBuild(items);
            RegistryStore.ClearResume(rp.Opened.Manifest.StickId);
        }
    }

    List<ResumeItem>? resumeOffer;

    async Task ResumeBuild(List<ResumeItem> items)
    {
        if (plan == null) return;
        SetBusy(true);
        try
        {
            foreach (var item in items.OrderBy(i => i.Position))
            {
                if (!File.Exists(item.IsoPath)) { Log($"{item.MenuName}: {item.IsoPath} isn't there any more; skipped."); continue; }
                var iso = await LoadIso(item.IsoPath);
                if (iso == null) continue;
                if (item.ExpectedSha256 != null) { iso.ExpectedSha256 = item.ExpectedSha256; iso.ExpectedSource = item.ExpectedSource; }
                if (iso.Editions.Count > 0 && item.KeepEditions.Count > 0) iso.KeepEditions = item.KeepEditions.Where(k => iso.Editions.Any(x => x.Index == k)).ToHashSet();
                if (iso.IsWindows) iso.Setup = item.Setup.Clone();
                PlanEntry e;
                if (item.ReplacesId != null && plan.Entries.FirstOrDefault(x => x.Id == item.ReplacesId && x.Existing != null) is PlanEntry old)
                {
                    plan.Replace(old, iso);
                    e = old;
                }
                else
                {
                    e = plan.Add(iso);
                    plan.Move(e, Math.Clamp(item.Position, 0, plan.Entries.Count - 1) - plan.Entries.IndexOf(e));
                }
                e.MenuName = item.MenuName;
                e.Folder = item.Folder;
                if (e.CanPersist) e.PersistBytes = item.PersistBytes;
                RefreshAll(e);
            }
            Log("Ready to continue: click Apply.");
        }
        finally { SetBusy(false); RefreshAll(); }
    }

    async Task CheckNewer(UsbDisk disk, StickStore.OpenStick stick)
    {
        var found = new List<NewerIso>();
        foreach (var e in stick.Manifest.Entries)
            try { if (await OnlineService.FindNewer(e.Id, e.MenuName, e.IsoFileName) is { } n) found.Add(n); }
            catch { /* offline or the site changed: no result */ }
        if (IsDisposed || plan?.Disk.Number != disk.Number) return;
        newer = found;
        newerCheckFor = disk.Number;
        foreach (var n in found) Log($"Newer version out: {n.MenuName} {n.NewVersion} (the stick has {n.CurrentVersion}). Use Newer to download it.");
        UpdateButtons();
        RefreshPage(currentPage);
    }

    void StartFresh()
    {
        if (plan == null) return;
        if (MessageBox.Show(this,
                "Start a new stick on this drive?\n\nNothing is erased until you click Build, " +
                "but then EVERYTHING on the drive, including the ISOs on it now, is erased.",
                Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            return;
        plan = StickPlan.NewStick(plan.Disk);
        RefreshAll();
        ShowPage("ISOs");
    }

    // ================================================================= entries

    PlanEntry? Selected => plan != null && isoList.Selected is PlanEntry e && plan.Entries.Contains(e) ? e : null;

    void Select(PlanEntry e)
    {
        isoList.Selected = e;
        ShowDetails();
        UpdateButtons();
    }

    async void AddIsos()
    {
        if (plan == null || busy) return;
        var picked = PickIsos(multi: true);
        if (picked == null) return;
        if (currentPage != "ISOs") ShowPage("ISOs");
        await AddIsoPaths(picked);
    }

    async Task AddIsoPaths(string[] picked)
    {
        if (plan == null) return;
        SetBusy(true);
        var problems = new List<string>();
        try
        {
            var todo = new List<string>();
            foreach (var path in picked.Distinct(StringComparer.OrdinalIgnoreCase))
                if (plan.Entries.Any(e => e.NewIso?.Path.Equals(path, StringComparison.OrdinalIgnoreCase) == true))
                    Log($"{Path.GetFileName(path)} is already in the list.");
                else todo.Add(path);
            if (todo.Count == 0) return;

            // Several ISOs are checked at the same time (up to 3: reading the whole file for its SHA-256 is
            // the slow part, and fast disks can read more than one at once); they're added in the order chosen
            int finished = 0;
            void Working() => ShowWorking(todo.Count == 1 ? $"Checking {Path.GetFileName(todo[0])}..." : $"Checking {todo.Count} ISOs ({finished} done)...",
                "Reading each ISO to work out its SHA-256 and looking inside it (large ISOs take a minute)");
            Working();
            using var gate = new SemaphoreSlim(3);
            var jobs = todo.Select(async path =>
            {
                await gate.WaitAsync();
                try { return await LoadIso(path, todo.Count > 1 ? problems : null, showWorking: false); }
                finally { gate.Release(); finished++; Working(); }
            }).ToList();
            foreach (var job in jobs)
            {
                var iso = await job;
                if (iso != null) { var e = plan.Add(iso); RefreshAll(e); }
            }
        }
        finally { HideWorking(); SetBusy(false); RefreshAll(); }
        if (problems.Count > 0)
            MessageBox.Show(this, $"{problems.Count} of the ISOs can't be used:\n\n" + string.Join("\n\n", problems), Text,
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
        OfferToolsShrink();
    }

    void ChoosePersist()
    {
        if (plan == null || busy || Selected is not PlanEntry e) return;
        if (!e.CanPersist)
        {
            MessageBox.Show(this, e.NewIso == null && e.Existing is { CasperChecked: not true }
                    ? "This ISO was written by an older version, so its Ubuntu start-up settings haven't been read yet.\n\n" +
                      "Click Update Boot Menu on the Stick page (or apply any change) first; then saved files can be turned on if it's an Ubuntu-type ISO."
                    : "Saved files only work with Ubuntu-type ISOs (Ubuntu, its flavours, Linux Mint) whose start-up could be read.",
                Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        using var dlg = new PersistDialog(plan, e);
        if (dlg.ShowDialog(this) == DialogResult.OK)
            Log(e.PersistBytes > 0
                ? $"{e.MenuName}: keeps files ({Format.Size(Core.Layout.RoundUp(e.PersistBytes))})" + (e.MakesPersist ? " - made when you apply." : ".")
                : $"{e.MenuName}: saved files off.");
        RefreshAll(e);
    }

    // The ISOs don't fit but a smaller tools partition would make room: point to it
    void OfferToolsShrink()
    {
        if (plan == null || plan.ToolsBytes == 0) return;
        var sp = plan.PlanSpace();
        if (sp.Errors.Count == 0 || sp.Errors.Any(e => e.Contains("tools partition", StringComparison.OrdinalIgnoreCase))) return;
        long keep = plan.ToolsBytes;
        plan.ToolsBytes = 0;
        bool wouldFit = plan.PlanSpace().Errors.Count == 0;
        plan.ToolsBytes = keep;
        if (!wouldFit) return;
        if (MessageBox.Show(this,
                $"{sp.Errors[0]}\n\nA smaller tools partition would make room. Choose a new size now?" +
                (plan.ExistingTools != null && plan.ToolsUsedBytes > 0 ? "\n\nThe files on it are kept: they're moved via this PC and checked." : ""),
                "Not enough room", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
        {
            toolsReason = "The ISOs don't all fit. Make the tools partition smaller until the warning goes away.";
            ShowPage("Tools");
        }
    }

    async void ReplaceSelected()
    {
        if (plan == null || Selected is not PlanEntry e) return;
        if (e.IsReplace)
        {
            plan.CancelReplace(e);   // the button reads "Undo Replace"
            RefreshAll(e);
            return;
        }
        var picked = PickIsos(multi: false);
        if (picked == null) return;
        SetBusy(true);
        try
        {
            var iso = await LoadIso(picked[0]);
            if (iso != null)
            {
                if (e.IsNew) { e.NewIso = iso; e.MenuName = iso.DefaultMenuName; }
                else plan.Replace(e, iso);
            }
        }
        finally { SetBusy(false); RefreshAll(e); }
        OfferToolsShrink();
    }

    void RemoveSelected()
    {
        if (busy || plan == null || Selected is not PlanEntry e) return;
        var order = IsoList.MenuOrder(plan);
        int i = order.IndexOf(e);
        plan.Remove(e);
        var next = IsoList.MenuOrder(plan);
        RefreshAll(next.Count > 0 ? next[Math.Clamp(i, 0, next.Count - 1)] : null);
    }

    void MoveSelected(int delta)
    {
        if (plan == null || busy || Selected is not PlanEntry e) return;
        // Up and down go by the list as shown (a folder's ISOs together), staying in the same folder
        var order = IsoList.MenuOrder(plan);
        int i = order.IndexOf(e) + delta;
        if (i < 0 || i >= order.Count) return;
        var other = order[i];
        if (!GrubConfig.CleanName(other.Folder).Equals(GrubConfig.CleanName(e.Folder), StringComparison.OrdinalIgnoreCase))
        {
            // Moving past the edge of a folder: just leave the folder (or join the next one)
            e.Folder = other.Folder;
        }
        plan.Move(e, plan.Entries.IndexOf(other) - plan.Entries.IndexOf(e));
        RefreshAll(e);
    }

    void SetHash()
    {
        if (Selected?.NewIso is not IsoImage iso) return;
        string msg = $"Paste the SHA-256 published for {iso.FileName}.\n\n" +
                     $"This file's SHA-256 is:\n{iso.Sha256}\n\nLeave empty to remove the expected hash.";
        string? input = TextPrompt.Show(this, "Expected SHA-256", msg, iso.ExpectedSha256 ?? "");
        if (input == null) return;
        if (input.Trim().Length == 0)
        {
            iso.ExpectedSha256 = null;
            iso.ExpectedSource = "";
        }
        else
        {
            string? h = HashService.Normalise(input);
            if (h == null)
            {
                MessageBox.Show(this, "That doesn't look like a SHA-256 (64 letters and numbers, 0-9 and a-f).", Text,
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            iso.ExpectedSha256 = h;
            iso.ExpectedSource = "the hash you entered";
        }
        Log($"{iso.FileName}: SHA-256 {Format.Hash(iso.HashStatus).ToLowerInvariant()}");
        RefreshAll(Selected);
    }

    string[]? PickIsos(bool multi)
    {
        using var dlg = new OpenFileDialog
        {
            Filter = "Images (*.iso, *.img, *.bin, *.vhd, *.vhdx)|*.iso;*.img;*.bin;*.vhd;*.vhdx|ISO images (*.iso)|*.iso|Disk images (*.img, *.bin, *.vhd, *.vhdx)|*.img;*.bin;*.vhd;*.vhdx",
            Multiselect = multi, Title = "Choose images",
        };
        return dlg.ShowDialog(this) == DialogResult.OK ? dlg.FileNames : null;
    }

    /// <summary>
    /// Checks one ISO. A problem is shown in a message, or added to `problems` when several are checked at once.
    /// </summary>
    async Task<IsoImage?> LoadIso(string path, List<string>? problems = null, bool showWorking = true)
    {
        if (plan == null) return null;
        if (plan.Entries.Any(e => e.NewIso?.Path.Equals(path, StringComparison.OrdinalIgnoreCase) == true))
        {
            Log($"{Path.GetFileName(path)} is already in the list.");
            return null;
        }
        Log($"Checking {Path.GetFileName(path)}...");
        if (showWorking) ShowWorking($"Checking {Path.GetFileName(path)}...", "Reading the whole ISO to work out its SHA-256 and looking inside it (large ISOs take a minute)");
        try
        {
            int disk = plan.Disk.Number;
            var iso = await Task.Run(() =>
            {
                if (DiskService.DiskOf(path, DiskService.DiskNumbersByLetter()) == disk)
                    throw new InvalidOperationException("it's stored on the USB drive being written to. Copy it to this PC first.");
                return IsoService.Analyse(path, Log);
            });
            if (iso.ExpectedSha256 == null && OnlineService.Identify(iso.FileName) != null)
            {
                Log("    Looking up the published SHA-256 on the official download site...");
                if (await OnlineService.LookupChecksum(iso.FileName) is { } found)
                {
                    iso.ExpectedSha256 = found.Hash;
                    iso.ExpectedSource = found.Source;
                }
            }
            Log($"    {iso.TypeText}, {Format.Size(iso.ContentBytes)}" + (iso.NeedsWimSplit ? " (install.wim will be split for FAT32)" : "")
                + (iso.NeedsEsdConvert ? " (install.esd will be converted to .wim and split for FAT32; this adds 10-30 minutes to the build)" : ""));
            switch (iso.HashStatus)
            {
                case HashStatus.Verified: Log($"    SHA-256 matches {iso.ExpectedSource}."); break;
                case HashStatus.Mismatch:
                    Log($"    SHA-256 DOES NOT MATCH {iso.ExpectedSource}. The file may be damaged or not the real one.");
                    break;
                default: Log("    SHA-256 not checked: no checksum file found. Use Set SHA-256 (ISO tab) to paste the published hash."); break;
            }
            if (iso.IsWindows && lastSetup != null)
            {
                iso.Setup = lastSetup.Clone();
                if (iso.Setup.Summary.Length > 0) Log($"    Using the same Windows setup choices as before ({iso.Setup.Summary}); change them in its Setup tab.");
            }
            if (iso.NeedsEsdConvert && iso.Editions.Count > 0)
                Log($"    Windows editions kept: {string.Join(", ", iso.KeptEditions.Select(k => k.Name))} " +
                    $"({iso.KeepEditions.Count} of {iso.Editions.Count}; change them in its Editions tab)");
            return iso;
        }
        catch (Exception ex)
        {
            Log($"    Can't use {Path.GetFileName(path)}: " + ex.Message);
            if (problems != null) problems.Add($"{Path.GetFileName(path)}: {ex.Message}");
            else MessageBox.Show(this, $"Can't use {Path.GetFileName(path)}:\n\n{ex.Message}", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return null;
        }
        finally { if (showWorking) HideWorking(); }
    }

    void ChooseFolder()
    {
        if (plan == null || busy || Selected is not PlanEntry e) return;
        var existing = plan.Entries.Select(x => GrubConfig.CleanName(x.Folder)).Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        string? name = TextPrompt.Show(this, "New Folder",
            $"Folder for \"{e.MenuName}\" in the boot menu. Leave empty to keep it at the top level." +
            (existing.Count > 0 ? $"\n\nFolders so far: {string.Join(", ", existing)}" : ""), e.Folder);
        if (name == null) return;
        name = GrubConfig.CleanName(name);
        // Same spelling as an existing folder, so they don't end up as two
        e.Folder = existing.FirstOrDefault(x => x.Equals(name, StringComparison.OrdinalIgnoreCase)) ?? (name.Length > 40 ? name[..40] : name);
        Log(e.Folder.Length > 0 ? $"{e.MenuName}: in folder \"{e.Folder}\"." : $"{e.MenuName}: top level of the menu.");
        RefreshAll(e);
    }

    void RenameFolder(string folder)
    {
        if (plan == null || busy || folder.Length == 0) return;
        string? name = TextPrompt.Show(this, "Rename Folder", "New name for this boot menu folder:", folder);
        if (name == null) return;
        name = GrubConfig.CleanName(name);
        if (name.Length == 0) return;
        if (name.Length > 40) name = name[..40];
        foreach (var e in plan.Entries.Where(x => GrubConfig.CleanName(x.Folder).Equals(folder, StringComparison.OrdinalIgnoreCase))) e.Folder = name;
        RefreshAll(Selected);
    }

    void RenameEntry(PlanEntry e)
    {
        if (plan == null || busy) return;
        string? name = TextPrompt.Show(this, "Rename", "Name in the boot menu:", e.MenuName);
        if (name == null) return;
        name = GrubConfig.CleanName(name);
        if (name.Length == 0) return;
        e.MenuName = name;
        RefreshAll(e);
    }

    // ================================================================= apply

    async void Apply()
    {
        if (plan == null) return;
        var problems = await Task.Run(() => plan.Validate(full: true));
        if (problems.Count > 0)
        {
            MessageBox.Show(this, string.Join("\n\n", problems), Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        var lines = new List<string>();
        foreach (var r in plan.Removed) lines.Add($"  Remove: {r.MenuName}");
        foreach (var e in plan.Entries.Where(e => e.IsReplace)) lines.Add($"  Replace: {e.Existing!.MenuName} with {e.NewIso!.FileName}");
        foreach (var e in plan.Entries.Where(e => e.IsNew)) lines.Add($"  Add: {e.NewIso!.FileName}");
        if (plan.RemoveForeign && plan.ForeignPartitions.Count > 0)
            lines.Add($"  Remove the partition(s) Ubuntu made by itself ({Format.Size(plan.ForeignPartitions.Sum(f => f.Size))})");
        foreach (var e in plan.Entries.Where(x => x.PersistChanged))
            lines.Add(e.MakesPersist
                ? $"  {GrubConfig.CleanName(e.MenuName)}: saved files, {Format.Size(Core.Layout.RoundUp(e.PersistBytes))}" + (e.DropsPersist ? " (new and empty: the files saved now are deleted)" : "")
                : $"  {GrubConfig.CleanName(e.MenuName)}: saved files turned off (the files saved now are deleted)");
        if (plan.ToolsChanged)
            lines.Add(plan.ToolsBytes == 0
                ? $"  Remove the tools partition and its files ({Format.Size(plan.ToolsUsedBytes)})"
                : plan.ExistingTools != null
                    ? $"  Resize the tools partition to {Format.Size(Core.Layout.RoundUp(plan.ToolsBytes))} (its files are moved via this PC)"
                    : $"  Tools partition: {Format.Size(Core.Layout.RoundUp(plan.ToolsBytes))}, exFAT");
        var notChecked = plan.Entries.Where(e => e.NewIso?.HashStatus == HashStatus.NotChecked).Select(e => e.NewIso!.FileName).ToList();

        if (plan.Fresh)
        {
            // Erases the whole drive: the size has to be typed
            string details = string.Join("\n", lines.Select(l => l.Trim())) +
                             (notChecked.Count > 0 ? "\n\nSHA-256 not checked (no expected hash): " + string.Join(", ", notChecked) : "");
            if (!ConfirmErase.Ask(this, "Erase and build on", plan.Disk, details)) return;
        }
        else
        {
            lines.Insert(0, $"Changes to the stick on {plan.Disk}:\n");
            lines.Add("\nBoot menu:");
            for (int i = 0; i < plan.Entries.Count; i++)
                lines.Add($"  {i + 1}. {GrubConfig.CleanName(plan.Entries[i].MenuName)}{(plan.Entries[i].Id == plan.EffectiveDefault ? "  (default)" : "")}");
            lines.Add(plan.TimeoutSeconds is int t ? $"  Starts the default after {t} seconds" : "  Waits for a choice");
            if (notChecked.Count > 0)
                lines.Add("\nSHA-256 not checked (no expected hash):\n  " + string.Join("\n  ", notChecked));
            lines.Add("\nContinue?");
            if (MessageBox.Show(this, string.Join("\n", lines), "Apply changes?", MessageBoxButtons.YesNo, MessageBoxIcon.Question,
                    MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                return;
        }

        var applier = Hooked(new Applier());
        // Asked once, when the first ISO has been written: read back now, or leave it to Check
        applier.AskCheckNow = context => (bool)Invoke(() => CheckDialog.Ask(this, context));
        var thePlan = plan;
        bool finished = false, wasCancelled = false;
        StartJob(plan.Fresh ? "Building the stick" : "Applying changes", "Stop", stoppable: true, confirmStop: true);
        try
        {
            await Task.Run(() => applier.Apply(thePlan, cancelSource!.Token));
            finished = true;
            EndJob("Finished");
            MessageBox.Show(this, "The USB drive is ready.\n\nEject it safely before removing it.", Text,
                MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (OperationCanceledException) when (closeWhenStopped)
        {
            wasCancelled = true;
            EndJob("Cancelled");
        }
        catch (OperationCanceledException)
        {
            wasCancelled = true;
            EndJob("Cancelled");
            string where = applier.LogFilePath != null ? $"\n\nThe log is saved here:\n{applier.LogFilePath}" : "";
            MessageBox.Show(this, "The build was cancelled.\n\nISOs that had finished are on the stick and in its menu. " +
                "The one in progress was removed, so its space is free again." + where,
                Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            EndJob($"Stopped: {lastStatus?.Activity}");
            ShowLog(true);
            string where = applier.LogFilePath != null
                ? $"\n\nThe log, with exactly what failed, is saved here:\n{applier.LogFilePath}"
                : "";
            var answer = MessageBox.Show(this, "That didn't finish:\n\n" + ex.Message +
                "\n\nThe stick's menu only lists ISOs that were written and checked in full." + where +
                (applier.LogFilePath != null ? "\n\nOpen the log now?" : ""),
                Text, applier.LogFilePath != null ? MessageBoxButtons.YesNo : MessageBoxButtons.OK, MessageBoxIcon.Error);
            if (answer == DialogResult.Yes && applier.LogFilePath != null)
                try { Process.Start(new ProcessStartInfo { FileName = applier.LogFilePath, UseShellExecute = true }); } catch { /* no text viewer */ }
        }
        finally
        {
            if (applier.StickId is string sid)
            {
                if (finished) RegistryStore.ClearResume(sid);
                else
                {
                    // Remember what's left, so opening the stick again offers to carry on
                    try
                    {
                        var now = await Task.Run(() => StickStore.TryOpen(thePlan.Disk.Number));
                        RegistryStore.SaveResume(sid, RegistryStore.Pending(thePlan, now?.Manifest));
                    }
                    catch { /* nothing to resume then */ }
                }
            }
            FinishJob();
            if (!closeWhenStopped) OpenSelectedDisk(expectStick: finished || !thePlan.Fresh);   // show what's on the stick now
        }
        _ = wasCancelled;
    }

    // ================================================================= jobs (build, check, copy, test...): progress on the bar and the Activity page

    Applier Hooked(Applier a)
    {
        a.Log += Log;
        a.Progress += p => Ui(() => SetProgress(p));
        a.Status += info => Ui(() => ShowStatus(info));
        return a;
    }

    void SetProgress(int p)
    {
        p = Math.Clamp(p, 0, 100);
        if (p == progressValue && changesBar.Progress.Value == p) return;
        progressValue = p;
        changesBar.Progress.Value = progressValue;
        rail.Badges["Activity"] = cancelSource != null || checkingStick ? $"{progressValue}%" : "";
        rail.Invalidate();
        if (currentPage == "Activity") RefreshPage("Activity");
    }

    void StartJob(string title, string stopText, bool stoppable, bool confirmStop = false)
    {
        cancelSource = new CancellationTokenSource();
        checkingStick = !confirmStop;   // jobs other than a build stop without asking
        canStop = stoppable;
        jobTitle = title;
        jobResult = "";
        steps.Clear();
        lastStatus = null;
        speed.Reset();
        buildClock.Restart();
        activityClock.Restart();
        statusTimer.Start();
        changesBar.Progress.Style = ProgressBarStyle.Blocks;
        changesBar.Running = true;
        changesBar.Stop.Text = stopText;
        changesBar.Stop.Enabled = true;
        changesBar.Stop.Visible = stoppable;
        changesBar.SetRunText(title + "...");
        SetProgress(0);
        SetBusy(true);
        ShowPage("Activity");
    }

    void EndJob(string result)
    {
        jobResult = result;
        if (steps.LastOrDefault() is Step last && !last.Done) { last.Done = true; last.Took = last.Clock.Elapsed; }
    }

    void FinishJob()
    {
        statusTimer.Stop();
        buildClock.Stop();
        checkingStick = false;
        cancelSource?.Dispose();
        cancelSource = null;
        if (jobResult.Length == 0) jobResult = "Finished";
        changesBar.Running = false;
        changesBar.Stop.Text = "Stop";
        rail.Badges["Activity"] = "";
        rail.Invalidate();
        SetBusy(false);
        RefreshPage(currentPage);
        if (closeWhenStopped) BeginInvoke(new Action(Close));
    }

    /// <summary>Runs a long job with progress and a Stop button (no confirmation needed to stop).</summary>
    async Task<bool> RunJob(string title, string stopText, Func<CancellationToken, Task> job, bool stoppable = true)
    {
        StartJob(title, stopText, stoppable);
        var token = cancelSource!.Token;
        try
        {
            await job(token);
            EndJob("Finished");
            return true;
        }
        catch (OperationCanceledException)
        {
            Log("Stopped.");
            EndJob("Stopped");
            return false;
        }
        catch (Exception ex)
        {
            EndJob("Failed: " + ex.Message);
            throw;
        }
        finally { FinishJob(); }
    }

    /// <summary>A new status from the job: the bar's text, the step list and the clocks.</summary>
    void ShowStatus(ProgressInfo info)
    {
        if (lastStatus == null || lastStatus.Activity != info.Activity)
        {
            speed.Reset();             // speeds of different steps (writing vs reading back) don't mix
            activityClock.Restart();
            if (steps.LastOrDefault() is Step last && !last.Done) { last.Done = true; last.Took = last.Clock.Elapsed; }
            steps.Add(new Step(info.Activity));
        }
        if (info.Measured) speed.Add(info.WorkDone);
        lastStatus = info;
        RenderStatus();
    }

    void RenderStatus()
    {
        if (lastStatus is not ProgressInfo s) return;
        changesBar.SetRunText(s.Activity);
        if (currentPage == "Activity") RefreshPage("Activity");
    }

    /// <summary>Speed and time left, when the step can be measured.</summary>
    (string Speed, string Left) Rates()
    {
        if (lastStatus is not { Measured: true } s) return ("—", "—");
        double bps = speed.BytesPerSecond;
        if (bps <= 0) return ("—", "—");
        return (SpeedMeter.Speed(bps), bps > 512 * 1024 ? SpeedMeter.Remaining(TimeSpan.FromSeconds((s.WorkTotal - s.WorkDone) / bps)) : "—");
    }

    void CancelBuild()
    {
        if (cancelSource == null || cancelSource.IsCancellationRequested || !canStop) return;
        if (!checkingStick && MessageBox.Show(this,
                "Stop the build?\n\nISOs that have finished stay on the stick and in its menu. The one in progress is " +
                "stopped and its partition removed.",
                "Stop the build?", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            return;
        cancelSource.Cancel();
        changesBar.Stop.Enabled = false;
        changesBar.Stop.Text = "Stopping...";
        Log("Stopping at the next safe point...");
    }

    // ================================================================= other jobs

    async void SaveReport()
    {
        if (plan is not { Fresh: false, Opened: not null } p) return;
        string html = StickReport.Html(p.Disk, p.Opened);
        string? path = await Task.Run(() => LogFiles.Save($"BootHop_Report_{DateTime.Now:yyyy-MM-dd_HH-mm-ss}.html", html));
        if (path == null) { Log("The report couldn't be saved."); return; }
        Log($"Report saved: {path}");
        try { Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true }); } catch { /* no browser */ }
    }

    async void CopyDiagnostics()
    {
        var disk = plan?.Disk;
        var stick = plan?.Opened;
        string text = await Task.Run(() => StickReport.Diagnostics(disk, stick, LogFiles.Latest()));
        try
        {
            Clipboard.SetText(text);
            Log("Diagnostics copied: paste them where you need them (they include the last log).");
            MessageBox.Show(this, "Diagnostics copied to the clipboard (they include the last log).", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex) { Log("Couldn't copy to the clipboard: " + ex.Message); }
    }

    async void TestCapacity(UsbDisk disk)
    {
        if (busy) return;
        if (plan != null && plan.HasChanges && plan.Disk.Number == disk.Number) { MessageBox.Show(this, "Apply or undo the changes for this drive first.", Text); return; }
        if (!ConfirmErase.Ask(this, "Test", disk,
                "The whole drive is written and read back to check it really holds its size (fake drives don't) and every part works. " +
                "It can take an hour or more on a large or slow drive. Afterwards the drive is empty."))
            return;
        var test = new CapacityTest();
        test.Log += Log;
        test.Progress += (phase, done, total) => Ui(() =>
        {
            SetProgress((int)Math.Clamp((phase == "Writing" ? 0 : 50) + 50.0 * done / Math.Max(1, total), 0, 100));
            ShowStatus(new ProgressInfo($"{phase} the test data", $"{Format.Size(done)} of {Format.Size(total)}", true, done, total, done, total));
        });
        CapacityTest.Result? result = null;
        bool ran = await RunJob($"Testing {disk.Name}", "Stop Test", token => Task.Run(() => result = test.Run(disk, token), token));
        if (result != null)
            MessageBox.Show(this, result.Summary, "Test Drive", MessageBoxButtons.OK, result.Ok ? MessageBoxIcon.Information : MessageBoxIcon.Error);
        else if (!ran) MessageBox.Show(this, "The test was stopped. The drive has been erased.", "Test Drive", MessageBoxButtons.OK, MessageBoxIcon.Information);
        if (plan?.Disk.Number == disk.Number) OpenSelectedDisk();
    }

    async void CopyStick(UsbDisk target, HashSet<string> leaveOut)
    {
        if (plan is not { Fresh: false, Opened: not null } p || busy) return;
        if (!ConfirmErase.Ask(this, "Copy to", target, "Then it becomes a copy of this stick: the boot menu, the ISOs ticked, the tools partition's files and Ubuntu's saved files."))
            return;
        var applier = Hooked(new Applier());
        try
        {
            bool done = await RunJob($"Copying to {target.Name}", "Stop Copying", token => Task.Run(() => applier.CloneStick(p.Disk, p.Opened, target, leaveOut, token), token));
            if (done) MessageBox.Show(this, $"{target} is now a copy of the stick.\n\nEject both drives safely before removing them.", Text,
                MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "The copy didn't finish:\n\n" + ex.Message + (applier.LogFilePath != null ? $"\n\nLog: {applier.LogFilePath}" : ""),
                Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    async void ApplyDriverChanges()
    {
        if (plan is not { Fresh: false, Opened: not null } p || busy || driverChanges is not { Any: true } changes) return;
        var applier = Hooked(new Applier());
        try
        {
            bool done = await RunJob("Updating driver packs", "Stop", token => Task.Run(() => applier.ApplyDrivers(p.Disk, p.Opened, changes, token), token));
            if (done) MessageBox.Show(this, "The driver packs on the stick are up to date.\n\nEject the USB drive safely before removing it.", Text,
                MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            ShowLog(true);
            MessageBox.Show(this, "The driver packs couldn't be changed:\n\n" + ex.Message + (applier.LogFilePath != null ? $"\n\nLog: {applier.LogFilePath}" : ""),
                Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            driverStore = null;
            driverChanges = new();
            OpenSelectedDisk(expectStick: true);
        }
    }

    async void ShowNewer()
    {
        if (plan == null || busy || newer.Count == 0) return;
        using var dlg = new NewerDialog(newer);
        if (dlg.ShowDialog(this) != DialogResult.OK || dlg.Chosen is not NewerIso n) return;
        var entry = plan.Entries.FirstOrDefault(x => x.Id == n.EntryId && x.Existing != null);
        if (entry == null) return;
        if (await SaveDownload(n.FileName, n.DownloadUrl, async (folder, progress, token) =>
            {
                string to = Path.Combine(folder, n.FileName);
                if (!File.Exists(to)) await OnlineService.Download(n.DownloadUrl, to, progress, token);
                return to;
            }) is not string dest) return;
        SetBusy(true);
        try
        {
            var iso = await LoadIso(dest);
            if (iso == null) return;
            if (iso.HashStatus == HashStatus.Mismatch)
            {
                MessageBox.Show(this, "The download doesn't match its published SHA-256, so it wasn't used. Delete it and try again.", Text,
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
            plan.Replace(entry, iso);
            newer.Remove(n);
            Log($"{entry.MenuName}: will be replaced with {iso.FileName}. Click Apply.");
        }
        finally { SetBusy(false); RefreshAll(entry); }
        ShowPage("ISOs");
    }

    /// <summary>Asks for a folder on this PC and downloads into it with progress. The file's path, or null if stopped or failed.</summary>
    async Task<string?> SaveDownload(string fileName, string url, Func<string, Action<long, long>, CancellationToken, Task<string>> fetch)
    {
        if (plan == null) return null;
        using var folder = new FolderBrowserDialog { Description = "Where to save the downloaded ISO (on this PC, not the stick)", UseDescriptionForTitle = true,
            InitialDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads") };
        if (folder.ShowDialog(this) != DialogResult.OK) return null;
        if (DiskService.DiskOf(Path.Combine(folder.SelectedPath, fileName), await Task.Run(DiskService.DiskNumbersByLetter)) == plan.Disk.Number)
        {
            MessageBox.Show(this, "Save it on this PC, not on the stick being changed.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return null;
        }
        Log($"Downloading {url}");
        string? dest = null;
        try
        {
            bool done = await RunJob($"Downloading {fileName}", "Stop Download", async token => dest = await fetch(folder.SelectedPath, (got, total) => Ui(() =>
            {
                if (total > 0) SetProgress((int)Math.Clamp(100.0 * got / total, 0, 100));
                ShowStatus(new ProgressInfo($"Downloading {fileName}", url, true, got, Math.Max(total, got), got, Math.Max(total, got)));
            }), token));
            return done ? dest : null;
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "The download didn't finish:\n\n" + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            return null;
        }
    }

    async void DownloadIso()
    {
        if (plan == null || busy) return;
        IsoDownload d;
        using (var dlg = new DownloadDialog())
        {
            if (dlg.ShowDialog(this) != DialogResult.OK || dlg.Chosen is not { } chosen) return;
            d = chosen;
        }
        if (await SaveDownload(d.FileName, d.DownloadUrl, (folder, progress, token) => OnlineService.Fetch(d, folder, progress, token)) is not string dest || plan == null) return;
        PlanEntry? added = null;
        SetBusy(true);
        try
        {
            var iso = await LoadIso(dest);
            if (iso == null || plan == null) return;
            if (d.ZipSha256.Length > 0) { iso.ExpectedSha256 = iso.Sha256; iso.ExpectedSource = d.ZipSource; }   // its .zip was checked
            if (iso.HashStatus == HashStatus.Mismatch)
            {
                MessageBox.Show(this, "The download doesn't match its published SHA-256, so it wasn't used. Delete it and try again.", Text,
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
            added = plan.Add(iso);
            added.MenuName = $"{d.Name} {d.Version}";
            Log($"{added.MenuName}: added. Click {(plan.Fresh ? "Build" : "Apply")} to write it to the stick.");
        }
        finally { SetBusy(false); if (added != null) RefreshAll(added); else RefreshAll(); }
        ShowPage("ISOs");
        OfferToolsShrink();
    }

    async void UpdateBootMenu()
    {
        if (plan is not { Fresh: false, Opened: not null } p || busy) return;
        string written = string.IsNullOrEmpty(p.Opened.Manifest.ToolVersion) ? "an earlier version" : "version " + p.Opened.Manifest.ToolVersion;
        if (MessageBox.Show(this,
                $"Update the boot menu on this stick?\n\n  {p.Disk}\n\nIts boot menu and boot files were written by {written}; " +
                $"they'll be replaced with version {UpdateService.CurrentVersion}'s. The ISOs, their names, order, default " +
                "and countdown stay as they are.",
                "Update Boot Menu?", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            return;

        var applier = Hooked(new Applier());
        try
        {
            await RunJob("Updating the boot menu", "", _ => Task.Run(() => applier.UpdateBootMenu(p.Disk, p.Opened)), stoppable: false);
            MessageBox.Show(this, "The boot menu is up to date.\n\nEject the USB drive safely before removing it.", Text,
                MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            ShowLog(true);
            string where = applier.LogFilePath != null ? $"\n\nThe log is saved here:\n{applier.LogFilePath}" : "";
            MessageBox.Show(this, "The boot menu couldn't be updated:\n\n" + ex.Message + where, Text,
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            OpenSelectedDisk(expectStick: true);
        }
    }

    async void CheckStick()
    {
        if (plan is not { Fresh: false, Opened: not null } p || busy) return;
        var applier = Hooked(new Applier());
        try
        {
            List<Applier.CheckLine>? results = null;
            bool done = await RunJob("Checking the stick", "Stop Check", token => Task.Run(() => results = applier.CheckStick(p.Disk, p.Opened, token), token));
            if (done && results != null)
            {
                lastCheck = results;
                lastCheckTime = DateTime.Now;
                bool allOk = results.All(r => r.Ok);
                jobResult = allOk ? "All OK" : "Problems found";
                ShowPage("Check");
                MessageBox.Show(this, (allOk ? "Everything on the stick matches what was written." : "Problems were found: see the Check page.") +
                    (applier.LogFilePath != null ? $"\n\nLog: {applier.LogFilePath}" : ""),
                    "Check", MessageBoxButtons.OK, allOk ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "The check couldn't finish:\n\n" + ex.Message +
                (applier.LogFilePath != null ? $"\n\nLog: {applier.LogFilePath}" : ""), Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        // Read the stick's records again (the check saves its date and result there)
        OpenSelectedDisk(expectStick: true);
    }

    List<Applier.CheckLine>? lastCheck;
    DateTime lastCheckTime;

    void OpenCommandLine()
    {
        // Opens a command prompt in this .exe's folder showing the command-line help.
        // It inherits this app's admin rights, so changes can be made from it.
        string exe = Environment.ProcessPath ?? Application.ExecutablePath;
        Process.Start(new ProcessStartInfo
        {
            FileName = Path.Combine(Environment.SystemDirectory, "cmd.exe"),
            Arguments = $"/k \"\"{exe}\" --help\"",
            WorkingDirectory = Path.GetDirectoryName(exe)!,
            UseShellExecute = true,
        });
    }

    // ================================================================= updates

    void AfterStartup()
    {
        UpdateService.CleanUpOldVersion();

        // Show what's new once after an update
        string current = UpdateService.CurrentVersion;
        if (AppSettings.Existed && settings.LastVersion != current)
        {
            string? from = settings.LastVersion != null && UpdateService.IsNewer(current, settings.LastVersion) ? settings.LastVersion : null;
            var entries = Changelog.Since(from, current);
            if (entries.Count > 0) ShowWhatsNew(entries, $"Updated to {current}");
        }
        settings.LastVersion = current;
        settings.Save();

        // When to check automatically:
        //  - 5 seconds after opening
        //  - every 5 minutes after a failed check, until one works
        //  - every 6 hours while open
        //  - when you come back to the window, if the last good check was over an hour ago
        //  - after the computer wakes from sleep
        var first = new System.Windows.Forms.Timer { Interval = 5000 };
        first.Tick += async (_, _) => { first.Stop(); first.Dispose(); await CheckForUpdates(); };
        first.Start();
        updateTimer.Tick += async (_, _) =>
        {
            var now = DateTime.Now;
            if (lastCheckAt != null && !lastCheckOk && now - lastCheckAt >= TimeSpan.FromMinutes(5)) await CheckForUpdates();
            else if (lastGoodCheck != DateTime.MinValue && now - lastGoodCheck >= TimeSpan.FromHours(6)) await CheckForUpdates();
        };
        updateTimer.Start();
        Activated += async (_, _) =>
        {
            if (lastGoodCheck != DateTime.MinValue && DateTime.Now - lastGoodCheck >= TimeSpan.FromHours(1)) await CheckForUpdates();
        };
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
    }

    void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode != PowerModes.Resume) return;
        BeginInvoke(new Action(async () => { await Task.Delay(15000); await CheckForUpdates(); }));
    }

    bool checking;

    async Task CheckForUpdates(bool manual = false)
    {
        if (!manual && !settings.CheckUpdates) return;
        if (checking) return;
        checking = true;
        try
        {
            update = await UpdateService.CheckAsync();
            lastCheckAt = DateTime.Now;
            lastCheckOk = true;
            lastGoodCheck = DateTime.Now;
            ShowUpdate();
            if (manual && update == null)
                MessageBox.Show(this, $"You have the latest version ({UpdateService.CurrentVersion}).", Text,
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            lastCheckAt = DateTime.Now;
            lastCheckOk = false;
            if (manual)
                MessageBox.Show(this, "Couldn't check for updates. Check the internet connection and try again.\n\n" + ex.Message,
                    Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally { checking = false; }
    }

    void ShowUpdate()
    {
        rail.Notice = update == null ? null : $"Update to {update.Version}";
        rail.Invalidate();
        if (currentPage == "Settings") RefreshPage("Settings");
    }

    async Task InstallUpdate()
    {
        if (update == null || installing) return;
        if (string.IsNullOrEmpty(update.DownloadUrl)) { OpenUrl(update.PageUrl); return; }
        if (busy)
        {
            MessageBox.Show(this, "Wait until the USB drive has finished, then update.", Text,
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if (plan != null && plan.HasChanges && MessageBox.Show(this,
                "Updating restarts BootHop, and changes you haven't applied are lost.\n\nUpdate now?",
                Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            return;

        installing = true;
        SetBusy(true);
        try
        {
            var p = new Progress<int>(pct => { rail.Notice = $"Downloading... {pct}%"; rail.Invalidate(); });
            await UpdateService.InstallAsync(update, p);
            rail.Notice = "Restarting...";
            Application.Exit();
        }
        catch (Exception ex)
        {
            installing = false;
            SetBusy(false);
            ShowUpdate();
            MessageBox.Show(this, "The update didn't install:\n\n" + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    void ShowWhatsNew(List<ChangelogEntry> entries, string title)
    {
        if (entries.Count == 0) return;
        MessageBox.Show(this, Changelog.AsText(entries), title, MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    static void OpenUrl(string url)
    {
        if (!url.StartsWith(UpdateService.ReleasesPage)) return;   // only ever this project's release pages
        Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
    }

    void SetBusy(bool on)
    {
        busyCount = Math.Max(0, busyCount + (on ? 1 : -1));
        UseWaitCursor = busy && cancelSource == null;
        UpdateButtons();
    }
}
