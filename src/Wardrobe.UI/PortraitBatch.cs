using Wardrobe.Contracts.Outfits;
using Wardrobe.Core.Outfits;

namespace Wardrobe.UI;

/// <summary>
/// "Standardize Portraits": removes the background of many outfit pictures in one go so Wardrobe Studio can frame them alike. One picture
/// at a time, off the framework thread, cancellable. Each outfit keeps its original screenshot, its crop and its own Studio settings;
/// only its shown picture and mask change. The run can be undone until it is kept (the replaced pictures stay on disk until then): by
/// Keep, by the next run, or when Wardrobe unloads.
/// </summary>
public sealed class PortraitBatch(OutfitService outfits, BackgroundRemover remover, PictureRenderer renderer, OutfitImages images) : IDisposable
{
    public void Dispose()
    {
        Cancel();
        if (!Running)
            Keep();
    }

    public sealed record Change(long Id, string Name, string? OldImage, PictureEdit? OldEdit, string NewImage, PictureEdit NewEdit);

    private readonly Lock gate = new();
    private readonly List<Change> changes = [];
    private readonly List<(string Name, string Error)> failures = [];
    private CancellationTokenSource? cts;
    private Task? run;

    public bool Running => run is { IsCompleted: false };

    public int Done { get; private set; }

    public int Total { get; private set; }

    public string Current { get; private set; } = string.Empty;

    public bool WasCancelled { get; private set; }

    public IReadOnlyList<Change> Changes
    {
        get
        {
            lock (gate)
                return changes.ToList();
        }
    }

    public IReadOnlyList<(string Name, string Error)> Failures
    {
        get
        {
            lock (gate)
                return failures.ToList();
        }
    }

    /// <summary>Outfits whose picture has no background removal yet (and that still have their original screenshot).</summary>
    public bool Needs(Outfit o) => o.OriginalImage is { } f && images.PathOf(f) is not null && o.PictureEdit?.Mask is not { Enabled: true };

    /// <summary>Starts a run for the given outfits (a previous run that was not undone is kept first).</summary>
    public void Start(IReadOnlyList<long> ids)
    {
        if (Running)
            return;
        Keep();
        lock (gate)
            failures.Clear();
        Done = 0;
        Total = ids.Count;
        WasCancelled = false;
        Current = string.Empty;
        cts = new CancellationTokenSource();
        var ct = cts.Token;
        run = Task.Run(async () =>
        {
            foreach (var id in ids)
            {
                if (ct.IsCancellationRequested)
                {
                    WasCancelled = true;
                    break;
                }

                if (outfits.Outfits.FirstOrDefault(o => o.Id == id) is not { } o)
                {
                    Done++;
                    continue;
                }

                Current = o.Name;
                try
                {
                    await ProcessAsync(o, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    WasCancelled = true;
                    break;
                }
                catch (Exception e)
                {
                    lock (gate)
                        failures.Add((o.Name, e.Message));
                }

                Done++;
            }

            Current = string.Empty;
        }, CancellationToken.None);
    }

    public void Cancel() => cts?.Cancel();

    private async Task ProcessAsync(Outfit o, CancellationToken ct)
    {
        var source = o.OriginalImage!;
        var old = o.PictureEdit;
        var baseEdit = old is not null && old.OriginalFile == source
            ? old
            : new PictureEdit(source, 0, 0, 1, 1, PictureAspect.Original, false, 0, false, false, 0);
        var mask = baseEdit.Mask is { } existing
            ? existing with { Enabled = true }
            : await remover.CreateMaskAsync(source, BackgroundRemover.HintFor(old), progress: null, ct: ct).ConfigureAwait(false);
        var edit = baseEdit with { Mask = mask, Revision = baseEdit.Revision + 1 };
        var made = mask.MaskFile != baseEdit.Mask?.MaskFile;
        RenderedPicture rendered;
        try
        {
            rendered = await renderer.RenderAsync(edit, ct).ConfigureAwait(false);
        }
        catch
        {
            if (made)
                TryDelete(mask.MaskFile);
            throw;
        }

        edit = edit with { Character = rendered.Character };
        if (outfits.Outfits.FirstOrDefault(x => x.Id == o.Id) is not { } now || now.ImageFile != o.ImageFile || now.PictureEdit != old)
        {
            // Deleted, or given another picture, meanwhile: that one stays.
            TryDelete(rendered.File);
            if (made)
                TryDelete(mask.MaskFile);
            return;
        }

        await outfits.SetImageAsync(o.Id, rendered.File, edit, ct).ConfigureAwait(false);
        lock (gate)
            changes.Add(new Change(o.Id, o.Name, o.ImageFile, old, rendered.File, edit));
    }

    /// <summary>Puts every changed outfit's previous picture back (only where the outfit still shows the batch's picture).</summary>
    public async Task UndoAsync()
    {
        if (Running)
            return;
        List<Change> list;
        lock (gate)
        {
            list = changes.ToList();
            changes.Clear();
        }

        foreach (var c in list)
        {
            if (outfits.Outfits.FirstOrDefault(o => o.Id == c.Id) is { } now && now.ImageFile == c.NewImage)
                await outfits.SetImageAsync(c.Id, c.OldImage, c.OldEdit).ConfigureAwait(false);
            foreach (var f in new[] { c.NewImage, c.NewEdit.Mask?.MaskFile }.OfType<string>())
                if (!outfits.PictureInUse(f))
                    TryDelete(f);
        }
    }

    /// <summary>Keeps the run: the pictures it replaced are removed when no outfit uses them any more (originals are always kept).</summary>
    public void Keep()
    {
        List<Change> list;
        lock (gate)
        {
            list = changes.ToList();
            changes.Clear();
        }

        foreach (var c in list)
            if (c.OldImage is { } f && !outfits.PictureInUse(f))
                TryDelete(f);
    }

    private void TryDelete(string file)
    {
        try
        {
            images.Delete(file);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
