using System.Collections.ObjectModel;

namespace Lantern.Core;

public static class Arrange
{
    /// <summary>
    /// Makes the list the wanted one with single steps, so that what a window has drawn for the rows that stay is kept:
    /// a letter typed into the search does not build every map anew.
    /// </summary>
    public static void Like<T>(this ObservableCollection<T> list, IReadOnlyList<T> wanted) where T : class
    {
        var stay = new HashSet<T>(wanted, ReferenceEqualityComparer.Instance);
        for (var i = list.Count - 1; i >= 0; i--) if (!stay.Contains(list[i])) list.RemoveAt(i);
        var place = new Dictionary<T, int>(ReferenceEqualityComparer.Instance);
        for (var i = 0; i < wanted.Count; i++) place[wanted[i]] = i;
        var away = list.Count;                                  // so that it ends whatever the order
        for (var i = 0; i < wanted.Count; i++)
        {
            if (i < list.Count && ReferenceEquals(list[i], wanted[i])) continue;
            var at = -1;
            for (var j = i + 1; j < list.Count && at < 0; j++) if (ReferenceEquals(list[j], wanted[i])) at = j;
            if (at < 0) { list.Insert(i, wanted[i]); continue; }
            // one that belongs far below stands in front: moving it is one step, moving all others past it is many
            var to = Math.Min(place[list[i]], list.Count - 1);
            if (to > at && away-- > 0) { list.Move(i, to); i--; }
            else list.Move(at, i);
        }
        while (list.Count > wanted.Count) list.RemoveAt(list.Count - 1);
    }
}
