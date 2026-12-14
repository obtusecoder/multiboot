using System.Text.Json;

namespace MultiBootUSB.Core;

public static class DiskService
{
    /// <summary>
    /// Lists USB disks only. Disks that Windows is running from (boot/system) are
    /// always left out, so the tool can't be pointed at the PC's own drive.
    /// </summary>
    public static List<UsbDisk> ListUsbDisks()
    {
        string json = PowerShellRunner.Run(@"
$d = @(Get-Disk | Where-Object { $_.BusType -eq 'USB' -and -not $_.IsBoot -and -not $_.IsSystem } |
       Select-Object Number, FriendlyName, Size)
ConvertTo-Json -InputObject $d -Compress");

        var result = new List<UsbDisk>();
        if (string.IsNullOrWhiteSpace(json)) return result;

        using var doc = JsonDocument.Parse(json);
        foreach (var e in doc.RootElement.EnumerateArray())
        {
            result.Add(new UsbDisk
            {
                Number = e.GetProperty("Number").GetInt32(),
                Name = e.GetProperty("FriendlyName").GetString() ?? "USB disk",
                SizeBytes = e.GetProperty("Size").GetInt64(),
            });
        }
        return result;
    }
}
