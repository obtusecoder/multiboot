using System.Text.Json;
using Microsoft.Win32;

namespace MultiBootUSB.Core;

/// <summary>One ISO still to be written when a build stopped early, with the choices made for it.</summary>
public class ResumeItem
{
    public string IsoPath { get; set; } = "";
    public string MenuName { get; set; } = "";
    public string Folder { get; set; } = "";
    /// <summary>The entry it replaces on the stick (null = a new entry).</summary>
    public string? ReplacesId { get; set; }
    public int Position { get; set; }
    public string? ExpectedSha256 { get; set; }
    public string ExpectedSource { get; set; } = "";
    public List<int> KeepEditions { get; set; } = new();
    public WindowsSetupOptions Setup { get; set; } = new();
    public long PersistBytes { get; set; }
}

/// <summary>
/// Things kept between runs in the registry (HKEY_CURRENT_USER\Software\BootHop), never next to
/// the .exe or on the stick: unfinished builds (to continue them) and Windows setup profiles.
/// No passwords are ever part of either.
/// </summary>
public static class RegistryStore
{
    const string Root = @"Software\BootHop";
    const string OldRoot = @"Software\MultiBootUSB";

    /// <summary>
    /// The app was called MultiBoot USB Builder before 0.9.0: its settings, profiles and unfinished builds
    /// are copied to the new name the first time (the old key is left for older copies of the app).
    /// </summary>
    public static void MoveFromOldName()
    {
        try
        {
            using var have = Registry.CurrentUser.OpenSubKey(Root);
            if (have != null) return;
            using var old = Registry.CurrentUser.OpenSubKey(OldRoot);
            if (old == null) return;
            using var to = Registry.CurrentUser.CreateSubKey(Root);
            CopyKey(old, to);
        }
        catch { /* settings are a convenience */ }
    }

    static void CopyKey(RegistryKey from, RegistryKey to)
    {
        foreach (var name in from.GetValueNames())
            if (from.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is object v)
                to.SetValue(name, v, from.GetValueKind(name));
        foreach (var sub in from.GetSubKeyNames())
        {
            using var f = from.OpenSubKey(sub);
            using var t = to.CreateSubKey(sub);
            if (f != null) CopyKey(f, t);
        }
    }
    static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    static Dictionary<string, string> ReadAll(string sub)
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey($@"{Root}\{sub}");
            if (key == null) return d;
            foreach (var name in key.GetValueNames())
                if (key.GetValue(name) is string v) d[name] = v;
        }
        catch { /* not readable: nothing saved */ }
        return d;
    }

    static void Write(string sub, string name, string? value)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey($@"{Root}\{sub}");
            if (value == null) key.DeleteValue(name, false);
            else key.SetValue(name, value, RegistryValueKind.String);
        }
        catch { /* a convenience only */ }
    }

    // ---- unfinished builds, by stick id

    public static void SaveResume(string stickId, List<ResumeItem> items) =>
        Write("Resume", stickId, items.Count == 0 ? null : JsonSerializer.Serialize(items, Json));

    public static List<ResumeItem>? LoadResume(string stickId)
    {
        if (!ReadAll("Resume").TryGetValue(stickId, out var json)) return null;
        try { return JsonSerializer.Deserialize<List<ResumeItem>>(json); } catch { return null; }
    }

    public static void ClearResume(string stickId) => Write("Resume", stickId, null);

    /// <summary>What's left to write in a plan that stopped (the ISOs not yet on the stick as planned).</summary>
    public static List<ResumeItem> Pending(StickPlan plan, StickManifest? now)
    {
        var items = new List<ResumeItem>();
        for (int i = 0; i < plan.Entries.Count; i++)
        {
            var e = plan.Entries[i];
            if (e.NewIso is not IsoImage iso) continue;
            var onStick = now?.Entries.FirstOrDefault(x => x.Id == e.Id);
            if (onStick != null && onStick.IsoSha256 == iso.Sha256) continue;   // that one finished
            items.Add(new ResumeItem
            {
                IsoPath = iso.Path, MenuName = e.MenuName, Folder = e.Folder, ReplacesId = e.IsReplace ? e.Id : null, Position = i,
                ExpectedSha256 = iso.ExpectedSha256, ExpectedSource = iso.ExpectedSource,
                KeepEditions = iso.KeepEditions.ToList(), Setup = iso.Setup.Clone(), PersistBytes = e.PersistBytes,
            });
        }
        return items;
    }

    // ---- Windows setup profiles, by name

    public static Dictionary<string, WindowsSetupOptions> LoadProfiles()
    {
        var result = new Dictionary<string, WindowsSetupOptions>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, json) in ReadAll("Profiles"))
            try { if (JsonSerializer.Deserialize<WindowsSetupOptions>(json) is { } o) result[name] = o; } catch { /* skip a damaged one */ }
        return result;
    }

    public static void SaveProfile(string name, WindowsSetupOptions o) => Write("Profiles", name, JsonSerializer.Serialize(o, Json));
    public static void DeleteProfile(string name) => Write("Profiles", name, null);
}
