using System.Net;
using System.Text;

namespace MultiBootUSB.Core;

/// <summary>A printable page listing what's on a stick: ISOs, versions, checksums, sizes, last check, layout.</summary>
public static class StickReport
{
    static string H(string? s) => WebUtility.HtmlEncode(s ?? "");

    static string When(DateTime? utc) => utc is DateTime d ? d.ToLocalTime().ToString("d MMM yyyy HH:mm") : "never";

    /// <summary>"6 ISOs, last checked 3 weeks ago (all OK), 12.0 GB free" for the main window.</summary>
    public static string Summary(UsbDisk disk, StickStore.OpenStick stick, DateTime? now = null)
    {
        var m = stick.Manifest;
        var free = Layout.FreeExtents(disk.SizeBytes, stick.Partitions.Select(p => (p.Offset, p.Size)));
        string check = m.LastCheckUtc is DateTime c ? $"last checked {Ago((now ?? DateTime.UtcNow) - c)} ({(m.LastCheckOk == true ? "all OK" : "PROBLEMS found")})" : "never checked";
        return $"{m.Entries.Count} ISO{(m.Entries.Count == 1 ? "" : "s")}, {check}, {Format.Size(free.Sum(f => f.Length))} free";
    }

    public static string Ago(TimeSpan t) =>
        t.TotalHours < 1 ? "just now" : t.TotalDays < 1 ? $"{(int)t.TotalHours} hour{((int)t.TotalHours == 1 ? "" : "s")} ago"
        : t.TotalDays < 14 ? $"{(int)t.TotalDays} day{((int)t.TotalDays == 1 ? "" : "s")} ago"
        : t.TotalDays < 60 ? $"{(int)(t.TotalDays / 7)} weeks ago" : $"{(int)(t.TotalDays / 30)} months ago";

    /// <summary>Everything useful for reporting a problem, as text: versions, the drive's layout, the stick's contents and the last log.</summary>
    public static string Diagnostics(UsbDisk? disk, StickStore.OpenStick? stick, string? lastLogPath)
    {
        var sb = new StringBuilder();
        sb.Append($"MultiBoot USB Builder {Applier.ToolVersion}\r\nWindows: {Environment.OSVersion.VersionString}\r\n");
        if (disk != null)
        {
            sb.Append($"USB drive: {disk}\r\n");
            try
            {
                foreach (var p in DiskService.GetPartitions(disk.Number))
                    sb.Append($"  partition {p.Number}: offset {p.Offset:N0}, size {p.Size:N0}, type {p.GptType}, label {p.Label}, letter {(p.Letter.Length > 0 ? p.Letter : "-")}\r\n");
            }
            catch (Exception ex) { sb.Append($"  (partitions not readable: {ex.Message})\r\n"); }
        }
        if (stick != null)
        {
            sb.Append($"Stick: {Summary(disk!, stick)}; written by {stick.Manifest.ToolVersion}\r\n");
            sb.Append(System.Text.Json.JsonSerializer.Serialize(stick.Manifest, StickStore.Json)).Append("\r\n");
        }
        if (lastLogPath != null && File.Exists(lastLogPath))
        {
            string log = File.ReadAllText(lastLogPath);
            if (log.Length > 60000) log = "...\r\n" + log[^60000..];
            sb.Append($"---- Last log ({Path.GetFileName(lastLogPath)})\r\n").Append(log);
        }
        return sb.ToString();
    }

    public static string Html(UsbDisk disk, StickStore.OpenStick stick)
    {
        var m = stick.Manifest;
        var sb = new StringBuilder();
        sb.Append("<!doctype html><html lang=\"en-GB\"><head><meta charset=\"utf-8\"><title>")
          .Append(H(m.MenuTitle)).Append(" - stick report</title><style>")
          .Append("body{font:14px/1.45 'Segoe UI',system-ui,sans-serif;color:#1d2129;margin:24px;max-width:1100px}")
          .Append("h1{font-size:22px;margin:0 0 4px}h2{font-size:16px;margin:24px 0 8px}.muted{color:#5f6672}")
          .Append("table{border-collapse:collapse;width:100%;font-size:13px}th,td{border:1px solid #d5d9e0;padding:6px 8px;text-align:left;vertical-align:top}")
          .Append("th{background:#f2f4f7}.mono{font-family:Consolas,monospace;font-size:11.5px;word-break:break-all}")
          .Append(".ok{color:#1a7f37;font-weight:600}.bad{color:#b42318;font-weight:600}")
          .Append("@media print{body{margin:0}a{color:inherit;text-decoration:none}}")
          .Append("</style></head><body>");
        sb.Append($"<h1>{H(m.MenuTitle)}</h1>");
        sb.Append($"<div class=\"muted\">{H(disk.Name)}, {Format.Size(disk.SizeBytes)} &middot; written by MultiBoot USB Builder {H(m.ToolVersion)}, ")
          .Append($"last changed {When(m.UpdatedUtc)} &middot; report made {DateTime.Now:d MMM yyyy HH:mm}</div>");

        sb.Append("<h2>Boot menu</h2><table><tr><th>#</th><th>Menu name</th><th>Folder</th><th>ISO file</th><th>Version</th><th>Size</th>")
          .Append("<th>SHA-256 of the ISO</th><th>Written</th><th>Last check</th><th>Extras</th></tr>");
        for (int i = 0; i < m.Entries.Count; i++)
        {
            var e = m.Entries[i];
            var info = OnlineService.Identify(e.IsoFileName);
            string hash = e.HashStatus switch
            {
                HashStatus.Verified => $"<span class=\"ok\">matches</span> {H(e.HashSource)}",
                HashStatus.Mismatch => "<span class=\"bad\">DOES NOT MATCH</span> " + H(e.HashSource),
                _ => "not compared with a published checksum",
            };
            string check = e.LastCheckUtc == null ? "never" : $"<span class=\"{(e.LastCheckOk == true ? "ok" : "bad")}\">{(e.LastCheckOk == true ? "OK" : "PROBLEM")}</span> {When(e.LastCheckUtc)}";
            var extras = new List<string>();
            if (e.Id == (m.DefaultEntryId ?? m.Entries.FirstOrDefault()?.Id)) extras.Add("starts by default");
            if (e.PersistPartitionGuid != null) extras.Add($"keeps files ({Format.Size(e.PersistBytes)})");
            if (e.SetupSummary.Length > 0) extras.Add("Windows setup: " + H(e.SetupSummary));
            if (e.Editions.Count > 0) extras.Add("editions: " + H(string.Join(", ", e.Editions)));
            sb.Append($"<tr><td>{i + 1}</td><td>{H(e.MenuName)}</td><td>{H(e.Folder)}</td><td>{H(e.IsoFileName)}</td>")
              .Append($"<td>{H(info?.Version ?? "")}</td><td>{Format.Size(e.ContentBytes)}</td>")
              .Append($"<td><div class=\"mono\">{H(e.IsoSha256)}</div>{hash}</td><td>{When(e.WrittenUtc)}</td><td>{check}</td><td>{string.Join("<br>", extras)}</td></tr>");
        }
        sb.Append("</table>");
        sb.Append($"<p class=\"muted\">Countdown: {(m.TimeoutSeconds is int t ? $"{t} seconds" : "off (waits for a choice)")}. ")
          .Append($"Whole-stick check: {(m.LastCheckUtc == null ? "never run" : $"{(m.LastCheckOk == true ? "everything matched" : "problems found")}, {When(m.LastCheckUtc)}")}.</p>");

        sb.Append("<h2>Layout</h2><table><tr><th>Partition</th><th>Contents</th><th>Starts at</th><th>Size</th></tr>");
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [stick.BootPartition.Guid] = "Boot menu (MBUSB_BOOT)" };
        if (m.ToolsPartitionGuid != null) names[m.ToolsPartitionGuid] = "Tools (exFAT)";
        foreach (var e in m.Entries)
        {
            names[e.PartitionGuid] = e.MenuName + $" ({e.FatLabel})";
            if (e.PersistPartitionGuid != null) names[e.PersistPartitionGuid] = e.MenuName + ": saved files (ext4)";
        }
        foreach (var p in stick.Partitions.OrderBy(p => p.Offset))
            sb.Append($"<tr><td>{p.Number}</td><td>{H(names.TryGetValue(p.Guid, out var n) ? n : p.IsLinuxType ? "Not made by this app (Linux)" : "Made by Windows")}</td>")
              .Append($"<td>{Format.Size(p.Offset)}</td><td>{Format.Size(p.Size)}</td></tr>");
        long used = stick.Partitions.Sum(p => p.Size);
        sb.Append($"</table><p class=\"muted\">Free: about {Format.Size(Math.Max(0, disk.SizeBytes - used - 2 * Format.MiB))}.</p>");
        sb.Append("</body></html>");
        return sb.ToString();
    }
}
