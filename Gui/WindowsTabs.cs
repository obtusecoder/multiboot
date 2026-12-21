using MultiBootUSB.Core;

namespace MultiBootUSB.Gui;

/// <summary>
/// The Windows tabs of the selected ISO (Setup, Drivers, Editions, Run After): what was the Windows setup window,
/// now inside the ISOs page. Changes are kept straight away (no OK button); problems show in red under them.
/// </summary>
public static class WindowsTabs
{
    static Label Note(string t, int width) => new() { Text = t, AutoSize = true, MaximumSize = new Size(width, 0), ForeColor = Theme.TextDim, Margin = new Padding(3, 2, 3, 8) };
    static Label Key(string t) => new() { Text = t, AutoSize = true, ForeColor = Theme.TextDim, Margin = new Padding(3, 8, 3, 3) };

    static FlowLayoutPanel Column(int width) => new()
    {
        FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Width = width, Margin = new Padding(0), Padding = new Padding(0),
    };

    /// <summary>Automatic setup: profile, the answers, account, PC name, edition and key.</summary>
    public static Control Setup(WindowsSetupOptions o, int width, ToolTip tips, Action changed, Form owner)
    {
        var col = Column(width);
        bool loading = true;
        var problems = new Label { AutoSize = true, MaximumSize = new Size(width, 0), ForeColor = Theme.Danger, Margin = new Padding(3, 6, 3, 3) };

        // Profiles: saved sets of choices in the registry on this PC (never any passwords)
        var profiles = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = width - 170 };
        var save = new Button { Text = "Save", AutoSize = true };
        var delete = new Button { Text = "Delete", AutoSize = true };
        tips.SetToolTip(save, "Save these choices as a profile on this PC (e.g. a client's name)");
        col.Controls.Add(Key("Profile"));
        var profileRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
        profileRow.Controls.AddRange(new Control[] { profiles, save, delete });
        col.Controls.Add(profileRow);

        CheckBox Box(string text, string tip, bool on, int indent = 0)
        {
            var c = new CheckBox { Text = text, AutoSize = true, Checked = on, Margin = new Padding(3 + indent, 4, 3, 2) };
            tips.SetToolTip(c, tip);
            col.Controls.Add(c);
            return c;
        }
        var enabled = Box("Automatic Setup", "Answers Windows Setup's questions for you. You still pick the disk, so it's always a clean install where you choose.\n" +
                                             "The answers go inside this ISO's own Setup; other installers on the stick aren't affected.", o.Enabled);
        enabled.Font = Theme.Strong;
        var local = Box("Local Account", "No Microsoft account or internet needed", o.LocalAccount, 22);
        var checks = Box("Skip Hardware Checks", "Skips the TPM 2.0, Secure Boot, RAM and CPU checks", o.SkipHardwareChecks, 22);
        var uk = Box("UK Region", "English (UK) formats, UK keyboard and UK time zone", o.UkRegion, 22);
        var privacy = Box("Skip Privacy Questions", "Skips the privacy questions, with the most private choices", o.SkipPrivacy, 22);
        var wifi = Box("Skip Wi-Fi Screen", "Skips the Wi-Fi screen during setup", o.SkipWifi, 22);
        var bitlocker = Box("No Auto BitLocker", "Stops Windows turning BitLocker device encryption on by itself", o.NoAutoBitLocker, 22);

        int half = (width - 16) / 2;
        var grid = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, Margin = new Padding(0, 6, 0, 0) };
        TextBox Field(string label, string value, int max, string placeholder, string tip, int column, int row)
        {
            var cell = Column(half);
            cell.Controls.Add(Key(label));
            var t = new TextBox { Text = value, MaxLength = max, Width = half - 8, PlaceholderText = placeholder };
            tips.SetToolTip(t, tip);
            cell.Controls.Add(t);
            grid.Controls.Add(cell, column, row);
            return t;
        }
        var account = Field("Account Name", o.AccountName, 20, "Ask", "Filled in: Setup creates this administrator account with no password, and Windows asks for a new " +
                            "password at the first sign-in (no password is stored on the stick).\nEmpty: Windows' own screen asks for the name and password.", 0, 0);
        var computer = Field("PC Name", o.ComputerName, 15, "Ask", "The new PC's name (up to 15 letters, numbers and dashes)", 1, 0);
        var editionCell = Column(half);
        editionCell.Controls.Add(Key("Edition"));
        var edition = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = half - 8, Items = { "Ask", "Home", "Pro" } };
        edition.SelectedIndex = Math.Clamp((int)o.Edition, 0, 2);
        tips.SetToolTip(edition, "Home or Pro installs that edition without asking (using Microsoft's generic install key; it doesn't activate Windows).");
        editionCell.Controls.Add(edition);
        grid.Controls.Add(editionCell, 0, 1);
        var key = Field("Product Key", o.ProductKey, 29, "None", "A product key entered here is used instead of the generic install key", 1, 1);
        var org = Field("Organisation", o.Organization, 60, "None", "Shown in Windows as the registered organisation", 0, 2);
        col.Controls.Add(grid);
        col.Controls.Add(Note("You still pick the disk.", width));
        col.Controls.Add(problems);

        void Sync()
        {
            foreach (Control c in new Control[] { local, checks, uk, privacy, wifi, bitlocker, grid }) c.Enabled = enabled.Checked;
            account.Enabled = enabled.Checked && local.Checked;
            delete.Enabled = profiles.SelectedIndex > 0;
        }
        void Collect()
        {
            if (loading) return;
            o.Enabled = enabled.Checked;
            o.LocalAccount = local.Checked;
            o.AccountName = local.Checked ? account.Text.Trim() : "";
            o.SkipHardwareChecks = checks.Checked;
            o.UkRegion = uk.Checked;
            o.SkipPrivacy = privacy.Checked;
            o.SkipWifi = wifi.Checked;
            o.NoAutoBitLocker = bitlocker.Checked;
            o.ComputerName = computer.Text.Trim();
            o.Organization = org.Text.Trim();
            o.Edition = (SetupEdition)Math.Max(0, edition.SelectedIndex);
            o.ProductKey = key.Text.Trim();
            var p = o.Validate();
            problems.Text = string.Join("\n", p);
            problems.Visible = p.Count > 0;
            Sync();
            changed();
        }
        void Show(WindowsSetupOptions v)
        {
            loading = true;
            enabled.Checked = v.Enabled; local.Checked = v.LocalAccount; account.Text = v.AccountName; checks.Checked = v.SkipHardwareChecks;
            uk.Checked = v.UkRegion; privacy.Checked = v.SkipPrivacy; wifi.Checked = v.SkipWifi; bitlocker.Checked = v.NoAutoBitLocker;
            computer.Text = v.ComputerName; org.Text = v.Organization; edition.SelectedIndex = Math.Clamp((int)v.Edition, 0, 2); key.Text = v.ProductKey;
            // A profile holds the Drivers and Run After choices too
            o.DriverFolders = v.DriverFolders.ToList();
            o.DriverPacksMode = v.DriverPacksMode;
            o.PostInstallFolder = v.PostInstallFolder;
            o.PostInstallRun = v.PostInstallRun;
            loading = false;
            Collect();
        }
        void LoadNames(string? select)
        {
            loading = true;
            profiles.Items.Clear();
            profiles.Items.Add("(None)");
            foreach (var n in RegistryStore.LoadProfiles().Keys.OrderBy(n => n)) profiles.Items.Add(n);
            profiles.SelectedItem = select != null && profiles.Items.Contains(select) ? select : "(None)";
            loading = false;
        }
        LoadNames(null);
        loading = false;

        foreach (var c in new[] { enabled, local, checks, uk, privacy, wifi, bitlocker }) c.CheckedChanged += (_, _) => Collect();
        foreach (var t in new[] { account, computer, key, org }) t.TextChanged += (_, _) => Collect();
        edition.SelectedIndexChanged += (_, _) => Collect();
        profiles.SelectedIndexChanged += (_, _) =>
        {
            if (loading) return;
            if (profiles.SelectedIndex > 0 && RegistryStore.LoadProfiles().TryGetValue((string)profiles.SelectedItem!, out var p)) Show(p);
            Sync();
        };
        save.Click += (_, _) =>
        {
            string? name = TextPrompt.Show(owner, "Save Profile", "Name for these choices (e.g. a client's name):",
                profiles.SelectedIndex > 0 ? (string)profiles.SelectedItem! : "");
            if (string.IsNullOrWhiteSpace(name)) return;
            RegistryStore.SaveProfile(name.Trim(), o);
            LoadNames(name.Trim());
            Sync();
        };
        delete.Click += (_, _) =>
        {
            if (profiles.SelectedIndex <= 0) return;
            RegistryStore.DeleteProfile((string)profiles.SelectedItem!);
            LoadNames(null);
            Sync();
        };
        Sync();
        var initial = o.Validate();
        problems.Text = string.Join("\n", initial);
        problems.Visible = initial.Count > 0;
        return col;
    }

    static readonly string[] PackModes = { "Auto", "Always", "Never" };

    /// <summary>Driver packs (automatic, always, never) and driver folders added to Setup.</summary>
    public static Control Drivers(WindowsSetupOptions o, int width, ToolTip tips, Action changed, Form owner)
    {
        var col = Column(width);
        col.Controls.Add(Key("Driver Packs"));
        var mode = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = width - 10, Items = { "Automatic", "Always", "Never" } };
        mode.SelectedIndex = Math.Max(0, Array.IndexOf(PackModes, o.DriverPacksMode));
        tips.SetToolTip(mode, "Automatic: adds the step only when the stick has driver packs (or Windows Update drivers turned on).\n" +
                              "Setup matches the PC's model to a pack on the stick's tools partition and installs it.");
        col.Controls.Add(mode);
        col.Controls.Add(Note("Uses the stick's pack for that PC, if it has one.", width));

        col.Controls.Add(Key("Extra Drivers for Setup"));
        var list = new ListBox { Width = width - 10, Height = 96, HorizontalScrollbar = true };
        foreach (var d in o.DriverFolders) list.Items.Add(d);
        tips.SetToolTip(list, "Folders of extracted drivers (.inf files) that Setup loads, e.g. so it can see the disk. Subfolders are included.");
        col.Controls.Add(list);
        var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 6, 0, 0) };
        var add = new Button { Text = "Add Folder", AutoSize = true };
        var remove = new Button { Text = "Remove", AutoSize = true, Enabled = false };
        row.Controls.AddRange(new Control[] { add, remove });
        col.Controls.Add(row);

        void Collect()
        {
            o.DriverPacksMode = PackModes[Math.Max(0, mode.SelectedIndex)];
            o.DriverFolders = list.Items.Cast<string>().ToList();
            remove.Enabled = list.SelectedIndex >= 0;
            changed();
        }
        mode.SelectedIndexChanged += (_, _) => Collect();
        list.SelectedIndexChanged += (_, _) => remove.Enabled = list.SelectedIndex >= 0;
        add.Click += (_, _) =>
        {
            using var dlg = new FolderBrowserDialog { Description = "Folder with the drivers (.inf files)", UseDescriptionForTitle = true };
            if (dlg.ShowDialog(owner) != DialogResult.OK) return;
            if (!Directory.EnumerateFiles(dlg.SelectedPath, "*.inf", SearchOption.AllDirectories).Any())
            {
                MessageBox.Show(owner, "That folder has no driver files (.inf). Choose the folder the drivers were extracted to.", "BootHop",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            if (!list.Items.Contains(dlg.SelectedPath)) list.Items.Add(dlg.SelectedPath);
            Collect();
        };
        remove.Click += (_, _) => { if (list.SelectedIndex >= 0) list.Items.RemoveAt(list.SelectedIndex); Collect(); };
        return col;
    }

    /// <summary>Your own files to run after Windows installs (needs automatic setup).</summary>
    public static Control RunAfter(WindowsSetupOptions o, int width, ToolTip tips, Action changed, Form owner)
    {
        var col = Column(width);
        if (!o.Enabled) col.Controls.Add(new Label { Text = "Turn on Automatic Setup (Setup tab) to use this.", AutoSize = true, MaximumSize = new Size(width, 0), ForeColor = Theme.WarnIcon, Margin = new Padding(3, 2, 3, 8) });
        col.Controls.Add(Key("Folder"));
        var folder = new TextBox { Width = width - 10, ReadOnly = true, Text = o.PostInstallFolder, PlaceholderText = "None" };
        col.Controls.Add(folder);
        var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 6, 0, 0) };
        var browse = new Button { Text = "Choose Folder", AutoSize = true };
        var clear = new Button { Text = "None", AutoSize = true };
        row.Controls.AddRange(new Control[] { browse, clear });
        col.Controls.Add(row);
        col.Controls.Add(Key("File to Run"));
        var run = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = width - 10 };
        col.Controls.Add(run);
        col.Controls.Add(Note("The whole folder goes into this installer on the stick. Setup puts it in C:\\BootHop\\PostInstall on the new PC and runs " +
                              "the file at the first sign-in (.cmd, .bat, .ps1, .exe or .msi). Its output goes to run.log in that folder.", width));
        bool loading = false;

        void Fill(string dir, string pick)
        {
            loading = true;
            folder.Text = dir;
            run.Items.Clear();
            if (dir.Length > 0 && Directory.Exists(dir))
                foreach (var f in Directory.EnumerateFiles(dir)
                             .Where(f => new[] { ".cmd", ".bat", ".ps1", ".exe", ".msi" }.Contains(Path.GetExtension(f).ToLowerInvariant()))
                             .Select(f => Path.GetFileName(f)!).OrderBy(f => f))
                    run.Items.Add(f);
            if (pick.Length > 0 && run.Items.Contains(pick)) run.SelectedItem = pick;
            else if (run.Items.Count == 1) run.SelectedIndex = 0;
            run.Enabled = dir.Length > 0;
            loading = false;
        }
        void Collect()
        {
            if (loading) return;
            o.PostInstallFolder = folder.Text;
            o.PostInstallRun = folder.Text.Length > 0 ? run.SelectedItem as string ?? "" : "";
            changed();
        }
        Fill(o.PostInstallFolder, o.PostInstallRun);
        run.SelectedIndexChanged += (_, _) => Collect();
        browse.Click += (_, _) =>
        {
            using var dlg = new FolderBrowserDialog { Description = "Folder with the files to run after Windows installs", UseDescriptionForTitle = true };
            if (dlg.ShowDialog(owner) != DialogResult.OK) return;
            Fill(dlg.SelectedPath, "");
            Collect();
            if (run.Items.Count == 0)
                MessageBox.Show(owner, "That folder has no .cmd, .bat, .ps1, .exe or .msi file to run.", "BootHop", MessageBoxButtons.OK, MessageBoxIcon.Information);
        };
        clear.Click += (_, _) => { Fill("", ""); Collect(); };
        return col;
    }

    /// <summary>Which Windows editions to keep when install.esd is converted.</summary>
    public static Control Editions(IsoImage iso, int width, Action changed)
    {
        var col = Column(width);
        var count = new Label { AutoSize = true, Margin = new Padding(3, 4, 3, 6) };
        col.Controls.Add(count);
        var box = new CheckedListBox { CheckOnClick = true, Width = width - 10, Height = Math.Min(300, 24 * iso.Editions.Count + 8), BorderStyle = BorderStyle.None };
        foreach (var ed in iso.Editions) box.Items.Add(ed.Name, iso.KeepEditions.Contains(ed.Index));
        col.Controls.Add(box);
        var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 6, 0, 0) };
        var all = new Button { Text = "All", AutoSize = true };
        var homePro = new Button { Text = "Home and Pro", AutoSize = true };
        row.Controls.AddRange(new Control[] { all, homePro });
        col.Controls.Add(row);
        col.Controls.Add(Note("Fewer editions = smaller and faster. Windows Setup only offers the editions kept here.", width));
        bool loading = false;

        void Collect()
        {
            if (loading) return;
            var keep = new HashSet<int>();
            for (int i = 0; i < box.Items.Count; i++) if (box.GetItemChecked(i)) keep.Add(iso.Editions[i].Index);
            if (keep.Count > 0) iso.KeepEditions = keep;
            count.Text = $"Editions: {iso.KeepEditions.Count} of {iso.Editions.Count} included";
            changed();
        }
        count.Text = $"Editions: {iso.KeepEditions.Count} of {iso.Editions.Count} included";
        box.ItemCheck += (_, e) =>
        {
            // Keep at least one
            if (e.NewValue == CheckState.Unchecked && box.CheckedIndices.Count == 1 && box.CheckedIndices[0] == e.Index) e.NewValue = CheckState.Checked;
            else box.BeginInvoke(new Action(Collect));
        };
        all.Click += (_, _) => { loading = true; for (int i = 0; i < box.Items.Count; i++) box.SetItemChecked(i, true); loading = false; Collect(); };
        homePro.Click += (_, _) =>
        {
            var def = IsoImage.DefaultEditions(iso.Editions);
            loading = true;
            for (int i = 0; i < iso.Editions.Count; i++) box.SetItemChecked(i, def.Contains(iso.Editions[i].Index));
            loading = false;
            Collect();
        };
        return col;
    }
}
