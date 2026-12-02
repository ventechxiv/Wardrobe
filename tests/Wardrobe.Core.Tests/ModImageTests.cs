using Wardrobe.Contracts.GameData;
using Wardrobe.Core.Formats.Penumbra;
using Wardrobe.Core.GameData;

namespace Wardrobe.Core.Tests;

public sealed class PenumbraModImagesTests : IDisposable
{
    private readonly DirectoryInfo dir = Directory.CreateTempSubdirectory("wardrobe-images-");

    private string Mod(string name, string? metaJson, params string[] files)
    {
        var mod = Directory.CreateDirectory(Path.Combine(dir.FullName, name)).FullName;
        if (metaJson is not null)
            File.WriteAllText(Path.Combine(mod, "meta.json"), metaJson);
        foreach (var f in files)
        {
            var path = Path.Combine(mod, f.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, [1, 2, 3]);
        }

        return mod;
    }

    [Fact]
    public void Meta_image_comes_first_then_option_images_then_root_images_with_cover_preferred()
    {
        var mod = Mod("m", """
            { "FileVersion": 4, "Name": "M", "Image": "images\\_MetaImage.png",
              "Groups": [ { "Name": "Top", "Options": [ { "Name": "Red", "Image": "images/red.jpg" } ] } ] }
            """, "images/_MetaImage.png", "images/red.jpg", "zzz.png", "cover.jpg", "notes.txt");

        var found = PenumbraModImages.Find(mod).Select(p => Path.GetRelativePath(mod, p).Replace('\\', '/')).ToList();

        Assert.Equal(["images/_MetaImage.png", "images/red.jpg", "cover.jpg", "zzz.png"], found);
    }

    [Fact]
    public void Heliosphere_style_cover_without_meta_image_is_found()
    {
        var mod = Mod("hs", """{ "FileVersion": 3, "Name": "HS", "Image": "" }""", "cover.webp");
        Assert.Equal("cover.webp", Path.GetFileName(Assert.Single(PenumbraModImages.Find(mod))));
    }

    [Fact]
    public void Paths_outside_the_mod_folder_missing_files_and_non_images_are_ignored()
    {
        Mod("other", null, "secret.png");
        var mod = Mod("m2", """{ "Image": "..\\other\\secret.png", "Groups": [ { "Image": "C:\\Windows\\win.ini" } ] }""", "meta-only.txt");
        Assert.Empty(PenumbraModImages.Find(mod));

        var broken = Mod("m3", "{ not json", "cover.png");
        Assert.Equal("cover.png", Path.GetFileName(Assert.Single(PenumbraModImages.Find(broken))));
    }

    [Fact]
    public void Missing_folder_returns_nothing()
        => Assert.Empty(PenumbraModImages.Find(Path.Combine(dir.FullName, "nope")));

    public void Dispose()
    {
        try { dir.Delete(recursive: true); } catch (IOException) { }
    }
}

public sealed class GameIconTests
{
    [Fact]
    public void Icons_are_looked_up_by_kind_and_id_and_do_not_change_the_version()
    {
        var icons = new Dictionary<GameEntityKey, uint>
        {
            [new GameEntityKey(GameEntityKind.Item, 5)] = 40001,
            [new GameEntityKey(GameEntityKind.Mount, 5)] = 4001,
        };
        var with = new GameDataIndex(new GameDataSnapshot("t", [], [], [], [], icons));
        var without = new GameDataIndex(new GameDataSnapshot("t", [], [], [], []));

        Assert.Equal(40001u, with.IconFor(GameEntityKind.Item, 5));
        Assert.Equal(4001u, with.IconFor(GameEntityKind.Mount, 5));
        Assert.Equal(0u, with.IconFor(GameEntityKind.Minion, 5));
        Assert.Equal(0u, without.IconFor(GameEntityKind.Item, 5));
        Assert.Equal(without.Version, with.Version); // icons never force re-analysis
    }
}
