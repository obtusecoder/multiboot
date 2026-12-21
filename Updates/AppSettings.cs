using System.Text.Json;
using Microsoft.Win32;

namespace MultiBootUSB.Updates;

/// <summary>
/// The app's own settings, kept in the Windows registry under
/// HKEY_CURRENT_USER\Software\BootHop (MultiBootUSB before 0.9.0), so no file sits next to the .exe.
/// Settings from older versions (MultiBootUSB.settings.json) are moved there and the file removed.
/// </summary>
public class AppSettings
{
    public bool CheckUpdates { get; set; } = true;
    public string? LastVersion { get; set; }
    /// <summary>"Windows" (follow Windows' light or dark setting), "Light" or "Dark".</summary>
    public string Theme { get; set; } = "Windows";
    /// <summary>The left menu shrunk to icons.</summary>
    public bool NarrowMenu { get; set; }

    const string KeyPath = @"Software\BootHop";

    /// <summary>True when settings were already saved before this run (so this isn't a first run).</summary>
    public static bool Existed { get; private set; }

    static string ExeDir => Path.GetDirectoryName(Environment.ProcessPath ?? AppContext.BaseDirectory)!;

    /// <summary>Where versions 0.2.0-0.2.4 kept the settings.</summary>
    static readonly string[] OldFiles =
    {
        Path.Combine(ExeDir, "MultiBootUSB.settings.json"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MultiBootUSB", "settings.json"),
    };

    public static AppSettings Load()
    {
        var s = new AppSettings();
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(KeyPath);
            if (key != null)
            {
                Existed = true;
                s.CheckUpdates = key.GetValue("CheckUpdates") is not int i || i != 0;
                s.LastVersion = key.GetValue("LastVersion") as string;
                s.Theme = key.GetValue("Theme") as string ?? "Windows";
                s.NarrowMenu = key.GetValue("NarrowMenu") is int n && n != 0;
            }
        }
        catch { /* registry not readable: use defaults */ }

        MigrateOldFile(s);
        return s;
    }

    public void Save()
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(KeyPath);
            key.SetValue("CheckUpdates", CheckUpdates ? 1 : 0, RegistryValueKind.DWord);
            if (LastVersion != null) key.SetValue("LastVersion", LastVersion, RegistryValueKind.String);
            key.SetValue("Theme", Theme, RegistryValueKind.String);
            key.SetValue("NarrowMenu", NarrowMenu ? 1 : 0, RegistryValueKind.DWord);
        }
        catch { /* settings are a convenience; the app works without them */ }
    }

    /// <summary>Moves settings from an older version's file into the registry, then deletes the file.</summary>
    static void MigrateOldFile(AppSettings s)
    {
        foreach (var file in OldFiles)
        {
            try
            {
                if (!File.Exists(file)) continue;
                if (!Existed)
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(file));
                    var root = doc.RootElement;
                    if (root.TryGetProperty("CheckUpdates", out var cu) && cu.ValueKind is JsonValueKind.True or JsonValueKind.False)
                        s.CheckUpdates = cu.GetBoolean();
                    if (root.TryGetProperty("LastVersion", out var lv) && lv.ValueKind == JsonValueKind.String)
                        s.LastVersion = lv.GetString();
                    Existed = true;
                    s.Save();
                }
                File.Delete(file);
            }
            catch { /* leave it; it's harmless */ }
        }
    }
}
