using System.Diagnostics;
using MultiBootUSB.Core;

namespace MultiBootUSB.Gui;

public class MainForm : Form
{
    readonly ComboBox diskBox = new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
    readonly Button refreshButton = new() { Text = "Refresh", AutoSize = true };
    readonly ListView isoList = new()
    {
        View = View.Details, FullRowSelect = true, Dock = DockStyle.Fill, HideSelection = false,
    };
    readonly Button addButton = new() { Text = "Add ISO...", AutoSize = true };
    readonly Button removeButton = new() { Text = "Remove", AutoSize = true };
    readonly Label spaceLabel = new() { AutoSize = true, Anchor = AnchorStyles.Left, Padding = new Padding(8, 0, 0, 0) };
    readonly Button buildButton = new() { Text = "Build USB", AutoSize = true, Font = new Font(SystemFonts.MessageBoxFont!, FontStyle.Bold) };
    readonly Button cliButton = new() { Text = "Open command line", AutoSize = true };
    readonly ProgressBar progress = new() { Dock = DockStyle.Fill, Height = 18 };
    readonly TextBox logBox = new()
    {
        Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill,
        Font = new Font(FontFamily.GenericMonospace, 9f), BackColor = SystemColors.Window,
    };

    readonly List<IsoImage> isos = new();
    bool busy;

    public MainForm()
    {
        Text = "MultiBoot USB Builder";
        Font = SystemFonts.MessageBoxFont!;
        MinimumSize = new Size(720, 560);
        Size = new Size(860, 640);
        StartPosition = FormStartPosition.CenterScreen;

        isoList.Columns.Add("Boot menu name", 220);
        isoList.Columns.Add("Type", 100);
        isoList.Columns.Add("Size", 80);
        isoList.Columns.Add("File", 360);

        // --- layout ---
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(10), ColumnCount = 1, RowCount = 7 };
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));          // disk label
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));          // disk row
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));          // iso label
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 50));       // iso list
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));          // buttons
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));          // progress
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 50));       // log

        root.Controls.Add(new Label { Text = "USB drive (everything on it will be erased):", AutoSize = true });

        var diskRow = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2 };
        diskRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        diskRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        diskRow.Controls.Add(diskBox, 0, 0);
        diskRow.Controls.Add(refreshButton, 1, 0);
        root.Controls.Add(diskRow);

        root.Controls.Add(new Label { Text = "ISOs (boot menu order):", AutoSize = true, Padding = new Padding(0, 8, 0, 0) });
        root.Controls.Add(isoList);

        var buttons = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = false };
        buttons.Controls.AddRange(new Control[] { addButton, removeButton, spaceLabel });
        var rightButtons = new FlowLayoutPanel { Dock = DockStyle.Right, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, WrapContents = false };
        rightButtons.Controls.AddRange(new Control[] { buildButton, cliButton });
        var buttonRow = new Panel { Dock = DockStyle.Top, Height = buildButton.PreferredSize.Height + 10 };
        buttonRow.Controls.Add(buttons);
        buttonRow.Controls.Add(rightButtons);
        root.Controls.Add(buttonRow);

        root.Controls.Add(progress);
        root.Controls.Add(logBox);
        Controls.Add(root);

        // --- events ---
        refreshButton.Click += (_, _) => LoadDisks();
        addButton.Click += (_, _) => AddIsos();
        removeButton.Click += (_, _) => RemoveSelected();
        buildButton.Click += (_, _) => BuildStick();
        cliButton.Click += (_, _) => OpenCommandLine();
        diskBox.SelectedIndexChanged += (_, _) => UpdateSpace();
        FormClosing += (_, e) =>
        {
            if (busy && MessageBox.Show(this, "A build is running. Closing now will leave the USB drive half-written.\n\nClose anyway?",
                    Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                e.Cancel = true;
        };

        Shown += (_, _) => LoadDisks();
        UpdateSpace();
    }

    void Log(string msg)
    {
        if (InvokeRequired) { BeginInvoke(new Action(() => Log(msg))); return; }
        logBox.AppendText($"[{DateTime.Now:HH:mm:ss}] {msg}{Environment.NewLine}");
    }

    async void LoadDisks()
    {
        SetBusy(true);
        try
        {
            var disks = await Task.Run(DiskService.ListUsbDisks);
            diskBox.Items.Clear();
            foreach (var d in disks) diskBox.Items.Add(d);
            if (diskBox.Items.Count > 0) diskBox.SelectedIndex = 0;
            Log(disks.Count == 0 ? "No USB drives found. Plug one in and click Refresh." : $"Found {disks.Count} USB drive(s).");
        }
        catch (Exception ex) { Log("Could not list drives: " + ex.Message); }
        finally { SetBusy(false); }
    }

    async void AddIsos()
    {
        using var dlg = new OpenFileDialog
        {
            Filter = "ISO images (*.iso)|*.iso",
            Multiselect = true,
            Title = "Add ISO files",
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;

        SetBusy(true);
        try
        {
            foreach (var path in dlg.FileNames)
            {
                if (isos.Any(i => i.Path.Equals(path, StringComparison.OrdinalIgnoreCase)))
                {
                    Log($"{Path.GetFileName(path)} is already in the list.");
                    continue;
                }
                Log($"Checking {Path.GetFileName(path)}...");
                try
                {
                    var iso = await Task.Run(() => IsoService.Analyse(path));
                    isos.Add(iso);
                    Log($"    OK: {iso.TypeText}, {Format.Size(iso.ContentBytes)}" +
                        (iso.NeedsWimSplit ? " (install.wim will be split for FAT32)" : ""));
                }
                catch (Exception ex)
                {
                    Log("    Can't use this ISO: " + ex.Message);
                }
            }
        }
        finally
        {
            RefreshIsoList();
            SetBusy(false);
        }
    }

    void RemoveSelected()
    {
        foreach (ListViewItem item in isoList.SelectedItems)
            isos.Remove((IsoImage)item.Tag!);
        RefreshIsoList();
    }

    void RefreshIsoList()
    {
        isoList.BeginUpdate();
        isoList.Items.Clear();
        foreach (var iso in isos)
        {
            var item = new ListViewItem(new[] { iso.MenuName, iso.TypeText, Format.Size(iso.ContentBytes), iso.Path }) { Tag = iso };
            isoList.Items.Add(item);
        }
        isoList.EndUpdate();
        UpdateSpace();
    }

    void UpdateSpace()
    {
        long need = Builder.RequiredBytes(isos);
        if (diskBox.SelectedItem is UsbDisk d)
        {
            spaceLabel.Text = $"Needs {Format.Size(need)} of {Format.Size(d.SizeBytes)}";
            spaceLabel.ForeColor = need > d.SizeBytes ? Color.Firebrick : SystemColors.ControlText;
        }
        else
        {
            spaceLabel.Text = isos.Count > 0 ? $"Needs {Format.Size(need)}" : "";
            spaceLabel.ForeColor = SystemColors.ControlText;
        }
    }

    async void BuildStick()
    {
        if (diskBox.SelectedItem is not UsbDisk disk)
        {
            MessageBox.Show(this, "Choose a USB drive first.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        var problems = Builder.Validate(disk, isos);
        if (problems.Count > 0)
        {
            MessageBox.Show(this, string.Join("\n", problems), Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        string menu = string.Join("\n", isos.Select((iso, i) => $"  {i + 1}. {iso.MenuName}"));
        var answer = MessageBox.Show(this,
            $"EVERYTHING on this drive will be erased:\n\n  {disk}\n\nBoot menu:\n{menu}\n\nContinue?",
            "Erase USB drive?", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
        if (answer != DialogResult.Yes) return;

        var builder = new Builder();
        builder.Log += Log;
        builder.Progress += p => BeginInvoke(new Action(() => progress.Value = Math.Clamp(p, 0, 100)));

        SetBusy(true);
        try
        {
            await Task.Run(() => builder.Build(disk, isos.ToList()));
            MessageBox.Show(this, "The USB drive is ready.\n\nEject it safely before removing it.", Text,
                MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            Log("BUILD FAILED: " + ex.Message);
            MessageBox.Show(this, "The build failed:\n\n" + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            SetBusy(false);
        }
    }

    void OpenCommandLine()
    {
        // Opens a command prompt in this .exe's folder showing the command-line help.
        // It inherits this app's admin rights, so builds can be run from it.
        string exe = Environment.ProcessPath ?? Application.ExecutablePath;
        Process.Start(new ProcessStartInfo
        {
            FileName = Path.Combine(Environment.SystemDirectory, "cmd.exe"),
            Arguments = $"/k \"\"{exe}\" --help\"",
            WorkingDirectory = Path.GetDirectoryName(exe)!,
            UseShellExecute = true,
        });
    }

    void SetBusy(bool on)
    {
        busy = on;
        foreach (var c in new Control[] { diskBox, refreshButton, addButton, removeButton, buildButton, isoList })
            c.Enabled = !on;
        UseWaitCursor = on;
        if (!on) UpdateSpace();
    }
}
