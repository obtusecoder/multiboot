using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace MultiBootUSB.Core;

/// <summary>
/// Runs a PowerShell script with the copy of Windows PowerShell built into Windows.
/// Disk, partition and ISO-mount work uses Windows' own Storage cmdlets, which are
/// on every Windows 10/11 PC, so nothing extra has to be bundled for them.
/// </summary>
public static class PowerShellRunner
{
    const string ErrorMarker = "MBUSB-ERROR: ";

    public static string Run(string script)
    {
        // Stop on the first error so a failed step can't be ignored, and report the error
        // as one plain line (PowerShell's own error output is long and sometimes XML).
        string full =
            "$ErrorActionPreference = 'Stop'\n$ProgressPreference = 'SilentlyContinue'\n" +
            // Results are read as UTF-8, so names with accents or symbols come through intact
            "[Console]::OutputEncoding = [System.Text.Encoding]::UTF8\n" +
            "try {\n" + script + "\n}\n" +
            "catch {\n" +
            // Write-Output goes the same way as every other result, which is known to reach us
            $"    Write-Output ('{ErrorMarker}' + ([string]$_.Exception.Message -replace '\\s+', ' ').Trim())\n" +
            "    exit 1\n" +
            "}\n";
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
            throw new InvalidOperationException(CleanError(err, output, p.ExitCode));
        return output.Trim();
    }

    /// <summary>Puts text inside single quotes for PowerShell, escaping any quotes in it.</summary>
    public static string Quote(string s) => "'" + s.Replace("'", "''") + "'";

    /// <summary>Turns PowerShell's error output into a short readable message.</summary>
    public static string CleanError(string err, string output, int exitCode = 1)
    {
        // Our own one-line message, written by the catch block above
        var marked = output.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith(ErrorMarker.Trim()));
        if (marked != null)
        {
            string m = marked[ErrorMarker.Trim().Length..].Trim();
            return m.Length > 0 ? m : $"A PowerShell step failed (exit code {exitCode}) without a message.";
        }

        // Otherwise PowerShell may have sent its error as CLIXML: pull the text out of it
        string text = err;
        if (text.Contains("#< CLIXML"))
        {
            var parts = Regex.Matches(text, "<S S=\"Error\">(.*?)</S>", RegexOptions.Singleline)
                .Select(m => Regex.Replace(m.Groups[1].Value, "_x([0-9A-Fa-f]{4})_",
                    x => ((char)Convert.ToInt32(x.Groups[1].Value, 16)).ToString()))
                .Select(WebUtility.HtmlDecode);
            text = string.Concat(parts);
        }
        var lines = (text + "\n" + output).Split('\n')
            .Select(l => l.TrimEnd('\r').Trim())
            .Where(l => l.Length > 0 && !l.StartsWith("+") && !l.StartsWith("~") && !l.StartsWith("At line:"))
            .Take(3);
        string msg = string.Join(" ", lines);
        if (msg.Length > 0) return msg;

        // Nothing useful found: show whatever PowerShell sent, so the problem can be traced
        string raw = (text + " " + output).Replace("\r", " ").Replace("\n", " ").Trim();
        while (raw.Contains("  ")) raw = raw.Replace("  ", " ");
        return raw.Length > 0
            ? $"A PowerShell step failed (exit code {exitCode}): {(raw.Length > 600 ? raw[..600] + "..." : raw)}"
            : $"A PowerShell step failed (exit code {exitCode}) and sent no output.";
    }
}
