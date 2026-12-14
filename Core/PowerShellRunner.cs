using System.Diagnostics;
using System.Text;

namespace MultiBootUSB.Core;

/// <summary>
/// Runs a PowerShell script with the copy of Windows PowerShell built into Windows.
/// Disk, partition and ISO-mount work uses Windows' own Storage cmdlets, which are
/// on every Windows 10/11 PC, so nothing extra has to be bundled for them.
/// </summary>
public static class PowerShellRunner
{
    public static string Run(string script)
    {
        // Stop on the first error so a failed step can't be ignored
        string full = "$ErrorActionPreference = 'Stop'\n$ProgressPreference = 'SilentlyContinue'\n" + script;
        string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(full));

        var psi = new ProcessStartInfo
        {
            FileName = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"),
            Arguments = $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand {encoded}",
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
        };

        using var p = Process.Start(psi) ?? throw new InvalidOperationException("Could not start PowerShell.");
        var errTask = p.StandardError.ReadToEndAsync();
        string output = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        string err = errTask.Result;

        if (p.ExitCode != 0)
            throw new InvalidOperationException("PowerShell step failed:\n" + CleanError(err, output));
        return output.Trim();
    }

    /// <summary>Puts text inside single quotes for PowerShell, escaping any quotes in it.</summary>
    public static string Quote(string s) => "'" + s.Replace("'", "''") + "'";

    static string CleanError(string err, string output)
    {
        // PowerShell error text is long; the first non-empty lines are the useful part
        var lines = (err + "\n" + output).Split('\n')
            .Select(l => l.TrimEnd('\r'))
            .Where(l => l.Trim().Length > 0)
            .Take(6);
        return string.Join("\n", lines);
    }
}
