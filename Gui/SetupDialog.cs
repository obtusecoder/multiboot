using MultiBootUSB.Core;

namespace MultiBootUSB.Gui;

/// <summary>Automatic setup and driver choices for one Windows installer.</summary>
public class SetupDialog : Form
{
    WindowsSetupOptions o;
    readonly ComboBox profiles = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 220 };
    readonly TextBox postFolder = new() { Width = 360, ReadOnly = true };
    readonly ComboBox postRun = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 260 };
    bool loadingProfile;

    static readonly string[] PackModes = { "Auto", "Always", "Never" };
    readonly ComboBox usePacks = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 400,
        Items = { "Automatic: only when the stick has driver packs", "Always add the driver-pack step", "Never" } };
    readonly CheckBox enabled = new() { Text = "Automatic setup (answers Windows Setup's questions for you)", AutoSize = true, Font = Theme.Strong };
    readonly CheckBox local = new() { Text = "Local account: no Microsoft account or internet needed", AutoSize = true };
    readonly TextBox account = new() { Width = 180, MaxLength = 20 };
    readonly CheckBox checks = new() { Text = "Skip hardware checks (TPM 2.0, Secure Boot, RAM, CPU)", AutoSize = true };
    readonly CheckBox uk = new() { Text = "English (UK) formats, UK keyboard and UK time zone", AutoSize = true };
    readonly CheckBox privacy = new() { Text = "Skip the privacy questions (most private choices)", AutoSize = true };
    readonly CheckBox wifi = new() { Text = "Skip the Wi-Fi screen", AutoSize = true };
    readonly CheckBox bitlocker = new() { Text = "Stop Windows turning BitLocker device encryption on by itself", AutoSize = true };
    readonly TextBox computer = new() { Width = 180, MaxLength = 15 };
    readonly TextBox org = new() { Width = 180, MaxLength = 60 };
    readonly ComboBox edition = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 180 };
    readonly TextBox key = new() { Width = 260, MaxLength = 29 };
    readonly ListBox drivers = new() { Width = 470, Height = 90, HorizontalScrollbar = true };
    readonly Panel options = new() { AutoSize = true, Dock = DockStyle.Fill };

    public SetupDialog(string isoName, WindowsSetupOptions current)
    {
        o = current.Clone();
        Text = $"Windows setup: {isoName}";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false; MaximizeBox = false; ShowInTaskbar = false;
        Font = Theme.Body;
        Load += (_, _) => Theme.ApplyWindow(this);
        AutoSize = true; AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(14);

        var root = new TableLayoutPanel { AutoSize = true, ColumnCount = 1, Dock = DockStyle.Fill };
        Label Note(string t) => new() { Text = t, AutoSize = true, MaximumSize = new Size(470, 0), ForeColor = Theme.TextDim, Margin = new Padding(22, 0, 3, 6) };

        // Saved sets of choices (kept in the registry on this PC; no passwords are ever part of them)
        var profileRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 0, 0, 8) };
        var saveProfile = new Button { Text = "Save as profile...", AutoSize = true };
        var deleteProfile = new Button { Text = "Delete", AutoSize = true };
        profileRow.Controls.Add(new Label { Text = "Profile:", AutoSize = true, Margin = new Padding(3, 7, 3, 0) });
        profileRow.Controls.AddRange(new Control[] { profiles, saveProfile, deleteProfile });
        root.Controls.Add(profileRow);
        root.Controls.Add(enabled);
        root.Controls.Add(Note("You still choose the disk in Setup, so it's always a clean install where you pick. " +
                               "These answers go inside this ISO's own Setup, so other installers on the stick aren't affected."));

        var opt = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, Margin = new Padding(18, 4, 0, 0) };
        void Row(Control a, Control? b = null)
        {
            opt.Controls.Add(a);
            if (b != null) opt.Controls.Add(b); else opt.SetColumnSpan(a, 2);
        }
        Label L(string t) => new() { Text = t, AutoSize = true, Margin = new Padding(3, 7, 8, 3) };
        Row(local);
        Row(L("Account name (optional):"), account);
        var accountNote = Note("Filled in: Setup creates this administrator account with no password, and Windows asks for a new " +
                               "password at the first sign-in (no password is stored on the stick). Empty: Windows' own screen asks for the name and password.");
        Row(accountNote);
        Row(checks);
        Row(uk);
        Row(privacy);
        Row(wifi);
        Row(bitlocker);
        Row(L("Computer name (optional):"), computer);
        Row(L("Organisation (optional):"), org);
        Row(L("Edition:"), edition);
        Row(L("Product key (optional):"), key);
        Row(Note("Edition Home or Pro installs that edition without asking (using Microsoft's generic install key; it doesn't activate Windows). " +
                 "A product key you enter here is used instead."));
        options.Controls.Add(opt);
        root.Controls.Add(options);

        // Right-hand column: drivers and your own files (the window is wide rather than tall, to fit 1080p screens)
        var right = new TableLayoutPanel { AutoSize = true, ColumnCount = 1, Dock = DockStyle.Fill, Margin = new Padding(18, 0, 0, 0) };
        right.Controls.Add(new Label { Text = "Driver packs (Driver packs, on the toolbar): install the one for the PC being set up", AutoSize = true, Font = Theme.Strong, Margin = new Padding(3, 4, 3, 2) });
        right.Controls.Add(usePacks);
        right.Controls.Add(Note("Works with or without automatic setup. Setup matches the PC's model to a pack on the stick's tools partition " +
                               "and installs it; without a match, Windows' own drivers are used."));
        right.Controls.Add(new Label { Text = "Drivers added to Setup (e.g. Intel RST/VMD so Setup can see the disk):", AutoSize = true, Margin = new Padding(3, 12, 3, 4), Font = Theme.Strong });
        right.Controls.Add(drivers);
        var drvButtons = new FlowLayoutPanel { AutoSize = true };
        var addDrv = new Button { Text = "Add folder...", AutoSize = true };
        var removeDrv = new Button { Text = "Remove", AutoSize = true };
        drvButtons.Controls.AddRange(new Control[] { addDrv, removeDrv });
        right.Controls.Add(drvButtons);
        right.Controls.Add(Note("Choose folders with the extracted driver files (.inf). Subfolders are included."));

        right.Controls.Add(new Label { Text = "After Windows installs, run your own files (needs automatic setup):", AutoSize = true, Margin = new Padding(3, 12, 3, 4), Font = Theme.Strong });
        var postRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        var browsePost = new Button { Text = "Folder...", AutoSize = true };
        var clearPost = new Button { Text = "None", AutoSize = true };
        postRow.Controls.AddRange(new Control[] { postFolder, browsePost, clearPost });
        right.Controls.Add(postRow);
        var runRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        runRow.Controls.Add(new Label { Text = "File to run:", AutoSize = true, Margin = new Padding(3, 7, 3, 0) });
        runRow.Controls.Add(postRun);
        right.Controls.Add(runRow);
        right.Controls.Add(Note("The whole folder is copied into this installer on the stick; Setup puts it in C:\\BootHop\\PostInstall on the new PC, " +
                               "and the file runs at the first sign-in (.cmd, .bat, .ps1, .exe or .msi). Its output goes to run.log in that folder."));

        var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 10, 0, 0) };
        var ok = new Button { Text = "OK", AutoSize = true };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true };
        buttons.Controls.AddRange(new Control[] { cancel, ok });
        var cols = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, Dock = DockStyle.Fill };
        cols.Controls.Add(root, 0, 0);
        cols.Controls.Add(right, 1, 0);
        cols.Controls.Add(buttons, 0, 1);
        cols.SetColumnSpan(buttons, 2);
        Controls.Add(cols);
        AcceptButton = ok;
        CancelButton = cancel;

        edition.Items.AddRange(new object[] { "Ask during setup", "Home", "Pro" });
        Display(o);
        LoadProfileNames(null);

        void Sync()
        {
            options.Enabled = enabled.Checked;
            account.Enabled = enabled.Checked && local.Checked;
            removeDrv.Enabled = drivers.SelectedIndex >= 0;
            postRun.Enabled = postFolder.Text.Length > 0;
            deleteProfile.Enabled = profiles.SelectedIndex > 0;
        }
        enabled.CheckedChanged += (_, _) => Sync();
        local.CheckedChanged += (_, _) => Sync();
        drivers.SelectedIndexChanged += (_, _) => Sync();
        Sync();

        profiles.SelectedIndexChanged += (_, _) =>
        {
            if (loadingProfile || profiles.SelectedIndex <= 0) { Sync(); return; }
            if (RegistryStore.LoadProfiles().TryGetValue((string)profiles.SelectedItem!, out var p)) Display(p);
            Sync();
        };
        saveProfile.Click += (_, _) =>
        {
            string? name = TextPrompt.Show(this, "Save profile", "Name for these choices (e.g. a client's name):",
                profiles.SelectedIndex > 0 ? (string)profiles.SelectedItem! : "");
            if (string.IsNullOrWhiteSpace(name)) return;
            Collect();
            RegistryStore.SaveProfile(name.Trim(), o);
            LoadProfileNames(name.Trim());
            Sync();
        };
        deleteProfile.Click += (_, _) =>
        {
            if (profiles.SelectedIndex <= 0) return;
            RegistryStore.DeleteProfile((string)profiles.SelectedItem!);
            LoadProfileNames(null);
            Sync();
        };
        browsePost.Click += (_, _) =>
        {
            using var dlg = new FolderBrowserDialog { Description = "Folder with the files to run after Windows installs", UseDescriptionForTitle = true };
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            SetPostFolder(dlg.SelectedPath, "");
            if (postRun.Items.Count == 0)
                MessageBox.Show(this, "That folder has no .cmd, .bat, .ps1, .exe or .msi file to run.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            Sync();
        };
        clearPost.Click += (_, _) => { SetPostFolder("", ""); Sync(); };


        addDrv.Click += (_, _) =>
        {
            using var dlg = new FolderBrowserDialog { Description = "Folder with the drivers (.inf files)", UseDescriptionForTitle = true };
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            if (!Directory.EnumerateFiles(dlg.SelectedPath, "*.inf", SearchOption.AllDirectories).Any())
            {
                MessageBox.Show(this, "That folder has no driver files (.inf). Choose the folder the drivers were extracted to.", Text,
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            if (!drivers.Items.Contains(dlg.SelectedPath)) drivers.Items.Add(dlg.SelectedPath);
            Sync();
        };
        removeDrv.Click += (_, _) => { if (drivers.SelectedIndex >= 0) drivers.Items.RemoveAt(drivers.SelectedIndex); Sync(); };

        ok.Click += (_, _) =>
        {
            Collect();
            var problems = o.Validate();
            if (problems.Count > 0)
            {
                MessageBox.Show(this, string.Join("\n", problems), Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            DialogResult = DialogResult.OK;
        };
    }

    /// <summary>Shows a set of choices in the window.</summary>
    void Display(WindowsSetupOptions v)
    {
        enabled.Checked = v.Enabled;
        local.Checked = v.LocalAccount;
        account.Text = v.AccountName;
        checks.Checked = v.SkipHardwareChecks;
        uk.Checked = v.UkRegion;
        privacy.Checked = v.SkipPrivacy;
        wifi.Checked = v.SkipWifi;
        bitlocker.Checked = v.NoAutoBitLocker;
        computer.Text = v.ComputerName;
        org.Text = v.Organization;
        edition.SelectedIndex = Math.Clamp((int)v.Edition, 0, 2);
        key.Text = v.ProductKey;
        drivers.Items.Clear();
        foreach (var d in v.DriverFolders) drivers.Items.Add(d);
        usePacks.SelectedIndex = Math.Max(0, Array.IndexOf(PackModes, v.DriverPacksMode));
        SetPostFolder(v.PostInstallFolder, v.PostInstallRun);
    }

    void SetPostFolder(string folder, string run)
    {
        postFolder.Text = folder;
        postRun.Items.Clear();
        if (folder.Length > 0 && Directory.Exists(folder))
            foreach (var f in Directory.EnumerateFiles(folder)
                         .Where(f => new[] { ".cmd", ".bat", ".ps1", ".exe", ".msi" }.Contains(Path.GetExtension(f).ToLowerInvariant()))
                         .Select(f => Path.GetFileName(f)!).OrderBy(f => f))
                postRun.Items.Add(f);
        if (run.Length > 0 && postRun.Items.Contains(run)) postRun.SelectedItem = run;
        else if (postRun.Items.Count == 1) postRun.SelectedIndex = 0;
    }

    void LoadProfileNames(string? select)
    {
        loadingProfile = true;
        profiles.Items.Clear();
        profiles.Items.Add("(none)");
        foreach (var name in RegistryStore.LoadProfiles().Keys.OrderBy(n => n)) profiles.Items.Add(name);
        profiles.SelectedItem = select != null && profiles.Items.Contains(select) ? select : "(none)";
        loadingProfile = false;
    }

    void Collect()
    {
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
        o.DriverFolders = drivers.Items.Cast<string>().ToList();
        o.DriverPacksMode = PackModes[Math.Max(0, usePacks.SelectedIndex)];
        o.PostInstallFolder = postFolder.Text;
        o.PostInstallRun = postFolder.Text.Length > 0 ? postRun.SelectedItem as string ?? "" : "";
    }

    /// <summary>The chosen options, after OK.</summary>
    public WindowsSetupOptions Result => o;
}
