using Lantern.Core;

namespace Lantern.Tests;

public class SceneTests
{
    private DateTime _now = new(2026, 12, 22, 20, 0, 0);
    private readonly Scene _scene = new();

    private bool See(bool name = false, bool button = false, bool main = false, double after = 0.8)
    {
        _now = _now.AddSeconds(after);
        return _scene.See(new Signs(name, button, main), _now);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Match_ends_in_the_lobby_and_in_the_main_menu(bool lobby)
    {
        See(name: true);
        Assert.False(_scene.ChatPossible(_now));
        for (var i = 0; i < 1000; i++) See();                                          // a long match
        Assert.Equal(Scene.Kind.Match, _scene.Now);
        Assert.False(See(button: lobby, main: !lobby));                                // once could be a misreading
        See();                                                                         // every other look goes elsewhere
        Assert.True(See(button: lobby, main: !lobby));
        Assert.Equal(Scene.Kind.Menu, _scene.Now);
        Assert.Equal(lobby, _scene.ChatPossible(_now));
        Assert.False(See(button: lobby, main: !lobby));                                // entered only once
        See(name: true);
        Assert.Equal(Scene.Kind.Match, _scene.Now);
    }

    [Fact]
    public void One_misreading_does_not_end_a_match()
    {
        See(name: true);
        for (var i = 0; i < 5; i++) { Assert.False(See(button: true)); Assert.False(See(after: 10)); }
        Assert.Equal(Scene.Kind.Match, _scene.Now);
    }

    [Fact]
    public void A_match_settles_until_something_is_written_again()
    {
        Assert.False(_scene.Settled(_now));
        See(name: true);
        See(after: 5);
        Assert.False(_scene.Settled(_now));                                            // the name may still be there, read better this time
        See(after: 12);
        Assert.True(_scene.Settled(_now));
        See(button: true);
        Assert.False(_scene.Settled(_now));                                            // the end, perhaps: every kind of look again
        See(after: 20);
        Assert.True(_scene.Settled(_now));
        _scene.Hint(_now);
        Assert.False(_scene.Settled(_now));
        See(button: true, after: 20); See(button: true);
        Assert.False(_scene.Settled(_now.AddMinutes(5)));                              // never in a menu: the next match may start any time
    }

    [Fact]
    public void From_the_main_menu_into_a_lobby_chat_is_possible_again()
    {
        See(main: true); See(main: true);
        Assert.False(_scene.ChatPossible(_now));
        See(button: true);
        Assert.True(_scene.ChatPossible(_now));
    }

    [Fact]
    public void Asking_for_the_map_counts_when_no_menu_is_in_sight()
    {
        See(button: true); See(button: true);
        _scene.Asked(_now);
        Assert.Equal(Scene.Kind.Menu, _scene.Now);                                     // the lobby is still there
        _scene.Asked(_now.AddSeconds(10));
        Assert.Equal(Scene.Kind.Unknown, _scene.Now);                                  // a match whose name was missed
    }

    [Fact]
    public void Main_menu_is_told_by_its_words()
    {
        Assert.True(MenuWords.Main(["RIFT PASS", "QUESTS", "STORE"]));
        Assert.True(MenuWords.Main(["(QUIT [ESC]"]));
        Assert.True(MenuWords.Main(["BONE CHILL", "EVENT INFO", "quests"]));
        Assert.False(MenuWords.Main(["STORE", "STORE"]));
        Assert.False(MenuWords.Main(["IRONWORKS OF MISERY", "THE MACMILLAN ESTATE", "BACK [ESC]", "Quick & Quiet"]));
    }
}
