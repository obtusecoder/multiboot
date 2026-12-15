using System.Diagnostics;
using MultiBootUSB.Core;

namespace MultiBootUSB.Gui;

/// <summary>Newer releases of ISOs on the stick: download one and replace the old one, or open its download page.</summary>
public class NewerDialog : Form
{
    readonly ListView list = new() { View = View.Details, FullRowSelect = true, Width = 640, Height = 180, MultiSelect = false, HideSelection = false };

    public NewerIso? Chosen => list.SelectedItems.Count == 1 ? list.SelectedItems[0].Tag as NewerIso : null;

    public NewerDialog(List<NewerIso> items)
    {
        Text = "Newer ISOs";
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
            AutoSize = true, MaximumSize = new Size(640, 0), Margin = new Padding(3, 0, 3, 8),
            Text = "These are newer than the ISOs on the stick (found on each distribution's official download site). " +
                   "Download and replace saves the new ISO on this PC, checks it against its published SHA-256, and sets it to " +
                   "replace the old one; then click Apply changes. Ubuntu's saved files start empty with a new version.",
        });
        list.Columns.Add("Menu entry", 200);
        list.Columns.Add("On the stick", 90);
        list.Columns.Add("Newer", 90);
        list.Columns.Add("File", 250);
        foreach (var n in items)
            list.Items.Add(new ListViewItem(new[] { n.MenuName, n.CurrentVersion, n.NewVersion, n.FileName }) { Tag = n });
        if (list.Items.Count > 0) list.Items[0].Selected = true;
        layout.Controls.Add(list);

        var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 10, 0, 0) };
        var close = new Button { Text = "Close", DialogResult = DialogResult.Cancel, AutoSize = true };
        var replace = new Button { Text = "Download and replace...", DialogResult = DialogResult.OK, AutoSize = true };
        var page = new Button { Text = "Open download page", AutoSize = true };
        buttons.Controls.AddRange(new Control[] { close, replace, page });
        layout.Controls.Add(buttons);
        Controls.Add(layout);
        CancelButton = close;
        Theme.SetKind(replace, "accent");

        void Sync() => replace.Enabled = page.Enabled = Chosen != null;
        list.SelectedIndexChanged += (_, _) => Sync();
        page.Click += (_, _) =>
        {
            if (Chosen is { } n) try { Process.Start(new ProcessStartInfo { FileName = n.PageUrl, UseShellExecute = true }); } catch { /* no browser */ }
        };
        Sync();
    }
}
