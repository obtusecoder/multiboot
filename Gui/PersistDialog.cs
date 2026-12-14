using MultiBootUSB.Core;

namespace MultiBootUSB.Gui;

/// <summary>
/// Saved files for one Ubuntu entry: on/off, a size slider with a guide, and a map of the stick
/// after the change. Changes the entry (and turns it off on any other entry) only when OK is clicked.
/// </summary>
public class PersistDialog : Form
{
    readonly StickPlan plan;
    readonly PlanEntry entry;
    readonly Dictionary<PlanEntry, long> original;
    readonly CheckBox useBox = new() { AutoSize = true };
    readonly TrackBar slider = new() { Dock = DockStyle.Top, TickStyle = TickStyle.None, Height = 34, Width = 650 };
    readonly NumericUpDown sizeBox = new() { DecimalPlaces = 1, Increment = 0.5m, Width = 80 };
    readonly Label rangeLabel = new() { AutoSize = true, ForeColor = SystemColors.GrayText, Margin = new Padding(8, 7, 0, 0) };
    readonly PartitionMap after = new() { Width = 650 };
    readonly Label guide = new() { AutoSize = true, MaximumSize = new Size(640, 0), Margin = new Padding(3, 8, 3, 3) };
    readonly Button ok = new() { Text = "OK", DialogResult = DialogResult.OK, AutoSize = true };
    bool loading;
    const decimal GB = 1024m * 1024 * 1024;

    public PersistDialog(StickPlan plan, PlanEntry entry)
    {
        this.plan = plan;
        this.entry = entry;
        original = plan.Entries.ToDictionary(e => e, e => e.PersistBytes);
        string name = GrubConfig.CleanName(entry.MenuName);
        Text = "Saved files: " + name;
        Font = SystemFonts.MessageBoxFont!;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;

        var layout = new TableLayoutPanel { AutoSize = true, ColumnCount = 1, Dock = DockStyle.Fill, Padding = new Padding(12) };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 660));
        layout.Controls.Add(new Label
        {
            AutoSize = true, MaximumSize = new Size(640, 0), Margin = new Padding(3, 0, 3, 8),
            Text = "With saved files on, the boot menu has two lines for this ISO:\n\n" +
                   $"  {name}{GrubConfig.KeepFilesSuffix}\n" +
                   "      Ubuntu as you left it: files, settings, installed apps and updates are kept on the stick.\n\n" +
                   $"  {name}{GrubConfig.FreshSuffix}\n" +
                   "      A clean start that ignores the saved files. Use this one to install Ubuntu on a PC, so the\n" +
                   "      installed system has nothing of yours in it.",
        });
        useBox.Text = $"Keep files between starts ({Format.Size(StickPlan.MinPersistBytes)} or more)";
        layout.Controls.Add(useBox);

        var sizeRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 6, 0, 0) };
        sizeRow.Controls.Add(new Label { Text = "Space for saved files:", AutoSize = true, Margin = new Padding(3, 7, 3, 0) });
        sizeRow.Controls.Add(sizeBox);
        sizeRow.Controls.Add(new Label { Text = "GB", AutoSize = true, Margin = new Padding(3, 7, 3, 0) });
        sizeRow.Controls.Add(rangeLabel);
        layout.Controls.Add(sizeRow);
        layout.Controls.Add(slider);
        layout.Controls.Add(new Label { Text = plan.Fresh ? "The stick after Build USB:" : "After Apply changes:", AutoSize = true, Font = new Font(Font, FontStyle.Bold), Margin = new Padding(3, 8, 3, 0) });
        layout.Controls.Add(after);
        layout.Controls.Add(guide);

        var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 10, 0, 0) };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true };
        buttons.Controls.AddRange(new Control[] { cancel, ok });
        layout.Controls.Add(buttons);
        Controls.Add(layout);
        AcceptButton = ok;
        CancelButton = cancel;

        // Only one entry can keep files: the others are turned off while this one is on
        var others = plan.Entries.Where(e => e != entry && e.PersistBytes > 0).ToList();
        foreach (var o in others) o.PersistBytes = 0;
        long max = plan.MaxPersistBytes(entry);
        foreach (var o in others) o.PersistBytes = original[o];

        loading = true;
        decimal maxGb = Math.Max(1m, Math.Floor(max / GB * 10) / 10);
        decimal minGb = StickPlan.MinPersistBytes / GB;
        bool canHave = max >= StickPlan.MinPersistBytes;
        sizeBox.Maximum = Math.Max(minGb, maxGb);
        sizeBox.Minimum = minGb;
        slider.Minimum = (int)(minGb * 2);
        slider.Maximum = Math.Max(slider.Minimum, (int)Math.Floor(sizeBox.Maximum * 2));
        slider.LargeChange = Math.Max(1, (slider.Maximum - slider.Minimum) / 10);
        useBox.Checked = entry.PersistBytes > 0;
        useBox.Enabled = canHave || entry.PersistBytes > 0;
        // A suggestion: a quarter of the free space, between 4 and 32 GB
        long start = entry.PersistBytes > 0 ? entry.PersistBytes : Math.Clamp(max / 4, Math.Min(max, 4L * 1024 * Format.MiB), 32L * 1024 * Format.MiB);
        sizeBox.Value = Math.Clamp(Math.Round(start / GB, 1), sizeBox.Minimum, sizeBox.Maximum);
        slider.Value = Math.Clamp((int)Math.Round(sizeBox.Value * 2), slider.Minimum, slider.Maximum);
        rangeLabel.Text = canHave ? $"from {minGb:0.#} to {sizeBox.Maximum:0.#} GB" : "not enough free space on the stick";
        loading = false;

        useBox.CheckedChanged += (_, _) => Changed();
        slider.Scroll += (_, _) =>
        {
            if (loading) return;
            loading = true;
            sizeBox.Value = Math.Clamp(slider.Value / 2m, sizeBox.Minimum, sizeBox.Maximum);
            loading = false;
            Changed();
        };
        sizeBox.ValueChanged += (_, _) =>
        {
            if (loading) return;
            loading = true;
            slider.Value = Math.Clamp((int)Math.Round(sizeBox.Value * 2), slider.Minimum, slider.Maximum);
            loading = false;
            Changed();
        };
        FormClosed += (_, _) =>
        {
            if (DialogResult == DialogResult.OK) return;
            foreach (var (e, bytes) in original) e.PersistBytes = bytes;
        };
        Changed();
    }

    void Changed()
    {
        if (loading) return;
        sizeBox.Enabled = slider.Enabled = useBox.Checked;
        foreach (var (e, bytes) in original) e.PersistBytes = bytes;
        long chosen = useBox.Checked ? (long)(sizeBox.Value * GB) / Format.MiB * Format.MiB : 0;
        // Showing the size it already is keeps it exactly as it is (and keeps its files)
        if (chosen > 0 && entry.ExistingPersistBytes > 0 && Math.Abs(chosen - entry.ExistingPersistBytes) < 0.05m * GB)
            chosen = entry.ExistingPersistBytes;
        entry.PersistBytes = chosen;
        var turnedOff = new List<PlanEntry>();
        if (chosen > 0)
            foreach (var o in plan.Entries.Where(o => o != entry && o.PersistBytes > 0)) { o.PersistBytes = 0; turnedOff.Add(o); }

        after.Display(plan.Preview(), plan.Disk.SizeBytes);
        var sp = plan.PlanSpace();
        var lines = new List<string>();
        if (sp.Errors.Count > 0) lines.Add("⚠ " + sp.Errors[0]);
        else lines.Add($"Room left for more ISOs after this: {Format.Size(sp.FreeAfter.Sum(f => f.Length))}.");

        if (chosen > 0)
            lines.Add($"Ubuntu can keep {Format.Size(Core.Layout.RoundUp(chosen))} of changes: about what you could download, install and save " +
                      "before it's full. Several GB covers normal use; updates and big apps need more.");
        if (entry.DropsPersist)
            lines.Add(entry.NeedsWrite
                ? "The ISO is being written again, so its saved files are deleted and it starts with empty ones (files saved with one version don't suit another)."
                : chosen > 0
                    ? $"Changing the size makes a new, empty saved-files partition: the files saved now ({Format.Size(entry.ExistingPersistBytes)} partition) are DELETED. Windows can't read them, so copy anything you need from Ubuntu first."
                    : "Turning it off DELETES the files saved now. Copy anything you need from Ubuntu first.");
        else if (entry.ExistingPersistBytes > 0)
            lines.Add("The saved files stay as they are.");
        foreach (var o in turnedOff)
            lines.Add($"Only one Ubuntu entry can keep files, so it's turned off for \"{o.MenuName}\"" +
                      (o.ExistingPersistBytes > 0 ? " and its saved files are DELETED." : "."));
        if (chosen > 0 && plan.ForeignPartitions.Count > 0 && !plan.RemoveForeign)
            lines.Add("⚠ The stick has a partition Ubuntu made by itself. It has to be removed first: open the stick again and say Yes when asked.");

        guide.Text = string.Join("\n\n", lines);
        guide.ForeColor = sp.Errors.Count > 0 ? Color.Firebrick : SystemColors.ControlText;
        ok.Enabled = !sp.Errors.Any(e => e.Contains("saved files", StringComparison.OrdinalIgnoreCase));
    }
}
