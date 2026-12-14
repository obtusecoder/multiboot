namespace MultiBootUSB.Core;

/// <summary>
/// A Windows tool (PowerShell, diskpart, DISM) that failed. Message is the short reason shown
/// in the window; Details has everything needed to trace it (what ran, exit code, full output),
/// which goes into the log file.
/// </summary>
public class StepFailedException : InvalidOperationException
{
    public string Details { get; }

    public StepFailedException(string message, string details) : base(message)
    {
        Details = details;
    }
}

/// <summary>Records every Windows tool the app runs, for the log file.</summary>
public static class ToolTrace
{
    /// <summary>Set while a build runs: receives one line per tool run (what, result, time).</summary>
    public static Action<string>? Line;

    public static void Record(string tool, string what, int exitCode, TimeSpan took) =>
        Line?.Invoke($"    [{tool}] {what} -> {(exitCode == 0 ? "ok" : "exit code " + exitCode)} ({took.TotalSeconds:0.0} s)");

    /// <summary>The first meaningful line of a script, to name it in the log.</summary>
    public static string Summary(string script)
    {
        var line = script.Split('\n').Select(l => l.Trim())
            .FirstOrDefault(l => l.Length > 0 && !l.StartsWith('#') && !l.StartsWith("$ErrorActionPreference")
                                 && !l.StartsWith("$ProgressPreference") && !l.StartsWith("[Console]") && l != "try {");
        line ??= "(script)";
        return line.Length > 140 ? line[..140] + "..." : line;
    }
}
