using MultiBootUSB.Core;

namespace MultiBootUSB.Gui;

/// <summary>Automatic setup and driver choices for one Windows installer.</summary>
public class SetupDialog : Form
{
    readonly WindowsSetupOptions o;

    readonly CheckBox enabled = new() { Text = "Automatic setup (answers Windows Setup's questions for you)", AutoSize = true, Font = new Font(SystemFonts.MessageBoxFont!, FontStyle.Bold) };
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
    readonly ListBox drivers = new() { Width = 520, Height = 80, HorizontalScrollbar = true };
    readonly Panel options = new() { AutoSize = true, Dock = DockStyle.Fill };

    public SetupDialog(string isoName, WindowsSetupOptions current)
    {
        o = current.Clone();
        Text = $"Windows setup: {isoName}";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false; MaximizeBox = false; ShowInTaskbar = false;
        Font = SystemFonts.MessageBoxFont!;
        AutoSize = true; AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(14);

        var root = new TableLayoutPanel { AutoSize = true, ColumnCount = 1, Dock = DockStyle.Fill };
        Label Note(string t) => new() { Text = t, AutoSize = true, MaximumSize = new Size(560, 0), ForeColor = SystemColors.GrayText, Margin = new Padding(22, 0, 3, 6) };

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

        root.Controls.Add(new Label { Text = "Drivers added to Setup (e.g. Intel RST/VMD so Setup can see the disk):", AutoSize = true, Margin = new Padding(3, 12, 3, 4), Font = new Font(SystemFonts.MessageBoxFont!, FontStyle.Bold) });
        root.Controls.Add(drivers);
        var drvButtons = new FlowLayoutPanel { AutoSize = true };
        var addDrv = new Button { Text = "Add folder...", AutoSize = true };
        var removeDrv = new Button { Text = "Remove", AutoSize = true };
        drvButtons.Controls.AddRange(new Control[] { addDrv, removeDrv });
        root.Controls.Add(drvButtons);
        root.Controls.Add(Note("Choose folders with the extracted driver files (.inf). Subfolders are included."));

        var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 10, 0, 0) };
        var ok = new Button { Text = "OK", AutoSize = true };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true };
        buttons.Controls.AddRange(new Control[] { cancel, ok });
        root.Controls.Add(buttons);
        Controls.Add(root);
        AcceptButton = ok;
        CancelButton = cancel;

        edition.Items.AddRange(new object[] { "Ask during setup", "Home", "Pro" });

        // current values
        enabled.Checked = o.Enabled;
        local.Checked = o.LocalAccount;
        account.Text = o.AccountName;
        checks.Checked = o.SkipHardwareChecks;
        uk.Checked = o.UkRegion;
        privacy.Checked = o.SkipPrivacy;
        wifi.Checked = o.SkipWifi;
        bitlocker.Checked = o.NoAutoBitLocker;
        computer.Text = o.ComputerName;
        org.Text = o.Organization;
        edition.SelectedIndex = (int)o.Edition;
        key.Text = o.ProductKey;
        foreach (var d in o.DriverFolders) drivers.Items.Add(d);

        void Sync()
        {
            options.Enabled = enabled.Checked;
            account.Enabled = enabled.Checked && local.Checked;
            removeDrv.Enabled = drivers.SelectedIndex >= 0;
        }
        enabled.CheckedChanged += (_, _) => Sync();
        local.CheckedChanged += (_, _) => Sync();
        drivers.SelectedIndexChanged += (_, _) => Sync();
        Sync();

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
    }

    /// <summary>The chosen options, after OK.</summary>
    public WindowsSetupOptions Result => o;
}
