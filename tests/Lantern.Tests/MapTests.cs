using Lantern.Core;

namespace Lantern.Tests;

public class MapTests
{
    [Fact]
    public void Every_map_is_found_by_its_own_banner()
    {
        foreach (var m in MapCatalog.All)
        {
            var hit = MapMatcher.Find([m.Name.ToUpperInvariant(), m.Realm.ToUpperInvariant()]);
            Assert.True(hit is not null, m.Name);
            Assert.Equal(m.Id, hit.Map.Id);
            Assert.True(hit.RealmSeen, m.Name);
        }
        Assert.Equal(MapCatalog.All.Count, MapCatalog.All.Select(m => m.Id).Distinct().Count());
    }

    [Theory]
    [InlineData("COAL TOWER ll", "coal-tower-ii")]
    [InlineData("COAL TOWER 11", "coal-tower-ii")]
    [InlineData("COAL T0WER I I", "coal-tower-ii")]
    [InlineData("COALTOWER", "coal-tower")]
    [InlineData("BADHAM PRESCHOOL lV", "badham-preschool-iv")]
    [InlineData("BADHAM PRESCHOOL |", "badham-preschool-i")]
    [InlineData("MOTHERS DWELLlNG", "mothers-dwelling")]
    [InlineData("RACCOON CITY POLICE STATION WEST WING", "raccoon-city-police-station-west-wing")]
    [InlineData("RACC00N CITY POLICE STATI0N EAST WING", "raccoon-city-police-station-east-wing")]
    [InlineData("MOUNT ORMOND RESORT III", "mount-ormond-resort-iii")]
    [InlineData("AZAROV'S RESTlNG PLACE", "azarovs-resting-place")]
    public void Small_reading_errors_do_not_matter(string line, string id) =>
        Assert.Equal(id, MapMatcher.Find(["x", line])?.Map.Id);

    [Fact]
    public void A_name_on_two_lines_is_joined() =>
        Assert.Equal("raccoon-city-police-station-east-wing",
            MapMatcher.Find(["RACCOON CITY POLICE STATION", "EAST WING", "RACCOON CITY"])?.Map.Id);

    [Theory]
    [InlineData("THE GAME")]                       // too common without its realm
    [InlineData("LEAVE THE GAME")]
    [InlineData("BLOODPOINTS")]
    [InlineData("REPAIR")]
    [InlineData("I love coal tower so much")]
    [InlineData("SEARCHING FOR MATCH")]
    public void Ordinary_text_is_not_a_map(string line) => Assert.Null(MapMatcher.Find([line]));

    [Fact]
    public void The_game_needs_its_realm() =>
        Assert.Equal("the-game", MapMatcher.Find(["THE GAME", "GIDEON MEAT PLANT"])?.Map.Id);

    [Fact]
    public void Name_alone_needs_two_looks_with_realm_one()
    {
        var vote = new MapVote();
        var alone = MapMatcher.Find(["DEAD SANDS"]);
        Assert.Null(vote.Push(alone));
        Assert.Equal("dead-sands", vote.Push(alone)?.Id);
        vote = new MapVote();
        vote.Push(alone);
        vote.Push(null);
        Assert.Equal("dead-sands", vote.Push(alone)?.Id);        // one missed look is fine
        vote.Push(null);
        vote.Push(null);
        Assert.Null(vote.Push(alone));                           // two are not
        Assert.Equal("dead-sands", new MapVote().Push(MapMatcher.Find(["DEAD SANDS", "FORSAKEN BONEYARD"]))?.Id);
    }

    [Theory]
    [InlineData("PLAY", true)]
    [InlineData("Ready", true)]
    [InlineData("CANCEL Fw", true)]
    [InlineData("CONTINUE", true)]
    [InlineData("HOLD TO CONTINUE NOW", false)]
    [InlineData("REPAIR", false)]
    public void Menu_buttons(string line, bool menu) => Assert.Equal(menu, MenuWords.Any([line]));

    [Theory]
    [InlineData("Preschool 4", "badham-preschool-iv")]
    [InlineData("Badham Preschool 1", "badham-preschool-i")]
    [InlineData("Rpd East Wing", "raccoon-city-police-station-east-wing")]
    [InlineData("Lerys", "treatment-theatre")]
    [InlineData("Ormond", "mount-ormond-resort")]
    [InlineData("Ormond II", "mount-ormond-resort-ii")]
    [InlineData("Ormond Lake Mine", "ormond-lake-mine")]
    [InlineData("Rancid Abbatoir", "rancid-abattoir")]
    [InlineData("Ironworks Of Misery", "ironworks-of-misery")]
    [InlineData("Ironworks of Misery II", "ironworks-of-misery-ii")]
    [InlineData("coal_tower_2", "coal-tower-ii")]
    [InlineData("THE GAME", "the-game")]
    [InlineData("Hawkins", "the-underground-complex")]
    [InlineData("Wreckers", "wreckers-yard")]
    [InlineData("Freddy Fazbears Pizza", "freddy-fazbears-pizza")]
    [InlineData("logo", null)]
    [InlineData("background", null)]
    public void Picture_names(string label, string? id) => Assert.Equal(id, MapMatcher.FromLabel(label)?.Id);
}
