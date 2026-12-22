using System.Diagnostics;
using MultiBootUSB.Core;

namespace MultiBootUSB.Gui;

/// <summary>Current ISOs to download from their official sites: pick one and it's downloaded, checked and added.</summary>
public class DownloadDialog : Form
{
    readonly ListView list = new() { View = View.Details, FullRowSelect = true, Width = 620, Height = 250, MultiSelect = false, HideSelection = false };
    readonly Label status = new() { AutoSize = true, MaximumSize = new Size(620, 0), Margin = new Padding(3, 8, 3, 0) };
    readonly CancellationTokenSource stop = new();

    public IsoDownload? Chosen => list.SelectedItems.Count == 1 ? list.SelectedItems[0].Tag as IsoDownload : null;

    /// <param name="ready">Already looked up (screenshots); null looks them up when the window opens.</param>
    public DownloadDialog(List<IsoDownload>? ready = null)
    {
        Text = "Download ISO";
        Font = Theme.Body;
        Load += (_, _) => Theme.ApplyWindow(this);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;

        var layout = new TableLayoutPanel { AutoSize = true, ColumnCount = 1, Dock = DockStyle.Fill, Padding = new Padding(12) };
        list.Columns.Add("Name", 200);
        list.Columns.Add("Version", 80);
        list.Columns.Add("File", 315);
        layout.Controls.Add(list);
        layout.Controls.Add(status);
        var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 10, 0, 0) };
        var close = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true };
        var download = new Button { Text = "Download", DialogResult = DialogResult.OK, AutoSize = true };
        var page = new Button { Text = "Open Page", AutoSize = true };
        buttons.Controls.AddRange(new Control[] { close, download, page });
        layout.Controls.Add(buttons);
        Controls.Add(layout);
        CancelButton = close;
        Theme.SetKind(download, "accent");

        void Sync() => download.Enabled = page.Enabled = Chosen != null;
        list.SelectedIndexChanged += (_, _) => Sync();
        list.DoubleClick += (_, _) => { if (Chosen != null) { DialogResult = DialogResult.OK; Close(); } };
        page.Click += (_, _) =>
        {
            if (Chosen is { } n) try { Process.Start(new ProcessStartInfo { FileName = n.PageUrl, UseShellExecute = true }); } catch { /* no browser */ }
        };
        FormClosed += (_, _) => stop.Cancel();
        Sync();

        void Fill(List<IsoDownload> items)
        {
            foreach (var d in items) list.Items.Add(new ListViewItem(new[] { d.Name, d.Version, d.FileName }) { Tag = d });
            int missing = OnlineService.CatalogNames.Count - items.Count;
            status.Text = items.Count == 0 ? "Nothing found. Check this PC's internet connection."
                : missing > 0 ? $"From each one's official site, checked after downloading. {missing} couldn't be found just now."
                : "From each one's official site, checked after downloading.";
        }
        if (ready != null) { Fill(ready); return; }
        status.Text = "Looking up the current versions...";
        Shown += async (_, _) =>
        {
            var found = await OnlineService.Catalog(stop.Token);
            if (!IsDisposed && !stop.IsCancellationRequested) Fill(found);
        };
    }
}
