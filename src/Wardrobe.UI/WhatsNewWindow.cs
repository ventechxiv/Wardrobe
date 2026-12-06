using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using Wardrobe.Contracts.Imports;
using Wardrobe.Core.About;

namespace Wardrobe.UI;

/// <summary>
/// "What's new in Wardrobe": the changelog shipped with the plugin. Opens by itself once after an update (only the versions
/// the player has not seen yet) and on demand with <c>/wardrobe changelog</c>, which shows every version.
/// </summary>
public sealed class WhatsNewWindow : Window
{
    private static readonly Vector4 Dim = new(0.6f, 0.6f, 0.6f, 1f);
    private static readonly Vector4 Heading = new(0.85f, 0.75f, 1f, 1f);

    private readonly ISettingsStore settings;
    private readonly Lazy<IReadOnlyList<ReleaseNotesEntry>> all = new(ReleaseNotes.LoadEmbedded);
    private IReadOnlyList<ReleaseNotesEntry> shown = [];
    private bool onlyNew;

    public WhatsNewWindow(ISettingsStore settings)
        : base("What's new in Wardrobe###WardrobeWhatsNew")
    {
        this.settings = settings;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(420, 300), MaximumSize = new Vector2(2000, 3000) };
        Size = new Vector2(620, 520);
        SizeCondition = ImGuiCond.FirstUseEver;
    }

    /// <summary>Every version's notes, newest first.</summary>
    public void ShowAll()
    {
        shown = all.Value;
        onlyNew = false;
        IsOpen = true;
    }

    /// <summary>
    /// Called once the database is ready: opens the window when this version's notes have not been shown on this install yet,
    /// then records the version so it opens only once per update. Safe to call from a background thread.
    /// </summary>
    public async Task ShowIfUpdatedAsync(Version current)
    {
        var stored = await settings.GetAsync(ReleaseNotes.LastSeenKey).ConfigureAwait(false);
        var lastSeen = Version.TryParse(stored, out var v) ? v : null;
        var fresh = ReleaseNotes.NewSince(all.Value, lastSeen, current);
        if (fresh.Count > 0)
        {
            shown = fresh;
            onlyNew = true;
            IsOpen = true;
        }

        if (lastSeen is null || lastSeen < current)
            await settings.SetAsync(ReleaseNotes.LastSeenKey, current.ToString()).ConfigureAwait(false);
    }

    public override void Draw()
    {
        if (onlyNew)
            ImGui.TextColored(Dim, "Wardrobe was updated. Here is what changed since you last used it.");
        if (shown.Count == 0)
        {
            ImGui.TextColored(Dim, "No release notes were found in this build.");
            return;
        }

        var footer = ImGui.GetFrameHeightWithSpacing() + ImGui.GetStyle().ItemSpacing.Y;
        if (ImGui.BeginChild("##notes", new Vector2(0, -footer), true))
        {
            foreach (var entry in shown)
            {
                ImGui.TextColored(Heading, entry.Date is null ? $"Version {entry.Version}" : $"Version {entry.Version} — {entry.Date}");
                ImGui.Separator();
                foreach (var line in entry.Lines)
                    DrawLine(line);
                ImGui.Spacing();
                ImGui.Spacing();
            }
        }

        ImGui.EndChild();

        if (onlyNew && shown.Count < all.Value.Count && ImGui.Button("Show all versions"))
            ShowAll();
        if (onlyNew && shown.Count < all.Value.Count)
            ImGui.SameLine();
        if (ImGui.Button("Close"))
            IsOpen = false;
        ImGui.SameLine();
        ImGui.TextColored(Dim, "Open this again any time with /wardrobe changelog");
    }

    /// <summary>Draws one Markdown line: "- " items become bullets (indented by their leading spaces); bold and code marks are removed.</summary>
    private static void DrawLine(string line)
    {
        if (line.Trim().Length == 0)
        {
            ImGui.Spacing();
            return;
        }

        var indent = line.Length - line.TrimStart().Length;
        var text = line.TrimStart();
        var bullet = text.StartsWith("- ", StringComparison.Ordinal) || text.StartsWith("* ", StringComparison.Ordinal);
        if (bullet)
            text = text[2..];
        text = text.Replace("**", string.Empty, StringComparison.Ordinal).Replace("`", string.Empty, StringComparison.Ordinal);

        var depth = indent / 2 * 16f;
        if (depth > 0)
            ImGui.Indent(depth);
        if (bullet)
            ImGui.Bullet();
        ImGui.TextWrapped(text);
        if (depth > 0)
            ImGui.Unindent(depth);
    }
}
