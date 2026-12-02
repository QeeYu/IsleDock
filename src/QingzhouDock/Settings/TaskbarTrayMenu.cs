using System.Text.Json.Nodes;
using QingzhouDock.Dock;

namespace QingzhouDock.Settings;

internal static class TaskbarTrayMenu
{
    internal static IReadOnlyList<DockMenuItem?> Build(TranslucentTaskbar.Snapshot snapshot,
        Action<TranslucentTaskbar.Snapshot, JsonObject> apply, Action<string?> openSettings)
    {
        var items = new List<DockMenuItem?>();
        foreach (var mode in TranslucentTaskbar.Modes)
        {
            var appearance = snapshot.Document[mode.Key] as JsonObject;
            var defaults = mode.Defaults();
            bool enabled = appearance?["enabled"]?.GetValue<bool>() ?? mode.Enabled;
            bool line = appearance?["show_line"]?.GetValue<bool>() ?? mode.Line;
            string accent = appearance?["accent"]?.GetValue<string>() ?? mode.Accent;
            var choices = new List<DockMenuItem>();

            void Set(string key, JsonNode newValue)
            {
                if (JsonNode.DeepEquals(appearance?[key] ?? defaults[key], newValue))
                    return;
                var edited = (JsonObject)snapshot.Document.DeepClone();
                var scene = (JsonObject)(edited[mode.Key] ?? (edited[mode.Key] = defaults.DeepClone()))!;
                scene[key] = newValue;
                apply(snapshot, edited);
            }

            if (!mode.IsDesktop)
                choices.Add(new("启用此场景", () => Set("enabled", !enabled), Checked: enabled));
            choices.Add(new("显示任务栏边线", () => Set("show_line", !line), Checked: line));
            choices.Add(new("色调与模糊设置…", () => openSettings(mode.Key), Icon: "\uE790"));
            foreach (var effect in TranslucentTaskbar.Accents)
                choices.Add(new(effect.Label, () => Set("accent", effect.Key), Checked: accent == effect.Key));

            items.Add(new(mode.Label, Children: choices, Checked: !mode.IsDesktop && enabled));
        }

        items.Add(null);
        items.Add(new("完整任务栏设置…", () => openSettings(null), Icon: "\uE713"));
        return items;
    }
}
