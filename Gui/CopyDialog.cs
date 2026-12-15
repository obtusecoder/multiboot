using MultiBootUSB.Core;

namespace MultiBootUSB.Gui;

/// <summary>Copy a stick: pick the USB drive to copy to, and untick ISOs to leave out if it doesn't all fit.</summary>
public class CopyDialog : Form
{
    readonly StickStore.OpenStick stick;
    readonly ComboBox targetBox = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 520 };
    readonly CheckedListBox entries = new() { Width = 520, Height = 180, CheckOnClick = true };
    readonly Label sizeLabel = new() { AutoSize = true, MaximumSize = new Size(520, 0), Margin = new Padding(3, 8, 3, 3) };
    readonly Button ok = new() { Text = "Copy", DialogResult = DialogResult.OK, AutoSize = true };

    record Item(StickEntry Entry, long Bytes)
    {
        public override string ToString() => $"{Entry.MenuName}  ({Format.Size(Bytes)}{(Entry.PersistPartitionGuid != null ? ", with saved files" : "")})";
    }

    public UsbDisk? Target => targetBox.SelectedItem as UsbDisk;

    /// <summary>Ids of the ISOs that are not ticked.</summary>
    public HashSet<string> LeaveOut => entries.Items.Cast<Item>().Where((it, i) => !entries.GetItemChecked(i)).Select(it => it.Entry.Id).ToHashSet();

    public CopyDialog(StickStore.OpenStick stick, List<UsbDisk> disks)
    {
        this.stick = stick;
        Text = "Copy to another stick";
        Font = Theme.Body;
        Load += (_, _) => Theme.ApplyWindow(this);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;

        var layout = new TableLayoutPanel { AutoSize = true, ColumnCount = 1, Dock = DockStyle.Fill, Padding = new Padding(12) };
        layout.Controls.Add(new Label
        {
            AutoSize = true, MaximumSize = new Size(520, 0), Margin = new Padding(3, 0, 3, 8),
            Text = "The drive you pick is erased and becomes a copy of this stick: the boot menu, every ISO ticked below, the tools " +
                   "partition's files and Ubuntu's saved files. Everything is read back to check it.",
        });
        layout.Controls.Add(new Label { Text = "Copy to:", AutoSize = true });
        foreach (var d in disks) targetBox.Items.Add(d);
        layout.Controls.Add(targetBox);
        layout.Controls.Add(new Label { Text = "ISOs to copy (untick any to leave out):", AutoSize = true, Margin = new Padding(3, 10, 3, 3) });
        foreach (var e in stick.Manifest.Entries)
        {
            long bytes = PartSize(e.PartitionGuid) + PartSize(e.PersistPartitionGuid);
            entries.Items.Add(new Item(e, bytes), true);
        }
        layout.Controls.Add(entries);
        layout.Controls.Add(sizeLabel);

        var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 10, 0, 0) };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true };
        buttons.Controls.AddRange(new Control[] { cancel, ok });
        layout.Controls.Add(buttons);
        Controls.Add(layout);
        AcceptButton = ok;
        CancelButton = cancel;

        targetBox.SelectedIndexChanged += (_, _) => Changed();
        // ItemCheck fires before the tick changes: work it out once it has
        entries.ItemCheck += (_, _) => BeginInvoke(new Action(Changed));
        if (targetBox.Items.Count > 0) targetBox.SelectedIndex = 0;
        Changed();
    }

    long PartSize(string? guid) =>
        guid == null ? 0 : stick.Partitions.FirstOrDefault(p => p.Guid.Equals(guid, StringComparison.OrdinalIgnoreCase))?.Size ?? 0;

    void Changed()
    {
        long need = Applier.CloneNeededBytes(stick, LeaveOut);
        if (Target is not UsbDisk t)
        {
            sizeLabel.Text = $"The copy needs {Format.Size(need)}.";
            ok.Enabled = false;
            return;
        }
        bool fits = need <= t.SizeBytes;
        sizeLabel.Text = fits
            ? $"The copy needs {Format.Size(need)}; {t.Name} holds {Format.Size(t.SizeBytes)}, so {Format.Size(t.SizeBytes - need)} is left free."
            : $"⚠ The copy needs {Format.Size(need)} but {t.Name} holds {Format.Size(t.SizeBytes)}. Untick ISOs to leave out until it fits.";
        sizeLabel.ForeColor = fits ? Theme.Text : Theme.Danger;
        ok.Enabled = fits;
    }
}
