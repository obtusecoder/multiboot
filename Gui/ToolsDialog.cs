using MultiBootUSB.Core;

namespace MultiBootUSB.Gui;

/// <summary>
/// Guided sizing of the tools partition: a slider, a before/after map of the stick and a
/// plain description of what will happen to the files already on it.
/// Changes plan.ToolsBytes only when OK is clicked.
/// </summary>
public class ToolsDialog : Form
{
    readonly StickPlan plan;
    readonly long original;
    readonly CheckBox useBox = new() { Text = "Have a tools partition (exFAT; shows in Explorer for your own files and tools)", AutoSize = true };
    readonly TrackBar slider = new() { Dock = DockStyle.Top, TickStyle = TickStyle.None, Height = 34 };
    readonly NumericUpDown sizeBox = new() { DecimalPlaces = 1, Increment = 0.5m, Width = 80 };
    readonly Label rangeLabel = new() { AutoSize = true, ForeColor = SystemColors.GrayText, Margin = new Padding(8, 7, 0, 0) };
    readonly PartitionMap before = new();
    readonly PartitionMap after = new();
    readonly Label guide = new() { AutoSize = true, MaximumSize = new Size(640, 0), Margin = new Padding(3, 8, 3, 3) };
    readonly Button ok = new() { Text = "OK", DialogResult = DialogResult.OK, AutoSize = true };
    bool loading;
    long minBytes, maxBytes;

    const decimal GB = 1024m * 1024 * 1024;

    public ToolsDialog(StickPlan plan, string? reason = null)
    {
        this.plan = plan;
        original = plan.ToolsBytes;
        Text = "Tools partition";
        Font = SystemFonts.MessageBoxFont!;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(700, 10);
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;

        var layout = new TableLayoutPanel { AutoSize = true, ColumnCount = 1, Dock = DockStyle.Fill, Padding = new Padding(12), Width = 680 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 660));

        if (reason != null)
            layout.Controls.Add(new Label { Text = reason, AutoSize = true, MaximumSize = new Size(640, 0), ForeColor = Color.Firebrick, Margin = new Padding(3, 0, 3, 8) });
        layout.Controls.Add(useBox);

        var sizeRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 6, 0, 0) };
        sizeRow.Controls.Add(new Label { Text = "Size:", AutoSize = true, Margin = new Padding(3, 7, 3, 0) });
        sizeRow.Controls.Add(sizeBox);
        sizeRow.Controls.Add(new Label { Text = "GB", AutoSize = true, Margin = new Padding(3, 7, 3, 0) });
        sizeRow.Controls.Add(rangeLabel);
        layout.Controls.Add(sizeRow);
        slider.Width = 650;
        layout.Controls.Add(slider);

        if (!plan.Fresh)
        {
            layout.Controls.Add(new Label { Text = "The stick now:", AutoSize = true, Font = new Font(Font, FontStyle.Bold), Margin = new Padding(3, 8, 3, 0) });
            before.Width = 650;
            layout.Controls.Add(before);
        }
        layout.Controls.Add(new Label { Text = plan.Fresh ? "The stick after Build USB:" : "After Apply changes:", AutoSize = true, Font = new Font(Font, FontStyle.Bold), Margin = new Padding(3, 8, 3, 0) });
        after.Width = 650;
        layout.Controls.Add(after);
        layout.Controls.Add(guide);

        var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 10, 0, 0) };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true };
        buttons.Controls.AddRange(new Control[] { cancel, ok });
        layout.Controls.Add(buttons);
        Controls.Add(layout);
        AcceptButton = ok;
        CancelButton = cancel;

        // Limits: the files already there plus some room; the most the ISOs leave free at the end
        maxBytes = plan.MaxToolsBytes();
        minBytes = StickPlan.MinToolsBytes;
        if (!plan.Fresh && plan.ExistingTools != null)
            minBytes = Math.Max(minBytes, Core.Layout.RoundUp(plan.ToolsUsedBytes + 256 * Format.MiB));
        // Keeping the current size is always allowed, even if it's outside the range above
        if (plan.ExistingTools is PartInfo cur) { maxBytes = Math.Max(maxBytes, cur.Size); minBytes = Math.Min(minBytes, cur.Size); }

        if (!plan.Fresh)
        {
            long keep = plan.ToolsBytes;
            plan.ToolsBytes = plan.ExistingTools?.Size ?? 0;
            var blocksNow = plan.Opened!.Partitions.Count > 0 ? NowBlocks() : new();
            plan.ToolsBytes = keep;
            before.Display(blocksNow, plan.Disk.SizeBytes);
        }

        loading = true;
        bool canHave = maxBytes >= minBytes;
        useBox.Checked = plan.ToolsBytes > 0;
        useBox.Enabled = canHave || plan.ToolsBytes > 0;
        decimal maxGb = Math.Max(0.5m, Math.Floor(maxBytes / GB * 10) / 10);
        decimal minGb = Math.Min(maxGb, Math.Ceiling(minBytes / GB * 10) / 10);
        sizeBox.Minimum = minGb;
        sizeBox.Maximum = maxGb;
        slider.Minimum = (int)Math.Ceiling(minGb * 2);    // half-GB steps
        slider.Maximum = Math.Max(slider.Minimum, (int)Math.Floor(maxGb * 2));
        slider.LargeChange = Math.Max(1, (slider.Maximum - slider.Minimum) / 10);
        long start = plan.ToolsBytes > 0 ? plan.ToolsBytes : SuggestedSize();
        sizeBox.Value = Math.Clamp(Math.Round(start / GB, 1), sizeBox.Minimum, sizeBox.Maximum);
        slider.Value = Math.Clamp((int)Math.Round(sizeBox.Value * 2), slider.Minimum, slider.Maximum);
        rangeLabel.Text = canHave ? $"from {minGb:0.#} to {maxGb:0.#} GB" : "no room left at the end of the stick";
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
        FormClosed += (_, _) => { if (DialogResult != DialogResult.OK) plan.ToolsBytes = original; };
        Changed();
    }

    // The stick as it is now: the partitions on it, plus free space
    List<StickPlan.MapBlock> NowBlocks()
    {
        var o = plan.Opened!;
        var names = new Dictionary<string, (string Name, string Kind)>(StringComparer.OrdinalIgnoreCase) { [o.BootPartition.Guid] = ("Boot menu", "boot") };
        if (plan.ExistingTools != null) names[plan.ExistingTools.Guid] = ("Tools", "tools");
        foreach (var e in o.Manifest.Entries)
        {
            names[e.PartitionGuid] = (GrubConfig.CleanName(e.MenuName), "iso");
            if (e.PersistPartitionGuid != null) names[e.PersistPartitionGuid] = ($"{GrubConfig.CleanName(e.MenuName)}: saved files", "persist");
        }
        foreach (var f in plan.ForeignPartitions) names[f.Guid] = ("Made by Ubuntu", "other");
        var blocks = o.Partitions.Select(p => names.TryGetValue(p.Guid, out var n)
            ? new StickPlan.MapBlock(p.Offset, p.Size, n.Name, n.Kind)
            : new StickPlan.MapBlock(p.Offset, p.Size, "Windows partition", "other")).ToList();
        foreach (var f in Core.Layout.FreeExtents(plan.Disk.SizeBytes, o.Partitions.Select(p => (p.Offset, p.Size))))
            blocks.Add(new StickPlan.MapBlock(f.Start, f.Length, "Free", "free"));
        return blocks.OrderBy(b => b.Offset).ToList();
    }

    // A suggestion for a new tools partition: a quarter of what's left, between 1 and 32 GB
    long SuggestedSize() => Math.Clamp(maxBytes / 4, Math.Min(maxBytes, 1024L * Format.MiB), 32L * 1024 * Format.MiB);

    long Chosen => useBox.Checked ? (long)(sizeBox.Value * GB) / Format.MiB * Format.MiB : 0;

    void Changed()
    {
        if (loading) return;
        sizeBox.Enabled = slider.Enabled = useBox.Checked;
        plan.ToolsBytes = Chosen;
        // Keep exactly the current size when the box shows it (rounding to 0.1 GB would otherwise resize it)
        if (plan.ExistingTools is PartInfo cur && useBox.Checked && Math.Abs(plan.ToolsBytes - cur.Size) < 0.05m * GB)
            plan.ToolsBytes = cur.Size;

        after.Display(plan.Preview(), plan.Disk.SizeBytes);
        var sp = plan.PlanSpace();
        long free = sp.FreeAfter.Sum(f => f.Length);
        var lines = new List<string>();
        if (sp.Errors.Count > 0) lines.Add("⚠ " + sp.Errors[0]);
        else lines.Add($"Room left for more ISOs after this: {Format.Size(free)}" +
                       (sp.FreeAfter.Count > 1 ? $" (largest single space {Format.Size(Core.Layout.Largest(sp.FreeAfter))})." : "."));

        var cur2 = plan.ExistingTools;
        if (cur2 == null)
        {
            if (plan.ToolsBytes > 0)
                lines.Add("A new, empty tools partition is made at the end of the stick. It keeps its drive letter so you can copy " +
                          "portable tools, drivers and documents to it in Explorer. The ISOs never use this space.");
            else lines.Add("No tools partition: all the space is kept for ISOs. You can add one later.");
        }
        else if (!plan.ToolsChanged)
            lines.Add($"The tools partition stays as it is ({Format.Size(cur2.Size)}, {Format.Size(plan.ToolsUsedBytes)} used).");
        else if (plan.ToolsBytes == 0)
            lines.Add($"The tools partition is REMOVED, with its files ({Format.Size(plan.ToolsUsedBytes)}). Copy anything you want to keep off it first.");
        else
        {
            string resize = $"Resizing from {Format.Size(cur2.Size)} to {Format.Size(Core.Layout.RoundUp(plan.ToolsBytes))}. ";
            if (plan.ToolsUsedBytes > 0)
            {
                string used = Format.Size(plan.ToolsUsedBytes);
                string need = Format.Size(plan.ToolsUsedBytes + 512 * Format.MiB);
                resize += "When you click Apply changes:\n" +
                          "  1. its files (" + used + ") are copied to this PC and checked,\n" +
                          "  2. the old partition is removed and the new one made at the end of the stick,\n" +
                          "  3. the files are copied back and checked again.\n" +
                          "This PC needs about " + need + " free. Nothing else on the stick is touched. " +
                          "If anything goes wrong after step 2, the copy on this PC is kept and the log says where.";
            }
            else resize += "It's empty, so it's simply remade at the new size.";
            lines.Add(resize);
        }

        guide.Text = string.Join("\n\n", lines);
        guide.ForeColor = sp.Errors.Count > 0 ? Color.Firebrick : SystemColors.ControlText;
        // ISOs that still don't fit are dealt with in the main window; only a tools size that can't work blocks OK
        ok.Enabled = !sp.Errors.Any(e => e.Contains("tools partition", StringComparison.OrdinalIgnoreCase));
    }
}
