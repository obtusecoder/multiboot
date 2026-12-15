using MultiBootUSB.Core;

namespace MultiBootUSB.Gui;

/// <summary>
/// Driver packs on the stick's tools partition: search the Dell, HP and Lenovo catalogs by model and add
/// packs, remove packs, and turn the Intel storage drivers and Windows Update drivers on or off.
/// Nothing changes until Apply; the result is in Changes.
/// </summary>
public class DriverPacksDialog : Form
{
    readonly DriverStore store;
    readonly long freeBytes;
    readonly ListView onStick = List(("Maker", 70), ("Model", 300), ("Windows", 90), ("Size", 80), ("", 120));
    readonly ListView results = List(("Maker", 70), ("Model", 300), ("Windows", 110), ("Released", 90), ("Size", 80));
    readonly TextBox searchBox = new() { Width = 360, PlaceholderText = "Model, e.g. Latitude 5440, EliteBook 840 G8, ThinkPad T14" };
    readonly Button searchButton = new() { Text = "Search", AutoSize = true };
    readonly Button addButton = new() { Text = "Add to the stick", AutoSize = true, Enabled = false };
    readonly Button removeButton = new() { Text = "Remove", AutoSize = true, Enabled = false };
    readonly Label searchStatus = new() { AutoSize = true, ForeColor = Theme.TextDim, Margin = new Padding(8, 8, 3, 0) };
    readonly CheckBox storageBox = new() { AutoSize = true, Text = "Intel storage drivers (RST/VMD), so Windows Setup can see the disk on PCs with Intel VMD turned on" };
    readonly CheckBox wuBox = new() { AutoSize = true, Text = "After Windows installs, get any drivers the PC is still missing from Windows Update" };
    readonly CheckedListBox hookList = new() { CheckOnClick = true, Width = 700, Height = 70 };
    readonly Label spaceLabel = new() { AutoSize = true, Margin = new Padding(3, 8, 3, 0) };
    readonly Button ok = new() { Text = "Apply", AutoSize = true };
    readonly List<StickEntry> hookless;
    List<DriverPackInfo>? catalog;

    public DriverChanges Changes { get; } = new();

    static ListView List(params (string Name, int Width)[] cols)
    {
        var lv = new ListView { View = View.Details, FullRowSelect = true, HideSelection = false, Width = 700, Height = 120, MultiSelect = true };
        foreach (var (n, w) in cols) lv.Columns.Add(n, w);
        return lv;
    }

    public DriverPacksDialog(DriverStore store, long freeBytes, List<StickEntry> hookless)
    {
        this.store = store;
        this.freeBytes = freeBytes;
        this.hookless = hookless;
        Text = "Driver packs";
        Font = Theme.Body;
        Load += (_, _) => Theme.ApplyWindow(this);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        var root = new TableLayoutPanel { AutoSize = true, ColumnCount = 1, Location = new Point(0, 0), Padding = new Padding(14, 14, 14, 4) };
        Label Head(string t) => new() { Text = t, AutoSize = true, Font = Theme.Strong, Margin = new Padding(3, 12, 3, 4) };
        Label Note(string t) => new() { Text = t, AutoSize = true, MaximumSize = new Size(700, 0), ForeColor = Theme.TextDim, Margin = new Padding(3, 0, 3, 4) };

        root.Controls.Add(Note("When a Windows installer on this stick is used, Setup matches the PC's model to a pack here and installs it. " +
                               "Packs are kept on the tools partition and used by every Windows installer on the stick."));
        root.Controls.Add(Head("On this stick"));
        root.Controls.Add(onStick);
        var stickButtons = new FlowLayoutPanel { AutoSize = true };
        stickButtons.Controls.Add(removeButton);
        root.Controls.Add(stickButtons);

        root.Controls.Add(Head("Add a Dell, HP or Lenovo model"));
        var searchRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        searchRow.Controls.AddRange(new Control[] { searchBox, searchButton, searchStatus });
        root.Controls.Add(searchRow);
        root.Controls.Add(results);
        var addRow = new FlowLayoutPanel { AutoSize = true };
        addRow.Controls.Add(addButton);
        root.Controls.Add(addRow);
        root.Controls.Add(Note("Packs come from each maker's official catalog and are checked against the maker's published checksum. " +
                               "For other PCs (custom builds, Asus, MSI...) use the two options below."));

        root.Controls.Add(Head("For every PC"));
        root.Controls.Add(storageBox);
        root.Controls.Add(Note("Windows Setup loads these by itself and adds them to the new Windows. Downloaded from Intel " +
                               $"(version {DriverPacks.RstVersion}, 12th to 15th Gen; checked against Intel's SHA-512)."));
        root.Controls.Add(wuBox);
        root.Controls.Add(Note("A scheduled task searches Windows Update after start-up (Microsoft matches drivers to the PC's exact hardware) " +
                               "and removes itself once it has worked. It logs to C:\\Windows\\Setup\\Scripts\\MultiBootUSB-drivers.log."));

        if (hookless.Count > 0)
        {
            root.Controls.Add(Head("Windows installers added before this version"));
            root.Controls.Add(Note("These don't install driver packs yet. Ticked ones get the step added to their Setup image (about a minute each; " +
                                   "their other settings stay as they are)."));
            foreach (var e in hookless) hookList.Items.Add(e.MenuName, true);
            hookList.Height = Math.Min(120, 24 * hookless.Count + 8);
            root.Controls.Add(hookList);
        }

        // The buttons stay at the bottom; the rest scrolls if the screen is too small for it all
        var bottom = new TableLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, ColumnCount = 2, Padding = new Padding(14, 6, 14, 12) };
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, WrapContents = false };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true };
        buttons.Controls.AddRange(new Control[] { cancel, ok });
        bottom.Controls.Add(spaceLabel, 0, 0);
        bottom.Controls.Add(buttons, 1, 0);
        var scroller = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
        scroller.Controls.Add(root);
        Controls.Add(scroller);
        Controls.Add(bottom);
        var work = Screen.FromPoint(Cursor.Position).WorkingArea;
        var want = root.GetPreferredSize(Size.Empty);
        ClientSize = new Size(want.Width + SystemInformation.VerticalScrollBarWidth + 4,
                              Math.Min(want.Height + bottom.GetPreferredSize(Size.Empty).Height + 4, work.Height - 60));
        AcceptButton = ok;
        CancelButton = cancel;
        Theme.SetKind(ok, "accent");

        storageBox.Checked = store.StorageVersion.Length > 0;
        wuBox.Checked = store.WindowsUpdate;
        FillStick();

        searchButton.Click += async (_, _) => await Search();
        // Enter in the search box searches (Apply stays the window's main button)
        searchBox.KeyDown += async (_, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; await Search(); } };
        results.SelectedIndexChanged += (_, _) => addButton.Enabled = results.SelectedItems.Count > 0;
        results.DoubleClick += (_, _) => AddSelected();
        addButton.Click += (_, _) => AddSelected();
        onStick.SelectedIndexChanged += (_, _) => removeButton.Enabled = onStick.SelectedItems.Count > 0;
        removeButton.Click += (_, _) => RemoveSelected();
        storageBox.CheckedChanged += (_, _) => UpdateSpace();
        ok.Click += (_, _) =>
        {
            bool hadStorage = store.StorageVersion.Length > 0;
            if (storageBox.Checked != hadStorage || (storageBox.Checked && store.StorageVersion != DriverPacks.RstVersion)) Changes.Storage = storageBox.Checked;
            if (wuBox.Checked != store.WindowsUpdate) Changes.WindowsUpdate = wuBox.Checked;
            for (int i = 0; i < hookless.Count; i++)
                if (hookList.GetItemChecked(i)) Changes.HookEntryIds.Add(hookless[i].Id);
            DialogResult = DialogResult.OK;
        };
    }

    void FillStick()
    {
        onStick.BeginUpdate();
        onStick.Items.Clear();
        foreach (var p in store.Packs.Where(p => !Changes.Remove.Contains(p)))
            onStick.Items.Add(new ListViewItem(new[] { p.Maker, p.Model, p.Os, Format.Size(p.Bytes), "" }) { Tag = p });
        foreach (var p in Changes.Add)
            onStick.Items.Add(new ListViewItem(new[] { p.Maker, p.Model, p.Os, p.Size > 0 ? "~" + Format.Size(p.Size) : "", "to add" }) { Tag = p, ForeColor = Theme.Success });
        foreach (var p in Changes.Remove)
            onStick.Items.Add(new ListViewItem(new[] { p.Maker, p.Model, p.Os, Format.Size(p.Bytes), "to remove" }) { Tag = p, ForeColor = Theme.Danger });
        if (onStick.Items.Count == 0) onStick.Items.Add(new ListViewItem(new[] { "", "No driver packs yet", "", "", "" }) { ForeColor = Theme.TextDim });
        onStick.EndUpdate();
        UpdateSpace();
    }

    void UpdateSpace()
    {
        // Unpacked packs are usually bigger than the download (they're compressed): about 1.5x is allowed for
        long adding = Changes.Add.Sum(p => (long)((p.Size > 0 ? p.Size : 2L << 30) * 1.5)) + (storageBox.Checked && store.StorageVersion.Length == 0 ? 50L << 20 : 0);
        long freeing = Changes.Remove.Sum(p => p.Bytes);
        long after = freeBytes - adding + freeing;
        spaceLabel.Text = $"Tools partition: {Format.Size(freeBytes)} free now, about {Format.Size(Math.Max(0, after))} after this.";
        spaceLabel.ForeColor = after < 0 ? Theme.Danger : Theme.Text;
        if (after < 0) spaceLabel.Text += " Not enough room: make the tools partition bigger, or remove a pack.";
        ok.Enabled = after >= 0;
    }

    async Task Search()
    {
        string q = searchBox.Text.Trim();
        if (q.Length < 2) return;
        searchButton.Enabled = false;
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
            results.BeginUpdate();
            results.Items.Clear();
            foreach (var p in found)
                results.Items.Add(new ListViewItem(new[] { p.Maker, p.Model, (p.Os + " " + p.OsVersion).Trim(), Short(p.Released), p.Size > 0 ? Format.Size(p.Size) : "" }) { Tag = p });
            results.EndUpdate();
            searchStatus.Text = found.Count == 0 ? "No models found. Try fewer words, e.g. \"840 G8\"." : $"{found.Count} model(s)";
        }
        catch (Exception ex) { searchStatus.Text = "Search failed: " + ex.Message; }
        finally { searchButton.Enabled = true; UseWaitCursor = false; }
    }

    static string Short(string date) => DateTime.TryParse(date, out var d) ? d.ToString("MMM yyyy") : date.Length > 10 ? date[..10] : date;

    void AddSelected()
    {
        foreach (ListViewItem item in results.SelectedItems)
        {
            if (item.Tag is not DriverPackInfo p) continue;
            if (Changes.Add.Any(x => x.Maker == p.Maker && x.Model == p.Model)) continue;
            if (store.Packs.Any(x => x.Maker == p.Maker && x.Model == p.Model && !Changes.Remove.Contains(x))) continue;
            Changes.Add.Add(p);
        }
        FillStick();
    }

    void RemoveSelected()
    {
        foreach (ListViewItem item in onStick.SelectedItems)
        {
            switch (item.Tag)
            {
                case DriverPackInfo p: Changes.Add.Remove(p); break;
                case StoredPack s when Changes.Remove.Contains(s): Changes.Remove.Remove(s); break;   // undo a removal
                case StoredPack s: Changes.Remove.Add(s); break;
            }
        }
        FillStick();
    }
}
