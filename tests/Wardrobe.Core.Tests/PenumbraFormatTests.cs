using System.Text;
using System.Text.Json;
using Wardrobe.Contracts.Engine;
using Wardrobe.Core.Formats.Penumbra;

namespace Wardrobe.Core.Tests;

public class PenumbraFormatTests
{
    // Shape taken from a FileVersion 4 meta.json in a real library (content invented).
    private const string MetaV4 = """
    {
      "FileVersion": 4,
      "Identifier": "de2c847b-3a32-452b-9b3e-8fa23979b386",
      "LastWrite": "2026-07-21T21:32:40.4245526Z",
      "Name": "Test Hair",
      "Author": "Someone",
      "Description": "Hair for all female races",
      "Version": "1.0.0",
      "Website": "https://example.invalid/mod",
      "ModTags": [ "hair", "long" ],
      "DefaultData": { "Files": { "a/b.mdl": "x.mdl", "a/c.tex": "y.tex" } },
      "Groups": [
        { "Type": "Multi", "Id": "6caaff38-4352-4619-9ecb-8fc402d86b7d", "Name": "Race Selection",
          "Options": [ { "Id": "1", "Name": "Midlander", "Files": {} }, { "Id": "2", "Name": "Miqo'te", "Files": {} } ] },
        { "Type": "Single", "Id": "x", "Name": "Textures", "Options": [ { "Name": "Dark" } ] },
        { "Type": "SomethingNew", "Name": "Future", "Options": [] },
      ]
    }
    """;

    [Fact]
    public void Parses_v4_metadata_tags_and_groups()
    {
        var m = PenumbraModMetaReader.Parse(MetaV4, "fallback");
        Assert.Equal(4, m.FileVersion);
        Assert.Equal(Guid.Parse("de2c847b-3a32-452b-9b3e-8fa23979b386"), m.Identifier);
        Assert.Equal("Test Hair", m.Name);
        Assert.Equal("Someone", m.Author);
        Assert.Equal(["hair", "long"], m.Tags);
        Assert.Equal(2, m.DefaultFileCount);
        Assert.Equal(3, m.Groups.Count);
        Assert.Equal(OptionGroupType.Multi, m.Groups[0].Type);
        Assert.Equal(["Midlander", "Miqo'te"], m.Groups[0].Options);
        Assert.Equal(OptionGroupType.Single, m.Groups[1].Type);
        Assert.Equal(OptionGroupType.Unknown, m.Groups[2].Type);
    }

    [Fact]
    public void Missing_fields_fall_back_safely()
    {
        var m = PenumbraModMetaReader.Parse("""{ "FileVersion": 3 }""", "[T-Mi] Folder [6 options]");
        Assert.Equal("[T-Mi] Folder [6 options]", m.Name);
        Assert.Null(m.Identifier);
        Assert.Empty(m.Tags);
        Assert.Empty(m.Groups);
    }

    [Fact]
    public void Wrong_types_are_ignored_not_thrown()
    {
        var m = PenumbraModMetaReader.Parse("""{ "Name": 5, "ModTags": "x", "Groups": {}, "FileVersion": "4" }""", "fb");
        Assert.Equal("fb", m.Name);
        Assert.Empty(m.Tags);
        Assert.Equal(0, m.FileVersion);
    }

    [Fact]
    public void Invalid_json_throws_json_exception()
        => Assert.ThrowsAny<JsonException>(() => PenumbraModMetaReader.Parse("{ not json", "fb"));

    [Fact]
    public void Reads_from_directory_with_brackets_in_name()
    {
        var dir = Directory.CreateTempSubdirectory("wardrobe-test-");
        try
        {
            var mod = Directory.CreateDirectory(Path.Combine(dir.FullName, "[T-Mi] Nebula Eyes [6 options]"));
            File.WriteAllText(Path.Combine(mod.FullName, "meta.json"), MetaV4);
            var m = PenumbraModMetaReader.TryReadFromDirectory(mod.FullName);
            Assert.Equal("Test Hair", m!.Name);
            Assert.Null(PenumbraModMetaReader.TryReadFromDirectory(dir.FullName));
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    [Fact]
    public void Parses_collection_inheritance_in_order()
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var json = $$"""{ "Version": 2, "Id": "x", "Name": "n", "Settings": {}, "Inheritance": [ "{{a}}", "not-a-guid", "{{b}}" ] }""";
        var id = new CollectionId(Guid.NewGuid());
        var inh = PenumbraCollectionFile.ParseInheritance(new MemoryStream(Encoding.UTF8.GetBytes(json)), id);
        Assert.Equal(id, inh.Collection);
        Assert.Equal([new CollectionId(a), new CollectionId(b)], inh.Parents);
    }

    [Fact]
    public void Collection_without_inheritance_has_no_parents()
    {
        var inh = PenumbraCollectionFile.ParseInheritance(new MemoryStream("""{ "Inheritance": [] }"""u8.ToArray()), CollectionId.None);
        Assert.Empty(inh.Parents);
    }
}
