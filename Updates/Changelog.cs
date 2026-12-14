using System.Reflection;
using System.Text.Json;

namespace MultiBootUSB.Updates;

public record ChangelogEntry(string Version, string Date, List<string> Changes);

/// <summary>Reads Changelog.json (bundled in the .exe; also used for release notes).</summary>
public static class Changelog
{
    public static List<ChangelogEntry> Load()
    {
        try
        {
            using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("Changelog.json");
            if (s == null) return new();
            return JsonSerializer.Deserialize<List<ChangelogEntry>>(s, new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new();
        }
        catch { return new(); }
    }

    /// <summary>
    /// What changed after an update: everything newer than from, up to and including to,
    /// newest first. from = null shows just the current version.
    /// </summary>
    public static List<ChangelogEntry> Since(string? from, string to) =>
        Load().Where(e => from == null
                ? e.Version == to
                : UpdateService.IsNewer(e.Version, from) && !UpdateService.IsNewer(e.Version, to))
            .OrderByDescending(e => e.Version, Comparer<string>.Create((a, b) =>
                UpdateService.IsNewer(a, b) ? 1 : UpdateService.IsNewer(b, a) ? -1 : 0))
            .ToList();

    public static string AsText(IEnumerable<ChangelogEntry> entries) =>
        string.Join("\n\n", entries.Select(e =>
            $"Version {e.Version} ({e.Date})\n" + string.Join("\n", e.Changes.Select(c => "  • " + c))));
}
