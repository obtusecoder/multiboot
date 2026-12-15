using System.Text;

namespace MultiBootUSB.Core;

/// <summary>Saves log files in the same folder as the .exe.</summary>
public static class LogFiles
{
    public static string ExeFolder => Path.GetDirectoryName(Environment.ProcessPath ?? AppContext.BaseDirectory)!;

    /// <summary>
    /// Saves a log next to the .exe. If that folder can't be written to, it goes in
    /// %LOCALAPPDATA%\BootHop\logs instead. Returns the file's path, or null.
    /// </summary>
    public static string? Save(string fileName, string text)
    {
        var folders = new[]
        {
            ExeFolder,
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BootHop", "logs"),
        };
        foreach (var dir in folders)
        {
            try
            {
                Directory.CreateDirectory(dir);
                string path = Path.Combine(dir, fileName);
                File.WriteAllText(path, text, new UTF8Encoding(false));
                return path;
            }
            catch { /* try the next folder */ }
        }
        return null;
    }

    /// <summary>The newest log this app saved (next to the .exe or in the fallback folder), or null.</summary>
    public static string? Latest()
    {
        var dirs = new[] { ExeFolder, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BootHop", "logs"),
                          Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MultiBootUSB", "logs") };
        return dirs.Where(Directory.Exists)
            .SelectMany(d => { try { return Directory.GetFiles(d, "BootHop_*.log").Concat(Directory.GetFiles(d, "MultiBootUSB_*.log")).ToArray(); } catch { return Array.Empty<string>(); } })
            .OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
    }
}
