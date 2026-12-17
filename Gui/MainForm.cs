using System.Diagnostics;
using Microsoft.Win32;
using MultiBootUSB.Core;
using MultiBootUSB.Updates;

namespace MultiBootUSB.Gui;

public partial class MainForm : Form
{
    // --- drive
    readonly ComboBox diskBox = new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
    readonly Button refreshButton = new() { AutoSize = true, Text = "Refresh" };
    readonly ToolTip tips = new();
    List<NewerIso> newer = new();
    int newerCheckFor = -1;   // disk number the newer-ISO check ran for

    // --- banner: new stick (amber) or existing stick (green)
    readonly InfoBar banner = new() { Dock = DockStyle.Fill };

    // --- toolbar (whole-stick actions)
    readonly ToolStrip toolbar = new() { GripStyle = ToolStripGripStyle.Hidden, ImageScalingSize = new Size(22, 22), Padding = new Padding(6, 2, 6, 2) };
    ToolStripButton tbCheck = null!, tbBootMenu = null!, tbNewer = null!, tbCopy = null!, tbReport = null!, tbTools = null!, tbDrivers = null!, tbTest = null!, tbErase = null!, tbCli = null!;

    // --- entries
    readonly ListView list = new()
    {
        View = View.Details, FullRowSelect = true, Dock = DockStyle.Fill, HideSelection = false,
        LabelEdit = true, MultiSelect = false, AllowDrop = true,
    };
    readonly Label emptyLabel = new()
    {
        Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, ForeColor = Theme.TextDim, AllowDrop = true,
        Text = "Drag ISO files here, or click Add ISO.",
    };
    readonly Button addButton = new() { Text = "Add ISO...", AutoSize = true };
    readonly Button removeButton = new() { Text = "Remove", AutoSize = true };
    readonly Button upButton = new() { Text = "Move up", AutoSize = true };
    readonly Button downButton = new() { Text = "Move down", AutoSize = true };
    WindowsSetupOptions? lastSetup;   // reused for the next Windows ISO added in this session
    readonly Button cancelButton = new() { Text = "Cancel build", AutoSize = true, Visible = false };
    CancellationTokenSource? cancelSource;
    bool closeWhenStopped;   // the window was closed during a build: close once it has stopped

    // --- the selected ISO's options
    readonly FlowLayoutPanel details = new() { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Padding = new Padding(4) };
    PlanEntry? detailsFor;
    bool editingDetails;   // typing in the details panel: refresh everything else, not the panel itself

    // --- boot menu
    readonly ComboBox defaultBox = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 230 };
    readonly CheckBox countdownCheck = new() { Text = "Start it after", AutoSize = true, Margin = new Padding(3, 6, 0, 0) };
    readonly NumericUpDown countdownSeconds = new() { Minimum = 0, Maximum = 600, Value = 10, Width = 56 };
    readonly TextBox titleBox = new() { Width = 230, MaxLength = 60 };
    readonly BootMenuPreview preview = new() { Dock = DockStyle.Fill };
    bool checkingStick;

    // --- changes to apply
    readonly TableLayoutPanel changesPanel = new() { Dock = DockStyle.Fill, AutoScroll = true, ColumnCount = 2, Padding = new Padding(2, 2, SystemInformation.VerticalScrollBarWidth + 6, 2) };

    // --- layout of the stick
    readonly Label spaceLabel = new() { AutoSize = true, Padding = new Padding(0, 2, 0, 0) };
    readonly PartitionMap map = new();

    // --- run
    readonly Button applyButton = new() { Text = "Build USB", AutoSize = true, Font = Theme.Strong, MinimumSize = new Size(140, 30) };
    readonly Button logButton = new() { Text = "Show details", AutoSize = true, MinimumSize = new Size(140, 30) };
    readonly FlatProgress progress = new() { Dock = DockStyle.Top, Height = 10 };
    readonly Panel progressCard = new() { Dock = DockStyle.Fill, Visible = false };

    // Status under the progress bar: what it's doing, then amounts, speed and time
    readonly Label activityLabel = new() { Dock = DockStyle.Top, AutoEllipsis = true, Height = 20, Padding = new Padding(0, 3, 0, 0) };
    readonly Label statsLabel = new() { Dock = DockStyle.Top, AutoEllipsis = true, Height = 18, ForeColor = Theme.TextDim };
    readonly System.Windows.Forms.Timer statusTimer = new() { Interval = 1000 };
    readonly SpeedMeter speed = new();
    readonly Stopwatch buildClock = new();
    readonly Stopwatch activityClock = new();
    ProgressInfo? lastStatus;
    readonly TextBox logBox = new()
    {
        Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill,
        Font = new Font("Consolas", 9f),
    };
    TableLayoutPanel root = null!;
    Form? logWindow;

    // --- updates
    readonly StatusStrip status = new() { SizingGrip = false };
    readonly ToolStripStatusLabel versionLabel = new();
    readonly ToolStripStatusLabel updateLabel = new() { IsLink = true, Visible = false };
    readonly ToolStripMenuItem autoCheckItem = new("Check for new versions automatically") { CheckOnClick = true };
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
        MinimumSize = new Size(940, 700);
        // A wide rectangle (about 16:10) rather than nearly square, made smaller to fit small screens
        var work = Screen.FromPoint(Cursor.Position).WorkingArea;
        Size = new Size(Math.Min(1400, (int)(work.Width * 0.95)), Math.Min(960, (int)(work.Height * 0.95)));
        StartPosition = FormStartPosition.CenterScreen;
        AllowDrop = true;
        KeyPreview = true;

        list.Columns.Add("Boot menu (in order)", 210);
        list.Columns.Add("Status", 240);
        list.Columns.Add("Size", 62);
        list.Columns.Add("ISO file", 200);
        // The file column takes whatever width is left, so there's no sideways scrolling
        list.Resize += (_, _) => FitColumns();

        // ---- Help: bottom right of the status bar (no menu bar, which saves a row of space)
        var help = new ToolStripDropDownButton("Help") { Alignment = ToolStripItemAlignment.Right, ShowDropDownArrow = true };
        help.DropDownItems.Add("Keyboard shortcuts", null, (_, _) => ShowShortcuts());
        help.DropDownItems.Add("Check for updates now", null, async (_, _) => await CheckForUpdates(manual: true));
        help.DropDownItems.Add(autoCheckItem);
        help.DropDownItems.Add("What's new", null, (_, _) => ShowWhatsNew(Changelog.Load(), "What's new"));
        help.DropDownItems.Add("Copy diagnostics", null, (_, _) => CopyDiagnostics());
        help.DropDownItems.Add(new ToolStripSeparator());
        help.DropDownItems.Add("Releases page", null, (_, _) => OpenUrl(UpdateService.ReleasesPage));

        // ---- toolbar: things done to the whole stick
        ToolStripButton Tool(string text, string glyph, string tip, Action click)
        {
            var b = new ToolStripButton(text, Icons.Make(glyph, 22, Theme.Accent))
            {
                TextImageRelation = TextImageRelation.ImageAboveText, ToolTipText = tip, AutoSize = true, Padding = new Padding(4, 0, 4, 0),
            };
            b.Click += (_, _) => click();
            b.Tag = glyph;
            toolbar.Items.Add(b);
            return b;
        }
        tbCheck = Tool("Check stick", Icons.Check, "Reads everything on the stick back and compares it with what was written,\nto catch a failing USB drive before you need it.", CheckStick);
        tbBootMenu = Tool("Update boot menu", Icons.Sync, "Rewrites only the stick's boot menu and boot files with this version's.\nNo ISO is touched; takes a few seconds.", UpdateBootMenu);
        tbNewer = Tool("Newer ISOs", Icons.Download, "Newer releases of Ubuntu, Mint, Fedora or Debian ISOs on this stick.", ShowNewer);
        tbCopy = Tool("Copy stick", Icons.Copy, "Makes another USB drive an exact copy of this stick (ISOs, menu, tools files, saved files).", CopyStick);
        tbReport = Tool("Report", Icons.Print, "A printable page of what's on the stick: ISOs, versions, checksums, sizes, last check.", SaveReport);
        toolbar.Items.Add(new ToolStripSeparator());
        tbTools = Tool("Tools partition", Icons.Tools, "An exFAT partition at the end of the stick for your own files and portable tools.\nChoose its size, or none.", () => ChooseTools());
        tbDrivers = Tool("Driver packs", Icons.Drivers, "Driver packs for Dell, HP and Lenovo models, Intel storage drivers and Windows Update drivers,\n" +
            "installed by the stick's Windows installers on the PC being set up. Kept on the tools partition.", ShowDriverPacks);
        tbTest = Tool("Test drive", Icons.Drive, "Tests the size of the drive. This will ERASE your drive.", TestCapacity);
        tbErase = Tool("Erase and start again", Icons.Delete, "Start a new stick on this drive (nothing is erased until you build).", StartFresh);
        toolbar.Items.Add(new ToolStripSeparator());
        tbCli = Tool("Command line", Icons.Command, "Opens a command prompt for the command-line version.", OpenCommandLine);

        // ---- layout
        toolbar.Renderer = status.Renderer = new Theme.Renderer();
        root = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12, 6, 12, 6), ColumnCount = 1 };
        void Row(Control c, SizeType t = SizeType.AutoSize, float h = 0)
        {
            root.RowStyles.Add(new RowStyle(t, h));
            root.Controls.Add(c);
        }

        var diskRow = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 3 };
        diskRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        diskRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        diskRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        diskRow.Controls.Add(new Label { Text = "USB drive:", AutoSize = true, Margin = new Padding(0, 7, 6, 0) }, 0, 0);
        diskRow.Controls.Add(diskBox, 1, 0);
        diskRow.Controls.Add(refreshButton, 2, 0);
        tips.SetToolTip(refreshButton, "Look for USB drives again (F5). Plugging one in or out is noticed by itself.");
        Row(diskRow);
        var bannerHolder = new Panel { Dock = DockStyle.Top, Height = 44, Margin = new Padding(4, 8, 4, 4) };
        bannerHolder.Controls.Add(banner);
        Row(bannerHolder);

        // Left: ISO list above the boot menu settings. Right: the selected ISO's options, full height
        var top = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2, Margin = new Padding(0) };
        top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 62));
        top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 38));
        top.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        top.RowStyles.Add(new RowStyle(SizeType.Absolute, 190));
        var isoBox = new Card("ISOs in the boot menu") { Dock = DockStyle.Fill };
        var listHolder = new Panel { Dock = DockStyle.Fill };
        listHolder.Controls.Add(emptyLabel);
        listHolder.Controls.Add(list);
        var listButtons = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, WrapContents = false, Padding = new Padding(0, 4, 0, 0) };
        listButtons.Controls.AddRange(new Control[] { addButton, removeButton, upButton, downButton });
        isoBox.Controls.Add(listHolder);
        isoBox.Controls.Add(listButtons);
        var detailsBox = new Card("Selected ISO") { Dock = DockStyle.Fill };
        detailsBox.Controls.Add(details);
        top.Controls.Add(isoBox, 0, 0);
        top.Controls.Add(detailsBox, 1, 0);
        top.SetRowSpan(detailsBox, 2);
        Row(top, SizeType.Percent, 100);

        // Boot menu settings and preview (under the ISO list)
        var menuBox = new Card("Boot menu") { Dock = DockStyle.Fill };
        var menuGrid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2 };
        menuGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        menuGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        var settingsCol = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, Dock = DockStyle.Fill };
        settingsCol.Controls.Add(new Label { Text = "Title:", AutoSize = true, Margin = new Padding(3, 0, 3, 0) });
        settingsCol.Controls.Add(titleBox);
        settingsCol.Controls.Add(new Label { Text = "Starts by default:", AutoSize = true, Margin = new Padding(3, 8, 3, 0) });
        settingsCol.Controls.Add(defaultBox);
        var countdownRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 4, 0, 0) };
        countdownRow.Controls.Add(countdownCheck);
        countdownRow.Controls.Add(countdownSeconds);
        countdownRow.Controls.Add(new Label { Text = "seconds", AutoSize = true, Margin = new Padding(3, 7, 3, 0) });
        settingsCol.Controls.Add(countdownRow);
        menuGrid.Controls.Add(settingsCol, 0, 0);
        var previewHolder = new Panel { Dock = DockStyle.Fill, Padding = new Padding(8, 0, 0, 0) };
        previewHolder.Controls.Add(preview);
        menuGrid.Controls.Add(previewHolder, 1, 0);
        menuBox.Controls.Add(menuGrid);
        top.Controls.Add(menuBox, 0, 1);
        var changesBox = new Card("Changes to apply") { Dock = DockStyle.Fill };
        changesPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        changesPanel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        changesBox.Controls.Add(changesPanel);

        Row(new Label { Text = "Stick layout after this (click a block):", AutoSize = true, Margin = new Padding(4, 8, 3, 2), ForeColor = Theme.TextDim });
        Row(map);
        Row(spaceLabel);

        // Bottom: changes to apply (or, while something runs, its progress) on the left; the main buttons on the right
        var runRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Margin = new Padding(0, 6, 0, 0) };
        runRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        runRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        progressCard.Dock = DockStyle.Top;
        progressCard.Height = 58;
        progressCard.Controls.Add(statsLabel);
        progressCard.Controls.Add(activityLabel);
        progressCard.Controls.Add(progress);   // added last = shown on top
        var bottomLeft = new Panel { Dock = DockStyle.Fill };
        bottomLeft.Controls.Add(changesBox);
        bottomLeft.Controls.Add(progressCard);
        progressCard.VisibleChanged += (_, _) => changesBox.Visible = !progressCard.Visible;
        runRow.Controls.Add(bottomLeft, 0, 0);
        var runButtons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.RightToLeft, WrapContents = false, Anchor = AnchorStyles.Right | AnchorStyles.Bottom };
        runButtons.Controls.AddRange(new Control[] { applyButton, cancelButton, logButton });
        runRow.Controls.Add(runButtons, 1, 0);
        Row(runRow, SizeType.Absolute, 116);
        // Changes wrap to the panel's width (no sideways scrolling), so they're laid out again when it changes
        changesPanel.AutoScroll = false;
        changesPanel.HorizontalScroll.Maximum = 0;
        changesPanel.HorizontalScroll.Visible = false;
        changesPanel.HorizontalScroll.Enabled = false;
        changesPanel.AutoScroll = true;
        int lastChangesWidth = 0;
        changesPanel.SizeChanged += (_, _) => { if (Math.Abs(changesPanel.Width - lastChangesWidth) > 8) { lastChangesWidth = changesPanel.Width; ShowChanges(); } };

        status.Items.AddRange(new ToolStripItem[] { versionLabel, updateLabel, new ToolStripStatusLabel { Spring = true }, help });
        versionLabel.Text = $"Version {UpdateService.CurrentVersion}";

        Controls.Add(root);
        Controls.Add(toolbar);
        Controls.Add(status);

        Theme.SetKind(applyButton, "accent");
        ApplyTheme();
        Theme.Changed += ApplyTheme;
        Disposed += (_, _) => Theme.Changed -= ApplyTheme;

        // ---- events
        refreshButton.Click += (_, _) => LoadDisks();
        statusTimer.Tick += (_, _) => RenderStatus();   // keeps the clocks moving during long steps
        diskBox.SelectedIndexChanged += (_, _) => { if (!loadingUi) OpenSelectedDisk(); };
        titleBox.TextChanged += (_, _) =>
        {
            if (loadingUi || plan == null) return;
            plan.MenuTitle = titleBox.Text;
            RefreshLight();
        };
        addButton.Click += (_, _) => AddIsos();
        removeButton.Click += (_, _) => RemoveSelected();
        upButton.Click += (_, _) => MoveSelected(-1);
        downButton.Click += (_, _) => MoveSelected(+1);
        cancelButton.Click += (_, _) => CancelBuild();
        logButton.Click += (_, _) => ShowLog(logWindow?.Visible != true);
        list.SelectedIndexChanged += (_, _) => { if (!loadingUi) { ShowDetails(); UpdateButtons(); } };
        list.BeforeLabelEdit += (_, e) => e.CancelEdit = busy;
        list.AfterLabelEdit += OnRenamed;
        defaultBox.SelectedIndexChanged += (_, _) =>
        {
            if (loadingUi || plan == null || defaultBox.SelectedItem is not DefaultItem d) return;
            plan.DefaultEntryId = d.Entry.Id;
            RefreshLight();
        };
        countdownCheck.CheckedChanged += (_, _) => MenuOptionsChanged();
        countdownSeconds.ValueChanged += (_, _) => MenuOptionsChanged();
        applyButton.Click += (_, _) => Apply();
        preview.EntryClicked += e => Select(e);
        map.BlockClicked += MapClicked;

        // Drag ISO files in from Explorer (anywhere on the list or window); drag rows to reorder
        foreach (Control c in new Control[] { this, list, emptyLabel })
        {
            c.DragEnter += OnDragEnter;
            c.DragOver += OnDragOver;
            c.DragDrop += OnDragDrop;
        }
        list.ItemDrag += (_, e) => { if (!busy && e.Item is ListViewItem) list.DoDragDrop(e.Item, DragDropEffects.Move); };
        plugTimer.Tick += (_, _) => DrivesChanged();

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

    /// <summary>Shows that something is happening when there's no amount to measure (reading a drive, checking an ISO).</summary>
    void ShowWorking(string what, string detail = "")
    {
        if (cancelSource != null) return;   // a job is showing its own progress
        progress.Style = ProgressBarStyle.Marquee;
        progress.MarqueeAnimationSpeed = 30;
        activityLabel.Text = what;
        statsLabel.Text = detail;
        progressCard.Visible = true;
    }

    void HideWorking()
    {
        if (cancelSource != null) return;
        progress.Style = ProgressBarStyle.Blocks;
        progressCard.Visible = false;
    }

    void FitColumns()
    {
        if (list.Columns.Count < 4 || list.ClientSize.Width <= 0) return;
        // Leave room for the up/down scrollbar whether or not it's showing, so a sideways one never appears
        // and share the width out so all four columns fit
        int avail = list.Width - SystemInformation.VerticalScrollBarWidth - 6;
        int size = 66;
        list.Columns[0].Width = (int)(avail * 0.32);
        list.Columns[1].Width = (int)(avail * 0.36);
        list.Columns[2].Width = size;
        list.Columns[3].Width = Math.Max(60, avail - list.Columns[0].Width - list.Columns[1].Width - size);
    }

    // ================================================================= keyboard, drag and drop, plugging in

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        bool typing = ActiveControl is TextBoxBase or NumericUpDown or ComboBox || (ActiveControl as ContainerControl)?.ActiveControl is TextBoxBase;
        switch (keyData)
        {
            case Keys.Control | Keys.O: AddIsos(); return true;
            case Keys.F5: if (!busy) LoadDisks(); return true;
            case Keys.Control | Keys.Up: MoveSelected(-1); return true;
            case Keys.Control | Keys.Down: MoveSelected(+1); return true;
            case Keys.Delete when !typing && list.Focused: RemoveSelected(); return true;
            case Keys.F2 when Selected != null:
                if (details.Controls.Find("nameBox", true).FirstOrDefault() is TextBox nb) { nb.Focus(); nb.SelectAll(); }
                return true;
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
                   "Removing it gives that space back for more ISOs. Nothing is removed now: it goes when you click Apply changes, " +
                   "and you can undo it in the Changes list before then.\n\n" +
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

    /// <summary>Colours that depend on light or dark mode; runs at start and when Windows switches mode.</summary>
    void ApplyTheme()
    {
        Theme.ApplyWindow(this);
        foreach (ToolStripItem i in toolbar.Items)
            if (i is ToolStripButton b && b.Tag is string glyph)
            {
                var old = b.Image;
                b.Image = Icons.Make(glyph, 22, Theme.Accent);
                old?.Dispose();
            }
        emptyLabel.ForeColor = Theme.TextDim;
        emptyLabel.BackColor = Theme.Surface;
        statsLabel.ForeColor = Theme.TextDim;
        logBox.BackColor = Theme.Surface;
        if (plan != null) RefreshAll(Selected);
        else ShowDetails(force: true);
    }

    void ShowShortcuts() => MessageBox.Show(this,
        "Ctrl+O\tAdd ISOs\nDelete\tRemove the selected ISO (in the list)\nF2\tRename the selected ISO\n" +
        "Ctrl+Up / Ctrl+Down\tMove the selected ISO up or down\nF5\tLook for USB drives again\n\n" +
        "You can also drag ISO files onto the window to add them, and drag ISOs in the list to reorder them.",
        "Keyboard shortcuts", MessageBoxButtons.OK, MessageBoxIcon.Information);

    static string[] DroppedIsos(DragEventArgs e) =>
        e.Data?.GetData(DataFormats.FileDrop) is string[] files
            ? files.Where(f => f.EndsWith(".iso", StringComparison.OrdinalIgnoreCase) && File.Exists(f)).ToArray()
            : Array.Empty<string>();

    void OnDragEnter(object? sender, DragEventArgs e) => OnDragOver(sender, e);

    void OnDragOver(object? sender, DragEventArgs e)
    {
        if (busy || plan == null) { e.Effect = DragDropEffects.None; return; }
        if (e.Data?.GetDataPresent(typeof(ListViewItem)) == true) e.Effect = DragDropEffects.Move;
        else e.Effect = DroppedIsos(e).Length > 0 ? DragDropEffects.Copy : DragDropEffects.None;
    }

    async void OnDragDrop(object? sender, DragEventArgs e)
    {
        if (busy || plan == null) return;
        if (e.Data?.GetData(typeof(ListViewItem)) is ListViewItem dragged && dragged.Tag is PlanEntry moving)
        {
            // Dropped on another row: take its place
            var at = list.PointToClient(new Point(e.X, e.Y));
            var target = list.GetItemAt(at.X, at.Y)?.Tag as PlanEntry ?? plan.Entries.LastOrDefault();
            if (target != null && target != moving) plan.Move(moving, plan.Entries.IndexOf(target) - plan.Entries.IndexOf(moving));
            RefreshAll(moving);
            return;
        }
        var isos = DroppedIsos(e);
        if (isos.Length > 0) await AddIsoPaths(isos);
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
        try { deviceNotify = RegisterDeviceNotification(Handle, ref filter, 0); } catch { /* then F5 / Refresh only */ }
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
            return;
        }
        LoadDisks();
    }

    // ================================================================= details of the selected ISO

    void Select(PlanEntry e)
    {
        foreach (ListViewItem item in list.Items)
            if (item.Tag == e) { item.Selected = true; item.Focused = true; item.EnsureVisible(); }
        list.Focus();
    }

    void MapClicked(StickPlan.MapBlock b)
    {
        if (plan == null || busy) return;
        var e = b.EntryId != null ? plan.Entries.FirstOrDefault(x => x.Id == b.EntryId) : null;
        switch (b.Kind)
        {
            case "iso" or "new" when e != null: Select(e); break;
            case "persist" when e != null: Select(e); ChoosePersist(); break;
            case "tools": ChooseTools(); break;
            case "free": AddIsos(); break;
        }
    }

    int DetailsWidth => Math.Max(180, details.Width - SystemInformation.VerticalScrollBarWidth - 16);

    Label Heading(string text) => new() { Text = text, AutoSize = true, MaximumSize = new Size(DetailsWidth, 0), Font = Theme.Title, Margin = new Padding(3, 2, 3, 4) };
    Label Small(string text, Color? color = null) => new() { Text = text, AutoSize = true, MaximumSize = new Size(DetailsWidth, 0), ForeColor = color ?? Theme.TextDim, Margin = new Padding(3, 0, 3, 2) };
    Label Caption(string text) => new() { Text = text, AutoSize = true, Margin = new Padding(3, 10, 3, 2), Font = Theme.Strong };

    Control ButtonRow(string text, Action click, string? tip = null, bool enabled = true)
    {
        var b = new Button { Text = text, AutoSize = true, Enabled = enabled && !busy, Margin = new Padding(3, 2, 3, 2) };
        b.Click += (_, _) => click();
        if (tip != null) tips.SetToolTip(b, tip);
        return b;
    }

    /// <summary>Shows only the options that apply to the selected ISO.</summary>
    void ShowDetails(bool force = false)
    {
        var e = Selected;
        if (!force && e == detailsFor && details.Controls.Count > 0) return;
        detailsFor = e;
        details.SuspendLayout();
        foreach (Control c in details.Controls.Cast<Control>().ToList()) c.Dispose();
        details.Controls.Clear();
        if (plan == null || e == null)
        {
            details.Controls.Add(Small(plan == null ? "Pick a USB drive above." : plan.Entries.Count == 0
                ? "Add ISOs to see their options here." : "Select an ISO in the list to see its options."));
            Theme.Apply(details);
            details.ResumeLayout();
            return;
        }

        var iso = e.NewIso;
        details.Controls.Add(Heading(GrubConfig.CleanName(e.MenuName)));
        string type = iso?.TypeText ?? (e.Existing!.IsWindows ? "Windows" : e.Existing.WholeImage ? "Linux, whole ISO (has a file over 4 GB)" : e.Casper != null ? "Ubuntu-type live system" : "Other (UEFI)");
        details.Controls.Add(Small($"{e.StatusText} · {type} · {e.SizeText}"));
        details.Controls.Add(Small(e.IsReplace ? $"{e.Existing!.IsoFileName}  →  {Path.GetFileName(iso!.Path)}" : Path.GetFileName(e.FileText)));
        details.Controls.Add(Small("SHA-256: " + e.HashText, e.NeedsWrite && iso!.HashStatus == HashStatus.Mismatch ? Theme.Danger : null));
        if (e.SecureBoot == SecureBootStatus.NeedsOff)
            details.Controls.Add(Small("Secure Boot: not signed for it, so Secure Boot has to be off on the PC to start this ISO " +
                                       "(the stick's menu says so if it's on).", Theme.Danger));
        else if (e.SecureBoot == SecureBootStatus.Signed)
            details.Controls.Add(Small("Secure Boot: signed, starts with it on (F9 in the stick's menu checks a particular PC)."));
        if (iso != null) details.Controls.Add(ButtonRow("Set SHA-256...", SetHash, "Paste the SHA-256 published for this ISO to check it."));

        details.Controls.Add(Caption("Name in the boot menu"));
        var nameBox = new TextBox { Name = "nameBox", Text = e.MenuName, Width = Math.Max(200, details.ClientSize.Width - 40), Enabled = !busy };
        nameBox.TextChanged += (_, _) =>
        {
            string n = GrubConfig.CleanName(nameBox.Text);
            if (n.Length == 0) return;
            e.MenuName = n;
            editingDetails = true;
            try { RefreshAll(e); } finally { editingDetails = false; }
        };
        details.Controls.Add(nameBox);

        details.Controls.Add(Caption("Folder in the boot menu"));
        var folderBox = new ComboBox { DropDownStyle = ComboBoxStyle.DropDown, Width = Math.Max(200, details.ClientSize.Width - 40), Enabled = !busy, Text = e.Folder };
        folderBox.Items.Add("(none)");
        foreach (var f in plan.Entries.Select(x => GrubConfig.CleanName(x.Folder)).Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase))
            folderBox.Items.Add(f);
        folderBox.Text = e.Folder;
        void FolderChanged()
        {
            string f = folderBox.Text == "(none)" ? "" : GrubConfig.CleanName(folderBox.Text);
            if (f.Length > 40) f = f[..40];
            var same = plan.Entries.Select(x => GrubConfig.CleanName(x.Folder)).FirstOrDefault(x => x.Equals(f, StringComparison.OrdinalIgnoreCase));
            e.Folder = same ?? f;
            editingDetails = true;
            try { RefreshAll(e); } finally { editingDetails = false; }
        }
        folderBox.TextChanged += (_, _) => FolderChanged();
        folderBox.SelectedIndexChanged += (_, _) => FolderChanged();
        details.Controls.Add(folderBox);
        details.Controls.Add(Small("Leave empty to keep it at the top of the menu."));

        bool windows = iso?.IsWindows ?? e.Existing!.IsWindows;
        if (windows)
        {
            details.Controls.Add(Caption("Windows"));
            if (iso != null)
            {
                if (iso.NeedsEsdConvert && iso.Editions.Count > 0)
                {
                    details.Controls.Add(Small($"Editions: {iso.KeepEditions.Count} of {iso.Editions.Count} included", Theme.Text));
                    details.Controls.Add(ButtonRow("Editions...", ChooseEditions));
                }
                details.Controls.Add(Small("Setup: " + (iso.Setup.Summary.Length > 0 ? iso.Setup.Summary : "Default"), Theme.Text));
                details.Controls.Add(ButtonRow("Windows setup...", ChooseSetup, "Automatic setup, drivers, profiles and your own files to run after install."));
            }
            else
            {
                details.Controls.Add(Small("Setup: " + (e.Existing!.SetupSummary.Length > 0 ? e.Existing.SetupSummary : "Default"), Theme.Text));
                details.Controls.Add(Small("To change its setup, use Replace ISO... with the same ISO."));
            }
        }
        if (e.CanPersist || iso == null && e.Existing is { IsWindows: false, CasperChecked: not true })
        {
            details.Controls.Add(Caption("Ubuntu saved files"));
            details.Controls.Add(Small(e.PersistBytes > 0 ? $"Keeps your files ({Format.Size(Core.Layout.RoundUp(e.PersistBytes))})" : "Off: starts fresh every time", Theme.Text));
            details.Controls.Add(ButtonRow("Saved files...", ChoosePersist, "Keep files, settings and apps between starts, with a fresh line for installing."));
        }

        details.Controls.Add(Caption("ISO"));
        var actions = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Margin = new Padding(0) };
        actions.Controls.Add(ButtonRow(e.IsReplace ? "Undo replace" : "Replace ISO...", ReplaceSelected, "Swap in another ISO (e.g. a newer version), keeping its place and name."));
        if (plan.EffectiveDefault != e.Id)
            actions.Controls.Add(ButtonRow("Start by default", () => { plan.DefaultEntryId = e.Id; RefreshAll(e); }));
        actions.Controls.Add(ButtonRow("Remove", RemoveSelected));
        details.Controls.Add(actions);
        Theme.Apply(details);
        details.ResumeLayout();
    }

    // ================================================================= changes and log

    void ShowChanges()
    {
        changesPanel.SuspendLayout();
        foreach (Control c in changesPanel.Controls.Cast<Control>().ToList()) c.Dispose();
        changesPanel.Controls.Clear();
        changesPanel.RowStyles.Clear();
        var changes = plan?.Changes() ?? new();
        if (changes.Count == 0)
        {
            changesPanel.Controls.Add(new Label { Text = plan == null ? "" : "Nothing to apply yet.", AutoSize = true, ForeColor = Theme.TextDim }, 0, 0);
        }
        int row = 0;
        foreach (var c in changes)
        {
            var text = new Label { Text = (c.Erases ? "⚠ " : "• ") + c.Text, AutoSize = true, MaximumSize = new Size(Math.Max(120, changesPanel.Width - SystemInformation.VerticalScrollBarWidth - 110), 0),
                                   ForeColor = c.Erases ? Theme.Danger : Theme.Text, Margin = new Padding(2, 3, 2, 3) };
            changesPanel.Controls.Add(text, 0, row);
            bool canUndo = !(plan!.Fresh && row == 0 && c.Erases);
            if (canUndo)
            {
                var undo = new LinkLabel { Text = "Undo", AutoSize = true, Margin = new Padding(2, 3, 2, 3), Enabled = !busy };
                undo.LinkClicked += (_, _) => { c.Undo(); RefreshAll(); };
                changesPanel.Controls.Add(undo, 1, row);
            }
            row++;
        }
        Theme.Apply(changesPanel);
        changesPanel.ResumeLayout();
    }

    /// <summary>The log ("details") in a window of its own beside the main one; closing it just hides it.</summary>
    void ShowLog(bool show)
    {
        if (logWindow == null)
        {
            logWindow = new Form
            {
                Text = "BootHop details", ShowInTaskbar = false, StartPosition = FormStartPosition.Manual,
                Size = new Size(760, 420), MinimumSize = new Size(420, 220), Icon = Icon, Font = Theme.Body,
            };
            logBox.Dock = DockStyle.Fill;
            logBox.Visible = true;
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
        logButton.Text = show ? "Hide details" : "Show details";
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

        SetBusy(true);
        try
        {
            ShowWorking($"Reading {disk}...", "Looking at its partitions and boot menu");
            var stick = await Task.Run(() => StickStore.TryOpen(disk.Number));
            for (int attempt = 1; stick == null && expectStick && attempt <= 6; attempt++)
            {
                Log("    Waiting for Windows to show the stick's partitions...");
                ShowWorking($"Reading {disk}...", $"Waiting for Windows to show the stick's partitions (try {attempt} of 6)");
                await Task.Delay(2000);
                stick = await Task.Run(() => StickStore.TryOpen(disk.Number));
            }
            plan = stick != null ? StickPlan.FromStick(disk, stick) : StickPlan.NewStick(disk);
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
            MessageBox.Show(this, $"Couldn't read {disk}:\n\n{ex.Message}\n\nPick the drive again in the list to retry. Nothing was changed.",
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
                    "Continue it? They're checked again with the same choices (editions, setup, saved files, folder); then click Apply changes.",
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
            Log("Ready to continue: click Apply changes.");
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
        foreach (var n in found) Log($"Newer version out: {n.MenuName} {n.NewVersion} (the stick has {n.CurrentVersion}). Use Newer ISOs... to download it.");
        UpdateButtons();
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
        if (plan == null || busy) return;
        var picked = PickIsos(multi: true);
        if (picked == null) return;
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
                if (iso != null) { plan.Add(iso); RefreshAll(); }
            }
        }
        finally { HideWorking(); SetBusy(false); RefreshAll(); }
        if (problems.Count > 0)
            MessageBox.Show(this, $"{problems.Count} of the ISOs can't be used:\n\n" + string.Join("\n\n", problems), Text,
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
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
        if (plan == null || busy || Selected is not PlanEntry e) return;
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
            Log($"    Can't use {Path.GetFileName(path)}: " + ex.Message);
            if (problems != null) problems.Add($"{Path.GetFileName(path)}: {ex.Message}");
            else MessageBox.Show(this, $"Can't use {Path.GetFileName(path)}:\n\n{ex.Message}", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return null;
        }
        finally { if (showWorking) HideWorking(); }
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
        RefreshLight();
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
                    string folder = GrubConfig.CleanName(e.Folder);
                    var item = new ListViewItem(new[]
                    {
                        (folder.Length > 0 ? folder + " › " : "") + e.MenuName,
                        string.Join(" · ", new[] { e.StatusText, e.SecureBoot == SecureBootStatus.NeedsOff ? "needs Secure Boot off" : "", e.NewIso?.EditionsText ?? "",
                            e.NewIso is { IsWindows: true } wi ? wi.Setup.Summary : e.Existing?.SetupSummary ?? "", e.PersistText,
                            e.NeedsWrite && e.NewIso!.HashStatus == HashStatus.Mismatch ? "SHA-256 DOES NOT MATCH" : "" }.Where(x => x.Length > 0)),
                        e.SizeText,
                        e.IsReplace ? $"{e.Existing!.IsoFileName}  →  {Path.GetFileName(e.NewIso!.Path)}" : Path.GetFileName(e.FileText),
                    }) { Tag = e };
                    if (e.NeedsWrite && e.NewIso!.HashStatus == HashStatus.Mismatch) item.ForeColor = Theme.Danger;
                    else if (e.IsNew || e.IsReplace) item.ForeColor = Theme.Success;
                    list.Items.Add(item);
                    if (e == select) { item.Selected = true; item.Focused = true; }
                    defaultBox.Items.Add(new DefaultItem(e));
                }
                defaultBox.SelectedItem = defaultBox.Items.Cast<DefaultItem>().FirstOrDefault(d => d.Entry.Id == plan.EffectiveDefault);
                countdownCheck.Checked = plan.TimeoutSeconds != null;
                if (titleBox.Text != plan.MenuTitle) titleBox.Text = plan.MenuTitle;
                if (plan.TimeoutSeconds is int t) countdownSeconds.Value = Math.Clamp(t, 0, 600);
            }
            list.EndUpdate();
            emptyLabel.Visible = plan != null && plan.Entries.Count == 0;
            list.Visible = !emptyLabel.Visible;
            FitColumns();

            if (plan == null)
            {
                banner.Text = "Plug in a USB drive.";
                banner.Kind = InfoBar.Kinds.Info;
            }
            else if (plan.Fresh)
            {
                banner.Text = $"New stick on {plan.Disk.Name} ({Format.Size(plan.Disk.SizeBytes)}): EVERYTHING on it will be erased when you build.";
                banner.Kind = InfoBar.Kinds.Warning;
            }
            else
            {
                banner.Text = $"BootHop stick: {StickReport.Summary(plan.Disk, plan.Opened!)}. Only what you change is written.";
                banner.Kind = InfoBar.Kinds.Success;
            }
        }
        finally { loadingUi = false; }
        if (!editingDetails) ShowDetails(force: true);
        ShowChanges();
        UpdateButtons();
    }

    /// <summary>After a small change (title, default, countdown): everything but the list and details.</summary>
    void RefreshLight()
    {
        ShowChanges();
        UpdateButtons();
    }

    void UpdateButtons()
    {
        var e = Selected;
        bool have = plan != null && !busy;
        bool stick = plan is { Fresh: false };
        foreach (var c in new Control[] { diskBox, refreshButton, list, defaultBox, countdownCheck, titleBox })
            c.Enabled = !busy;
        addButton.Enabled = have;
        removeButton.Enabled = have && e != null;
        upButton.Enabled = have && e != null && plan!.Entries.IndexOf(e) > 0;
        downButton.Enabled = have && e != null && plan!.Entries.IndexOf(e) < plan.Entries.Count - 1;
        countdownSeconds.Enabled = !busy && countdownCheck.Checked;

        // Toolbar: things that act on a stick that's already built need it to be one, with nothing waiting to apply
        bool idleStick = !busy && stick && !plan!.HasChanges;
        tbCheck.Enabled = tbBootMenu.Enabled = tbCopy.Enabled = tbReport.Enabled = idleStick;
        tbNewer.Enabled = !busy && stick && newer.Count > 0;
        tbNewer.Text = newer.Count > 0 ? $"Newer ISOs ({newer.Count})" : "Newer ISOs";
        tbTools.Enabled = have;
        tbDrivers.Enabled = idleStick;
        tbTest.Enabled = have;
        tbErase.Enabled = !busy && stick;
        tbCli.Enabled = !busy;
        if (stick && plan!.HasChanges)
            foreach (var b in new[] { tbCheck, tbBootMenu, tbCopy, tbReport })
                b.ToolTipText = b.ToolTipText.Split("\n(")[0] + "\n(Apply or undo your changes first.)";

        int changes = plan?.Changes().Count ?? 0;
        applyButton.Text = plan == null ? "Build USB"
            : plan.Fresh ? "Erase and build"
            : changes == 0 ? "No changes" : $"Apply {changes} change{(changes == 1 ? "" : "s")}";
        applyButton.Enabled = have && plan!.HasChanges;
        // Erasing the whole drive is shown in the warning colour, applying changes in the accent colour
        Theme.SetKind(applyButton, plan is { Fresh: true } ? "danger" : "accent");

        preview.Display(plan);
        if (plan == null) { spaceLabel.Text = ""; map.Clear(); return; }
        map.Display(plan.Preview(), plan.Disk.SizeBytes);
        var sp = plan.PlanSpace();
        long free = sp.FreeAfter.Sum(f => f.Length);
        spaceLabel.Text = sp.Errors.Count > 0
            ? "⚠ " + sp.Errors[0]
            : $"Free space after this: {Format.Size(free)}" +
              (sp.FreeAfter.Count > 1 ? $" (largest single space {Format.Size(Core.Layout.Largest(sp.FreeAfter))})" : "") +
              (plan.ExistingTools != null && !plan.ToolsChanged ? $"   ·   Tools partition {Format.Size(plan.ExistingTools.Size)}, {Format.Size(plan.ToolsUsedBytes)} used" : "");
        spaceLabel.ForeColor = sp.Errors.Count > 0 ? Theme.Danger : Theme.Text;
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
        // Asked once, when the first ISO has been written: read back now, or leave it to Check stick
        applier.AskCheckNow = context => (bool)Invoke(() => CheckDialog.Ask(this, context));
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
            progressCard.Visible = true;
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
            statusTimer.Stop();
            buildClock.Stop();
            cancelSource?.Dispose();
            cancelSource = null;
            cancelButton.Visible = false;
            applyButton.Visible = true;
            activityLabel.Text = finished ? "Finished" : wasCancelled ? "Cancelled" : $"Stopped: {lastStatus?.Activity}";
            statsLabel.Text = $"{(finished ? "Took" : "After")} {SpeedMeter.Clock(buildClock.Elapsed)}";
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
            SetBusy(false);
            if (closeWhenStopped) BeginInvoke(new Action(Close));
            else OpenSelectedDisk(expectStick: finished || !thePlan.Fresh);   // show what's on the stick now (retrying while Windows catches up)
        }
    }

    // ================================================================= other jobs

    /// <summary>Runs a long job with the progress bar, status lines and a Stop button (no confirmation needed to stop).</summary>
    async Task<bool> RunJob(string stopText, Func<CancellationToken, Task> job, bool canStop = true)
    {
        cancelSource = new CancellationTokenSource();
        var token = cancelSource.Token;
        checkingStick = true;
        cancelButton.Text = stopText;
        cancelButton.Enabled = true;
        cancelButton.Visible = canStop;
        progress.Style = ProgressBarStyle.Blocks;
        progress.Value = 0;
        activityLabel.Text = "Starting...";
        statsLabel.Text = "";
        progressCard.Visible = true;
        applyButton.Visible = false;
        lastStatus = null;
        speed.Reset();
        buildClock.Restart();
        activityClock.Restart();
        statusTimer.Start();
        SetBusy(true);
        try
        {
            await job(token);
            return true;
        }
        catch (OperationCanceledException)
        {
            Log("Stopped.");
            return false;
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
            statsLabel.Text = $"Took {SpeedMeter.Clock(buildClock.Elapsed)}";
            SetBusy(false);
            if (closeWhenStopped) BeginInvoke(new Action(Close));
        }
    }

    void ChooseFolder()
    {
        if (plan == null || busy || Selected is not PlanEntry e) return;
        var existing = plan.Entries.Select(x => GrubConfig.CleanName(x.Folder)).Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        string? name = TextPrompt.Show(this, "Boot menu folder",
            $"Folder for \"{e.MenuName}\" in the boot menu. Leave empty to keep it at the top level." +
            (existing.Count > 0 ? $"\n\nFolders so far: {string.Join(", ", existing)}" : ""), e.Folder);
        if (name == null) return;
        name = GrubConfig.CleanName(name);
        // Same spelling as an existing folder, so they don't end up as two
        e.Folder = existing.FirstOrDefault(x => x.Equals(name, StringComparison.OrdinalIgnoreCase)) ?? (name.Length > 40 ? name[..40] : name);
        Log(e.Folder.Length > 0 ? $"{e.MenuName}: in folder \"{e.Folder}\"." : $"{e.MenuName}: top level of the menu.");
        RefreshAll(e);
    }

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
        }
        catch (Exception ex) { Log("Couldn't copy to the clipboard: " + ex.Message); }
    }

    async void TestCapacity()
    {
        if (plan == null || busy) return;
        var disk = plan.Disk;
        if (MessageBox.Show(this,
                $"Test this drive?\n\n  {disk}\n\nEVERYTHING on it is ERASED. The whole drive is written and read back to check it really " +
                "holds its size (fake drives don't) and every part works. It can take an hour or more on a large or slow drive. " +
                "Afterwards the drive is empty, ready for Build USB.",
                "Test drive?", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            return;
        var test = new CapacityTest();
        test.Log += Log;
        test.Progress += (phase, done, total) => Ui(() =>
        {
            progress.Value = (int)Math.Clamp((phase == "Writing" ? 0 : 50) + 50.0 * done / Math.Max(1, total), 0, 100);
            ShowStatus(new ProgressInfo($"{phase} the test data", $"{Format.Size(done)} of {Format.Size(total)}", true, done, total, done, total));
        });
        CapacityTest.Result? result = null;
        bool ran = await RunJob("Stop test", token => Task.Run(() => result = test.Run(disk, token), token));
        activityLabel.Text = ran ? "Test finished" : "Test stopped";
        if (result != null)
            MessageBox.Show(this, result.Summary, "Drive test", MessageBoxButtons.OK, result.Ok ? MessageBoxIcon.Information : MessageBoxIcon.Error);
        else if (!ran) MessageBox.Show(this, "The test was stopped. The drive has been erased.", "Drive test", MessageBoxButtons.OK, MessageBoxIcon.Information);
        OpenSelectedDisk();
    }

    async void CopyStick()
    {
        if (plan is not { Fresh: false, Opened: not null } p || busy) return;
        var disks = (await Task.Run(DiskService.ListUsbDisks)).Where(d => d.Number != p.Disk.Number).ToList();
        if (disks.Count == 0)
        {
            MessageBox.Show(this, "Plug in the USB drive to copy to, then try again.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        using var dlg = new CopyDialog(p.Opened, disks);
        if (dlg.ShowDialog(this) != DialogResult.OK || dlg.Target is not UsbDisk target) return;
        if (MessageBox.Show(this, $"EVERYTHING on this drive will be erased:\n\n  {target}\n\nThen it becomes a copy of the stick. Continue?",
                "Copy stick?", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            return;
        var applier = new Applier();
        applier.Log += Log;
        applier.Progress += pct => Ui(() => progress.Value = Math.Clamp(pct, 0, 100));
        applier.Status += info => Ui(() => ShowStatus(info));
        var leaveOut = dlg.LeaveOut;
        try
        {
            bool done = await RunJob("Stop copying", token => Task.Run(() => applier.CloneStick(p.Disk, p.Opened, target, leaveOut, token), token));
            activityLabel.Text = done ? "Copy finished" : "Copy stopped";
            if (done) MessageBox.Show(this, $"{target} is now a copy of the stick.\n\nEject both drives safely before removing them.", Text,
                MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            activityLabel.Text = "Copy failed";
            MessageBox.Show(this, "The copy didn't finish:\n\n" + ex.Message + (applier.LogFilePath != null ? $"\n\nLog: {applier.LogFilePath}" : ""),
                Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    async void ShowDriverPacks()
    {
        if (plan is not { Fresh: false, Opened: not null } p || busy) return;
        if (p.Opened.Manifest.ToolsPartitionGuid is not string toolsGuid)
        {
            MessageBox.Show(this, "Driver packs are kept on the stick's tools partition, and this stick doesn't have one.\n\n" +
                                  "Make one first (each model's pack takes about 1 to 4 GB), apply it, then open Driver packs again.",
                Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            ChooseTools();
            return;
        }
        DriverStore store;
        long free;
        SetBusy(true);
        ShowWorking("Reading the driver packs on the stick...");
        try
        {
            (store, free) = await Task.Run(() =>
            {
                var t = DiskService.EnsureLetter(p.Disk.Number, toolsGuid);
                string root = t.Letter + @":\";
                return (DriverPacks.Load(root), new DriveInfo(root).AvailableFreeSpace);
            });
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "The tools partition couldn't be read:\n\n" + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        finally { HideWorking(); SetBusy(false); }

        var hookless = p.Opened.Manifest.Entries.Where(e => e.IsWindows && !e.DriverHooks).ToList();
        using var dlg = new DriverPacksDialog(store, free, hookless);
        if (dlg.ShowDialog(this) != DialogResult.OK || !dlg.Changes.Any) return;
        var changes = dlg.Changes;
        var applier = new Applier();
        applier.Log += Log;
        applier.Progress += pct => Ui(() => progress.Value = Math.Clamp(pct, 0, 100));
        applier.Status += info => Ui(() => ShowStatus(info));
        try
        {
            bool done = await RunJob("Stop", token => Task.Run(() => applier.ApplyDrivers(p.Disk, p.Opened, changes, token), token));
            activityLabel.Text = done ? "Driver packs updated" : "Stopped";
            if (done) MessageBox.Show(this, "The driver packs on the stick are up to date.\n\nEject the USB drive safely before removing it.", Text,
                MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            activityLabel.Text = "Driver packs: failed";
            ShowLog(true);
            MessageBox.Show(this, "The driver packs couldn't be changed:\n\n" + ex.Message + (applier.LogFilePath != null ? $"\n\nLog: {applier.LogFilePath}" : ""),
                Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally { OpenSelectedDisk(expectStick: true); }
    }

    async void ShowNewer()
    {
        if (plan == null || busy || newer.Count == 0) return;
        using var dlg = new NewerDialog(newer);
        if (dlg.ShowDialog(this) != DialogResult.OK || dlg.Chosen is not NewerIso n) return;
        var entry = plan.Entries.FirstOrDefault(x => x.Id == n.EntryId && x.Existing != null);
        if (entry == null) return;
        using var folder = new FolderBrowserDialog { Description = "Where to save the downloaded ISO (on this PC, not the stick)", UseDescriptionForTitle = true,
            InitialDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads") };
        if (folder.ShowDialog(this) != DialogResult.OK) return;
        string dest = Path.Combine(folder.SelectedPath, n.FileName);
        if (DiskService.DiskOf(dest, await Task.Run(DiskService.DiskNumbersByLetter)) == plan.Disk.Number)
        {
            MessageBox.Show(this, "Save it on this PC, not on the stick being changed.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if (!File.Exists(dest))
        {
            Log($"Downloading {n.DownloadUrl}");
            var sw = Stopwatch.StartNew();
            try
            {
                bool done = await RunJob("Stop download", token => OnlineService.Download(n.DownloadUrl, dest, (got, total) => Ui(() =>
                {
                    if (total > 0) progress.Value = (int)Math.Clamp(100.0 * got / total, 0, 100);
                    ShowStatus(new ProgressInfo($"Downloading {n.FileName}", n.DownloadUrl, true, got, Math.Max(total, got), got, Math.Max(total, got)));
                }), token));
                activityLabel.Text = done ? "Download finished" : "Download stopped";
                if (!done) return;
            }
            catch (Exception ex)
            {
                activityLabel.Text = "Download failed";
                MessageBox.Show(this, "The download didn't finish:\n\n" + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
        }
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
            Log($"{entry.MenuName}: will be replaced with {iso.FileName}. Click Apply changes.");
        }
        finally { SetBusy(false); RefreshAll(entry); }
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
        progressCard.Visible = true;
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
        if (plan is not { Fresh: false, Opened: not null } p || busy) return;
        string written = string.IsNullOrEmpty(p.Opened.Manifest.ToolVersion) ? "an earlier version" : "version " + p.Opened.Manifest.ToolVersion;
        if (MessageBox.Show(this,
                $"Update the boot menu on this stick?\n\n  {p.Disk}\n\nIts boot menu and boot files were written by {written}; " +
                $"they'll be replaced with version {UpdateService.CurrentVersion}'s. The ISOs, their names, order, default " +
                "and countdown stay as they are.",
                "Update boot menu?", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            return;

        var applier = new Applier();
        applier.Log += Log;
        applier.Progress += pct => Ui(() => progress.Value = Math.Clamp(pct, 0, 100));
        applier.Status += info => Ui(() => ShowStatus(info));
        try
        {
            await RunJob("", _ => Task.Run(() => applier.UpdateBootMenu(p.Disk, p.Opened)), canStop: false);
            activityLabel.Text = "Boot menu updated";
            MessageBox.Show(this, "The boot menu is up to date.\n\nEject the USB drive safely before removing it.", Text,
                MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            activityLabel.Text = "Boot menu update failed";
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
        Theme.ApplyWindow(form);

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
                "Updating restarts BootHop, and changes you haven't applied are lost.\n\nUpdate now?",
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
