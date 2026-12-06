using Wardrobe.Core.About;

namespace Wardrobe.Core.Tests;

public sealed class ReleaseNotesTests
{
    private const string Sample = """
        # Changelog

        ## Unreleased
        - Not shipped yet.

        ## 0.1.10.0 — 2026-12-05
        - Tags scroll.

        ## 0.1.9.0 — 2026-12-05
        - **Customize+ stays editable.** Templates are switched.
          - Nested detail.

        ## 0.1.8.0
        - Open in Penumbra.
        """;

    [Fact]
    public void Parse_reads_released_sections_and_skips_unreleased()
    {
        var all = ReleaseNotes.Parse(Sample);

        Assert.Equal([new Version(0, 1, 10, 0), new Version(0, 1, 9, 0), new Version(0, 1, 8, 0)], all.Select(e => e.Version));
        Assert.Equal("2026-12-05", all[0].Date);
        Assert.Null(all[2].Date);
        Assert.Equal(["- Tags scroll."], all[0].Lines);
        Assert.Equal(["- **Customize+ stays editable.** Templates are switched.", "  - Nested detail."], all[1].Lines);
        Assert.DoesNotContain(all, e => e.Lines.Any(l => l.Contains("Not shipped", StringComparison.Ordinal)));
    }

    [Fact]
    public void NewSince_shows_every_version_after_the_last_one_seen()
    {
        var all = ReleaseNotes.Parse(Sample);

        var shown = ReleaseNotes.NewSince(all, new Version(0, 1, 8, 0), new Version(0, 1, 10, 0));

        Assert.Equal([new Version(0, 1, 10, 0), new Version(0, 1, 9, 0)], shown.Select(e => e.Version));
    }

    [Fact]
    public void NewSince_shows_nothing_once_the_current_version_was_seen()
    {
        var all = ReleaseNotes.Parse(Sample);

        Assert.Empty(ReleaseNotes.NewSince(all, new Version(0, 1, 10, 0), new Version(0, 1, 10, 0)));
        Assert.Empty(ReleaseNotes.NewSince(all, new Version(0, 1, 11, 0), new Version(0, 1, 10, 0)));
    }

    [Fact]
    public void NewSince_with_nothing_recorded_shows_only_the_current_version()
    {
        var all = ReleaseNotes.Parse(Sample);

        var shown = ReleaseNotes.NewSince(all, null, new Version(0, 1, 9, 0));

        Assert.Equal([new Version(0, 1, 9, 0)], shown.Select(e => e.Version));
    }

    [Fact]
    public void NewSince_treats_three_and_four_part_versions_alike()
    {
        var all = ReleaseNotes.Parse(Sample);

        Assert.Empty(ReleaseNotes.NewSince(all, new Version(0, 1, 10), new Version(0, 1, 10, 0)));
    }

    [Fact]
    public void Embedded_changelog_is_shipped_and_parses()
    {
        var all = ReleaseNotes.LoadEmbedded();

        Assert.NotEmpty(all);
        Assert.Contains(all, e => e.Version == new Version(0, 1, 1, 0));
        Assert.DoesNotContain(all, e => e.Lines.Any(l => l.Contains("â€", StringComparison.Ordinal)));
    }
}
