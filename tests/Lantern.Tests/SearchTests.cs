using Lantern.Core;

namespace Lantern.Tests;

public class SearchTests
{
    [Theory]
    [InlineData("ranc", "rancid-abattoir")]
    [InlineData("RANCID AB", "rancid-abattoir")]
    [InlineData("coal 2", "coal-tower-ii")]
    [InlineData("coal ii", "coal-tower-ii")]
    [InlineData("tower", "coal-tower")]
    [InlineData("lampkn", "lampkin-lane")]
    [InlineData("haddo", "lampkin-lane")]
    [InlineData("abbatoir", "rancid-abattoir")]
    [InlineData("sands dead", "dead-sands")]
    public void Best_match_comes_first(string typed, string id) => Assert.Equal(id, MapSearch.Find(typed)[0].Id);

    [Fact]
    public void Nothing_typed_lists_all_and_nonsense_lists_none()
    {
        Assert.Equal(MapCatalog.All.Count, MapSearch.Find("  ").Count);
        Assert.Empty(MapSearch.Find("qqxxzz"));
    }

    [Fact]
    public void Realm_lists_its_maps()
    {
        var found = MapSearch.Find("macmillan");
        Assert.Equal(MapCatalog.All.Count(m => m.Realm.Contains("MacMillan", StringComparison.OrdinalIgnoreCase)), found.Count);
        Assert.NotEmpty(found);
    }

    [Fact]
    public void Every_map_is_found_by_its_own_name() => Assert.All(MapCatalog.All, m => Assert.Equal(m.Id, MapSearch.Find(m.Name)[0].Id));
}
