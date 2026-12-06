using System.Text.RegularExpressions;

namespace Wardrobe.Core.About;

/// <summary>One "## X.Y.Z.W — date" section of docs/CHANGELOG.md.</summary>
public sealed record ReleaseNotesEntry(Version Version, string? Date, IReadOnlyList<string> Lines);

/// <summary>
/// The changelog shipped inside the plugin (docs/CHANGELOG.md, embedded at build time), so players can read what changed in game.
/// The "Unreleased" section is never shown.
/// </summary>
public static partial class ReleaseNotes
{
    /// <summary>Settings key holding the last version whose notes were shown (or skipped) on this install.</summary>
    public const string LastSeenKey = "whatsnew.last_seen_version";

    private const string ResourceName = "Wardrobe.CHANGELOG.md";

    [GeneratedRegex(@"^##\s+v?(\d+(?:\.\d+){1,3})\s*(?:[—–-]\s*(.+?))?\s*$")]
    private static partial Regex Heading();

    /// <summary>Released sections, newest first as written in the file.</summary>
    public static IReadOnlyList<ReleaseNotesEntry> Parse(string markdown)
    {
        var entries = new List<ReleaseNotesEntry>();
        Version? version = null;
        string? date = null;
        var lines = new List<string>();

        void Flush()
        {
            if (version is not null)
            {
                while (lines.Count > 0 && lines[^1].Trim().Length == 0)
                    lines.RemoveAt(lines.Count - 1);
                entries.Add(new ReleaseNotesEntry(version, date, lines.ToList()));
            }
            version = null;
            date = null;
            lines.Clear();
        }

        foreach (var raw in markdown.Replace("\r\n", "\n").Split('\n'))
        {
            if (raw.StartsWith("## ", StringComparison.Ordinal) || raw.StartsWith("# ", StringComparison.Ordinal))
            {
                Flush();
                var m = Heading().Match(raw);
                if (m.Success && Version.TryParse(m.Groups[1].Value, out var v))
                {
                    version = v;
                    date = m.Groups[2].Success ? m.Groups[2].Value : null;
                }
                continue;
            }

            if (version is not null && (lines.Count > 0 || raw.Trim().Length > 0))
                lines.Add(raw.TrimEnd());
        }

        Flush();
        return entries;
    }

    /// <summary>
    /// The sections to show after an update: those newer than <paramref name="lastSeen"/> up to and including <paramref name="current"/>.
    /// With nothing recorded yet (first run of a version that has this feature) only the current version's notes are shown.
    /// Nothing is shown when the current version was already seen.
    /// </summary>
    public static IReadOnlyList<ReleaseNotesEntry> NewSince(IReadOnlyList<ReleaseNotesEntry> all, Version? lastSeen, Version current)
    {
        var cur = Normalize(current);
        var seen = lastSeen is null ? null : Normalize(lastSeen);
        if (seen is not null && seen >= cur)
            return [];
        return all.Where(e => Normalize(e.Version) <= cur && (seen is null ? Normalize(e.Version) == cur : Normalize(e.Version) > seen))
                  .OrderByDescending(e => Normalize(e.Version))
                  .ToList();
    }

    /// <summary>The changelog embedded in Wardrobe.Core, or empty if it is missing.</summary>
    public static IReadOnlyList<ReleaseNotesEntry> LoadEmbedded()
    {
        using var stream = typeof(ReleaseNotes).Assembly.GetManifestResourceStream(ResourceName);
        if (stream is null)
            return [];
        using var reader = new StreamReader(stream);
        return Parse(reader.ReadToEnd());
    }

    /// <summary>Treats 0.1.10 and 0.1.10.0 as the same version.</summary>
    private static Version Normalize(Version v)
        => new(v.Major, v.Minor, Math.Max(0, v.Build), Math.Max(0, v.Revision));
}
