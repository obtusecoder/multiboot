using System.Diagnostics;
using Microsoft.Win32;
using MultiBootUSB.Core;
using MultiBootUSB.Updates;

namespace MultiBootUSB.Gui;

public class MainForm : Form
{
    // --- drive
    readonly ComboBox diskBox = new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
    readonly Button refreshButton = new() { Text = "Refresh", AutoSize = true };
    readonly Label modeLabel = new() { AutoSize = true, Font = new Font(SystemFonts.MessageBoxFont!, FontStyle.Bold), Padding = new Padding(0, 6, 0, 2) };
    readonly Button freshButton = new() { Text = "Erase and start again", AutoSize = true, Visible = false };
    readonly Button bootMenuButton = new() { Text = "Update boot menu", AutoSize = true, Visible = false };
    readonly ToolTip tips = new();

    // --- entries
    readonly ListView list = new()
    {
        View = View.Details, FullRowSelect = true, Dock = DockStyle.Fill, HideSelection = false,
        LabelEdit = true, MultiSelect = false,
    };
    readonly Button addButton = new() { Text = "Add ISO...", AutoSize = true };
    readonly Button replaceButton = new() { Text = "Replace...", AutoSize = true };
    readonly Button removeButton = new() { Text = "Remove", AutoSize = true };
    readonly Button renameButton = new() { Text = "Rename", AutoSize = true };
    readonly Button upButton = new() { Text = "Move up", AutoSize = true };
    readonly Button downButton = new() { Text = "Move down", AutoSize = true };
    readonly Button hashButton = new() { Text = "Set SHA-256...", AutoSize = true };
    readonly Button editionsButton = new() { Text = "Editions...", AutoSize = true };
    readonly Button setupButton = new() { Text = "Windows setup...", AutoSize = true };
    readonly Button persistButton = new() { Text = "Saved files...", AutoSize = true };
    WindowsSetupOptions? lastSetup;   // reused for the next Windows ISO added in this session
    readonly Button cancelButton = new() { Text = "Cancel build", AutoSize = true, Visible = false };
    CancellationTokenSource? cancelSource;
    bool closeWhenStopped;   // the window was closed during a build: close once it has stopped

    // --- menu options
    readonly ComboBox defaultBox = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 260 };
    readonly CheckBox countdownCheck = new() { Text = "Start it automatically after", AutoSize = true, Margin = new Padding(16, 6, 0, 0) };
    readonly NumericUpDown countdownSeconds = new() { Minimum = 0, Maximum = 600, Value = 10, Width = 60 };
    readonly TextBox titleBox = new() { Width = 200, MaxLength = 60 };
    readonly Button checkButton = new() { Text = "Check stick", AutoSize = true, Visible = false };
    bool checkingStick;
    readonly Label spaceLabel = new() { AutoSize = true, Padding = new Padding(0, 6, 0, 0) };
    readonly Button toolsButton = new() { Text = "Tools partition...", AutoSize = true };
    readonly Label toolsLabel = new() { AutoSize = true, Margin = new Padding(6, 8, 3, 0) };
    readonly PartitionMap map = new();

    // --- run
    readonly Button applyButton = new() { Text = "Build USB", AutoSize = true, Font = new Font(SystemFonts.MessageBoxFont!, FontStyle.Bold) };
    readonly Button cliButton = new() { Text = "Open command line", AutoSize = true };
    readonly ProgressBar progress = new() { Dock = DockStyle.Fill, Height = 18 };

    // Status under the progress bar: what it's doing, then amounts, speed and time
    readonly Label activityLabel = new() { Dock = DockStyle.Top, AutoEllipsis = true, Height = 20, Padding = new Padding(0, 4, 0, 0) };
    readonly Label statsLabel = new() { Dock = DockStyle.Top, AutoEllipsis = true, Height = 20, ForeColor = SystemColors.GrayText };
    readonly System.Windows.Forms.Timer statusTimer = new() { Interval = 1000 };
    readonly SpeedMeter speed = new();
    readonly Stopwatch buildClock = new();
    readonly Stopwatch activityClock = new();
    ProgressInfo? lastStatus;
    readonly TextBox logBox = new()
    {
        Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill,
        Font = new Font(FontFamily.GenericMonospace, 9f), BackColor = SystemColors.Window,
    };

    // --- updates
    readonly StatusStrip status = new() { SizingGrip = false };
    readonly ToolStripStatusLabel versionLabel = new();
    readonly ToolStripStatusLabel updateLabel = new() { IsLink = true, Visible = false };
    readonly ToolStripMenuItem autoCheckItem = new("Check for new versions automatically") { CheckOnClick = true };
    readonly System.Windows.Forms.Timer updateTimer = new() { Interval = 60_000 };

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

    public MainForm()
    {
        Text = "MultiBoot USB Builder";
        Font = SystemFonts.MessageBoxFont!;
        MinimumSize = new Size(820, 640);
        Size = new Size(980, 760);
        StartPosition = FormStartPosition.CenterScreen;

        list.Columns.Add("Menu name (in boot order)", 250);
        list.Columns.Add("Status", 80);
        list.Columns.Add("SHA-256", 90);
        list.Columns.Add("Size", 70);
        list.Columns.Add("ISO file", 380);

        // ---- menu bar
        var menu = new MenuStrip();
        var help = new ToolStripMenuItem("Help") { Alignment = ToolStripItemAlignment.Right };
        help.DropDownItems.Add("Check for updates now", null, async (_, _) => await CheckForUpdates(manual: true));
        help.DropDownItems.Add(autoCheckItem);
        help.DropDownItems.Add("What's new", null, (_, _) => ShowWhatsNew(Changelog.Load(), "What's new"));
        help.DropDownItems.Add(new ToolStripSeparator());
        help.DropDownItems.Add("Releases page", null, (_, _) => OpenUrl(UpdateService.ReleasesPage));
        menu.Items.Add(help);
        MainMenuStrip = menu;

        // ---- layout
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(10, 4, 10, 4), ColumnCount = 1 };
        void Row(Control c, SizeType t = SizeType.AutoSize, float h = 0)
        {
            root.RowStyles.Add(new RowStyle(t, h));
            root.Controls.Add(c);
        }

        Row(new Label { Text = "USB drive:", AutoSize = true });
        var diskRow = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2 };
        diskRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        diskRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        diskRow.Controls.Add(diskBox, 0, 0);
        diskRow.Controls.Add(refreshButton, 1, 0);
        Row(diskRow);

        var modeRow = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = false };
        modeRow.Controls.AddRange(new Control[] { modeLabel, checkButton, bootMenuButton, freshButton });
        tips.SetToolTip(setupButton, "Automatic setup and drivers for a Windows installer you're adding or replacing.\nTo change them for one already on the stick, Replace it with the same ISO.");
        tips.SetToolTip(checkButton, "Reads everything on the stick back and compares it with what was written,\nto catch a failing USB drive before you need it.");
        tips.SetToolTip(bootMenuButton, "Rewrites only the stick's boot menu and boot files with this version's.\nNo ISO is touched; takes a few seconds.");
        Row(modeRow);

        Row(list, SizeType.Percent, 55);

        var editRow = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true };
        editRow.Controls.AddRange(new Control[] { addButton, replaceButton, removeButton, renameButton, upButton, downButton, hashButton, editionsButton, setupButton, persistButton });
        tips.SetToolTip(persistButton, "Ubuntu-type ISOs: keep your files, settings and apps between starts,\nwith a separate fresh entry for installing.");
        Row(editRow);

        var menuRow = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true };
        menuRow.Controls.Add(new Label { Text = "Default entry:", AutoSize = true, Margin = new Padding(3, 7, 3, 0) });
        menuRow.Controls.Add(defaultBox);
        menuRow.Controls.Add(countdownCheck);
        menuRow.Controls.Add(countdownSeconds);
        menuRow.Controls.Add(new Label { Text = "seconds", AutoSize = true, Margin = new Padding(3, 7, 3, 0) });
        menuRow.Controls.Add(new Label { Text = "Menu title:", AutoSize = true, Margin = new Padding(16, 7, 3, 0) });
        menuRow.Controls.Add(titleBox);
        Row(menuRow);
        var toolsRow = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = false };
        toolsRow.Controls.AddRange(new Control[] { toolsButton, toolsLabel });
        tips.SetToolTip(toolsButton, "An exFAT partition at the end of the stick for your own files and portable tools.\nChoose its size, or none, and see how the stick will be laid out.");
        Row(toolsRow);
        Row(map);
        Row(spaceLabel);

        var runRow = new Panel { Dock = DockStyle.Top, Height = applyButton.PreferredSize.Height + 10 };
        var runButtons = new FlowLayoutPanel { Dock = DockStyle.Right, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, WrapContents = false };
        runButtons.Controls.AddRange(new Control[] { applyButton, cancelButton, cliButton });
        runRow.Controls.Add(runButtons);
        Row(runRow);
        Row(progress);
        var statusPanel = new Panel { Dock = DockStyle.Top, Height = 42 };
        statusPanel.Controls.Add(statsLabel);
        statusPanel.Controls.Add(activityLabel);   // added last = shown on top
        Row(statusPanel);
        Row(logBox, SizeType.Percent, 45);

        status.Items.AddRange(new ToolStripItem[] { versionLabel, updateLabel });
        versionLabel.Text = $"Version {UpdateService.CurrentVersion}";

        Controls.Add(root);
        Controls.Add(status);
        Controls.Add(menu);

        // ---- events
        refreshButton.Click += (_, _) => LoadDisks();
        statusTimer.Tick += (_, _) => RenderStatus();   // keeps the clocks moving during long steps
        diskBox.SelectedIndexChanged += (_, _) => { if (!loadingUi) OpenSelectedDisk(); };
        freshButton.Click += (_, _) => StartFresh();
        bootMenuButton.Click += (_, _) => UpdateBootMenu();
        checkButton.Click += (_, _) => CheckStick();
        toolsButton.Click += (_, _) => ChooseTools();
        titleBox.TextChanged += (_, _) =>
        {
            if (loadingUi || plan == null) return;
            plan.MenuTitle = titleBox.Text;
            UpdateButtons();
        };
        addButton.Click += (_, _) => AddIsos();
        replaceButton.Click += (_, _) => ReplaceSelected();
        removeButton.Click += (_, _) => RemoveSelected();
        renameButton.Click += (_, _) => { if (list.SelectedItems.Count == 1) list.SelectedItems[0].BeginEdit(); };
        upButton.Click += (_, _) => MoveSelected(-1);
        downButton.Click += (_, _) => MoveSelected(+1);
        hashButton.Click += (_, _) => SetHash();
        editionsButton.Click += (_, _) => ChooseEditions();
        setupButton.Click += (_, _) => ChooseSetup();
        persistButton.Click += (_, _) => ChoosePersist();
        cancelButton.Click += (_, _) => CancelBuild();
        list.SelectedIndexChanged += (_, _) => UpdateButtons();
        list.BeforeLabelEdit += (_, e) => e.CancelEdit = busy;
        list.AfterLabelEdit += OnRenamed;
        list.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.F2 && list.SelectedItems.Count == 1) list.SelectedItems[0].BeginEdit();
            if (e.KeyCode == Keys.Delete) RemoveSelected();
        };
        defaultBox.SelectedIndexChanged += (_, _) =>
        {
            if (loadingUi || plan == null || defaultBox.SelectedItem is not DefaultItem d) return;
            plan.DefaultEntryId = d.Entry.Id;
            UpdateButtons();
        };
        countdownCheck.CheckedChanged += (_, _) => MenuOptionsChanged();
        countdownSeconds.ValueChanged += (_, _) => MenuOptionsChanged();
        applyButton.Click += (_, _) => Apply();
        cliButton.Click += (_, _) => OpenCommandLine();
        updateLabel.Click += async (_, _) => await InstallUpdate();
        autoCheckItem.Checked = settings.CheckUpdates;
        autoCheckItem.CheckedChanged += (_, _) =>
        {
            settings.CheckUpdates = autoCheckItem.Checked;
            settings.Save();
            if (settings.CheckUpdates) _ = CheckForUpdates();
        };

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
                cancelButton.Enabled = false;
                cancelButton.Text = "Stopping...";
                Log("Stopping the build, then closing...");
                return;
            }
            if (busy && MessageBox.Show(this,
                    "MultiBoot USB Builder is still busy (reading a drive or checking an ISO). Close anyway?",
                    Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                e.Cancel = true;
        };
        FormClosed += (_, _) => SystemEvents.PowerModeChanged -= OnPowerModeChanged;

        Shown += (_, _) =>
        {
            LoadDisks();
            AfterStartup();
        };
        RefreshAll();
    }

    // ================================================================= log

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
                Log("No USB drives found. Plug one in and click Refresh.");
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

    async void OpenSelectedDisk()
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

        SetBusy(true);
        try
        {
            var stick = await Task.Run(() => StickStore.TryOpen(disk.Number));
            plan = stick != null ? StickPlan.FromStick(disk, stick) : StickPlan.NewStick(disk);
            Log(stick != null
                ? $"{disk}: MultiBoot stick with {stick.Manifest.Entries.Count} ISO(s)."
                : $"{disk}: not a MultiBoot stick yet.");
            var foreign = plan.ForeignPartitions;
            if (foreign.Count > 0)
            {
                long bytes = foreign.Sum(f => f.Size);
                Log($"    {foreign.Count} partition(s) on the stick weren't made by this app ({Format.Size(bytes)}): Ubuntu makes one by itself.");
                plan.RemoveForeign = MessageBox.Show(this,
                    $"This stick has {(foreign.Count == 1 ? "a partition" : $"{foreign.Count} partitions")} this app didn't make ({Format.Size(bytes)}).\n\n" +
                    "Ubuntu makes one by itself in the stick's free space when it's started from a stick written by version 0.4.2 or earlier. " +
                    "It takes the space meant for more ISOs, and may hold Ubuntu's logs from those starts.\n\n" +
                    "Remove it when you next click Apply changes? Nothing is removed until then. " +
                    "(Ubuntu ISOs on the stick are also told not to do this again.)",
                    "Partition made by Ubuntu", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes;
            }
        }
        catch (Exception ex)
        {
            Log($"Could not read {disk}: {ex.Message}");
            plan = StickPlan.NewStick(disk);
        }
        finally
        {
            SetBusy(false);
            RefreshAll();
        }
    }

    void StartFresh()
    {
        if (plan == null) return;
        if (MessageBox.Show(this,
                "Start a new stick on this drive?\n\nNothing is erased until you click Build USB, " +
                "but then EVERYTHING on the drive, including the ISOs on it now, is erased.",
                Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            return;
        plan = StickPlan.NewStick(plan.Disk);
        RefreshAll();
    }

    // ================================================================= entries

    PlanEntry? Selected => list.SelectedItems.Count == 1 ? list.SelectedItems[0].Tag as PlanEntry : null;

    async void AddIsos()
    {
        if (plan == null) return;
        var picked = PickIsos(multi: true);
        if (picked == null) return;
        SetBusy(true);
        try
        {
            foreach (var path in picked)
            {
                var iso = await LoadIso(path);
                if (iso != null) plan.Add(iso);
                RefreshAll();
            }
        }
        finally { SetBusy(false); RefreshAll(); }
        OfferToolsShrink();
    }

    void ChooseTools(string? reason = null)
    {
        if (plan == null || busy) return;
        using var dlg = new ToolsDialog(plan, reason);
        if (dlg.ShowDialog(this) == DialogResult.OK)
            Log(plan.ToolsChanged
                ? plan.ToolsBytes == 0 ? "Tools partition: none." : $"Tools partition: {Format.Size(Core.Layout.RoundUp(plan.ToolsBytes))} (made when you build or apply)."
                : "Tools partition: unchanged.");
        RefreshAll(Selected);
    }

    void ChoosePersist()
    {
        if (plan == null || busy || Selected is not PlanEntry e) return;
        if (!e.CanPersist)
        {
            MessageBox.Show(this, e.NewIso == null && e.Existing is { CasperChecked: not true }
                    ? "This ISO was written by an older version, so its Ubuntu start-up settings haven't been read yet.\n\n" +
                      "Click Update boot menu (or apply any change) first; then saved files can be turned on if it's an Ubuntu-type ISO."
                    : "Saved files only work with Ubuntu-type ISOs (Ubuntu, its flavours, Linux Mint) whose start-up could be read.",
                Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        using var dlg = new PersistDialog(plan, e);
        if (dlg.ShowDialog(this) == DialogResult.OK)
            Log(e.PersistBytes > 0
                ? $"{e.MenuName}: keeps files ({Format.Size(Core.Layout.RoundUp(e.PersistBytes))})" + (e.MakesPersist ? " - made when you build or apply." : ".")
                : $"{e.MenuName}: saved files off.");
        RefreshAll(e);
    }

    // The ISOs don't fit but a smaller tools partition would make room: walk the user through it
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
            ChooseTools("The ISOs don't all fit. Make the tools partition smaller until the warning below goes away.");
    }

    async void ReplaceSelected()
    {
        if (plan == null || Selected is not PlanEntry e) return;
        if (e.IsReplace)
        {
            plan.CancelReplace(e);   // the button reads "Undo replace"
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
        plan.Remove(e);
        RefreshAll();
    }

    void MoveSelected(int delta)
    {
        if (plan == null || Selected is not PlanEntry e) return;
        plan.Move(e, delta);
        RefreshAll(e);
    }

    void OnRenamed(object? sender, LabelEditEventArgs args)
    {
        // The editable column is the first one, which shows the menu name
        if (args.Label == null || plan == null) return;
        var e = (PlanEntry)list.Items[args.Item].Tag!;
        string name = GrubConfig.CleanName(args.Label);
        if (name.Length == 0)
        {
            args.CancelEdit = true;
            return;
        }
        e.MenuName = name;
        BeginInvoke(new Action(() => RefreshAll(e)));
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
        using var dlg = new OpenFileDialog { Filter = "ISO images (*.iso)|*.iso", Multiselect = multi, Title = "Choose ISO files" };
        return dlg.ShowDialog(this) == DialogResult.OK ? dlg.FileNames : null;
    }

    async Task<IsoImage?> LoadIso(string path)
    {
        if (plan == null) return null;
        if (plan.Entries.Any(e => e.NewIso?.Path.Equals(path, StringComparison.OrdinalIgnoreCase) == true))
        {
            Log($"{Path.GetFileName(path)} is already in the list.");
            return null;
        }
        Log($"Checking {Path.GetFileName(path)}...");
        try
        {
            int disk = plan.Disk.Number;
            var iso = await Task.Run(() =>
            {
                if (DiskService.DiskOf(path, DiskService.DiskNumbersByLetter()) == disk)
                    throw new InvalidOperationException("it's stored on the USB drive being written to. Copy it to this PC first.");
                return IsoService.Analyse(path, Log);
            });
            Log($"    {iso.TypeText}, {Format.Size(iso.ContentBytes)}" + (iso.NeedsWimSplit ? " (install.wim will be split for FAT32)" : "")
                + (iso.NeedsEsdConvert ? " (install.esd will be converted to .wim and split for FAT32; this adds 10-30 minutes to the build)" : ""));
            switch (iso.HashStatus)
            {
                case HashStatus.Verified: Log($"    SHA-256 matches {iso.ExpectedSource}."); break;
                case HashStatus.Mismatch:
                    Log($"    SHA-256 DOES NOT MATCH {iso.ExpectedSource}. The file may be damaged or not the real one.");
                    break;
                default: Log("    SHA-256 not checked: no checksum file found. Use Set SHA-256 to paste the published hash."); break;
            }
            if (iso.IsWindows && lastSetup != null)
            {
                iso.Setup = lastSetup.Clone();
                if (iso.Setup.Summary.Length > 0) Log($"    Using the same Windows setup choices as before ({iso.Setup.Summary}); change them with Windows setup...");
            }
            if (iso.NeedsEsdConvert && iso.Editions.Count > 0)
                Log($"    Windows editions kept: {string.Join(", ", iso.KeptEditions.Select(k => k.Name))} " +
                    $"({iso.KeepEditions.Count} of {iso.Editions.Count}; use Editions... to change)");
            return iso;
        }
        catch (Exception ex)
        {
            Log("    Can't use this ISO: " + ex.Message);
            return null;
        }
    }

    // ================================================================= menu options

    record DefaultItem(PlanEntry Entry)
    {
        public override string ToString() => Entry.MenuName;
    }

    void MenuOptionsChanged()
    {
        if (loadingUi || plan == null) return;
        countdownSeconds.Enabled = countdownCheck.Checked && !busy;
        plan.TimeoutSeconds = countdownCheck.Checked ? (int)countdownSeconds.Value : null;
        UpdateButtons();
    }

    // ================================================================= display

    void RefreshAll(PlanEntry? select = null)
    {
        loadingUi = true;
        try
        {
            select ??= Selected;
            list.BeginUpdate();
            list.Items.Clear();
            defaultBox.Items.Clear();
            if (plan != null)
            {
                for (int i = 0; i < plan.Entries.Count; i++)
                {
                    var e = plan.Entries[i];
                    var item = new ListViewItem(new[]
                    {
                        e.MenuName,
                        string.Join(" · ", new[] { e.StatusText, e.NewIso?.EditionsText ?? "",
                            e.NewIso is { IsWindows: true } wi ? wi.Setup.Summary : e.Existing?.SetupSummary ?? "", e.PersistText }.Where(x => x.Length > 0)),
                        e.HashText, e.SizeText,
                        e.IsReplace ? $"{e.Existing!.IsoFileName}  →  {e.NewIso!.Path}" : e.FileText,
                    }) { Tag = e };
                    if (e.NeedsWrite && e.NewIso!.HashStatus == HashStatus.Mismatch) item.ForeColor = Color.Firebrick;
                    list.Items.Add(item);
                    if (e == select) { item.Selected = true; item.Focused = true; }
                    defaultBox.Items.Add(new DefaultItem(e));
                }
                defaultBox.SelectedItem = defaultBox.Items.Cast<DefaultItem>().FirstOrDefault(d => d.Entry.Id == plan.EffectiveDefault);
                countdownCheck.Checked = plan.TimeoutSeconds != null;
                titleBox.Text = plan.MenuTitle;
                if (plan.TimeoutSeconds is int t) countdownSeconds.Value = Math.Clamp(t, 0, 600);
            }
            list.EndUpdate();

            if (plan == null)
            {
                modeLabel.Text = "Plug in a USB drive and click Refresh.";
                modeLabel.ForeColor = SystemColors.ControlText;
            }
            else if (plan.Fresh)
            {
                modeLabel.Text = plan.Opened == null && list.Items.Count == 0
                    ? "New stick: add ISOs, then Build USB. EVERYTHING on the drive will be erased."
                    : "New stick: EVERYTHING on the drive will be erased when you click Build USB.";
                modeLabel.ForeColor = Color.Firebrick;
            }
            else
            {
                modeLabel.Text = "MultiBoot stick: only the ISOs you add, replace or remove are written.";
                modeLabel.ForeColor = Color.DarkGreen;
            }
        }
        finally { loadingUi = false; }
        UpdateButtons();
    }

    void UpdateButtons()
    {
        var e = Selected;
        bool have = plan != null && !busy;
        foreach (var c in new Control[] { diskBox, refreshButton, list, defaultBox, countdownCheck, cliButton, titleBox })
            c.Enabled = !busy;
        addButton.Enabled = have;
        replaceButton.Enabled = have && e != null;
        replaceButton.Text = e?.IsReplace == true ? "Undo replace" : "Replace...";
        removeButton.Enabled = have && e != null;
        renameButton.Enabled = have && e != null;
        upButton.Enabled = have && e != null && plan!.Entries.IndexOf(e) > 0;
        downButton.Enabled = have && e != null && plan!.Entries.IndexOf(e) < plan.Entries.Count - 1;
        hashButton.Enabled = have && e?.NewIso != null;
        editionsButton.Enabled = have && e?.NewIso is { NeedsEsdConvert: true, Editions.Count: > 0 };
        setupButton.Enabled = have && e?.NewIso is { IsWindows: true };
        persistButton.Enabled = have && e != null && (e.CanPersist || e.NewIso == null && e.Existing is { IsWindows: false, CasperChecked: not true });
        countdownSeconds.Enabled = !busy && countdownCheck.Checked;
        freshButton.Visible = plan is { Fresh: false };
        freshButton.Enabled = !busy;
        // Applying changes updates the boot menu too, so this is for sticks with nothing else to change
        bootMenuButton.Visible = plan is { Fresh: false };
        checkButton.Visible = plan is { Fresh: false };
        checkButton.Enabled = !busy && plan is { Fresh: false, HasChanges: false };
        bootMenuButton.Enabled = !busy && plan is { Fresh: false, HasChanges: false };

        applyButton.Text = plan is { Fresh: false } ? "Apply changes" : "Build USB";
        applyButton.Enabled = have && plan!.HasChanges;

        toolsButton.Enabled = have;
        if (plan == null) { spaceLabel.Text = ""; toolsLabel.Text = ""; map.Clear(); return; }
        var cur = plan.ExistingTools;
        toolsLabel.Text = plan.ToolsBytes == 0
            ? cur != null ? $"Tools partition will be REMOVED ({Format.Size(plan.ToolsUsedBytes)} of files)" : "No tools partition"
            : !plan.ToolsChanged ? $"Tools partition: {Format.Size(cur!.Size)}, {Format.Size(plan.ToolsUsedBytes)} used"
            : cur != null ? $"Tools partition: {Format.Size(cur.Size)} → {Format.Size(Core.Layout.RoundUp(plan.ToolsBytes))} (files moved via this PC)"
            : $"Tools partition: {Format.Size(Core.Layout.RoundUp(plan.ToolsBytes))} (new)";
        toolsLabel.ForeColor = plan.ToolsBytes == 0 && cur != null ? Color.Firebrick : SystemColors.ControlText;
        map.Display(plan.Preview(), plan.Disk.SizeBytes);
        var sp = plan.PlanSpace();
        long free = sp.FreeAfter.Sum(f => f.Length);
        spaceLabel.Text = sp.Errors.Count > 0
            ? sp.Errors[0]
            : $"Free space on the drive after this: {Format.Size(free)}" +
              (sp.FreeAfter.Count > 1 ? $" (largest single space {Format.Size(Core.Layout.Largest(sp.FreeAfter))})" : "");
        spaceLabel.ForeColor = sp.Errors.Count > 0 ? Color.Firebrick : SystemColors.ControlText;
    }

    void SetBusy(bool on)
    {
        busyCount = Math.Max(0, busyCount + (on ? 1 : -1));
        UseWaitCursor = busy;
        UpdateButtons();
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
        if (plan.Fresh) lines.Add($"EVERYTHING on this drive will be erased:\n  {plan.Disk}\n");
        else lines.Add($"Changes to the stick on {plan.Disk}:\n");
        foreach (var r in plan.Removed) lines.Add($"  Remove: {r.MenuName}");
        foreach (var e in plan.Entries.Where(e => e.IsReplace)) lines.Add($"  Replace: {e.Existing!.MenuName} with {e.NewIso!.FileName}");
        foreach (var e in plan.Entries.Where(e => e.IsNew && !plan.Fresh)) lines.Add($"  Add: {e.NewIso!.FileName}");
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
        lines.Add("\nBoot menu:");
        for (int i = 0; i < plan.Entries.Count; i++)
            lines.Add($"  {i + 1}. {GrubConfig.CleanName(plan.Entries[i].MenuName)}{(plan.Entries[i].Id == plan.EffectiveDefault ? "  (default)" : "")}");
        lines.Add(plan.TimeoutSeconds is int t ? $"  Starts the default after {t} seconds" : "  Waits for a choice");
        if (notChecked.Count > 0)
            lines.Add("\nSHA-256 not checked (no expected hash):\n  " + string.Join("\n  ", notChecked));
        lines.Add("\nContinue?");

        if (MessageBox.Show(this, string.Join("\n", lines), plan.Fresh ? "Erase USB drive?" : "Apply changes?",
                MessageBoxButtons.YesNo, plan.Fresh ? MessageBoxIcon.Warning : MessageBoxIcon.Question,
                MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            return;

        var applier = new Applier();
        applier.Log += Log;
        applier.Progress += p => Ui(() => progress.Value = Math.Clamp(p, 0, 100));
        applier.Status += info => Ui(() => ShowStatus(info));
        var thePlan = plan;

        SetBusy(true);
        lastStatus = null;
        speed.Reset();
        buildClock.Restart();
        activityClock.Restart();
        statusTimer.Start();
        bool finished = false, wasCancelled = false;
        cancelSource = new CancellationTokenSource();
        var token = cancelSource.Token;
        cancelButton.Text = "Cancel build";
        cancelButton.Enabled = true;
        cancelButton.Visible = true;
        applyButton.Visible = false;
        try
        {
            await Task.Run(() => applier.Apply(thePlan, token));
            finished = true;
            MessageBox.Show(this, "The USB drive is ready.\n\nEject it safely before removing it.", Text,
                MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (OperationCanceledException) when (closeWhenStopped)
        {
            wasCancelled = true;
        }
        catch (OperationCanceledException)
        {
            wasCancelled = true;
            string where = applier.LogFilePath != null ? $"\n\nThe log is saved here:\n{applier.LogFilePath}" : "";
            MessageBox.Show(this, "The build was cancelled.\n\nISOs that had finished are on the stick and in its menu. " +
                "The one in progress was removed, so its space is free again." + where,
                Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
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
            statusTimer.Stop();
            buildClock.Stop();
            cancelSource?.Dispose();
            cancelSource = null;
            cancelButton.Visible = false;
            applyButton.Visible = true;
            activityLabel.Text = finished ? "Finished" : wasCancelled ? "Cancelled" : $"Stopped: {lastStatus?.Activity}";
            statsLabel.Text = $"{(finished ? "Took" : "After")} {SpeedMeter.Clock(buildClock.Elapsed)}";
            SetBusy(false);
            if (closeWhenStopped) BeginInvoke(new Action(Close));
            else OpenSelectedDisk();   // show what's on the stick now
        }
    }

    /// <summary>Updates the two status lines under the progress bar.</summary>
    void ShowStatus(ProgressInfo info)
    {
        if (lastStatus == null || lastStatus.Activity != info.Activity)
        {
            speed.Reset();             // speeds of different steps (writing vs reading back) don't mix
            activityClock.Restart();
        }
        if (info.Measured) speed.Add(info.WorkDone);
        lastStatus = info;
        RenderStatus();
    }

    void RenderStatus()
    {
        if (lastStatus is not ProgressInfo s) return;
        activityLabel.Text = string.IsNullOrEmpty(s.Detail) ? s.Activity : $"{s.Activity}  ·  {s.Detail}";

        var parts = new List<string>();
        if (s.Measured)
        {
            if (s.ItemTotal > 0) parts.Add($"{Format.Size(s.ItemDone)} of {Format.Size(s.ItemTotal)}");
            double bps = speed.BytesPerSecond;
            if (bps > 0)
            {
                parts.Add(SpeedMeter.Speed(bps));
                if (bps > 512 * 1024)
                    parts.Add($"about {SpeedMeter.Remaining(TimeSpan.FromSeconds((s.WorkTotal - s.WorkDone) / bps))} left");
            }
        }
        else
        {
            parts.Add($"this step {SpeedMeter.Clock(activityClock.Elapsed)}");
        }
        parts.Add($"{s.Percent}% overall");
        parts.Add($"{SpeedMeter.Clock(buildClock.Elapsed)} elapsed");
        statsLabel.Text = string.Join("  ·  ", parts);
    }

    async void UpdateBootMenu()
    {
        if (plan is not { Fresh: false, Opened: not null } p) return;
        string written = string.IsNullOrEmpty(p.Opened.Manifest.ToolVersion) ? "an earlier version" : "version " + p.Opened.Manifest.ToolVersion;
        if (MessageBox.Show(this,
                $"Update the boot menu on this stick?\n\n  {p.Disk}\n\nIts boot menu and boot files were written by {written}; " +
                $"they'll be replaced with version {UpdateService.CurrentVersion}'s. The ISOs, their names, order, default " +
                "and countdown stay as they are.",
                "Update boot menu?", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            return;

        var applier = new Applier();
        applier.Log += Log;
        SetBusy(true);
        try
        {
            await Task.Run(() => applier.UpdateBootMenu(p.Disk, p.Opened));
            MessageBox.Show(this, "The boot menu is up to date.\n\nEject the USB drive safely before removing it.", Text,
                MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            string where = applier.LogFilePath != null ? $"\n\nThe log is saved here:\n{applier.LogFilePath}" : "";
            MessageBox.Show(this, "The boot menu couldn't be updated:\n\n" + ex.Message + where, Text,
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            SetBusy(false);
            OpenSelectedDisk();
        }
    }

    async void CheckStick()
    {
        if (plan is not { Fresh: false, Opened: not null } p) return;
        var applier = new Applier();
        applier.Log += Log;
        applier.Progress += pct => Ui(() => progress.Value = Math.Clamp(pct, 0, 100));
        applier.Status += info => Ui(() => ShowStatus(info));
        cancelSource = new CancellationTokenSource();
        var token = cancelSource.Token;
        checkingStick = true;
        cancelButton.Text = "Stop check";
        cancelButton.Enabled = true;
        cancelButton.Visible = true;
        applyButton.Visible = false;
        lastStatus = null;
        speed.Reset();
        buildClock.Restart();
        activityClock.Restart();
        statusTimer.Start();
        SetBusy(true);
        try
        {
            var results = await Task.Run(() => applier.CheckStick(p.Disk, p.Opened, token));
            bool allOk = results.All(r => r.Ok);
            string text = string.Join("\n", results.Select(r => $"{(r.Ok ? "OK" : "PROBLEM")}  {r.MenuName}: {r.Result}"));
            MessageBox.Show(this, (allOk ? "Everything on the stick matches what was written.\n\n" : "Problems were found:\n\n") + text +
                (applier.LogFilePath != null ? $"\n\nLog: {applier.LogFilePath}" : ""),
                "Check stick", MessageBoxButtons.OK, allOk ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
        }
        catch (OperationCanceledException)
        {
            Log("Check stopped.");
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "The check couldn't finish:\n\n" + ex.Message +
                (applier.LogFilePath != null ? $"\n\nLog: {applier.LogFilePath}" : ""), Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            statusTimer.Stop();
            buildClock.Stop();
            checkingStick = false;
            cancelSource?.Dispose();
            cancelSource = null;
            cancelButton.Visible = false;
            applyButton.Visible = true;
            activityLabel.Text = "Check finished";
            statsLabel.Text = $"Took {SpeedMeter.Clock(buildClock.Elapsed)}";
            SetBusy(false);
            if (closeWhenStopped) BeginInvoke(new Action(Close));
        }
    }

    void CancelBuild()
    {
        if (cancelSource == null || cancelSource.IsCancellationRequested) return;
        if (checkingStick)
        {
            cancelSource.Cancel();
            cancelButton.Enabled = false;
            cancelButton.Text = "Stopping...";
            return;
        }
        if (MessageBox.Show(this,
                "Stop the build?\n\nISOs that have finished stay on the stick and in its menu. The one in progress is " +
                "stopped and its partition removed.",
                "Cancel build?", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            return;
        cancelSource.Cancel();
        cancelButton.Enabled = false;
        cancelButton.Text = "Stopping...";
        Log("Cancelling: stopping at the next safe point...");
    }

    /// <summary>Automatic setup and drivers for a Windows installer being added or replaced.</summary>
    void ChooseSetup()
    {
        if (Selected?.NewIso is not { IsWindows: true } iso) return;
        using var dlg = new SetupDialog(iso.FileName, iso.Setup);
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        iso.Setup = dlg.Result;
        lastSetup = dlg.Result.Clone();
        Log($"{iso.FileName}: {(iso.Setup.Summary.Length > 0 ? iso.Setup.Summary : "no automatic setup or drivers")}");
        RefreshAll(Selected);
    }

    /// <summary>Lets the user pick which Windows editions to keep when install.esd is converted.</summary>
    void ChooseEditions()
    {
        if (Selected?.NewIso is not IsoImage iso || iso.Editions.Count == 0) return;
        using var form = new Form
        {
            Text = "Windows editions to keep",
            FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterParent,
            MinimizeBox = false, MaximizeBox = false, ShowInTaskbar = false,
            Font = Font, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(12),
        };
        var layout = new TableLayoutPanel { AutoSize = true, ColumnCount = 1, Dock = DockStyle.Fill };
        var intro = new Label
        {
            AutoSize = true, MaximumSize = new Size(440, 0), Margin = new Padding(0, 0, 0, 8),
            Text = $"{iso.FileName} has {iso.Editions.Count} editions. Each one kept adds time to the build. " +
                   "Windows Setup will only offer the editions kept here.",
        };
        var box = new CheckedListBox { CheckOnClick = true, Width = 440, Height = Math.Min(360, 22 * iso.Editions.Count + 8) };
        foreach (var ed in iso.Editions) box.Items.Add(ed.Name, iso.KeepEditions.Contains(ed.Index));
        var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 10, 0, 0) };
        var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, AutoSize = true };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true };
        var homePro = new Button { Text = "Home and Pro", AutoSize = true };
        var all = new Button { Text = "All", AutoSize = true };
        homePro.Click += (_, _) =>
        {
            var def = IsoImage.DefaultEditions(iso.Editions);
            for (int i = 0; i < iso.Editions.Count; i++) box.SetItemChecked(i, def.Contains(iso.Editions[i].Index));
        };
        all.Click += (_, _) => { for (int i = 0; i < box.Items.Count; i++) box.SetItemChecked(i, true); };
        buttons.Controls.AddRange(new Control[] { cancel, ok, all, homePro });
        layout.Controls.AddRange(new Control[] { intro, box, buttons });
        form.Controls.Add(layout);
        form.AcceptButton = ok;
        form.CancelButton = cancel;

        while (form.ShowDialog(this) == DialogResult.OK)
        {
            var keep = box.CheckedIndices.Cast<int>().Select(i => iso.Editions[i].Index).ToHashSet();
            if (keep.Count == 0)
            {
                MessageBox.Show(this, "Keep at least one edition.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                continue;
            }
            iso.KeepEditions = keep;
            Log($"{iso.FileName}: keeping {string.Join(", ", iso.KeptEditions.Select(k => k.Name))}");
            RefreshAll(Selected);
            break;
        }
    }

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

        // When to check automatically (like TenantHop):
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
        updateLabel.Visible = update != null;
        if (update != null)
            updateLabel.Text = string.IsNullOrEmpty(update.DownloadUrl)
                ? $"Version {update.Version} is available: open the releases page"
                : $"Version {update.Version} is available: Update now";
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
                "Updating restarts MultiBoot USB Builder, and changes you haven't applied are lost.\n\nUpdate now?",
                Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            return;

        installing = true;
        SetBusy(true);
        try
        {
            var p = new Progress<int>(pct => updateLabel.Text = $"Downloading version {update.Version}... {pct}%");
            await UpdateService.InstallAsync(update, p);
            updateLabel.Text = "Restarting...";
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
}
