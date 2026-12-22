using System.Drawing.Drawing2D;
using MultiBootUSB.Core;
using MultiBootUSB.Updates;

namespace MultiBootUSB.Gui;

/// <summary>The pages of the main window: Stick, ISOs, Boot Menu, Drivers, Tools, Check, Copy & Test, Activity and Settings.</summary>
public partial class MainForm
{
    readonly List<CommandBar> commandBars = new();

    // Stick
    CmdButton cmdCheck = null!, cmdUpdateMenu = null!, cmdNewer = null!, cmdReport = null!, cmdErase = null!;
    readonly SpaceRing ring = new() { Anchor = AnchorStyles.Left };
    readonly Legend ringLegend = new() { Vertical = true, Dock = DockStyle.Fill };
    readonly InfoList health = new() { Dock = DockStyle.Fill };
    readonly PartitionMap map = new() { Dock = DockStyle.Top, Height = 40 };
    readonly Legend mapLegend = new() { Dock = DockStyle.Top };
    readonly Label spaceNote = new() { Dock = DockStyle.Top, AutoSize = false, Height = 26, TextAlign = ContentAlignment.MiddleLeft };

    // ISOs
    CmdButton cmdAdd = null!, cmdDownload = null!, cmdFolder = null!, cmdUp = null!, cmdDown = null!, cmdNewer2 = null!;
    readonly IsoList isoList = new() { Dock = DockStyle.Fill };
    readonly Card inspector = new("") { Dock = DockStyle.Fill, Padding = new Padding(18, 16, 18, 12), Margin = new Padding(12, 0, 0, 0) };
    readonly InspectorHeader inspectorHead = new() { Dock = DockStyle.Top };
    readonly TabStrip inspectorTabs = new() { Dock = DockStyle.Top };
    readonly Panel inspectorBody = new() { Dock = DockStyle.Fill, AutoScroll = true, Padding = new Padding(0, 10, 0, 0) };
    readonly Panel isoMain = new() { Dock = DockStyle.Fill };
    readonly Panel newStickPanel = new() { Dock = DockStyle.Fill, Visible = false };
    readonly DropZone dropZone = new() { Dock = DockStyle.Fill, AllowDrop = true };
    readonly TextBox newTitleBox = new() { Width = 220, MaxLength = 60 };
    readonly Label newToolsLabel = new() { AutoSize = true };
    readonly Label newStickNote = new() { AutoSize = true };
    PlanEntry? detailsFor;
    string detailsTab = "General";
    bool editingDetails;   // typing in the details: refresh everything else, not the details themselves

    // Boot Menu
    readonly BootMenuPreview preview = new() { Dock = DockStyle.Fill, Editable = true };
    readonly TextBox titleBox = new() { MaxLength = 60, Dock = DockStyle.Top };
    readonly ComboBox defaultBox = new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Top };
    readonly NumericUpDown countdownSeconds = new() { Minimum = 0, Maximum = 600, Value = 10, Width = 64 };
    readonly ToggleSwitch countdownToggle = new();
    CmdButton cmdUpdateMenu2 = null!, cmdMenuFolder = null!;

    // Drivers
    CmdButton cmdApplyDrivers = null!, cmdReadDrivers = null!;
    DriverStore? driverStore;
    long driverFree;
    DriverChanges driverChanges = new();
    List<DriverPackInfo>? catalog;
    readonly ListView onStickList = PackList(("Model", 230), ("Maker", 70), ("Windows", 90), ("Size", 70), ("", 80));
    readonly ListView resultsList = PackList(("Model", 230), ("Maker", 70), ("Windows", 100), ("Released", 80), ("Size", 70));
    readonly TextBox searchBox = new() { PlaceholderText = "Model, e.g. Latitude 5440, EliteBook 840 G8, ThinkPad T14", Dock = DockStyle.Fill };
    readonly Label searchStatus = new() { AutoSize = true, Dock = DockStyle.Top, Padding = new Padding(0, 6, 0, 6) };
    readonly ToggleSwitch storageToggle = new(), wuToggle = new();
    readonly CheckedListBox hookList = new() { CheckOnClick = true, Dock = DockStyle.Fill, BorderStyle = BorderStyle.None };
    readonly Label driverSpace = new() { AutoSize = true, Dock = DockStyle.Top, Padding = new Padding(0, 8, 0, 0) };
    readonly Panel driversMain = new() { Dock = DockStyle.Fill };
    readonly Panel driversMessage = new() { Dock = DockStyle.Fill, Visible = false };
    readonly Label driversMessageText = new() { AutoSize = true, MaximumSize = new Size(620, 0) };
    readonly Button driversMessageButton = new() { AutoSize = true };
    Card hookCard = null!;
    bool loadingDrivers;

    // Tools
    CmdButton cmdToolsMax = null!, cmdToolsRemove = null!;
    readonly ToggleSwitch toolsToggle = new();
    readonly NumericUpDown toolsSize = new() { DecimalPlaces = 1, Increment = 0.5m, Width = 80 };
    readonly TrackBar toolsSlider = new() { TickStyle = TickStyle.None, Dock = DockStyle.Top, Height = 34 };
    readonly Label toolsRange = new() { AutoSize = true, Margin = new Padding(8, 7, 0, 0) };
    readonly Label toolsGuide = new() { AutoSize = true, Dock = DockStyle.Top, Padding = new Padding(0, 10, 0, 0) };
    readonly ListView toolsList = PackList(("Folder", 260), ("Size", 90));
    List<(string Name, long Bytes)>? toolsContents;
    string? toolsReason;
    bool loadingTools;
    const decimal GiB = 1024m * 1024 * 1024;

    // Check
    CmdButton cmdCheck2 = null!, cmdReport2 = null!;
    readonly ListView checkList = PackList(("", 34), ("ISO", 300), ("Result", 260), ("When", 140));
    readonly Card checkCard = new("Last Check") { Dock = DockStyle.Fill };
    readonly Label secureText = new() { AutoSize = true, Dock = DockStyle.Top };
    readonly Label secureWarn = new() { AutoSize = true, Dock = DockStyle.Top, Padding = new Padding(0, 4, 0, 0) };

    // Copy & Test
    readonly ComboBox copyTarget = new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Top };
    readonly CheckedListBox copyEntries = new() { CheckOnClick = true, Dock = DockStyle.Fill, BorderStyle = BorderStyle.None };
    readonly Label copyNeeds = new() { AutoSize = true, Margin = new Padding(10, 9, 3, 0) };
    readonly Button copyButton = new() { Text = "Copy", AutoSize = true };
    readonly ComboBox testTarget = new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Top };
    readonly Button testButton = new() { Text = "Test", AutoSize = true };
    bool loadingCopy;

    // Activity
    readonly StatCard statDone = new("Done"), statLeft = new("Left"), statSpeed = new("Speed"), statTime = new("Elapsed");
    readonly StepList stepList = new() { Dock = DockStyle.Fill };
    readonly PartitionMap activityMap = new() { Dock = DockStyle.Top, Height = 40 };
    CommandBar activityNote = null!;
    readonly System.Diagnostics.Stopwatch activityDrawn = new();

    // Settings
    readonly ToggleSwitch updatesToggle = new();
    readonly ComboBox themeBox = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 170, Items = { "Windows", "Light", "Dark" } };
    readonly Label versionText = new() { AutoSize = true };
    readonly Button updateNowButton = new() { Text = "Update Now", AutoSize = true, Visible = false };

    static ListView PackList(params (string Name, int Width)[] cols)
    {
        var lv = new ListView { View = View.Details, FullRowSelect = true, HideSelection = false, Dock = DockStyle.Fill, MultiSelect = true };
        foreach (var (n, w) in cols) lv.Columns.Add(n, w);
        // The widest column (the name) takes whatever the others leave, so there's never a sideways scrollbar
        lv.Tag = cols.Select((c, i) => (c.Width, i)).Max().i;
        lv.Resize += (_, _) => FitLists(lv.Parent!);
        return lv;
    }

    int S(int v) => LogicalToDeviceUnits(v);

    // ================================================================= building the pages

    /// <summary>A page: its title, the command bar (or a line of description) and the content under them.</summary>
    Panel Page(string key, string title, CommandBar bar, Control content)
    {
        var page = new Panel { Dock = DockStyle.Fill, Visible = false };
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Margin = new Padding(0), Padding = new Padding(0) };
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, S(48)));
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, S(42)));
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, S(14)));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var head = new Label { Text = title, UseMnemonic = false, AutoSize = false, Dock = DockStyle.Fill, Font = new Font(Theme.Title.FontFamily, 17f, FontStyle.Bold), TextAlign = ContentAlignment.TopLeft, Margin = new Padding(0) };
        bar.Dock = DockStyle.Fill;
        bar.Margin = new Padding(0);
        content.Dock = DockStyle.Fill;
        content.Margin = new Padding(0);
        grid.Controls.Add(head, 0, 0);
        grid.Controls.Add(bar, 0, 1);
        grid.Controls.Add(new Panel { Margin = new Padding(0) }, 0, 2);
        grid.Controls.Add(content, 0, 3);
        page.Controls.Add(grid);
        pages[key] = page;
        pageHost.Controls.Add(page);
        commandBars.Add(bar);
        return page;
    }

    static TableLayoutPanel Columns(params (SizeType Type, float Size)[] cols)
    {
        var t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = cols.Length, RowCount = 1, Margin = new Padding(0), Padding = new Padding(0) };
        foreach (var (type, size) in cols) t.ColumnStyles.Add(new ColumnStyle(type, size));
        t.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        return t;
    }

    static TableLayoutPanel Rows(params (SizeType Type, float Size)[] rows)
    {
        var t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = rows.Length, Margin = new Padding(0), Padding = new Padding(0) };
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        foreach (var (type, size) in rows) t.RowStyles.Add(new RowStyle(type, size));
        return t;
    }

    Card NewCard(string title, Padding? m = null)
    {
        var c = new Card(title) { Dock = DockStyle.Fill, Margin = m ?? new Padding(0, 0, 0, S(12)) };
        if (title.Length == 0) c.Padding = new Padding(16, 14, 16, 12);
        else c.Padding = new Padding(16, 40, 16, 12);
        return c;
    }

    static Label Key(string t) => new() { Text = t, AutoSize = true, ForeColor = Theme.TextDim, Padding = new Padding(0, 8, 0, 3), Dock = DockStyle.Top };
    static Label Dim(string t) => new() { Text = t, AutoSize = true, ForeColor = Theme.TextDim, Dock = DockStyle.Top };

    /// <summary>Wraps a label to the width of the card it's in.</summary>
    static Label Wrap(Label l, Control card)
    {
        card.Resize += (_, _) => l.MaximumSize = new Size(Math.Max(100, card.ClientSize.Width - card.Padding.Horizontal), 0);
        return l;
    }

    /// <summary>The name column of each list takes the width the others leave (lists on hidden pages miss their resize).</summary>
    static void FitLists(Control root)
    {
        foreach (Control c in root.Controls)
        {
            if (c is ListView lv && lv.Tag is int main && lv.Columns.Count > main && lv.ClientSize.Width > 0)
            {
                // The other columns keep their widths unless that would leave the name too narrow; then all shrink together
                if (lv.Columns[0].Tag is not int[] wanted)
                    lv.Columns[0].Tag = wanted = lv.Columns.Cast<ColumnHeader>().Select(h => h.Width).ToArray();
                int avail = lv.ClientSize.Width - 2;
                int others = wanted.Where((w, i) => i != main).Sum();
                double scale = others > 0 && avail - others < wanted[main] * 0.6 ? Math.Max(0.4, (avail - wanted[main] * 0.6) / others) : 1;
                int used = 0;
                for (int i = 0; i < lv.Columns.Count; i++)
                    if (i != main) { lv.Columns[i].Width = (int)(wanted[i] * scale); used += lv.Columns[i].Width; }
                lv.Columns[main].Width = Math.Max(60, avail - used);
            }
            FitLists(c);
        }
    }

    void BuildPages()
    {
        BuildStick();
        BuildIsos();
        BuildMenu();
        BuildDrivers();
        BuildTools();
        BuildCheck();
        BuildCopyTest();
        BuildActivity();
        BuildSettings();
    }

    void BuildStick()
    {
        var bar = new CommandBar();
        cmdCheck = bar.Add("Check", "shield", CheckStick, primary: true, "Reads everything on the stick back and compares it with what was written,\nto catch a failing USB drive before you need it.", tips);
        cmdUpdateMenu = bar.Add("Update Boot Menu", "refresh", UpdateBootMenu, false, "Rewrites only the stick's boot menu and boot files with this version's.\nNo ISO is touched; takes a few seconds.", tips);
        cmdNewer = bar.Add("Newer", "download", ShowNewer, false, "Newer releases of Ubuntu, Mint, Fedora or Debian ISOs on this stick", tips);
        cmdReport = bar.Add("Report", "doc", SaveReport, false, "A printable page of what's on the stick: ISOs, versions, checksums, sizes, last check", tips);
        bar.Separator();
        cmdErase = bar.Add("Erase...", "trash", StartFresh, false, "Start a new stick on this drive (nothing is erased until you build)", tips);

        var top = Columns((SizeType.Percent, 55), (SizeType.Percent, 45));
        var space = NewCard("Space", new Padding(0, 0, S(12), S(12)));
        var spaceGrid = Columns((SizeType.Absolute, S(176)), (SizeType.Percent, 100));
        ring.Size = new Size(S(150), S(150));
        spaceGrid.Controls.Add(ring, 0, 0);
        var legendHolder = new Panel { Dock = DockStyle.Fill, Padding = new Padding(0, S(28), 0, 0) };
        legendHolder.Controls.Add(ringLegend);
        spaceGrid.Controls.Add(legendHolder, 1, 0);
        space.Controls.Add(spaceGrid);
        var healthCard = NewCard("Health");
        healthCard.Controls.Add(health);
        top.Controls.Add(space, 0, 0);
        top.Controls.Add(healthCard, 1, 0);

        var layoutCard = NewCard("Layout");
        layoutCard.Controls.Add(spaceNote);
        layoutCard.Controls.Add(mapLegend);
        layoutCard.Controls.Add(new Panel { Dock = DockStyle.Top, Height = S(8) });
        layoutCard.Controls.Add(map);
        mapLegend.Height = S(24);
        map.BlockClicked += MapClicked;

        var content = Rows((SizeType.Absolute, S(300)), (SizeType.Absolute, S(170)), (SizeType.Percent, 100));
        content.Controls.Add(top, 0, 0);
        content.Controls.Add(layoutCard, 0, 1);
        Page("Stick", "Stick", bar, content);
    }

    void BuildIsos()
    {
        var bar = new CommandBar();
        cmdAdd = bar.Add("Add Image", "plus", AddIsos, primary: true, "Add .iso, .img, .bin, .vhd or .vhdx files (or drag them onto the window)", tips);
        cmdDownload = bar.Add("Download ISO", "download", DownloadIso, false, "Download Ubuntu, Mint, Debian, Fedora or Memtest86+, check it and add it", tips);
        cmdFolder = bar.Add("New Folder", "folderplus", ChooseFolder, false, "Put the selected ISO in a boot menu folder", tips);
        bar.Separator();
        cmdUp = bar.Add("Up", "up", () => MoveSelected(-1), false, "Move the selected ISO up the boot menu", tips);
        cmdDown = bar.Add("Down", "down", () => MoveSelected(+1), false, "Move the selected ISO down the boot menu", tips);
        bar.Separator();
        cmdNewer2 = bar.Add("Newer", "download", ShowNewer, false, "Newer releases of Ubuntu, Mint, Fedora or Debian ISOs on this stick", tips);

        var main = Columns((SizeType.Percent, 100), (SizeType.Absolute, S(420)));
        main.Controls.Add(isoList, 0, 0);
        inspector.Controls.Add(inspectorBody);
        inspector.Controls.Add(inspectorTabs);
        inspector.Controls.Add(inspectorHead);
        main.Controls.Add(inspector, 1, 0);
        isoMain.Controls.Add(main);

        // A new stick with nothing on it yet: a big place to drop ISOs, the tools size and the menu's title
        var addButton = new Button { Text = "+ Add Image", AutoSize = true };
        Theme.SetKind(addButton, "accent");
        addButton.Click += (_, _) => AddIsos();
        dropZone.Controls.Add(addButton);
        dropZone.Button = addButton;
        var bottom = Columns((SizeType.Percent, 50), (SizeType.Percent, 50));
        bottom.Height = S(78);
        bottom.Dock = DockStyle.Bottom;
        var toolsCard = NewCard("", new Padding(0, S(12), S(12), 0));
        var toolsRow = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false };
        var toolsButton = new Button { Text = "Choose Size", AutoSize = true };
        toolsButton.Click += (_, _) => ShowPage("Tools");
        toolsRow.Controls.Add(new Label { Text = "Tools", AutoSize = true, Font = Theme.Strong, Margin = new Padding(0, 9, 16, 0) });
        newToolsLabel.Margin = new Padding(0, 9, 16, 0);
        toolsRow.Controls.Add(newToolsLabel);
        toolsRow.Controls.Add(toolsButton);
        toolsCard.Controls.Add(toolsRow);
        var titleCard = NewCard("", new Padding(0, S(12), 0, 0));
        var titleRow = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false };
        titleRow.Controls.Add(new Label { Text = "Menu Title", AutoSize = true, Font = Theme.Strong, Margin = new Padding(0, 9, 16, 0) });
        newTitleBox.Margin = new Padding(0, 5, 0, 0);
        titleRow.Controls.Add(newTitleBox);
        titleCard.Controls.Add(titleRow);
        bottom.Controls.Add(toolsCard, 0, 0);
        bottom.Controls.Add(titleCard, 1, 0);
        newStickPanel.Controls.Add(dropZone);
        newStickPanel.Controls.Add(bottom);

        var content = new Panel { Dock = DockStyle.Fill };
        content.Controls.Add(isoMain);
        content.Controls.Add(newStickPanel);
        Page("ISOs", "ISOs", bar, content);

        isoList.SelectionChanged += () => { if (!loadingUi) { ShowDetails(); UpdateButtons(); } };
        isoList.Reordered += Reorder;
        isoList.MoreClicked += (e, at) => ShowIsoMenu(e, at);
        isoList.Activated += _ => FocusName();
        inspectorTabs.Changed += t => { detailsTab = t; ShowDetails(force: true); };
        inspectorHead.MoreClicked += at => { if (Selected is PlanEntry e) ShowIsoMenu(e, at); };
        newTitleBox.TextChanged += (_, _) =>
        {
            if (loadingUi || plan == null) return;
            plan.MenuTitle = newTitleBox.Text;
            RefreshLight();
        };
    }

    void ShowIsoMenu(PlanEntry e, Point screen)
    {
        if (plan == null) return;
        var menu = new ContextMenuStrip { Renderer = new Theme.Renderer(), ShowImageMargin = false, Font = Font };
        menu.Items.Add("Rename", null, (_, _) => FocusName());
        if (plan.EffectiveDefault != e.Id) menu.Items.Add("Set as Default", null, (_, _) => { plan.DefaultEntryId = e.Id; RefreshAll(e); });
        menu.Items.Add("Move to Folder...", null, (_, _) => ChooseFolder());
        menu.Items.Add(e.IsReplace ? "Undo Replace" : "Replace...", null, (_, _) => ReplaceSelected());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Move Up", null, (_, _) => MoveSelected(-1));
        menu.Items.Add("Move Down", null, (_, _) => MoveSelected(+1));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Remove", null, (_, _) => RemoveSelected());
        foreach (ToolStripItem i in menu.Items) i.Enabled = !busy;
        menu.Closed += (_, _) => BeginInvoke(new Action(menu.Dispose));
        menu.Show(screen);
    }

    void BuildMenu()
    {
        var bar = new CommandBar();
        cmdUpdateMenu2 = bar.Add("Update Boot Menu", "refresh", UpdateBootMenu, false, "Rewrites only the stick's boot menu and boot files with this version's.\nNo ISO is touched; takes a few seconds.", tips);
        bar.Separator();
        cmdMenuFolder = bar.Add("New Folder", "folderplus", () => { if (Selected != null) ChooseFolder(); else ShowPage("ISOs"); }, false, "Put the selected ISO in a boot menu folder", tips);

        var main = Columns((SizeType.Percent, 100), (SizeType.Absolute, S(300)));
        var holder = new RoundedHolder { Dock = DockStyle.Fill, Margin = new Padding(0, 0, S(12), 0), Fill = Color.FromArgb(20, 23, 29) };
        holder.Controls.Add(preview);
        holder.Padding = new Padding(S(6));
        preview.Font = new Font(FontFamily.GenericMonospace, 11f);
        main.Controls.Add(holder, 0, 0);

        var side = Rows((SizeType.AutoSize, 0), (SizeType.Percent, 100));
        var card = NewCard("");
        card.AutoSize = true;
        card.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        card.Dock = DockStyle.Top;
        var stack = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1 };
        stack.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        titleBox.Margin = new Padding(0);
        defaultBox.Margin = new Padding(0);
        stack.Controls.Add(Key("Title"));
        stack.Controls.Add(titleBox);
        stack.Controls.Add(Key("Default"));
        stack.Controls.Add(defaultBox);
        stack.Controls.Add(Key("Countdown"));
        var row = new TableLayoutPanel { AutoSize = true, ColumnCount = 3, Dock = DockStyle.Top, Margin = new Padding(0) };
        row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        countdownSeconds.Margin = new Padding(0);
        row.Controls.Add(countdownSeconds, 0, 0);
        row.Controls.Add(new Label { Text = "seconds", AutoSize = true, Margin = new Padding(8, 5, 0, 0) }, 1, 0);
        countdownToggle.Margin = new Padding(0, 3, 0, 0);
        tips.SetToolTip(countdownToggle, "On: the default starts by itself after the countdown. Off: the menu waits for a choice.");
        row.Controls.Add(countdownToggle, 2, 0);
        stack.Controls.Add(row);
        card.Controls.Add(stack);
        card.Height = stack.GetPreferredSize(Size.Empty).Height + card.Padding.Vertical;
        side.Controls.Add(card, 0, 0);
        var hint = Dim("Drag to reorder · Double-click to rename");
        hint.Padding = new Padding(2, 0, 0, 0);
        side.Controls.Add(hint, 0, 1);
        main.Controls.Add(side, 1, 0);
        Page("Boot Menu", "Boot Menu", bar, main);

        titleBox.TextChanged += (_, _) =>
        {
            if (loadingUi || plan == null) return;
            plan.MenuTitle = titleBox.Text;
            RefreshLight();
        };
        defaultBox.SelectedIndexChanged += (_, _) =>
        {
            if (loadingUi || plan == null || defaultBox.SelectedItem is not DefaultItem d) return;
            plan.DefaultEntryId = d.Entry.Id;
            RefreshLight();
        };
        countdownToggle.CheckedChanged += (_, _) => MenuOptionsChanged();
        countdownSeconds.ValueChanged += (_, _) => MenuOptionsChanged();
        preview.EntryClicked += e => Select(e);
        preview.EntryMoved += (a, b) => Reorder(a, b);
        preview.EntryRename += (e, folder) => { if (folder) RenameFolder(GrubConfig.CleanName(e.Folder)); else RenameEntry(e); };
    }

    record DefaultItem(PlanEntry Entry)
    {
        public override string ToString() => GrubConfig.CleanName(Entry.MenuName);
    }

    void MenuOptionsChanged()
    {
        if (loadingUi || plan == null) return;
        countdownSeconds.Enabled = countdownToggle.Checked && !busy;
        plan.TimeoutSeconds = countdownToggle.Checked ? (int)countdownSeconds.Value : null;
        RefreshLight();
    }

    void BuildDrivers()
    {
        var bar = new CommandBar();
        cmdApplyDrivers = bar.Add("Apply Driver Changes", "into", ApplyDriverChanges, primary: true,
            "Downloads and adds the packs chosen, removes the ones taken off, and sets the options below, on the stick's tools partition", tips);
        cmdReadDrivers = bar.Add("Read Again", "refresh", () => { driverStore = null; driverChanges = new(); RefreshPage("Drivers"); }, false, "Read the driver packs on the stick again (undoes changes not applied)", tips);

        var main = Columns((SizeType.Percent, 50), (SizeType.Percent, 50));
        var left = Rows((SizeType.Percent, 55), (SizeType.Absolute, S(150)), (SizeType.Percent, 45));
        var stickCard = NewCard("On Stick", new Padding(0, 0, S(12), S(12)));
        var removeButton = new Button { Text = "Remove", AutoSize = true, Dock = DockStyle.Bottom };
        removeButton.Click += (_, _) => RemoveSelectedPacks();
        var removeRow = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(0, 8, 0, 0) };
        removeRow.Controls.Add(removeButton);
        removeRow.Controls.Add(driverSpace);
        driverSpace.Dock = DockStyle.None;
        driverSpace.Margin = new Padding(12, 8, 0, 0);
        stickCard.Controls.Add(onStickList);
        stickCard.Controls.Add(removeRow);
        left.Controls.Add(stickCard, 0, 0);

        var everyCard = NewCard("For Every PC", new Padding(0, 0, S(12), S(12)));
        var everyGrid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2 };
        everyGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        everyGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        Control TwoLine(string a, string b)
        {
            var p = new Panel { Dock = DockStyle.Fill, Height = S(44), Margin = new Padding(0, 2, 0, 2) };
            p.Controls.Add(new Label { Text = b, AutoSize = true, ForeColor = Theme.TextDim, Dock = DockStyle.Top });
            p.Controls.Add(new Label { Text = a, AutoSize = true, Font = Theme.Strong, Dock = DockStyle.Top });
            return p;
        }
        everyGrid.Controls.Add(TwoLine("Intel Storage", $"RST / VMD {DriverPacks.RstVersion}, so Setup can see the disk"), 0, 0);
        everyGrid.Controls.Add(storageToggle, 1, 0);
        everyGrid.Controls.Add(TwoLine("Windows Update", "Gets missing drivers after install"), 0, 1);
        everyGrid.Controls.Add(wuToggle, 1, 1);
        tips.SetToolTip(storageToggle, "Intel RST/VMD storage drivers, so Windows Setup can see the disk on PCs with Intel VMD turned on.\n" +
                                       $"Downloaded from Intel (version {DriverPacks.RstVersion} or newer, 12th to 15th Gen; checked against Intel's SHA-512 or signature).");
        tips.SetToolTip(wuToggle, "A scheduled task searches Windows Update after start-up and removes itself once it has worked.\n" +
                                  "It logs to C:\\Windows\\Setup\\Scripts\\BootHop-drivers.log.");
        everyCard.Controls.Add(everyGrid);
        left.Controls.Add(everyCard, 0, 1);

        hookCard = NewCard("Older Windows Installers", new Padding(0, 0, S(12), 0));
        hookCard.Controls.Add(hookList);
        var hookNote = Dim("Ticked ones get the driver step added to their Setup (about a minute each).");
        hookNote.Padding = new Padding(0, 0, 0, 6);
        hookCard.Controls.Add(hookNote);
        left.Controls.Add(hookCard, 0, 2);
        main.Controls.Add(left, 0, 0);

        var searchCard = NewCard("Dell · HP · Lenovo", new Padding(0));
        var searchRow = new TableLayoutPanel { Dock = DockStyle.Top, Height = S(34), ColumnCount = 2 };
        searchRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        searchRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var searchButton = new Button { Text = "Search", AutoSize = true, Margin = new Padding(8, 0, 0, 0) };
        searchRow.Controls.Add(searchBox, 0, 0);
        searchRow.Controls.Add(searchButton, 1, 0);
        var addRow = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(0, 8, 0, 0) };
        var addPack = new Button { Text = "Add to Stick", AutoSize = true, Enabled = false };
        addRow.Controls.Add(addPack);
        searchCard.Controls.Add(resultsList);
        searchCard.Controls.Add(searchStatus);
        searchCard.Controls.Add(searchRow);
        searchCard.Controls.Add(addRow);
        main.Controls.Add(searchCard, 1, 0);
        driversMain.Controls.Add(main);

        var msgStack = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, Dock = DockStyle.Fill, WrapContents = false };
        msgStack.Controls.Add(driversMessageText);
        driversMessageButton.Margin = new Padding(0, 12, 0, 0);
        msgStack.Controls.Add(driversMessageButton);
        var msgCard = NewCard("");
        msgCard.Dock = DockStyle.Top;
        msgCard.Height = S(140);
        msgCard.Controls.Add(msgStack);
        driversMessage.Controls.Add(msgCard);

        var content = new Panel { Dock = DockStyle.Fill };
        content.Controls.Add(driversMain);
        content.Controls.Add(driversMessage);
        Page("Drivers", "Drivers", bar, content);

        searchButton.Click += async (_, _) => await SearchPacks();
        searchBox.KeyDown += async (_, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; await SearchPacks(); } };
        resultsList.SelectedIndexChanged += (_, _) => addPack.Enabled = resultsList.SelectedItems.Count > 0 && !busy;
        resultsList.DoubleClick += (_, _) => AddSelectedPacks();
        addPack.Click += (_, _) => AddSelectedPacks();
        onStickList.SelectedIndexChanged += (_, _) => removeButton.Enabled = onStickList.SelectedItems.Count > 0;
        storageToggle.CheckedChanged += (_, _) => DriverOptionsChanged();
        wuToggle.CheckedChanged += (_, _) => DriverOptionsChanged();
        hookList.ItemCheck += (_, _) => BeginInvoke(new Action(DriverOptionsChanged));
        driversMessageButton.Click += (_, _) => ShowPage("Tools");
    }

    void BuildTools()
    {
        var bar = new CommandBar();
        cmdToolsMax = bar.Add("Use All Free Space", "expand", () => SetToolsSize(toolsSize.Maximum), false, "Make the tools partition as big as the space left at the end of the stick", tips);
        bar.Separator();
        cmdToolsRemove = bar.Add("Remove Tools...", "trash", () => { toolsToggle.Checked = false; }, false, "No tools partition (its files are deleted when you apply)", tips);

        var main = Columns((SizeType.Percent, 50), (SizeType.Percent, 50));
        var sizeCard = NewCard("Size", new Padding(0, 0, S(12), 0));
        var stack = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1 };
        stack.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        var onRow = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, Margin = new Padding(0, 0, 0, 6) };
        onRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        onRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        onRow.Controls.Add(new Label { Text = "Tools Partition", AutoSize = true, Font = Theme.Strong, Margin = new Padding(0, 2, 0, 0) }, 0, 0);
        onRow.Controls.Add(toolsToggle, 1, 0);
        tips.SetToolTip(toolsToggle, "An exFAT partition at the end of the stick for your own files and portable tools (shows in Explorer as TOOLS)");
        stack.Controls.Add(onRow);
        var sizeRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 4, 0, 0) };
        sizeRow.Controls.Add(toolsSize);
        sizeRow.Controls.Add(new Label { Text = "GB", AutoSize = true, Margin = new Padding(4, 7, 0, 0) });
        sizeRow.Controls.Add(toolsRange);
        stack.Controls.Add(sizeRow);
        stack.Controls.Add(toolsSlider);
        toolsGuide.MaximumSize = new Size(S(560), 0);
        stack.Controls.Add(toolsGuide);
        stack.Controls.Add(Dim("exFAT · Shows in Explorer as TOOLS · Shrinks if an ISO needs the room"));
        sizeCard.Controls.Add(stack);
        main.Controls.Add(sizeCard, 0, 0);
        var contentsCard = NewCard("Contents", new Padding(0));
        contentsCard.Controls.Add(toolsList);
        main.Controls.Add(contentsCard, 1, 0);
        var wrap = Rows((SizeType.Absolute, S(380)), (SizeType.Percent, 100));
        wrap.Controls.Add(main, 0, 0);
        Page("Tools", "Tools", bar, wrap);

        toolsToggle.CheckedChanged += (_, _) => ToolsChanged();
        toolsSlider.Scroll += (_, _) =>
        {
            if (loadingTools) return;
            loadingTools = true;
            toolsSize.Value = Math.Clamp(toolsSlider.Value / 2m, toolsSize.Minimum, toolsSize.Maximum);
            loadingTools = false;
            ToolsChanged();
        };
        toolsSize.ValueChanged += (_, _) =>
        {
            if (loadingTools) return;
            loadingTools = true;
            toolsSlider.Value = Math.Clamp((int)Math.Round(toolsSize.Value * 2), toolsSlider.Minimum, toolsSlider.Maximum);
            loadingTools = false;
            ToolsChanged();
        };
    }

    void BuildCheck()
    {
        var bar = new CommandBar();
        cmdCheck2 = bar.Add("Check Stick", "shield", CheckStick, primary: true, "Reads everything on the stick back and compares it with what was written", tips);
        cmdReport2 = bar.Add("Report", "doc", SaveReport, false, "A printable page of what's on the stick", tips);
        checkCard.Controls.Add(checkList);
        checkCard.Margin = new Padding(0, 0, 0, S(12));
        checkCard.Padding = new Padding(16, 40, 16, 12);
        var bottom = Columns((SizeType.Percent, 50), (SizeType.Percent, 50));
        var sb = NewCard("Secure Boot", new Padding(0, 0, S(12), 0));
        sb.Controls.Add(secureWarn);
        sb.Controls.Add(secureText);
        var f9 = NewCard("F9 on the Stick", new Padding(0));
        f9.Controls.Add(Wrap(Dim("Checks a PC before you start an ISO: Secure Boot, TPM and the disks it can see."), f9));
        bottom.Controls.Add(sb, 0, 0);
        bottom.Controls.Add(f9, 1, 0);
        var content = Rows((SizeType.Absolute, S(300)), (SizeType.Absolute, S(120)), (SizeType.Percent, 100));
        content.Controls.Add(checkCard, 0, 0);
        content.Controls.Add(bottom, 0, 1);
        Page("Check", "Check", bar, content);
    }

    void BuildCopyTest()
    {
        var bar = new CommandBar("Copy this stick to another, or test a drive.");
        var main = Columns((SizeType.Percent, 50), (SizeType.Percent, 50));

        var copy = NewCard("Copy Stick", new Padding(0, 0, S(12), 0));
        var copyFoot = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, WrapContents = false, Padding = new Padding(0, 10, 0, 0) };
        Theme.SetKind(copyButton, "accent");
        copyFoot.Controls.Add(copyButton);
        copyFoot.Controls.Add(copyNeeds);
        var copyWarn = new Label { Text = "This will ERASE the drive you copy to.", AutoSize = true, ForeColor = Theme.Danger, Font = Theme.Strong, Dock = DockStyle.Bottom, Padding = new Padding(0, 8, 0, 0) };
        copy.Controls.Add(copyEntries);
        copy.Controls.Add(Key("ISOs to Copy"));
        copy.Controls.Add(copyTarget);
        copy.Controls.Add(Key("To"));
        copy.Controls.Add(copyWarn);
        copy.Controls.Add(copyFoot);
        main.Controls.Add(copy, 0, 0);

        var test = NewCard("Test Drive", new Padding(0));
        var testFoot = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, WrapContents = false, Padding = new Padding(0, 10, 0, 0) };
        Theme.SetKind(testButton, "danger");
        testFoot.Controls.Add(testButton);
        testFoot.Controls.Add(new Label { Text = "An hour or more on large drives", AutoSize = true, ForeColor = Theme.TextDim, Margin = new Padding(10, 9, 3, 0) });
        var testWarn = new Label { Text = "This will ERASE your drive.", AutoSize = true, ForeColor = Theme.Danger, Font = Theme.Strong, Dock = DockStyle.Bottom, Padding = new Padding(0, 8, 0, 0) };
        var testText = Wrap(new Label { Text = "Tests the size of the drive: checks it really holds its size (fake drives don't) and every part works.", AutoSize = true, Dock = DockStyle.Top }, test);
        test.Controls.Add(testTarget);
        test.Controls.Add(Key("Drive"));
        test.Controls.Add(testText);
        test.Controls.Add(testWarn);
        test.Controls.Add(testFoot);
        main.Controls.Add(test, 1, 0);
        var wrap = Rows((SizeType.Absolute, S(400)), (SizeType.Percent, 100));
        wrap.Controls.Add(main, 0, 0);
        Page("Copy & Test", "Copy & Test", bar, wrap);

        copyTarget.SelectedIndexChanged += (_, _) => { if (!loadingCopy) CopyChanged(); };
        copyEntries.ItemCheck += (_, _) => BeginInvoke(new Action(CopyChanged));
        copyButton.Click += (_, _) =>
        {
            if (copyTarget.SelectedItem is not DiskItem t || plan?.Opened == null) return;
            var leave = new HashSet<string>();
            for (int i = 0; i < copyEntries.Items.Count; i++)
                if (!copyEntries.GetItemChecked(i) && copyEntries.Items[i] is CopyItem ci) leave.Add(ci.Entry.Id);
            CopyStick(t.Disk, leave);
        };
        testButton.Click += (_, _) => { if (testTarget.SelectedItem is DiskItem d) TestCapacity(d.Disk); };
    }

    record CopyItem(StickEntry Entry, long Bytes)
    {
        public override string ToString() => $"{GrubConfig.CleanName(Entry.MenuName)}   {Format.Size(Bytes)}{(Entry.PersistPartitionGuid != null ? " (with saved files)" : "")}";
    }

    void BuildActivity()
    {
        activityNote = new CommandBar("Nothing running.");
        var stats = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 1, Margin = new Padding(0) };
        for (int i = 0; i < 4; i++) stats.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25));
        int c = 0;
        foreach (var s in new[] { statDone, statLeft, statSpeed, statTime })
        {
            s.Dock = DockStyle.Fill;
            s.Margin = new Padding(0, 0, c < 3 ? S(12) : 0, S(12));
            stats.Controls.Add(s, c++, 0);
        }
        var stepsCard = NewCard("");
        stepsCard.Controls.Add(stepList);
        var mapCard = NewCard("", new Padding(0));
        mapCard.Controls.Add(activityMap);
        var content = Rows((SizeType.Absolute, S(96)), (SizeType.Percent, 100), (SizeType.Absolute, S(74)));
        content.Controls.Add(stats, 0, 0);
        content.Controls.Add(stepsCard, 0, 1);
        content.Controls.Add(mapCard, 0, 2);
        Page("Activity", "Activity", activityNote, content);
    }

    void BuildSettings()
    {
        var bar = new CommandBar($"BootHop {UpdateService.CurrentVersion}");
        var list = Rows((SizeType.Absolute, S(76)), (SizeType.Absolute, S(76)), (SizeType.Absolute, S(76)), (SizeType.Absolute, S(76)), (SizeType.Percent, 100));
        Card Row(string title, string sub, params Control[] right)
        {
            var card = NewCard("");
            var text = new Panel { Dock = DockStyle.Fill };
            var subLabel = new Label { Text = sub, AutoSize = true, ForeColor = Theme.TextDim, Dock = DockStyle.Top, Tag = "sub" };
            text.Controls.Add(subLabel);
            text.Controls.Add(new Label { Text = title, AutoSize = true, Font = Theme.Strong, Dock = DockStyle.Top });
            var flow = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false, Dock = DockStyle.Right, Padding = new Padding(0, S(4), 0, 0) };
            foreach (var r in right) { r.Margin = new Padding(8, 0, 0, 0); flow.Controls.Add(r); }
            card.Controls.Add(text);
            card.Controls.Add(flow);
            return card;
        }
        updatesToggle.Checked = settings.CheckUpdates;
        list.Controls.Add(Row("Check for Updates", "On start · GitHub", updatesToggle), 0, 0);
        themeBox.SelectedItem = settings.Theme is "Light" or "Dark" ? settings.Theme : "Windows";
        list.Controls.Add(Row("Theme", "Light, dark, or follow Windows", themeBox), 0, 1);
        list.Controls.Add(Row("Logs", "Saved next to BootHop.exe (or in %LOCALAPPDATA%\\BootHop\\logs)"), 0, 2);
        var whatsNew = new Button { Text = "What's New", AutoSize = true };
        var checkNow = new Button { Text = "Check Now", AutoSize = true };
        Theme.SetKind(updateNowButton, "accent");
        var versionCard = Row("Version", "", versionText, checkNow, whatsNew, updateNowButton);
        versionCard.Controls[0].Controls.OfType<Label>().First(l => (string?)l.Tag == "sub").Visible = false;
        list.Controls.Add(versionCard, 0, 3);
        Page("Settings", "Settings", bar, list);

        updatesToggle.CheckedChanged += (_, _) =>
        {
            settings.CheckUpdates = updatesToggle.Checked;
            settings.Save();
            if (settings.CheckUpdates) _ = CheckForUpdates();
        };
        themeBox.SelectedIndexChanged += (_, _) =>
        {
            string t = (string)themeBox.SelectedItem!;
            if (t == settings.Theme || (t == "Windows" && settings.Theme is not ("Light" or "Dark"))) return;
            settings.Theme = t;
            settings.Save();
            Theme.Force = t switch { "Light" => false, "Dark" => true, _ => null };
            Theme.Reload();
        };
        whatsNew.Click += (_, _) => ShowWhatsNew(Changelog.Load(), "What's new");
        checkNow.Click += async (_, _) => await CheckForUpdates(manual: true);
        updateNowButton.Click += async (_, _) => await InstallUpdate();
    }

    // ================================================================= keeping everything up to date

    void RefreshAll(PlanEntry? select = null)
    {
        loadingUi = true;
        try
        {
            select ??= Selected;
            if (plan != null && select == null && plan.Entries.Count > 0) select = IsoList.MenuOrder(plan)[0];
            isoList.EmptyText = plan == null ? "Plug in a USB drive." : "Drag ISO or image files here, or click Add Image.";
            isoList.Display(plan, select);
            defaultBox.Items.Clear();
            if (plan != null)
            {
                foreach (var e in plan.Entries) defaultBox.Items.Add(new DefaultItem(e));
                defaultBox.SelectedItem = defaultBox.Items.Cast<DefaultItem>().FirstOrDefault(d => d.Entry.Id == plan.EffectiveDefault);
                countdownToggle.Checked = plan.TimeoutSeconds != null;
                if (titleBox.Text != plan.MenuTitle) titleBox.Text = plan.MenuTitle;
                if (newTitleBox.Text != plan.MenuTitle) newTitleBox.Text = plan.MenuTitle;
                if (plan.TimeoutSeconds is int t) countdownSeconds.Value = Math.Clamp(t, 0, 600);
            }
            UpdateRailDrive();
        }
        finally { loadingUi = false; }
        if (!editingDetails) ShowDetails(force: true);
        UpdateButtons();
        RefreshPage(currentPage);
    }

    /// <summary>After a small change (title, default, countdown): everything but the list and details.</summary>
    void RefreshLight()
    {
        UpdateButtons();
        if (currentPage is "Stick" or "Boot Menu") RefreshPage(currentPage);
    }

    void UpdateRailDrive()
    {
        if (plan == null)
        {
            rail.DriveTitle = diskBox.Items.Count == 0 ? "No USB Drive" : "USB Drive";
            rail.DriveSub = diskBox.Items.Count == 0 ? "Plug one in" : "";
            rail.DriveStatus = "";
            rail.DriveEmpty = true;
        }
        else
        {
            rail.DriveTitle = $"{plan.Disk.Name} {ConfirmErase.SizeWord(plan.Disk)} GB";
            if (plan.Fresh)
            {
                rail.DriveSub = $"Disk {plan.Disk.Number}" + (plan.Opened != null ? " · BootHop" : "");
                rail.DriveStatus = plan.Opened != null ? "To Erase" : "Not Set Up";
                rail.DriveEmpty = plan.Opened == null;
                rail.DriveStatusColor = Theme.WarnIcon;
            }
            else
            {
                var m = plan.Opened!.Manifest;
                rail.DriveSub = $"Disk {plan.Disk.Number} · BootHop";
                rail.DriveEmpty = false;
                (rail.DriveStatus, rail.DriveStatusColor) = m.LastCheckOk == false ? ("Problem", Theme.Danger)
                    : m.Entries.Any(e => e.LastCheckOk == false) ? ("Problem", Theme.Danger)
                    : ("All OK", Theme.Success);
            }
        }
        rail.Badges["ISOs"] = newer.Count > 0 ? newer.Count.ToString() : "";
        rail.Invalidate();
    }

    void UpdateButtons()
    {
        bool have = plan != null && !busy;
        bool stick = plan is { Fresh: false };
        bool idleStick = !busy && stick && !plan!.HasChanges;
        var e = Selected;
        var order = plan != null ? IsoList.MenuOrder(plan) : new();

        cmdCheck.Enabled = cmdCheck2.Enabled = cmdUpdateMenu.Enabled = cmdUpdateMenu2.Enabled = cmdReport.Enabled = cmdReport2.Enabled = idleStick;
        cmdNewer.Enabled = cmdNewer2.Enabled = !busy && stick && newer.Count > 0;
        cmdNewer.Text = cmdNewer2.Text = newer.Count > 0 ? $"Newer ({newer.Count})" : "Newer";
        cmdErase.Enabled = !busy && stick;
        cmdAdd.Enabled = cmdDownload.Enabled = have;
        cmdFolder.Enabled = cmdMenuFolder.Enabled = have && e != null;
        cmdUp.Enabled = have && e != null && order.IndexOf(e) > 0;
        cmdDown.Enabled = have && e != null && order.IndexOf(e) < order.Count - 1;
        cmdApplyDrivers.Enabled = idleStick && driverChanges.Any && !DriverSpaceShort;
        cmdReadDrivers.Enabled = idleStick;
        cmdToolsMax.Enabled = cmdToolsRemove.Enabled = have && toolsToggle.Enabled;
        copyButton.Enabled = idleStick && copyTarget.SelectedItem is DiskItem && CopyFits;
        testButton.Enabled = !busy && testTarget.SelectedItem is DiskItem;
        foreach (var c in new Control[] { titleBox, defaultBox, countdownToggle, newTitleBox, toolsToggle, toolsSize, toolsSlider })
            c.Enabled = have;
        countdownSeconds.Enabled = have && countdownToggle.Checked;
        if (stick && plan!.HasChanges)
            foreach (var b in new Control[] { cmdCheck, cmdCheck2, cmdUpdateMenu, cmdUpdateMenu2, cmdReport })
                tips.SetToolTip(b, "Apply or undo your changes first.");

        // The changes bar
        var changes = plan?.Changes() ?? new();
        changesBar.Count = plan?.Fresh == true ? Math.Max(0, changes.Count - (changes.Count > 0 && changes[0].Erases ? 1 : 0)) : changes.Count;
        changesBar.Summary = changes.Where(c => !(plan!.Fresh && c.Erases)).Select(c => ShortChange(c.Text)).ToList();
        changesBar.Empty = plan == null ? "Plug in a USB drive." : plan.Fresh ? "New stick: add ISOs to build it." : "No changes";
        changesBar.Apply.Text = plan is { Fresh: true } ? "Build" : "Apply";
        changesBar.Apply.Enabled = have && plan!.HasChanges;
        changesBar.Review.Enabled = plan != null && changes.Count > 0;
        Theme.SetKind(changesBar.Apply, plan is { Fresh: true } ? "danger" : "accent");
        if (plan != null)
        {
            var sp = plan.PlanSpace();
            changesBar.Right = sp.Errors.Count > 0 ? "⚠ Doesn't fit" : $"{Format.Size(sp.FreeAfter.Sum(f => f.Length))} Free";
            changesBar.RightColor = sp.Errors.Count > 0 ? Theme.Danger : Color.Empty;
            tips.SetToolTip(changesBar, sp.Errors.Count > 0 ? sp.Errors[0] : "");
        }
        else changesBar.Right = "";
        changesBar.PerformLayout();
        changesBar.Invalidate();
        preview.Display(plan);
    }

    /// <summary>"Add Fedora 43", "Rename Strelec"... for the bar (the full text is in Review).</summary>
    static (string Verb, string Name) ShortChange(string text)
    {
        if (text.Contains("tools partition", StringComparison.OrdinalIgnoreCase))
        {
            if (text.StartsWith("Remove")) return ("Remove", "Tools");
            var size = System.Text.RegularExpressions.Regex.Match(text, @"\d+(\.\d+)? (GB|MB)");
            return (text.StartsWith("Resize") ? "Resize" : "Add", "Tools" + (size.Success ? " " + size.Value : ""));
        }
        string[] verbs = { "Add", "Remove", "Replace", "Rename", "Put", "Take", "Start", "Turn", "Saved", "New", "Wait", "Menu", "Erase" };
        string verb = verbs.FirstOrDefault(v => text.StartsWith(v + " ") || text.StartsWith(v + ":")) ?? "";
        string rest = verb.Length > 0 ? text[verb.Length..].TrimStart(' ', ':') : text;
        if (verb == "Rename" && rest.LastIndexOf(" to ", StringComparison.Ordinal) is int at and > 0) rest = rest[(at + 4)..];
        foreach (var cut in new[] { " with ", " to ", " in folder ", " out of ", " and its", ",", " by default", " (" })
        {
            int i = rest.IndexOf(cut, StringComparison.Ordinal);
            if (i > 0) rest = rest[..i];
        }
        if (verb == "Saved") { verb = "Saved Files"; rest = rest.Replace("files for ", ""); }
        if (verb == "Turn") { verb = "Saved Files Off"; rest = rest.Replace("off saved files for ", ""); }
        if (verb == "Put") verb = "Move";
        if (verb == "Take") verb = "Move";
        if (verb == "Start") { verb = "Default"; }
        if (verb == "New") { verb = "New"; rest = "Order"; }
        if (verb == "Menu") { verb = "Title"; rest = rest.Replace("title", "").Trim(); }
        if (verb == "Wait") { verb = "No Countdown"; rest = ""; }
        if (rest.Length > 28) rest = rest[..27] + "…";
        return (verb, rest.Trim());
    }

    void RefreshPage(string key)
    {
        if (!pages.ContainsKey(key)) return;
        switch (key)
        {
            case "Stick": RefreshStick(); break;
            case "ISOs": RefreshIsos(); break;
            case "Boot Menu": preview.Display(plan); break;
            case "Drivers": RefreshDrivers(); break;
            case "Tools": RefreshTools(); break;
            case "Check": RefreshCheck(); break;
            case "Copy & Test": RefreshCopyTest(); break;
            case "Activity":
                // Jobs report often: a few redraws a second is plenty (the 1 second timer keeps the clocks moving)
                if (cancelSource != null && activityDrawn.IsRunning && activityDrawn.ElapsedMilliseconds < 250) break;
                activityDrawn.Restart();
                RefreshActivity();
                break;
            case "Settings": RefreshSettings(); break;
        }
    }

    static readonly Color IsoBlue = Color.FromArgb(59, 130, 246), NewGreen = Color.FromArgb(34, 197, 94),
        ToolsAmber = Color.FromArgb(245, 158, 11), SavedPurple = Color.FromArgb(168, 85, 247), BootGrey = Color.FromArgb(96, 104, 120);
    static Color FreeColor => Theme.Dark ? Color.FromArgb(58, 58, 58) : Color.FromArgb(229, 229, 229);

    void RefreshStick()
    {
        if (plan == null)
        {
            ring.Parts = new();
            ring.Big = "";
            ring.Small = "";
            ringLegend.Rows = new();
            health.Rows = new() { new InfoList.Row("", "Plug in a USB drive.", "", "", Color.Empty, false) };
            map.Clear();
            mapLegend.Rows = new();
            spaceNote.Text = "";
            Invalidate(true);
            return;
        }
        var blocks = plan.Preview();
        long Sum(params string[] kinds) => blocks.Where(b => kinds.Contains(b.Kind)).Sum(b => b.Size);
        long iso = Sum("iso"), saved = Sum("persist"), fresh = Sum("new"), tools = Sum("tools"), free = Sum("free"), other = Sum("boot", "other");
        ring.Parts = new() { (IsoBlue, iso), (SavedPurple, saved), (NewGreen, fresh), (ToolsAmber, tools), (BootGrey, other), (FreeColor, free) };
        ring.Big = $"{ConfirmErase.SizeWord(plan.Disk)} GB";
        ring.Small = $"{Format.Size(free)} Free";
        ringLegend.Rows = new()
        {
            (IsoBlue, "ISOs", Format.Size(iso)), (SavedPurple, "Saved Files", Format.Size(saved)), (NewGreen, "New", Format.Size(fresh)),
            (ToolsAmber, "Tools", Format.Size(tools)), (FreeColor, "Free", Format.Size(free)),
        };
        ringLegend.Height = ringLegend.PreferredHeight;

        var rows = new List<InfoList.Row>();
        var stickNewer = newer.ToDictionary(n => n.EntryId, n => n.NewVersion);
        foreach (var e in IsoList.MenuOrder(plan))
        {
            string name = GrubConfig.CleanName(e.MenuName);
            string right; Color color;
            if (e.IsNew) (right, color) = ("New", Theme.Success);
            else if (e.IsReplace) (right, color) = ("Replace", Theme.Accent);
            else if (e.Existing!.LastCheckOk == false) (right, color) = ("Check Failed", Theme.Danger);
            else if (e.Existing.LastCheckUtc is DateTime t) (right, color) = (Cap(StickReport.Ago(DateTime.UtcNow - t)), Theme.Success);
            else (right, color) = ("Not Checked", Theme.TextDim);
            rows.Add(new InfoList.Row(name, name, stickNewer.TryGetValue(e.Id, out var v) ? $"Newer: {v}" : "", right, color, e.NewIso?.IsWindows ?? e.Existing?.IsWindows ?? false));
        }
        if (rows.Count == 0) rows.Add(new InfoList.Row("", plan.Fresh ? "New stick: nothing on it yet." : "No ISOs on the stick.", "", "", Color.Empty, false));
        health.Rows = rows;

        map.Display(blocks, plan.Disk.SizeBytes);
        mapLegend.Rows = new() { (BootGrey, "Boot Menu", ""), (IsoBlue, "ISOs", ""), (NewGreen, "New", ""), (SavedPurple, "Saved Files", ""), (ToolsAmber, "Tools", ""), (FreeColor, "Free", "") };
        var sp = plan.PlanSpace();
        spaceNote.Text = sp.Errors.Count > 0 ? "⚠ " + sp.Errors[0]
            : sp.FreeAfter.Count > 1 ? $"Largest single free space: {Format.Size(Core.Layout.Largest(sp.FreeAfter))} · Click a block to open it" : "Click a block to open it";
        spaceNote.ForeColor = sp.Errors.Count > 0 ? Theme.Danger : Theme.TextDim;
        ring.Invalidate();
        ringLegend.Invalidate();
        health.Invalidate();
        mapLegend.Invalidate();
    }

    static string Cap(string s) => s.Length > 0 ? char.ToUpperInvariant(s[0]) + s[1..] : s;

    void MapClicked(StickPlan.MapBlock b)
    {
        if (plan == null || busy) return;
        var e = b.EntryId != null ? plan.Entries.FirstOrDefault(x => x.Id == b.EntryId) : null;
        switch (b.Kind)
        {
            case "iso" or "new" when e != null: ShowPage("ISOs"); Select(e); break;
            case "persist" when e != null: ShowPage("ISOs"); Select(e); ChoosePersist(); break;
            case "tools": ShowPage("Tools"); break;
            case "free": AddIsos(); break;
        }
    }

    void RefreshIsos()
    {
        bool empty = plan is { Fresh: true } && plan.Entries.Count == 0;
        newStickPanel.Visible = empty;
        isoMain.Visible = !empty;
        if (empty)
        {
            dropZone.Title = "Drop ISOs or Images Here";
            dropZone.Sub = $"{plan!.Disk.Name} {ConfirmErase.SizeWord(plan.Disk)} GB · Nothing is erased until you build.";
            newToolsLabel.Text = plan.ToolsBytes > 0 ? Format.Size(Core.Layout.RoundUp(plan.ToolsBytes)) : "None";
            dropZone.Invalidate();
        }
    }

    // ================================================================= the selected ISO

    void FocusName()
    {
        if (Selected == null) return;
        if (currentPage != "ISOs") ShowPage("ISOs");
        if (detailsTab != "General") { detailsTab = "General"; ShowDetails(force: true); }
        if (inspectorBody.Controls.Find("nameBox", true).FirstOrDefault() is TextBox nb) { nb.Focus(); nb.SelectAll(); }
    }

    /// <summary>The selected ISO on the right of the ISOs page: its name and status, and tabs for what applies to it.</summary>
    void ShowDetails(bool force = false)
    {
        var e = Selected;
        if (!force && e == detailsFor && inspectorBody.Controls.Count > 0) return;
        if (e != detailsFor) detailsTab = "General";
        detailsFor = e;
        inspectorBody.SuspendLayout();
        foreach (Control c in inspectorBody.Controls.Cast<Control>().ToList()) c.Dispose();
        inspectorBody.Controls.Clear();
        int width = Math.Max(S(300), inspector.ClientSize.Width - inspector.Padding.Horizontal - SystemInformation.VerticalScrollBarWidth - S(4));
        if (plan == null || e == null)
        {
            inspectorHead.Visible = inspectorTabs.Visible = false;
            inspectorBody.Controls.Add(new Label
            {
                Text = plan == null ? "Plug in a USB drive." : plan.Entries.Count == 0 ? "Add ISOs to see their options here." : "Select an ISO to see its options.",
                AutoSize = true, ForeColor = Theme.TextDim, Location = new Point(0, 0),
            });
            Theme.Apply(inspectorBody);
            inspectorBody.ResumeLayout();
            return;
        }
        inspectorHead.Visible = inspectorTabs.Visible = true;
        var iso = e.NewIso;
        bool windows = iso?.IsWindows ?? e.Existing!.IsWindows;
        inspectorHead.Name2 = GrubConfig.CleanName(e.MenuName);
        inspectorHead.Windows = windows;
        inspectorHead.Sub = $"{(e.IsNew ? "New" : e.IsReplace ? "Replace" : "On Stick")} · {e.SizeText}" + (plan.EffectiveDefault == e.Id ? " · Default" : "");
        inspectorHead.Invalidate();

        var tabs = new List<string> { "General" };
        if (windows) tabs.Add("Setup");
        if (windows && iso != null) tabs.Add("Drivers");
        if (windows && iso is { NeedsEsdConvert: true } && iso.Editions.Count > 0) tabs.Add("Editions");
        if (windows && iso != null) tabs.Add("Run After");
        if (!windows && (e.CanPersist || iso == null && e.Existing is { CasperChecked: not true })) tabs.Add("Saved Files");
        tabs.Add("ISO");
        if (!tabs.Contains(detailsTab)) detailsTab = "General";
        inspectorTabs.Tabs = tabs;
        inspectorTabs.Selected = detailsTab;
        inspectorTabs.Invalidate();

        var col = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Location = new Point(0, 0), Margin = new Padding(0) };
        Label K(string t) => new() { Text = t, AutoSize = true, ForeColor = Theme.TextDim, Margin = new Padding(0, 8, 0, 3) };
        Label Line(string t, Color? c = null) => new() { Text = t, AutoSize = true, MaximumSize = new Size(width, 0), ForeColor = c ?? Theme.Text, Margin = new Padding(0, 2, 0, 4) };
        Button B(string t, Action click, string? tip = null, bool danger = false)
        {
            var b = new Button { Text = t, AutoSize = true, Enabled = !busy, Margin = new Padding(0, 0, 8, 0) };
            b.Click += (_, _) => click();
            if (tip != null) tips.SetToolTip(b, tip);
            if (danger) b.ForeColor = Theme.Danger;
            return b;
        }
        void Changed()
        {
            editingDetails = true;
            try { RefreshAll(e); } finally { editingDetails = false; }
            if (iso?.IsWindows == true) lastSetup = iso.Setup.Clone();
        }

        switch (detailsTab)
        {
            case "General":
            {
                col.Controls.Add(K("Name"));
                var nameBox = new TextBox { Name = "nameBox", Text = e.MenuName, Width = width, Enabled = !busy };
                nameBox.TextChanged += (_, _) =>
                {
                    string n = GrubConfig.CleanName(nameBox.Text);
                    if (n.Length == 0) return;
                    e.MenuName = n;
                    inspectorHead.Name2 = n;
                    inspectorHead.Invalidate();
                    editingDetails = true;
                    try { RefreshAll(e); } finally { editingDetails = false; }
                };
                col.Controls.Add(nameBox);
                col.Controls.Add(K("Folder"));
                var folderBox = new ComboBox { DropDownStyle = ComboBoxStyle.DropDown, Width = width, Enabled = !busy };
                folderBox.Items.Add("Top of Menu");
                foreach (var f in plan.Entries.Select(x => GrubConfig.CleanName(x.Folder)).Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase))
                    folderBox.Items.Add(f);
                folderBox.Text = e.Folder.Length > 0 ? e.Folder : "Top of Menu";
                void FolderChanged()
                {
                    string f = folderBox.Text == "Top of Menu" ? "" : GrubConfig.CleanName(folderBox.Text);
                    if (f.Length > 40) f = f[..40];
                    var same = plan.Entries.Select(x => GrubConfig.CleanName(x.Folder)).FirstOrDefault(x => x.Equals(f, StringComparison.OrdinalIgnoreCase));
                    e.Folder = same ?? f;
                    editingDetails = true;
                    try { RefreshAll(e); } finally { editingDetails = false; }
                }
                folderBox.TextChanged += (_, _) => FolderChanged();
                folderBox.SelectedIndexChanged += (_, _) => FolderChanged();
                col.Controls.Add(folderBox);

                col.Controls.Add(K("Checks"));
                var chips = new ChipRow { Width = width };
                var hash = iso?.HashStatus ?? e.Existing!.HashStatus;
                chips.Chips.Add(hash switch
                {
                    HashStatus.Verified => ("SHA-256 ✓", Gui.Ui.ChipKind.Ok),
                    HashStatus.Mismatch => ("SHA-256 Mismatch", Gui.Ui.ChipKind.Danger),
                    _ => ("SHA-256 Not Checked", Gui.Ui.ChipKind.Plain),
                });
                chips.Chips.Add(e.LegacyImage ? ("Legacy BIOS Only", Gui.Ui.ChipKind.Warn) : e.SecureBoot switch
                {
                    SecureBootStatus.Signed => ("Secure Boot ✓", Gui.Ui.ChipKind.Ok),
                    SecureBootStatus.NeedsOff => ("No Secure Boot", Gui.Ui.ChipKind.Warn),
                    _ => ("Secure Boot Unknown", Gui.Ui.ChipKind.Plain),
                });
                tips.SetToolTip(chips, e.LegacyImage ? $"{GrubConfig.CleanName(e.MenuName)} starts only on PCs in legacy BIOS (CSM) mode" : e.SecureBoot == SecureBootStatus.NeedsOff ? $"{GrubConfig.CleanName(e.MenuName)} does not support Secure Boot" + (e.WholeImage ? ".\nTurn it off, or approve the ISO on the PC (in the stick's menu)." : "") : "");
                col.Controls.Add(chips);

                var actions = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Margin = new Padding(0, 14, 0, 0), MaximumSize = new Size(width, 0) };
                if (plan.EffectiveDefault != e.Id) actions.Controls.Add(B("Set as Default", () => { plan.DefaultEntryId = e.Id; RefreshAll(e); }));
                actions.Controls.Add(B(e.IsReplace ? "Undo Replace" : "Replace", ReplaceSelected, "Swap in another ISO (e.g. a newer version), keeping its place and name"));
                actions.Controls.Add(B("Remove", RemoveSelected, danger: true));
                col.Controls.Add(actions);
                break;
            }
            case "Setup" when iso != null:
                col.Controls.Add(WindowsTabs.Setup(iso.Setup, width, tips, Changed, this));
                break;
            case "Setup":
                col.Controls.Add(Line("Setup: " + (e.Existing!.SetupSummary.Length > 0 ? e.Existing.SetupSummary : "Default")));
                col.Controls.Add(Line("To change its setup, use Replace with the same ISO.", Theme.TextDim));
                break;
            case "Drivers" when iso != null:
                col.Controls.Add(WindowsTabs.Drivers(iso.Setup, width, tips, Changed, this));
                break;
            case "Editions" when iso != null:
                col.Controls.Add(WindowsTabs.Editions(iso, width, Changed));
                break;
            case "Run After" when iso != null:
                col.Controls.Add(WindowsTabs.RunAfter(iso.Setup, width, tips, Changed, this));
                break;
            case "Saved Files":
                col.Controls.Add(Line(e.PersistBytes > 0 ? $"Keeps your files ({Format.Size(Core.Layout.RoundUp(e.PersistBytes))})" : "Off: starts fresh every time"));
                col.Controls.Add(Line("Keeps files, settings and apps between starts. The boot menu gets a second line for starting fresh.", Theme.TextDim));
                var sf = B("Saved Files...", ChoosePersist);
                sf.Margin = new Padding(0, 8, 0, 0);
                col.Controls.Add(sf);
                break;
            case "ISO":
            {
                string type = iso?.TypeText ?? (e.LegacyImage ? (e.Existing!.LegacyFloppy ? "DOS floppy image" : "DOS disk image") : e.Existing!.IsWindows ? "Windows" : e.Existing.WholeImage ? "Linux, whole ISO (has a file over 4 GB)" : e.Casper != null ? "Ubuntu-type live system" : "Other (UEFI)");
                col.Controls.Add(K("File"));
                col.Controls.Add(Line(e.IsReplace ? $"{e.Existing!.IsoFileName}  →  {Path.GetFileName(iso!.Path)}" : Path.GetFileName(e.FileText)));
                col.Controls.Add(K("Type"));
                col.Controls.Add(Line(type));
                col.Controls.Add(K("Size"));
                col.Controls.Add(Line(e.SizeText));
                col.Controls.Add(K("SHA-256"));
                string sha = iso?.Sha256 ?? e.Existing!.IsoSha256;
                var shaBox = new TextBox { Text = sha, ReadOnly = true, Width = width, BorderStyle = BorderStyle.None };
                col.Controls.Add(shaBox);
                col.Controls.Add(Line(Format.Hash(iso?.HashStatus ?? e.Existing!.HashStatus) +
                    (iso?.ExpectedSource is { Length: > 0 } src ? $" ({src})" : e.Existing?.HashSource is { Length: > 0 } hs ? $" ({hs})" : ""),
                    e.NeedsWrite && iso!.HashStatus == HashStatus.Mismatch ? Theme.Danger : Theme.TextDim));
                if (iso != null)
                {
                    var set = B("Set SHA-256...", SetHash, "Paste the SHA-256 published for this ISO to check it");
                    set.Margin = new Padding(0, 4, 0, 0);
                    col.Controls.Add(set);
                }
                col.Controls.Add(K("Starts On"));
                col.Controls.Add(Line(e.LegacyImage ? "Legacy BIOS PCs only. On a UEFI PC the stick's menu says so on its line."
                    : e.WholeImage || e.Casper != null ? "UEFI and legacy BIOS PCs" : "UEFI PCs only. On a legacy BIOS PC the stick's menu says so on its line."));
                if (e.LegacyImage) break;
                col.Controls.Add(K("Secure Boot"));
                col.Controls.Add(Line(e.SecureBoot switch
                {
                    SecureBootStatus.NeedsOff => $"{GrubConfig.CleanName(e.MenuName)} does not support Secure Boot. Turn it off on the PC to start it" + (e.WholeImage ? ", or pick Approve on this PC in the stick's menu." : "."),
                    SecureBootStatus.Signed => "Signed: starts with Secure Boot on (F9 in the stick's menu checks a particular PC).",
                    _ => "Not known (written by an older version).",
                }, e.SecureBoot == SecureBootStatus.NeedsOff ? Theme.WarnIcon : Theme.Text));
                break;
            }
        }
        inspectorBody.Controls.Add(col);
        Theme.Apply(inspectorBody);
        inspectorBody.ResumeLayout();
    }

    // ================================================================= Drivers

    void RefreshDrivers()
    {
        bool ok = plan is { Fresh: false, Opened: not null } && plan.Opened.Manifest.ToolsPartitionGuid != null && !plan.HasChanges;
        if (!ok)
        {
            driversMain.Visible = false;
            driversMessage.Visible = true;
            driversMessageText.Text = plan == null ? "Plug in a USB drive."
                : plan.Fresh ? "Build the stick first. Driver packs are kept on its tools partition."
                : plan.Opened!.Manifest.ToolsPartitionGuid == null
                    ? "Driver packs are kept on the stick's tools partition, and this stick doesn't have one yet.\n\nMake one first (each model's pack takes about 1 to 4 GB) and apply it."
                    : "Apply or undo your changes first, then the driver packs on the stick can be read.";
            driversMessageButton.Text = "Go to Tools";
            driversMessageButton.Visible = plan is { Fresh: false } && plan.Opened!.Manifest.ToolsPartitionGuid == null;
            UpdateButtons();
            return;
        }
        driversMessage.Visible = false;
        driversMain.Visible = true;
        if (driverStore == null && !busy && !Demo) _ = LoadDriverStore();
        else FillDrivers();
    }

    async Task LoadDriverStore()
    {
        if (plan is not { Fresh: false, Opened: not null } p || p.Opened.Manifest.ToolsPartitionGuid is not string toolsGuid) return;
        SetBusy(true);
        ShowWorking("Reading the driver packs on the stick...");
        try
        {
            (driverStore, driverFree) = await Task.Run(() =>
            {
                var t = DiskService.EnsureLetter(p.Disk.Number, toolsGuid);
                string root = t.Letter + @":\";
                return (DriverPacks.Load(root), new DriveInfo(root).AvailableFreeSpace);
            });
            driverChanges = new();
        }
        catch (Exception ex)
        {
            Log("The tools partition couldn't be read: " + ex.Message);
            driverStore = new DriverStore();
        }
        finally { HideWorking(); SetBusy(false); }
        FillDrivers();
    }

    void FillDrivers()
    {
        if (driverStore is not DriverStore store) return;
        loadingDrivers = true;
        onStickList.BeginUpdate();
        onStickList.Items.Clear();
        foreach (var p in store.Packs.Where(p => !driverChanges.Remove.Contains(p)))
            onStickList.Items.Add(new ListViewItem(new[] { p.Model, p.Maker, p.Os, Format.Size(p.Bytes), "" }) { Tag = p });
        foreach (var p in driverChanges.Add)
            onStickList.Items.Add(new ListViewItem(new[] { p.Model, p.Maker, p.Os, p.Size > 0 ? "~" + Format.Size(p.Size) : "", "To Add" }) { Tag = p, ForeColor = Theme.Success });
        foreach (var p in driverChanges.Remove)
            onStickList.Items.Add(new ListViewItem(new[] { p.Model, p.Maker, p.Os, Format.Size(p.Bytes), "To Remove" }) { Tag = p, ForeColor = Theme.Danger });
        if (onStickList.Items.Count == 0) onStickList.Items.Add(new ListViewItem(new[] { "No driver packs yet", "", "", "", "" }) { ForeColor = Theme.TextDim });
        onStickList.EndUpdate();
        storageToggle.Checked = driverChanges.Storage ?? store.StorageVersion.Length > 0;
        wuToggle.Checked = driverChanges.WindowsUpdate ?? store.WindowsUpdate;
        var hookless = plan?.Opened?.Manifest.Entries.Where(e => e.IsWindows && !e.DriverHooks).ToList() ?? new();
        hookList.Items.Clear();
        foreach (var e in hookless) hookList.Items.Add(new HookItem(e), driverChanges.HookEntryIds.Contains(e.Id));
        hookCard.Visible = hookless.Count > 0;
        loadingDrivers = false;
        UpdateDriverSpace();
    }

    record HookItem(StickEntry Entry) { public override string ToString() => GrubConfig.CleanName(Entry.MenuName); }

    bool DriverSpaceShort;

    void UpdateDriverSpace()
    {
        if (driverStore is not DriverStore store) return;
        bool storageOn = storageToggle.Checked;
        long adding = driverChanges.Add.Sum(p => (long)((p.Size > 0 ? p.Size : 2L << 30) * 1.5)) + (storageOn && store.StorageVersion.Length == 0 ? 50L << 20 : 0);
        long after = driverFree - adding + driverChanges.Remove.Sum(p => p.Bytes);
        DriverSpaceShort = after < 0;
        driverSpace.Text = after < 0 ? "Not enough room on the tools partition" : $"Tools: {Format.Size(Math.Max(0, after))} Free after this";
        driverSpace.ForeColor = after < 0 ? Theme.Danger : Theme.TextDim;
        UpdateButtons();
    }

    void DriverOptionsChanged()
    {
        if (loadingDrivers || driverStore is not DriverStore store) return;
        bool had = store.StorageVersion.Length > 0;
        driverChanges.Storage = storageToggle.Checked != had || (storageToggle.Checked && !DriverPacks.StorageIsCurrent(store.StorageVersion)) ? storageToggle.Checked : null;
        driverChanges.WindowsUpdate = wuToggle.Checked != store.WindowsUpdate ? wuToggle.Checked : null;
        driverChanges.HookEntryIds.Clear();
        for (int i = 0; i < hookList.Items.Count; i++)
            if (hookList.GetItemChecked(i) && hookList.Items[i] is HookItem h) driverChanges.HookEntryIds.Add(h.Entry.Id);
        UpdateDriverSpace();
    }

    async Task SearchPacks()
    {
        string q = searchBox.Text.Trim();
        if (q.Length < 2) return;
        UseWaitCursor = true;
        try
        {
            if (catalog == null)
            {
                searchStatus.Text = "Reading the Dell, HP and Lenovo catalogs (first time takes a minute)...";
                var problems = new List<string>();
                catalog = await Task.Run(() => DriverCatalog.LoadAll(problems, null, CancellationToken.None));
                if (problems.Count > 0)
                    MessageBox.Show(this, "Some catalogs couldn't be read (check the internet connection):\n\n" + string.Join("\n", problems), Text,
                        MessageBoxButtons.OK, MessageBoxIcon.Warning);
                if (catalog.Count == 0) catalog = null;
            }
            var found = catalog == null ? new() : DriverCatalog.Search(catalog, q);
            resultsList.BeginUpdate();
            resultsList.Items.Clear();
            foreach (var p in found)
                resultsList.Items.Add(new ListViewItem(new[] { p.Model, p.Maker, (p.Os + " " + p.OsVersion).Trim(), ShortDate(p.Released), p.Size > 0 ? Format.Size(p.Size) : "" }) { Tag = p });
            resultsList.EndUpdate();
            searchStatus.Text = found.Count == 0 ? "No models found. Try fewer words, e.g. \"840 G8\"." : $"{found.Count} model{(found.Count == 1 ? "" : "s")}";
        }
        catch (Exception ex) { searchStatus.Text = "Search failed: " + ex.Message; }
        finally { UseWaitCursor = false; }
    }

    static string ShortDate(string date) => DateTime.TryParse(date, out var d) ? d.ToString("MMM yyyy") : date.Length > 10 ? date[..10] : date;

    void AddSelectedPacks()
    {
        if (driverStore is not DriverStore store) return;
        foreach (ListViewItem item in resultsList.SelectedItems)
        {
            if (item.Tag is not DriverPackInfo p) continue;
            if (driverChanges.Add.Any(x => x.Maker == p.Maker && x.Model == p.Model)) continue;
            if (store.Packs.Any(x => x.Maker == p.Maker && x.Model == p.Model && !driverChanges.Remove.Contains(x))) continue;
            driverChanges.Add.Add(p);
        }
        FillDrivers();
    }

    void RemoveSelectedPacks()
    {
        foreach (ListViewItem item in onStickList.SelectedItems)
            switch (item.Tag)
            {
                case DriverPackInfo p: driverChanges.Add.Remove(p); break;
                case StoredPack s when driverChanges.Remove.Contains(s): driverChanges.Remove.Remove(s); break;   // undo a removal
                case StoredPack s: driverChanges.Remove.Add(s); break;
            }
        FillDrivers();
    }

    // ================================================================= Tools

    long toolsMin, toolsMax;

    void RefreshTools()
    {
        loadingTools = true;
        try
        {
            if (plan == null)
            {
                toolsToggle.Enabled = false;
                toolsGuide.Text = "Plug in a USB drive.";
                toolsList.Items.Clear();
                return;
            }
            // Limits: the files already there plus some room; the most the ISOs leave free at the end
            toolsMax = plan.MaxToolsBytes();
            toolsMin = StickPlan.MinToolsBytes;
            if (!plan.Fresh && plan.ExistingTools != null)
                toolsMin = Math.Max(toolsMin, Core.Layout.RoundUp(plan.ToolsUsedBytes + 256 * Format.MiB));
            if (plan.ExistingTools is PartInfo cur) { toolsMax = Math.Max(toolsMax, cur.Size); toolsMin = Math.Min(toolsMin, cur.Size); }
            bool canHave = toolsMax >= toolsMin;
            decimal maxGb = Math.Max(0.5m, Math.Floor(toolsMax / GiB * 10) / 10);
            decimal minGb = Math.Min(maxGb, Math.Ceiling(toolsMin / GiB * 10) / 10);
            toolsSize.Minimum = minGb;
            toolsSize.Maximum = maxGb;
            toolsSlider.Minimum = (int)Math.Ceiling(minGb * 2);
            toolsSlider.Maximum = Math.Max(toolsSlider.Minimum, (int)Math.Floor(maxGb * 2));
            toolsSlider.LargeChange = Math.Max(1, (toolsSlider.Maximum - toolsSlider.Minimum) / 10);
            toolsToggle.Checked = plan.ToolsBytes > 0;
            toolsToggle.Enabled = !busy && (canHave || plan.ToolsBytes > 0);
            long start = plan.ToolsBytes > 0 ? plan.ToolsBytes : Math.Clamp(toolsMax / 4, Math.Min(toolsMax, 1024L * Format.MiB), 32L * 1024 * Format.MiB);
            toolsSize.Value = Math.Clamp(Math.Round(start / GiB, 1), toolsSize.Minimum, toolsSize.Maximum);
            toolsSlider.Value = Math.Clamp((int)Math.Round(toolsSize.Value * 2), toolsSlider.Minimum, toolsSlider.Maximum);
            toolsRange.Text = canHave ? $"{minGb:0.#} to {maxGb:0.#} GB" : "No room left at the end of the stick";
        }
        finally { loadingTools = false; }
        ToolsGuide();
        FillToolsContents();
    }

    void SetToolsSize(decimal gb)
    {
        if (plan == null) return;
        loadingTools = true;
        toolsToggle.Checked = true;
        toolsSize.Value = Math.Clamp(gb, toolsSize.Minimum, toolsSize.Maximum);
        toolsSlider.Value = Math.Clamp((int)Math.Round(toolsSize.Value * 2), toolsSlider.Minimum, toolsSlider.Maximum);
        loadingTools = false;
        ToolsChanged();
    }

    void ToolsChanged()
    {
        if (loadingTools || plan == null || busy) return;
        toolsSize.Enabled = toolsSlider.Enabled = toolsToggle.Checked;
        plan.ToolsBytes = toolsToggle.Checked ? (long)(toolsSize.Value * GiB) / Format.MiB * Format.MiB : 0;
        // Keep exactly the current size when the box shows it (rounding to 0.1 GB would otherwise resize it)
        if (plan.ExistingTools is PartInfo cur && toolsToggle.Checked && Math.Abs(plan.ToolsBytes - cur.Size) < 0.05m * GiB)
            plan.ToolsBytes = cur.Size;
        toolsReason = null;
        ToolsGuide();
        UpdateButtons();
        UpdateRailDrive();
    }

    void ToolsGuide()
    {
        if (plan == null) return;
        var sp = plan.PlanSpace();
        var lines = new List<string>();
        if (toolsReason != null) lines.Add(toolsReason);
        if (sp.Errors.Count > 0) lines.Add("⚠ " + sp.Errors[0]);
        else lines.Add($"Room left for ISOs after this: {Format.Size(sp.FreeAfter.Sum(f => f.Length))}");
        var cur = plan.ExistingTools;
        if (cur == null)
            lines.Add(plan.ToolsBytes > 0 ? "A new, empty tools partition is made at the end of the stick when you apply." : "No tools partition: all the space is kept for ISOs.");
        else if (!plan.ToolsChanged)
            lines.Add($"Stays as it is ({Format.Size(cur.Size)}, {Format.Size(plan.ToolsUsedBytes)} used).");
        else if (plan.ToolsBytes == 0)
            lines.Add($"The tools partition is REMOVED when you apply, with its files ({Format.Size(plan.ToolsUsedBytes)}). Copy anything you want to keep off it first.");
        else
            lines.Add($"Resized from {Format.Size(cur.Size)} to {Format.Size(Core.Layout.RoundUp(plan.ToolsBytes))} when you apply." +
                      (plan.ToolsUsedBytes > 0 ? $" Its files ({Format.Size(plan.ToolsUsedBytes)}) are copied to this PC, checked, and copied back." : ""));
        toolsGuide.Text = string.Join("\n\n", lines);
        toolsGuide.ForeColor = sp.Errors.Count > 0 || plan.ToolsBytes == 0 && cur != null ? Theme.Danger : Theme.Text;
    }

    void FillToolsContents()
    {
        toolsList.BeginUpdate();
        toolsList.Items.Clear();
        if (plan?.ExistingTools == null)
            toolsList.Items.Add(new ListViewItem(new[] { plan == null ? "" : plan.ToolsBytes > 0 ? "Made when you apply" : "No tools partition", "" }) { ForeColor = Theme.TextDim });
        else if (toolsContents == null)
        {
            toolsList.Items.Add(new ListViewItem(new[] { "Reading...", "" }) { ForeColor = Theme.TextDim });
            if (!busy && !Demo) _ = ReadToolsContents();
        }
        else
        {
            foreach (var (name, bytes) in toolsContents) toolsList.Items.Add(new ListViewItem(new[] { name, Format.Size(bytes) }));
            if (toolsContents.Count == 0) toolsList.Items.Add(new ListViewItem(new[] { "Empty", "" }) { ForeColor = Theme.TextDim });
        }
        toolsList.EndUpdate();
    }

    async Task ReadToolsContents()
    {
        if (plan is not { Fresh: false, Opened: not null } p || p.Opened.Manifest.ToolsPartitionGuid is not string guid) return;
        try
        {
            toolsContents = await Task.Run(() =>
            {
                var t = DiskService.EnsureLetter(p.Disk.Number, guid);
                var root = new DirectoryInfo(t.Letter + @":\");
                long Size(DirectoryInfo d) { try { return d.EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length); } catch { return 0; } }
                var list = root.EnumerateDirectories().Where(d => !d.Attributes.HasFlag(FileAttributes.System) || d.Name.StartsWith("$WinPE"))
                    .Select(d => (d.Name, Size(d))).ToList();
                long loose = root.EnumerateFiles().Sum(f => f.Length);
                if (loose > 0) list.Add(("Files", loose));
                return list.OrderByDescending(x => x.Item2).ToList();
            });
        }
        catch { toolsContents = new(); }
        if (currentPage == "Tools") FillToolsContents();
    }

    // ================================================================= Check

    void RefreshCheck()
    {
        checkList.BeginUpdate();
        checkList.Items.Clear();
        if (plan == null) { checkCard.Title = "Last Check"; checkList.EndUpdate(); return; }
        var m = plan.Opened?.Manifest;
        checkCard.Title = m?.LastCheckUtc is DateTime checkedAt
            ? $"Last Check · {(m.LastCheckOk == true ? "All OK" : "Problems Found")} · {Cap(StickReport.Ago(DateTime.UtcNow - checkedAt))}"
            : "Last Check · Never Checked";
        foreach (var e in IsoList.MenuOrder(plan))
        {
            string name = GrubConfig.CleanName(e.MenuName);
            var line = lastCheck?.FirstOrDefault(r => GrubConfig.CleanName(r.MenuName) == name);
            string mark, result, when;
            Color color;
            if (e.IsNew || e.IsReplace) (mark, result, when, color) = ("+", "Not written yet", "—", Theme.Accent);
            else if (line != null) (mark, result, when, color) = (line.Ok ? "✓" : "✗", line.Result, Cap(StickReport.Ago(DateTime.Now - lastCheckTime)), line.Ok ? Theme.Success : Theme.Danger);
            else if (e.Existing!.LastCheckUtc is DateTime t)
                (mark, result, when, color) = (e.Existing.LastCheckOk == true ? "✓" : "✗", e.Existing.LastCheckOk == true ? "Matches what was written" : "Problem found", Cap(StickReport.Ago(DateTime.UtcNow - t)),
                    e.Existing.LastCheckOk == true ? Theme.Success : Theme.Danger);
            else (mark, result, when, color) = ("·", "Not checked yet", "—", Theme.TextDim);
            var item = new ListViewItem(new[] { mark, name, result, when }) { UseItemStyleForSubItems = false };
            item.SubItems[0].ForeColor = color;
            checkList.Items.Add(item);
        }
        checkList.EndUpdate();
        checkCard.Invalidate();

        var entries = plan.Entries.Where(e => !e.LegacyImage).ToList();   // DOS images don't use Secure Boot
        int ok = entries.Count(e => e.SecureBoot == SecureBootStatus.Signed);
        var off = entries.Where(e => e.SecureBoot == SecureBootStatus.NeedsOff).Select(e => GrubConfig.CleanName(e.MenuName)).ToList();
        int unknown = entries.Count - ok - off.Count;
        secureText.Text = entries.Count == 0 ? "No ISOs yet." : $"{ok} of {entries.Count} OK" + (unknown > 0 ? $" · {unknown} not known (older versions)" : "");
        secureWarn.Text = string.Join("\n", off.Select(n => $"{n} does not support Secure Boot")
            .Concat(plan.Entries.Where(e => e.LegacyImage).Select(e => $"{GrubConfig.CleanName(e.MenuName)} starts only in legacy BIOS mode")));
        secureWarn.ForeColor = Theme.WarnIcon;
    }

    // ================================================================= Copy & Test

    bool CopyFits;

    void RefreshCopyTest()
    {
        loadingCopy = true;
        var disks = diskBox.Items.Cast<UsbDisk>().ToList();
        var keepCopy = (copyTarget.SelectedItem as UsbDisk)?.Number;
        var keepTest = (testTarget.SelectedItem as UsbDisk)?.Number;
        copyTarget.Items.Clear();
        foreach (var d in disks.Where(d => d.Number != plan?.Disk.Number)) copyTarget.Items.Add(new DiskItem(d));
        testTarget.Items.Clear();
        foreach (var d in disks) testTarget.Items.Add(new DiskItem(d));
        copyTarget.SelectedItem = copyTarget.Items.Cast<DiskItem>().FirstOrDefault(d => d.Disk.Number == keepCopy) ?? copyTarget.Items.Cast<object>().FirstOrDefault();
        testTarget.SelectedItem = testTarget.Items.Cast<DiskItem>().FirstOrDefault(d => d.Disk.Number == keepTest)
                                  ?? testTarget.Items.Cast<DiskItem>().FirstOrDefault(d => d.Disk.Number != plan?.Disk.Number) ?? testTarget.Items.Cast<object>().FirstOrDefault();
        var leaveOut = new HashSet<string>();
        for (int i = 0; i < copyEntries.Items.Count; i++) if (!copyEntries.GetItemChecked(i) && copyEntries.Items[i] is CopyItem ci) leaveOut.Add(ci.Entry.Id);
        copyEntries.Items.Clear();
        if (plan?.Opened is StickStore.OpenStick st && !plan.Fresh)
            foreach (var e in st.Manifest.Entries)
            {
                long PartSize(string? g) => g == null ? 0 : st.Partitions.FirstOrDefault(p => p.Guid.Equals(g, StringComparison.OrdinalIgnoreCase))?.Size ?? 0;
                copyEntries.Items.Add(new CopyItem(e, PartSize(e.PartitionGuid) + PartSize(e.PersistPartitionGuid)), !leaveOut.Contains(e.Id));
            }
        loadingCopy = false;
        CopyChanged();
    }

    record DiskItem(UsbDisk Disk)
    {
        public override string ToString() => $"{Disk.Name} {ConfirmErase.SizeWord(Disk)} GB · Disk {Disk.Number}";
    }

    void CopyChanged()
    {
        if (loadingCopy) return;
        if (plan?.Opened is not StickStore.OpenStick st || plan.Fresh)
        {
            copyNeeds.Text = plan == null ? "" : "Build the stick first.";
            CopyFits = false;
            UpdateButtons();
            return;
        }
        var leaveOut = new HashSet<string>();
        for (int i = 0; i < copyEntries.Items.Count; i++) if (!copyEntries.GetItemChecked(i) && copyEntries.Items[i] is CopyItem ci) leaveOut.Add(ci.Entry.Id);
        long need = Applier.CloneNeededBytes(st, leaveOut);
        if (copyTarget.SelectedItem is not DiskItem t)
        {
            copyNeeds.Text = $"Needs {Format.Size(need)} · Plug in the drive to copy to";
            CopyFits = false;
        }
        else
        {
            CopyFits = need <= t.Disk.SizeBytes;
            copyNeeds.Text = CopyFits ? $"Needs {Format.Size(need)}" : $"Needs {Format.Size(need)}: untick ISOs until it fits";
            copyNeeds.ForeColor = CopyFits ? Theme.TextDim : Theme.Danger;
        }
        UpdateButtons();
    }

    // ================================================================= Activity

    void RefreshActivity()
    {
        bool running = cancelSource != null;
        activityNote.NoteText = running ? $"{jobTitle} · {plan?.Disk.Name ?? ""}" : jobTitle.Length > 0 ? $"Last: {jobTitle} · {jobResult}" : "Nothing running.";
        var (spd, left) = running ? Rates() : ("—", "—");
        statDone.Value = jobTitle.Length == 0 ? "—" : $"{(running ? progressValue : jobResult == "Finished" ? 100 : progressValue)}%";
        statLeft.Value = running ? left : "—";
        statSpeed.Value = spd;
        statTime.Value = jobTitle.Length == 0 ? "—" : SpeedMeter.Clock(buildClock.Elapsed);
        stepList.Items = steps.Select(s => (s.Text, s.Done, s.Done ? SpeedMeter.Clock(s.Took) : SpeedMeter.Clock(s.Clock.Elapsed),
                                            !s.Done && running && lastStatus is { Measured: true, ItemTotal: > 0 } ls ? (int)(100.0 * ls.ItemDone / ls.ItemTotal) : -1,
                                            !s.Done && running ? lastStatus?.Detail ?? "" : "")).ToList();
        stepList.EmptyText = running ? "Starting..." : "Builds, checks, copies and tests show their steps here.";
        if (plan != null) activityMap.Display(plan.Preview(), plan.Disk.SizeBytes); else activityMap.Clear();
        foreach (var c in new Control[] { statDone, statLeft, statSpeed, statTime, stepList, activityNote }) c.Invalidate(true);
    }

    // ================================================================= Settings

    void RefreshSettings()
    {
        versionText.Text = update == null ? $"{UpdateService.CurrentVersion} · Up to date" : $"{UpdateService.CurrentVersion} · {update.Version} is available";
        versionText.Margin = new Padding(8, 6, 8, 0);
        updateNowButton.Visible = update != null;
        updatesToggle.Checked = settings.CheckUpdates;
    }
}

// ================================================================= small controls used by the pages

/// <summary>Rows with a letter tile, a name, an optional chip and a coloured note on the right (the Stick page's Health list).</summary>
public class InfoList : Control
{
    public record Row(string TileName, string Text, string Chip, string Right, Color RightColor, bool Windows);
    public List<Row> Rows = new();

    public InfoList() { SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Theme.Surface);
        int h = LogicalToDeviceUnits(44), y = 0;
        using var tileFont = new Font(Theme.Strong.FontFamily, 9f, FontStyle.Bold);
        using var line = new Pen(Theme.Border);
        foreach (var r in Rows)
        {
            if (y + h > Height + h) break;
            int x = 0;
            if (r.TileName.Length > 0)
            {
                var tile = new Rectangle(0, y + (h - LogicalToDeviceUnits(26)) / 2, LogicalToDeviceUnits(26), LogicalToDeviceUnits(26));
                Gui.Ui.Tile(g, tile, r.TileName, r.Windows, tileFont);
                x = tile.Right + LogicalToDeviceUnits(12);
            }
            int right = Width;
            if (r.Right.Length > 0)
            {
                var rs = TextRenderer.MeasureText(g, r.Right, Font, Size.Empty, TextFormatFlags.NoPadding);
                right -= rs.Width;
                TextRenderer.DrawText(g, r.Right, Font, new Point(right, y + (h - rs.Height) / 2), r.RightColor.IsEmpty ? Theme.TextDim : r.RightColor, TextFormatFlags.NoPadding);
                right -= LogicalToDeviceUnits(14);
            }
            if (r.Chip.Length > 0)
            {
                var cr = Gui.Ui.Chip(g, r.Chip, Gui.Ui.ChipKind.New, Font, right, y + h / 2);
                right = cr.X - LogicalToDeviceUnits(10);
            }
            TextRenderer.DrawText(g, r.Text, Font, new Rectangle(x, y, Math.Max(0, right - x), h), r.TileName.Length > 0 ? Theme.Text : Theme.TextDim,
                TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
            if (r.TileName.Length > 0) g.DrawLine(line, 0, y + h - 1, Width, y + h - 1);
            y += h;
        }
    }
}

/// <summary>The top of the selected-ISO panel: tile, name, status line and a ⋯ menu.</summary>
public class InspectorHeader : Control
{
    public string Name2 = "", Sub = "";
    public bool Windows;
    public event Action<Point>? MoreClicked;

    public InspectorHeader()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        Height = LogicalToDeviceUnits(52);
    }

    Rectangle More => new(Width - LogicalToDeviceUnits(28), LogicalToDeviceUnits(6), LogicalToDeviceUnits(28), LogicalToDeviceUnits(28));

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Theme.Surface);
        var tile = new Rectangle(0, LogicalToDeviceUnits(2), LogicalToDeviceUnits(38), LogicalToDeviceUnits(38));
        using (var f = new Font(Theme.Strong.FontFamily, 12f, FontStyle.Bold)) Gui.Ui.Tile(g, tile, Name2, Windows, f);
        int x = tile.Right + LogicalToDeviceUnits(12);
        using (var big = new Font(Theme.Title.FontFamily, 12.5f, FontStyle.Bold))
            TextRenderer.DrawText(g, Name2, big, new Rectangle(x, 0, More.X - x - 4, big.Height), Theme.Text, TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
        TextRenderer.DrawText(g, Sub, Font, new Rectangle(x, LogicalToDeviceUnits(26), More.X - x - 4, Font.Height), Theme.TextDim, TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
        Gui.Ui.Icon(g, "more", More, Theme.TextDim);
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        if (More.Contains(e.Location)) MoreClicked?.Invoke(PointToScreen(new Point(More.X, More.Bottom)));
    }

    protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); Cursor = More.Contains(e.Location) ? Cursors.Hand : Cursors.Default; }
}

/// <summary>A row of status chips (the General tab's Checks).</summary>
public class ChipRow : Control
{
    public List<(string Text, Gui.Ui.ChipKind Kind)> Chips = new();

    public ChipRow()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
        Size = new Size(LogicalToDeviceUnits(380), LogicalToDeviceUnits(26));
        Margin = new Padding(0, 2, 0, 0);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Theme.Surface);
        int x = 0;
        foreach (var (t, k) in Chips)
        {
            var size = Gui.Ui.ChipSize(g, t, Font);
            Gui.Ui.Chip(g, t, k, Font, x + size.Width, Height / 2);
            x += size.Width + LogicalToDeviceUnits(8);
        }
    }
}

/// <summary>The place to drop ISOs on a new stick, with the Add ISO button in the middle.</summary>
public class DropZone : Panel
{
    public string Title = "Drop ISOs Here", Sub = "";
    public Button? Button;

    public DropZone()
    {
        DoubleBuffered = true;
        ResizeRedraw = true;
    }

    protected override void OnLayout(LayoutEventArgs levent)
    {
        base.OnLayout(levent);
        if (Button != null)
        {
            var s = Button.GetPreferredSize(Size.Empty);
            Button.Bounds = new Rectangle((Width - Math.Max(s.Width, LogicalToDeviceUnits(120))) / 2, Height / 2 + LogicalToDeviceUnits(30), Math.Max(s.Width, LogicalToDeviceUnits(120)), LogicalToDeviceUnits(34));
        }
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Theme.Bg);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var pen = new Pen(Theme.ControlBorder, 2f) { DashStyle = DashStyle.Dash })
        using (var path = Theme.Round(new Rectangle(1, 1, Width - 3, Height - 3), 10))
            g.DrawPath(pen, path);
        int s = LogicalToDeviceUnits(56);
        Gui.Ui.Icon(g, "disc", new RectangleF((Width - s) / 2f, Height / 2f - LogicalToDeviceUnits(100), s, s), Theme.TextDim, 1.2f);
        using var big = new Font(Theme.Title.FontFamily, 12.5f, FontStyle.Bold);
        TextRenderer.DrawText(g, Title, big, new Rectangle(0, Height / 2 - LogicalToDeviceUnits(34), Width, big.Height), Theme.Text, TextFormatFlags.HorizontalCenter);
        TextRenderer.DrawText(g, Sub, Font, new Rectangle(0, Height / 2 - LogicalToDeviceUnits(6), Width, Font.Height), Theme.TextDim, TextFormatFlags.HorizontalCenter);
    }
}

/// <summary>A small card with a big number and a label (the Activity page).</summary>
public class StatCard : Control
{
    public string Value = "—";
    readonly string label;

    public StatCard(string label)
    {
        this.label = label;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Theme.Bg);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var path = Theme.Round(new Rectangle(0, 0, Width - 1, Height - 1), 7))
        {
            using var b = new SolidBrush(Theme.Surface);
            g.FillPath(b, path);
            using var p = new Pen(Theme.Dark ? Theme.Blend(Theme.Surface, Color.Black, 0.35f) : Theme.Border);
            g.DrawPath(p, path);
        }
        using var big = new Font(Theme.Title.FontFamily, 17f, FontStyle.Bold);
        int x = LogicalToDeviceUnits(16);
        TextRenderer.DrawText(g, Value, big, new Point(x, LogicalToDeviceUnits(12)), Theme.Text, TextFormatFlags.NoPadding);
        TextRenderer.DrawText(g, label, Font, new Point(x, Height - LogicalToDeviceUnits(14) - Font.Height), Theme.TextDim, TextFormatFlags.NoPadding);
    }
}

/// <summary>The steps of the job: done ones with a tick and their time, the current one numbered with its progress.</summary>
public class StepList : Control
{
    public List<(string Text, bool Done, string Time, int Percent, string Detail)> Items = new();
    public string EmptyText = "";

    public StepList() { SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Theme.Surface);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        if (Items.Count == 0)
        {
            TextRenderer.DrawText(g, EmptyText, Font, ClientRectangle, Theme.TextDim, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            return;
        }
        int h = LogicalToDeviceUnits(52), d = LogicalToDeviceUnits(26);
        // The latest steps, if they don't all fit
        int fit = Math.Max(1, Height / h);
        var show = Items.Skip(Math.Max(0, Items.Count - fit)).ToList();
        int first = Items.Count - show.Count, y = 0;
        using var line = new Pen(Theme.Border);
        for (int i = 0; i < show.Count; i++)
        {
            var (text, done, time, pct, detail) = show[i];
            var circle = new Rectangle(0, y + (h - d) / 2, d, d);
            if (done)
            {
                using var b = new SolidBrush(Theme.Success);
                g.FillEllipse(b, circle);
                using var p = new Pen(Color.White, 2f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                g.DrawLines(p, new[] { new PointF(circle.X + d * 0.28f, circle.Y + d * 0.52f), new PointF(circle.X + d * 0.44f, circle.Y + d * 0.68f), new PointF(circle.X + d * 0.72f, circle.Y + d * 0.36f) });
            }
            else
            {
                using var b = new SolidBrush(Theme.Accent);
                g.FillEllipse(b, circle);
                TextRenderer.DrawText(g, (first + i + 1).ToString(), Font, circle, Theme.OnAccent, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            }
            int x = circle.Right + LogicalToDeviceUnits(14);
            var ts = TextRenderer.MeasureText(g, time, Font, Size.Empty, TextFormatFlags.NoPadding);
            int textW = Width - x - ts.Width - LogicalToDeviceUnits(16);
            bool bar = !done && pct >= 0;
            string full = detail.Length > 0 ? $"{text}  ·  {detail}" : text;
            TextRenderer.DrawText(g, full, Font, new Rectangle(x, bar ? y + LogicalToDeviceUnits(8) : y, textW, bar ? Font.Height : h), Theme.Text,
                (bar ? 0 : TextFormatFlags.VerticalCenter) | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
            if (bar)
            {
                var track = new Rectangle(x, y + LogicalToDeviceUnits(14) + Font.Height, textW, LogicalToDeviceUnits(6));
                using (var tp = Theme.Round(track, 3)) using (var tb = new SolidBrush(Theme.Dark ? Color.FromArgb(58, 58, 58) : Color.FromArgb(229, 229, 229))) g.FillPath(tb, tp);
                var fill = new Rectangle(track.X, track.Y, Math.Max(track.Height, track.Width * pct / 100), track.Height);
                using (var fp = Theme.Round(fill, 3)) using (var fb = new SolidBrush(Theme.Accent)) g.FillPath(fb, fp);
            }
            TextRenderer.DrawText(g, time, Font, new Point(Width - ts.Width, y + (h - ts.Height) / 2), Theme.TextDim, TextFormatFlags.NoPadding);
            g.DrawLine(line, x, y + h - 1, Width, y + h - 1);
            y += h;
        }
    }
}

/// <summary>A rounded dark panel around the boot menu preview.</summary>
public class RoundedHolder : Panel
{
    public Color Fill = Color.Black;
    public RoundedHolder() { DoubleBuffered = true; ResizeRedraw = true; }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Theme.Bg);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var path = Theme.Round(new Rectangle(0, 0, Width - 1, Height - 1), 8);
        using var b = new SolidBrush(Fill);
        g.FillPath(b, path);
    }
}
