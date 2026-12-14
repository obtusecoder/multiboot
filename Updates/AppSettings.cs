using System.Text.Json;

namespace MultiBootUSB.Updates;

/// <summary>
/// The app's own settings. Kept next to the .exe (MultiBootUSB.settings.json) so the tool
/// stays portable; if that folder can't be written to, they go in %LOCALAPPDATA%\MultiBootUSB.
/// </summary>
public class AppSettings
{
    public bool CheckUpdates { get; set; } = true;
    public string? LastVersion { get; set; }

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    static string? path;
    public static bool Existed { get; private set; }

    static string ExeDir => Path.GetDirectoryName(Environment.ProcessPath ?? AppContext.BaseDirectory)!;

    static string PortablePath => Path.Combine(ExeDir, "MultiBootUSB.settings.json");
    static string FallbackPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MultiBootUSB", "settings.json");

    public static AppSettings Load()
    {
        foreach (var p in new[] { PortablePath, FallbackPath })
        {
            try
            {
                if (!File.Exists(p)) continue;
                path = p;
                Existed = true;
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(p)) ?? new AppSettings();
            }
            catch { /* unreadable: start with defaults */ }
        }
        return new AppSettings();
    }

    public void Save()
    {
        foreach (var p in path != null ? new[] { path } : new[] { PortablePath, FallbackPath })
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(p)!);
                File.WriteAllText(p, JsonSerializer.Serialize(this, Json));
                path = p;
                return;
            }
            catch { /* try the next place */ }
        }
    }
}
