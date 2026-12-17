namespace MultiBootUSB.Gui;

/// <summary>
/// Asked once per build, when the first ISO has been written: read everything back now (the usual, and
/// what happens if nobody answers within two minutes), or skip it in this build and use Check stick later.
/// </summary>
public class CheckDialog : Form
{
    const int Seconds = 120;
    readonly Button checkNow = new() { Text = "Check now", AutoSize = true, DialogResult = DialogResult.Yes };
    readonly Button later = new() { Text = "Skip, I'll check later", AutoSize = true, DialogResult = DialogResult.No };
    readonly Label countdown = new() { AutoSize = true, ForeColor = Theme.TextDim, Margin = new Padding(3, 10, 3, 0) };
    readonly System.Windows.Forms.Timer timer = new() { Interval = 1000 };
    int left = Seconds;

    public static bool Ask(IWin32Window owner, string context)
    {
        using var d = new CheckDialog(context);
        return d.ShowDialog(owner) != DialogResult.No;
    }

    CheckDialog(string context)
    {
        Text = "Check what was written?";
        Font = Theme.Body;
        Load += (_, _) => Theme.ApplyWindow(this);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;

        var root = new TableLayoutPanel { AutoSize = true, ColumnCount = 1, Padding = new Padding(16), Dock = DockStyle.Fill };
        root.Controls.Add(new Label { Text = "Read each ISO back from the stick to check it?", AutoSize = true, Font = Theme.Title, Margin = new Padding(3, 0, 3, 8) });
        root.Controls.Add(new Label
        {
            AutoSize = true, MaximumSize = new Size(520, 0), Margin = new Padding(3, 0, 3, 6),
            Text = $"{context}. Normally every ISO is read back as it's written, to make sure the stick holds exactly what was copied. " +
                   "That takes about as long again as the copying.",
        });
        root.Controls.Add(new Label
        {
            AutoSize = true, MaximumSize = new Size(520, 0), ForeColor = Theme.TextDim, Margin = new Padding(3, 0, 3, 6),
            Text = "If you skip it, the build finishes sooner and the stick works the same, but a faulty stick or a bad copy " +
                   "is only found when you run Check stick (on the toolbar). This choice is for every ISO in this build.",
        });
        root.Controls.Add(countdown);
        var buttons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Fill, Margin = new Padding(0, 12, 0, 0) };
        buttons.Controls.AddRange(new Control[] { later, checkNow });
        root.Controls.Add(buttons);
        Controls.Add(root);
        AcceptButton = checkNow;
        CancelButton = checkNow;   // closing the window = carry on checking

        Tick();
        timer.Tick += (_, _) => { if (--left <= 0) { timer.Stop(); DialogResult = DialogResult.Yes; } else Tick(); };
        Shown += (_, _) => { timer.Start(); System.Media.SystemSounds.Asterisk.Play(); };
        FormClosed += (_, _) => timer.Dispose();
    }

    void Tick() => countdown.Text = $"If you don't choose, checking carries on in {left / 60}:{left % 60:00}.";
}
