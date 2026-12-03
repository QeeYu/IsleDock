using System.Collections.Immutable;
using System.Globalization;
using QingzhouDock.Configuration;
using QingzhouDock.Services;

namespace QingzhouDock.FolderPanel;

internal static class FolderOrdering
{
    internal static string EntryKey(DirectoryEntry entry) => string.Concat(Path.GetFileName(entry.Source.FileSystemPath) ?? entry.Source.StableId, "\n",
        entry.LayoutCreationStamp.ToString(CultureInfo.InvariantCulture));

    internal static DirectoryEntry[] Sort(DirectoryEntry[] entries, FolderArrangement? arrangement)
    {
        var mode = arrangement?.Mode ?? FolderSortMode.FoldersFirst;
        var names = CultureInfo.CurrentCulture.CompareInfo;
        Array.Sort(entries, (left, right) =>
        {
            if (mode != FolderSortMode.Name)
            {
                int folder = (right.Kind == DockItemKind.Folder).CompareTo(left.Kind == DockItemKind.Folder);
                if (folder != 0)
                    return folder;
            }
            int name = names.Compare(left.DisplayName, right.DisplayName, CompareOptions.IgnoreCase | CompareOptions.NumericOrdering);
            return name != 0 ? name : StringComparer.Ordinal.Compare(left.Source.StableId, right.Source.StableId);
        });

        if (mode != FolderSortMode.Manual || arrangement!.Entries.IsEmpty)
            return entries;
        var ranks = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int index = 0; index < arrangement.Entries.Length; index++)
            ranks.TryAdd(arrangement.Entries[index], index);
        return entries.OrderBy(entry => ranks.GetValueOrDefault(EntryKey(entry), int.MaxValue)).ToArray();
    }

    internal static ImmutableArray<string> Move(IReadOnlyList<DirectoryEntry> entries, string source, string? before)
    {
        if (source == before || !entries.Any(item => item.Source.StableId == source) ||
            before is not null && !entries.Any(item => item.Source.StableId == before))
            return default;
        var order = entries.ToList();
        int oldIndex = order.FindIndex(item => item.Source.StableId == source);
        var moved = order[oldIndex];
        order.RemoveAt(oldIndex);
        int index = before is null ? order.Count : order.FindIndex(item => item.Source.StableId == before);
        if (index == oldIndex)
            return default;
        order.Insert(index, moved);
        return order.Select(EntryKey).ToImmutableArray();
    }
}
