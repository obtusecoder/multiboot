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

    // ---- One PowerShell kept running for all disk commands
    // Starting PowerShell and loading Windows' Storage cmdlets takes 1-2 seconds; a build or Update boot
    // menu runs dozens of commands, so they share one session. Each command runs in its own scope
    // (nothing carries over between them) and ends with a marker line, so its output is known to be
    // complete. If the session can't be started, commands fall back to one PowerShell each, as before.
    // A command is never sent twice: if the session dies during a command, that command fails.

    static readonly object Gate = new();
    static Process? session;
    static StringBuilder sessionErr = new();
    static bool sessionUnavailable;

    /// <summary>False forces one PowerShell per command (the old way), e.g. for a test.</summary>
    public static bool UseSession { get; set; } = true;

    public static string Run(string script)
    {
        lock (Gate)
        {
            if (UseSession && !sessionUnavailable && OperatingSystem.IsWindows())
            {
                if (session == null || session.HasExited)
                {
                    try { StartSession(); }
                    catch (Exception ex)
                    {
                        sessionUnavailable = true;   // use one PowerShell per command from now on
                        ToolTrace.Record("PowerShell session", "could not start: " + ex.Message, -1, TimeSpan.Zero);
                    }
                }
                if (session != null && !session.HasExited) return RunInSession(script);
            }
            return RunOnce(script);
        }
    }

    static string PsPath => Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");

    static void StartSession()
    {
        StopSession();
        var psi = new ProcessStartInfo
        {
            FileName = PsPath,
            Arguments = "-NoProfile -NonInteractive -NoLogo -ExecutionPolicy Bypass -Command -",
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            StandardInputEncoding = new UTF8Encoding(false),
        };
        var p = Process.Start(psi) ?? throw new InvalidOperationException("powershell.exe did not start.");
        sessionErr = new StringBuilder();
        p.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (sessionErr) sessionErr.AppendLine(e.Data); };
        p.BeginErrorReadLine();
        session = p;
        string ready = "MBUSB-READY-" + Guid.NewGuid().ToString("N");
        p.StandardInput.WriteLine("[Console]::OutputEncoding = [System.Text.Encoding]::UTF8; $ProgressPreference = 'SilentlyContinue'; [Console]::Out.WriteLine('" + ready + "'); [Console]::Out.Flush()");
        p.StandardInput.Flush();
        // Wait (up to 60 s) for it to answer; anything it printed before that is discarded
        var wait = Task.Run(() => { string? l; while ((l = p.StandardOutput.ReadLine()) != null) if (l.Trim() == ready) return true; return false; });
        if (!wait.Wait(TimeSpan.FromSeconds(60)) || !wait.Result)
        {
            StopSession();
            throw new InvalidOperationException("PowerShell didn't answer.");
        }
        AppDomain.CurrentDomain.ProcessExit -= OnExit;
        AppDomain.CurrentDomain.ProcessExit += OnExit;
    }

    static void OnExit(object? sender, EventArgs e) => StopSession();

    static void StopSession()
    {
        var p = session;
        session = null;
        if (p == null) return;
        try { if (!p.HasExited) { p.StandardInput.Close(); if (!p.WaitForExit(2000)) p.Kill(true); } } catch { /* already gone */ }
        try { p.Dispose(); } catch { }
    }

    static string RunInSession(string script)
    {
        var p = session!;
        string id = Guid.NewGuid().ToString("N");
        string done = "MBUSB-DONE-" + id;
        string errFile = Path.Combine(Path.GetTempPath(), $"mbusb-ps-{id}.txt");
        // Same error handling as a separate PowerShell, but a failure is reported instead of exiting
        string body = Wrap(script, errFile, exit: false);
        string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(body));
        lock (sessionErr) sessionErr.Clear();
        var sw = Stopwatch.StartNew();
        p.StandardInput.WriteLine(
            "$mbusbOut = & ([ScriptBlock]::Create([System.Text.Encoding]::Unicode.GetString([System.Convert]::FromBase64String('" + encoded + "')))) | Out-String -Width 8192; " +
            "[Console]::Out.Write($mbusbOut); [Console]::Out.WriteLine(''); [Console]::Out.WriteLine('" + done + "'); [Console]::Out.Flush(); Remove-Variable mbusbOut");
        p.StandardInput.Flush();

        var output = new StringBuilder();
        string? line;
        while ((line = p.StandardOutput.ReadLine()) != null && line.Trim() != done) output.AppendLine(line);
        string outText = output.ToString();
        string err;
        lock (sessionErr) err = sessionErr.ToString();
        if (line == null)
        {
            // The session ended in the middle of the command: report it; it is NOT run again
            StopSession();
            ToolTrace.Record("PowerShell", ToolTrace.Summary(script), -1, sw.Elapsed);
            throw new StepFailedException("PowerShell stopped unexpectedly during a step.",
                "Tool: Windows PowerShell (shared session ended)\r\nScript that ran:\r\n" + Indent(script) + "Output:\r\n" + Indent(outText) + "Error output:\r\n" + Indent(err));
        }
        bool failed = outText.Split('\n').Any(l => l.Trim().StartsWith(ErrorMarker.Trim()));
        ToolTrace.Record("PowerShell", ToolTrace.Summary(script), failed ? 1 : 0, sw.Elapsed);
        return Finish(script, outText, err, failed ? 1 : 0, errFile);
    }

    static string RunOnce(string script)
    {
        // Stop on the first error so a failed step can't be ignored, and report the error
        // as one plain line (PowerShell's own error output is long and sometimes XML).
        // The error is also written to a file, because on some PCs a failed step's own
        // output never reaches the app. The file always does.
        string errFile = Path.Combine(Path.GetTempPath(), $"mbusb-ps-{Guid.NewGuid():N}.txt");
        string full = Wrap(script, errFile, exit: true);
        string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(full));

        var psi = new ProcessStartInfo
        {
            FileName = PsPath,
            Arguments = $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand {encoded}",
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
        };

        var sw = Stopwatch.StartNew();
        using var p = Process.Start(psi) ?? throw new StepFailedException("Could not start PowerShell.", "powershell.exe did not start.");
        var errTask = p.StandardError.ReadToEndAsync();
        string output = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        string err = errTask.Result;
        ToolTrace.Record("PowerShell", ToolTrace.Summary(script), p.ExitCode, sw.Elapsed);
        return Finish(script, output, err, p.ExitCode, errFile);
    }

    /// <summary>The script inside a try/catch that reports any error as one line (and in a file, which always arrives).</summary>
    static string Wrap(string script, string errFile, bool exit)
    {
        return
            "$ErrorActionPreference = 'Stop'\n$ProgressPreference = 'SilentlyContinue'\n" +
            "try {\n" +
            // Results are read as UTF-8, so names with accents or symbols come through intact
            "[Console]::OutputEncoding = [System.Text.Encoding]::UTF8\n" +
            script + "\n}\n" +
            "catch {\n" +
            "    $msg = ([string]$_.Exception.Message -replace '\\s+', ' ').Trim()\n" +
            "    try {\n" +
            "        $info = 'Error: ' + $_.Exception.GetType().FullName + ': ' + $_.Exception.Message + \"`r`n\" +\n" +
            "                'Where: ' + $_.InvocationInfo.PositionMessage + \"`r`n\" +\n" +
            "                'Script stack: ' + $_.ScriptStackTrace + \"`r`n\" +\n" +
            "                'Category: ' + $_.CategoryInfo + \"`r`n\" +\n" +
            "                'Error id: ' + $_.FullyQualifiedErrorId\n" +
            $"        [System.IO.File]::WriteAllText({Quote(errFile)}, $info, [System.Text.Encoding]::UTF8)\n" +
            "    } catch { }\n" +
            $"    Write-Output ('{ErrorMarker}' + $msg)\n" +
            (exit ? $"    [Console]::Error.WriteLine('{ErrorMarker}' + $msg)\n    exit 1\n" : "") +
            "}\n";
    }

    /// <summary>Turns the result into the output, or a StepFailedException with everything known about the failure.</summary>
    static string Finish(string script, string output, string err, int exitCode, string errFile)
    {
        string fileError = "";
        try
        {
            if (File.Exists(errFile)) { fileError = File.ReadAllText(errFile).Trim(); File.Delete(errFile); }
        }
        catch { /* temp file only */ }

        if (exitCode != 0)
        {
            string reason = CleanError(err, output, exitCode);
            if (reason.StartsWith("A PowerShell step failed") && fileError.Length > 0)
            {
                // The output was lost, but the file has the error: use its first line
                string first = fileError.Split('\n')[0].Trim();
                int colon = first.IndexOf(": ", "Error: ".Length, StringComparison.Ordinal);
                reason = colon > 0 ? first[(colon + 2)..] : first;
            }
            string details =
                $"Tool: Windows PowerShell (exit code {exitCode})\r\n" +
                "PowerShell's error:\r\n" + Indent(fileError.Length > 0 ? fileError
                    : "(none recorded: PowerShell stopped before it could report the error)") +
                "Script that ran:\r\n" + Indent(script) +
                "Output:\r\n" + Indent(output) +
                "Error output:\r\n" + Indent(DecodeClixml(err));
            throw new StepFailedException(reason, details);
        }
        return output.Trim();
    }

    static string Indent(string s)
    {
        s = (s ?? "").Replace("\r\n", "\n").Trim('\n');
        if (s.Trim().Length == 0) return "    (nothing)\r\n";
        return string.Concat(s.Split('\n').Select(l => "    " + l.TrimEnd('\r') + "\r\n"));
    }

    /// <summary>PowerShell sometimes sends errors as CLIXML; this turns it back into plain text.</summary>
    public static string DecodeClixml(string err)
    {
        if (!err.Contains("#< CLIXML")) return err;
        var parts = Regex.Matches(err, "<S S=\"(?:Error|Warning|Verbose|Debug|Information)\">(.*?)</S>", RegexOptions.Singleline)
            .Select(m => Regex.Replace(m.Groups[1].Value, "_x([0-9A-Fa-f]{4})_",
                x => ((char)Convert.ToInt32(x.Groups[1].Value, 16)).ToString()))
            .Select(WebUtility.HtmlDecode);
        string text = string.Concat(parts);
        return text.Trim().Length > 0 ? text : err;   // nothing recognisable: keep it raw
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
