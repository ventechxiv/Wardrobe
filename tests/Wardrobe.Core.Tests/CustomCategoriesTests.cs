using Wardrobe.Contracts.Library;
using Wardrobe.Core.Classification;
using Wardrobe.Core.Library;

namespace Wardrobe.Core.Tests;

public sealed class CustomCategoriesTests
{
    [Fact]
    public void Keys_are_paths_under_the_parent_and_unique()
    {
        var existing = Taxonomy.BuiltIn.Append(new CategoryDefinition("clothing/tops/u-crop-hoodies", "Crop hoodies", "clothing/tops", 900)).ToList();

        Assert.Equal("u-cottagecore", CustomCategories.MakeKey("  Cottagecore ", null, existing));
        Assert.Equal("clothing/tops/u-crop-hoodies-2", CustomCategories.MakeKey("Crop  Hoodies!", "clothing/tops", existing));
    }

    [Fact]
    public void Names_must_be_present_and_unique_among_siblings()
    {
        var existing = Taxonomy.BuiltIn;

        Assert.NotNull(CustomCategories.Problem("   ", null, existing));
        Assert.NotNull(CustomCategories.Problem("!!!", null, existing));
        Assert.NotNull(CustomCategories.Problem("crop TOPS", "clothing/tops", existing));
        Assert.NotNull(CustomCategories.Problem(new string('a', CustomCategories.MaxNameLength + 1), null, existing));
        Assert.Null(CustomCategories.Problem("Crop tops", null, existing)); // same name elsewhere is fine
        Assert.Null(CustomCategories.Problem("Hoodies", "clothing/tops", existing));
    }

    [Fact]
    public void User_categories_count_towards_their_built_in_ancestors()
    {
        Assert.Equal(["clothing/tops/u-hoodies/u-zip", "clothing/tops/u-hoodies", "clothing/tops", "clothing"],
            Taxonomy.SelfAndAncestors("clothing/tops/u-hoodies/u-zip"));
        Assert.Equal(["u-cottagecore"], Taxonomy.SelfAndAncestors("u-cottagecore"));
        Assert.True(CustomCategories.IsUserMade("clothing/tops/u-hoodies"));
        Assert.False(CustomCategories.IsUserMade("clothing/tops"));
    }
}
