using MultiBootUSB.Core;

namespace MultiBootUSB.Gui;

/// <summary>
/// Before anything wipes a whole drive (building a new stick, Copy, Test Drive): names the drive and asks for its
/// size in GB to be typed, so it can't be done by accident. The red button only works once the number matches.
/// </summary>
public class ConfirmErase : Form
{
    public static bool Ask(IWin32Window owner, string action, UsbDisk disk, string? details = null)
    {
        using var f = new ConfirmErase(action, disk, details);
        return f.ShowDialog(owner) == DialogResult.OK;
    }

    /// <summary>The number to type: the drive's size in whole GB as people say it (a "64 GB" stick shows as 59.6 GB in Windows).</summary>
    public static string SizeWord(UsbDisk disk)
    {
        double decimalGb = disk.SizeBytes / 1e9;
        // Marketed sizes: 8, 16, 32, 64, 128, 256... (a drive holds a little less than its label)
        foreach (int m in new[] { 1, 2, 4, 8, 16, 32, 64, 128, 256, 512, 1000, 1024, 2000, 2048, 4000, 4096 })
            if (decimalGb <= m * 1.02 && decimalGb >= m * 0.85) return m.ToString();
        return Math.Round(decimalGb).ToString("0");
    }

    internal ConfirmErase(string action, UsbDisk disk, string? details)
    {
        string word = SizeWord(disk);
        Text = "BootHop";
        Font = Theme.Body;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;

        var root = new TableLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 1, Location = new Point(0, 0), Margin = new Padding(0), Padding = new Padding(0) };
        var body = new TableLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 1, Padding = new Padding(20, 18, 20, 12), Margin = new Padding(0), Dock = DockStyle.Fill };
        body.Controls.Add(new Label { Text = $"{action} {disk.Name} ({word} GB)?", AutoSize = true, MaximumSize = new Size(440, 0), Font = Theme.Title, Margin = new Padding(0, 0, 0, 8) });
        body.Controls.Add(new Label { Text = $"Everything on Disk {disk.Number} will be deleted. This can't be undone.", AutoSize = true, MaximumSize = new Size(440, 0), Margin = new Padding(0, 0, 0, 6) });
        if (!string.IsNullOrEmpty(details))
            body.Controls.Add(new Label { Text = details, AutoSize = true, MaximumSize = new Size(440, 0), ForeColor = Theme.TextDim, Margin = new Padding(0, 0, 0, 6) });
        body.Controls.Add(new Label { Text = $"Type {word} to confirm", AutoSize = true, ForeColor = Theme.TextDim, Margin = new Padding(0, 8, 0, 3) });
        var box = new TextBox { Width = 440 };
        body.Controls.Add(box);

        var foot = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Fill, Padding = new Padding(20, 10, 20, 14), Margin = new Padding(0), WrapContents = false };
        var go = new Button { Text = action.Split(' ')[0], AutoSize = true, Enabled = false };
        var cancel = new Button { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
        foot.Controls.AddRange(new Control[] { go, cancel });
        root.Controls.Add(body, 0, 0);
        root.Controls.Add(foot, 0, 1);
        Controls.Add(root);
        CancelButton = cancel;
        Theme.ApplyWindow(this);
        Theme.SetKind(go, "danger");
        foot.BackColor = Theme.Bg;
        body.BackColor = Theme.Surface;
        root.BackColor = Theme.Bg;
        BackColor = Theme.Bg;

        box.TextChanged += (_, _) => go.Enabled = box.Text.Trim().TrimEnd('g', 'G', 'b', 'B', ' ') == word;
        box.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter && go.Enabled) { e.SuppressKeyPress = true; go.PerformClick(); } };
        go.Click += (_, _) => { DialogResult = DialogResult.OK; Close(); };
        Shown += (_, _) => box.Focus();
    }
}
