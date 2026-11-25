using System.Collections.ObjectModel;

namespace WindowSill.App.ViewModels;

/// <summary>
/// Brings an ObservableCollection to a wanted list in place: only what changed is removed, inserted
/// or moved, so a list bound to it keeps its items, scroll position and focus instead of rebuilding
/// (and animating every item in again) each time the Mac sends a fresh catalog.
/// </summary>
public static class CollectionSync
{
    public static void SyncTo<T>(this ObservableCollection<T> target, IReadOnlyList<T> wanted) where T : class
    {
        var keep = new HashSet<T>(wanted, ReferenceEqualityComparer.Instance);
        for (int i = target.Count - 1; i >= 0; i--)
            if (!keep.Contains(target[i])) target.RemoveAt(i);
        for (int i = 0; i < wanted.Count; i++)
        {
            if (i < target.Count && ReferenceEquals(target[i], wanted[i])) continue;
            int at = -1;
            for (int j = i + 1; j < target.Count; j++)
                if (ReferenceEquals(target[j], wanted[i])) { at = j; break; }
            if (at >= 0) target.Move(at, i);
            else target.Insert(i, wanted[i]);
        }
    }
}
