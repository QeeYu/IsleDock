using System.Collections.Frozen;
using QingzhouDock.Configuration;
using QingzhouDock.Services;

namespace QingzhouDock.FolderPanel;

internal readonly record struct FolderEntryLabel(string Title, string? Extension = null);

internal static class FolderEntryLabels
{
    internal static IReadOnlyDictionary<string, FolderEntryLabel> Empty => FrozenDictionary<string, FolderEntryLabel>.Empty;

    internal static IReadOnlyDictionary<string, FolderEntryLabel> Create(IReadOnlyCollection<DirectoryEntry> entries)
    {
        var seen = new HashSet<string>(entries.Count, StringComparer.OrdinalIgnoreCase);
        var shared = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var labels = new Dictionary<string, FolderEntryLabel>(entries.Count, StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            var title = CompactName(entry);
            labels.Add(entry.Source.StableId, new(title));
            if (!seen.Add(title))
                shared.Add(title);
        }

        if (shared.Count == 0)
            return labels;
        foreach (var entry in entries)
        {
            var label = labels[entry.Source.StableId];
            if (label.Title.Length < entry.DisplayName.Length && shared.Contains(label.Title))
                labels[entry.Source.StableId] = label with { Extension = entry.DisplayName[(label.Title.Length + 1)..] };
        }
        return labels;
    }

    private static string CompactName(DirectoryEntry entry)
    {
        var name = entry.DisplayName;
        if (entry.Kind == DockItemKind.Folder || entry.Source.FileSystemPath is null || name.StartsWith('.'))
            return name;
        var dot = name.LastIndexOf('.');
        return dot > 0 && dot < name.Length - 1 ? name[..dot] : name;
    }
}
