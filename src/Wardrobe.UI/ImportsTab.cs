using System.Numerics;
using Dalamud.Bindings.ImGui;
using Wardrobe.Contracts.Imports;
using Wardrobe.Core.Imports;
using Wardrobe.Core.Library;

namespace Wardrobe.UI;

/// <summary>
/// Imports tab: watched folders, what Wardrobe found in them, and importing through the engine. Imports are always
/// disabled; a possible second copy needs an explicit confirmation.
/// </summary>
public sealed class ImportsTab(DownloadWatcher watcher, ModLibraryService library, ImportQueue queue)
{
    private const string ConfirmPopup = "Import a second copy?###wardrobeConfirmImport";

    private static readonly Vector4 Good = new(0.45f, 0.85f, 0.45f, 1f);
    private static readonly Vector4 Warn = new(1f, 0.75f, 0.3f, 1f);
    private static readonly Vector4 Bad = new(1f, 0.45f, 0.4f, 1f);
    private static readonly Vector4 Dim = new(0.6f, 0.6f, 0.6f, 1f);

    private string newFolder = string.Empty;
    private string? actionError;
    private bool showIgnored;
    private (long Id, string Name)? lastIgnored;
    private (long Id, string? Entry, string Label, string Reason)? pendingConfirm;

    public void Draw()
    {
        DrawFolders();
        ImGui.Separator();

        if (!watcher.IsRunning)
        {
            ImGui.TextColored(Dim, "Starting… (waits for the database)");
            return;
        }

        var records = watcher.Records;
        var visible = records.Where(r => showIgnored || r.State != ImportState.Ignored).ToList();
        var ignoredCount = records.Count(r => r.State == ImportState.Ignored);
        DrawImportStatus();
        ImGui.TextColored(Dim, $"{records.Count} files found · {watcher.Waiting} waiting for a download to finish");
        ImGui.SameLine();
        ImGui.Checkbox($"Show ignored ({ignoredCount})", ref showIgnored);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Ignored files are hidden. Tick this to see them and undo with Unignore.");

        if (lastIgnored is { } li && records.Any(r => r.Id == li.Id && r.State == ImportState.Ignored))
        {
            ImGui.TextColored(Dim, $"Ignored \"{li.Name}\".");
            ImGui.SameLine();
            if (ImGui.SmallButton("Undo"))
            {
                Run(watcher.SetIgnoredAsync(li.Id, false));
                lastIgnored = null;
            }
        }
        if (watcher.LastError is { } err)
            ImGui.TextColored(Bad, err);

        var installed = library.Snapshot.Mods
            .GroupBy(m => LibraryReportBuilder.NormalizeName(m.Name))
            .ToDictionary(g => g.Key, g => g.First().Name);

        const ImGuiTableFlags flags = ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY | ImGuiTableFlags.BordersInnerV
                                      | ImGuiTableFlags.Resizable | ImGuiTableFlags.SizingStretchProp;
        if (!ImGui.BeginTable("##imports", 5, flags, new Vector2(0, ImGui.GetContentRegionAvail().Y)))
            return;
        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableSetupColumn("File", ImGuiTableColumnFlags.WidthStretch, 1.2f);
        ImGui.TableSetupColumn("Contents", ImGuiTableColumnFlags.WidthStretch, 1.4f);
        ImGui.TableSetupColumn("Status", ImGuiTableColumnFlags.WidthFixed, 120);
        ImGui.TableSetupColumn("Notes", ImGuiTableColumnFlags.WidthStretch, 1.4f);
        ImGui.TableSetupColumn("", ImGuiTableColumnFlags.WidthFixed, 120);
        ImGui.TableHeadersRow();

        // Same content downloaded more than once (e.g. "Mod.pmp" and "Mod (1).pmp").
        var byHash = records.Where(r => r.Sha256 is not null).ToLookup(r => r.Sha256!);

        foreach (var r in visible)
        {
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.TextWrapped(r.FileName);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip($"{r.SourcePath}\n{r.Size / 1024.0 / 1024.0:0.0} MB · found {r.DetectedAt.LocalDateTime:g}\nSHA-256 {r.Sha256 ?? "(not yet)"}");

            ImGui.TableNextColumn();
            DrawContents(r, installed, byHash);

            ImGui.TableNextColumn();
            var (label, color) = StateLabel(r.State);
            ImGui.TextColored(color, label);

            ImGui.TableNextColumn();
            var notes = new List<string>();
            if (r.Message is { } m)
                notes.Add(m);
            if (r.Info?.Name is { } name && installed.TryGetValue(LibraryReportBuilder.NormalizeName(name), out var match))
                notes.Add($"An installed mod has this name: \"{match}\".");
            if (r.Sha256 is { } h && byHash[h].Where(o => o.Id != r.Id).Select(o => o.FileName).Distinct().ToList() is { Count: > 0 } twins)
                notes.Add($"Identical to {string.Join(", ", twins.Select(t => $"\"{t}\""))}.");
            if (r.Baseline && r.State != ImportState.Installed)
                notes.Add("Was already in the folder when Wardrobe started watching it: never imported automatically.");
            else if (queue.AutoImport && r.State == ImportState.Ready && queue.AutoImportBlocker(r) is { } blocker)
                notes.Add($"Not imported automatically: {blocker}");
            ImGui.TextWrapped(string.Join(" ", notes));

            ImGui.TableNextColumn();
            var isArchive = r.Kind == PackageKind.Container && r.Nested.Count > 0;
            if ((r.State is ImportState.Ready or ImportState.AlreadyImported && r.Kind is PackageKind.PenumbraPackage or PackageKind.TexToolsPackage)
                || (isArchive && r.State is ImportState.Ready or ImportState.NeedsChoice or ImportState.AlreadyImported or ImportState.Installed or ImportState.Failed))
            {
                var canInstall = queue.CanInstall;
                if (!canInstall)
                    ImGui.BeginDisabled();
                if (ImGui.SmallButton(isArchive ? $"Import all ({r.Nested.Count})##{r.Id}" : $"Import##{r.Id}"))
                    RequestImport(r, null, isArchive ? r.FileName : r.Info?.Name ?? r.FileName,
                        (isArchive ? r.Nested.Select(n => InstalledByFileName(Path.GetFileName(n.EntryPath))).FirstOrDefault(d => d is not null) : null)
                        ?? Duplicate(r, installed, byHash));
                if (isArchive && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                    ImGui.SetTooltip("Imports every mod package in this archive, one after another. Each starts disabled.");
                if (!canInstall)
                    ImGui.EndDisabled();
                ImGui.SameLine();
            }
            else if (r.State == ImportState.Failed && (r.Kind is PackageKind.PenumbraPackage or PackageKind.TexToolsPackage || r.ChosenEntry is not null))
            {
                if (ImGui.SmallButton($"Retry##{r.Id}"))
                    RequestImport(r, r.ChosenEntry, r.Info?.Name ?? r.FileName, FailedBefore);
                ImGui.SameLine();
            }

            if (r.State == ImportState.Ignored)
            {
                if (ImGui.SmallButton($"Unignore##{r.Id}"))
                    Run(watcher.SetIgnoredAsync(r.Id, false));
            }
            else if (r.State is ImportState.Ready or ImportState.NeedsChoice or ImportState.AlreadyImported or ImportState.NotImportable)
            {
                if (ImGui.SmallButton($"Ignore##{r.Id}"))
                {
                    Run(watcher.SetIgnoredAsync(r.Id, true));
                    lastIgnored = (r.Id, r.FileName);
                }
            }
        }

        ImGui.EndTable();
        DrawConfirm();
    }

    private void DrawImportStatus()
    {
        var auto = queue.AutoImport;
        var canInstall = queue.CanInstall;
        if (!canInstall)
            ImGui.BeginDisabled();
        if (ImGui.Checkbox("Import new downloads automatically", ref auto))
            Run(queue.SetAutoImportAsync(auto));
        if (!canInstall)
            ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip("Mod packages, and .zip / .7z / .rar archives of packages (every package inside), that arrive after the folder\n"
                             + "was added, are not already installed by name, and are not watched by Penumbra's own importer.\n"
                             + "Imported mods are never enabled.");
        ImGui.SameLine();
        if (!queue.CanInstall)
            ImGui.TextColored(Warn, "Importing needs Penumbra (not available right now).");
        else if (queue.Current is { } id && watcher.Records.FirstOrDefault(x => x.Id == id) is { } cur)
            ImGui.TextColored(Warn, $"Importing {cur.Info?.Name ?? cur.FileName}…{(queue.Pending > 0 ? $" ({queue.Pending} more queued)" : "")}");
        else
            ImGui.TextColored(Dim, "Imported mods always start disabled.");
    }

    /// <summary>Why importing this would likely create a second copy, or null.</summary>
    private static string? Duplicate(ImportRecord r, IReadOnlyDictionary<string, string> installed, ILookup<string, ImportRecord> byHash)
    {
        if (r.State == ImportState.Failed)
            return FailedBefore;
        if (r.Info?.Name is { } name && installed.TryGetValue(LibraryReportBuilder.NormalizeName(name), out var match))
            return $"An installed mod is already called \"{match}\".";
        if (r.Sha256 is { } h && byHash[h].FirstOrDefault(o => o.Id != r.Id && o.State == ImportState.Installed) is { } done)
            return $"The same file was imported before (\"{done.FileName}\").";
        if (r.State == ImportState.Installed)
            return "You imported from this archive before."; // perhaps only one of its packages
        return r.State == ImportState.AlreadyImported ? r.Message : null;
    }

    private void RequestImport(ImportRecord r, string? entry, string label, string? duplicateReason)
    {
        if (duplicateReason is null)
        {
            queue.Enqueue(r.Id, entry);
            return;
        }

        pendingConfirm = (r.Id, entry, label, duplicateReason);
    }

    private void DrawConfirm()
    {
        if (pendingConfirm is not null && !ImGui.IsPopupOpen(ConfirmPopup))
            ImGui.OpenPopup(ConfirmPopup);
        if (!ImGui.BeginPopupModal(ConfirmPopup, ImGuiWindowFlags.AlwaysAutoResize))
            return;

        if (pendingConfirm is { } c)
        {
            ImGui.TextUnformatted($"Import \"{c.Label}\"?");
            ImGui.TextColored(Warn, c.Reason);
            ImGui.TextUnformatted("Penumbra never overwrites: it would add a second copy, named \"… (2)\". The new copy starts disabled.");
            if (ImGui.Button("Import anyway"))
            {
                queue.Enqueue(c.Id, c.Entry);
                pendingConfirm = null;
                ImGui.CloseCurrentPopup();
            }

            ImGui.SameLine();
            if (ImGui.Button("Cancel"))
            {
                pendingConfirm = null;
                ImGui.CloseCurrentPopup();
            }
        }
        else
        {
            ImGui.CloseCurrentPopup();
        }

        ImGui.EndPopup();
    }

    private void DrawFolders()
    {
        ImGui.TextUnformatted("Watched folders");
        ImGui.SameLine();
        ImGui.TextColored(Dim, "(read-only: Wardrobe never moves, renames or deletes your downloads)");
        foreach (var f in watcher.Folders)
        {
            ImGui.TextUnformatted($"    {f.Path}");
            ImGui.SameLine();
            ImGui.TextColored(Dim, $"since {f.AddedAt.LocalDateTime:g}");
            if (watcher.IsClaimedByExternal(f.Path))
            {
                ImGui.SameLine();
                ImGui.TextColored(Warn, "Penumbra also auto-imports from here");
            }

            ImGui.SameLine();
            if (ImGui.SmallButton($"Stop watching##{f.Path}"))
                Run(watcher.RemoveFolderAsync(f.Path));
        }

        if (watcher.Folders.Count == 0)
            ImGui.TextColored(Dim, "    none");

        ImGui.SetNextItemWidth(360);
        ImGui.InputTextWithHint("##newfolder", @"Add a folder, e.g. D:\Mods\Downloads", ref newFolder, 512);
        ImGui.SameLine();
        if (ImGui.Button("Add") && newFolder.Trim().Length > 0)
        {
            Run(watcher.AddFolderAsync(newFolder.Trim()));
            newFolder = string.Empty;
        }

        ImGui.SameLine();
        if (ImGui.Button("Rescan now"))
            watcher.RequestRescan();

        if (watcher.External is { } ext)
        {
            if (ext.Error is { } e)
                ImGui.TextColored(Warn, e);
            else if (ext is { WatchEnabled: true, AutoImportEnabled: true })
                ImGui.TextColored(Warn, $"{ext.Owner}'s own download watcher auto-imports from {ext.Folder ?? "(no folder)"}. Wardrobe will never auto-import from that folder.");
            else
                ImGui.TextColored(Dim, $"{ext.Owner}'s own download watcher is {(ext.WatchEnabled ? "on, without automatic import" : "off")}.");
        }

        if (actionError is { } a)
            ImGui.TextColored(Bad, a);
    }

    private void DrawContents(ImportRecord r, IReadOnlyDictionary<string, string> installed, ILookup<string, ImportRecord> byHash)
    {
        switch (r.Kind)
        {
            case PackageKind.PenumbraPackage or PackageKind.TexToolsPackage:
                var kind = r.Kind == PackageKind.PenumbraPackage ? "Penumbra mod" : "TexTools modpack";
                ImGui.TextWrapped($"{kind}: {r.Info?.Name ?? "(no name)"}");
                if (r.Info is { } i && (i.Author is not null || i.Version is not null))
                    ImGui.TextColored(Dim, $"by {i.Author ?? "?"} · v{i.Version ?? "?"}");
                break;
            case PackageKind.Container:
                ImGui.TextWrapped($"Archive with {r.Nested.Count} mod package{(r.Nested.Count == 1 ? "" : "s")} (all are imported; or import one):");
                foreach (var n in r.Nested)
                {
                    var file = Path.GetFileName(n.EntryPath);
                    if (r.State is ImportState.Ready or ImportState.NeedsChoice or ImportState.AlreadyImported or ImportState.Installed or ImportState.Failed && queue.CanInstall)
                    {
                        if (ImGui.SmallButton($"Only this##{r.Id}_{n.EntryPath}"))
                            RequestImport(r, n.EntryPath, file, InstalledByFileName(file) ?? Duplicate(r, installed, byHash));
                        ImGui.SameLine();
                    }

                    ImGui.TextColored(r.ChosenEntry == n.EntryPath ? Good : Dim, $"  {file}");
                    if (ImGui.IsItemHovered())
                        ImGui.SetTooltip($"{n.EntryPath}\n{n.Size / 1024.0 / 1024.0:0.0} MB");
                }

                break;
            case null:
                ImGui.TextColored(Dim, "checking…");
                break;
            default:
                ImGui.TextColored(Dim, r.Kind.ToString());
                break;
        }
    }

    private const string FailedBefore = "It failed or was interrupted before. Check Penumbra first: it may already have imported it.";

    /// <summary>Nested packages carry no name until extracted; compare the file name with installed mods as a hint.</summary>
    private string? InstalledByFileName(string file)
    {
        var key = LibraryReportBuilder.NormalizeName(Path.GetFileNameWithoutExtension(file));
        return library.Snapshot.Mods.FirstOrDefault(m => LibraryReportBuilder.NormalizeName(m.Name) == key) is { } m
            ? $"An installed mod is already called \"{m.Name}\"."
            : null;
    }

    private static (string, Vector4) StateLabel(ImportState s) => s switch
    {
        ImportState.Detected => ("checking", Dim),
        ImportState.Ready => ("ready", Good),
        ImportState.NeedsChoice => ("choose a package", Warn),
        ImportState.NotImportable => ("can't import", Bad),
        ImportState.AlreadyImported => ("already imported", Dim),
        ImportState.Ignored => ("ignored", Dim),
        ImportState.Installed => ("installed", Good),
        ImportState.Failed => ("failed", Bad),
        ImportState.Queued => ("queued", Warn),
        ImportState.Installing => ("importing…", Warn),
        _ => (s.ToString(), Dim),
    };

    private void Run(Task task)
    {
        actionError = null;
        task.ContinueWith(t => actionError = t.Exception?.GetBaseException().Message, TaskContinuationOptions.OnlyOnFaulted);
    }
}
