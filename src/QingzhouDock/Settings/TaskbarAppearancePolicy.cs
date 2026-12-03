using System.Globalization;
using System.Text.Json.Nodes;

namespace QingzhouDock.Settings;

internal sealed class TaskbarAppearancePolicy
{
    private readonly JsonObject document;
    private readonly Scene desktop, visible, maximized, start, search, taskView, energy;

    internal TaskbarAppearancePolicy(JsonObject document)
    {
        this.document = (JsonObject)document.DeepClone();
        desktop = Read("desktop_appearance");
        visible = Read("visible_window_appearance");
        maximized = Read("maximized_window_appearance");
        start = Read("start_opened_appearance");
        search = Read("search_opened_appearance");
        taskView = Read("task_view_opened_appearance");
        energy = Read("battery_saver_appearance");
    }

    internal bool WatchWindows => visible.Enabled || maximized.Enabled;
    internal bool WatchLauncher => start.Enabled || search.Enabled;
    internal bool WatchTaskView => taskView.Enabled;
    internal bool WatchEnergy => energy.Enabled;
    internal bool WatchWindowTitles => HasWindowMatch("window_title");
    internal bool WatchWindowProcesses => HasWindowMatch("process_name");

    private bool HasWindowMatch(string key) => document["ignored_windows"]?[key] is JsonArray { Count: > 0 } ||
        visible.Enabled && visible.Rules?[key] is JsonObject { Count: > 0 } ||
        maximized.Enabled && maximized.Rules?[key] is JsonObject { Count: > 0 };

    internal bool Ignore(WindowIdentity window) => Matches(document["ignored_windows"] as JsonObject, window, rules: false) is not null;

    internal Appearance Resolve(bool saving, bool viewingTasks, bool starts, bool searching,
        WindowIdentity? topMaximized, bool hasVisible, WindowIdentity? foreground)
    {
        if (saving && energy.Enabled)
            return energy.Style;
        if (viewingTasks && taskView.Enabled)
            return taskView.Style;
        if (starts && start.Enabled)
            return start.Style;
        if (!starts && searching && search.Enabled)
            return search.Style;
        if (topMaximized is { } max && maximized.Enabled)
            return Rule(maximized, max);
        if (hasVisible && visible.Enabled)
            return topMaximized is null && foreground is { } active ? Rule(visible, active) : visible.Style;
        return desktop.Style;
    }

    private Scene Read(string key)
    {
        var defaults = TranslucentTaskbar.Modes.Single(mode => mode.Key == key).Defaults();
        var value = document[key] as JsonObject;
        return new((value?["enabled"] ?? defaults["enabled"])?.GetValue<bool>() ?? true,
            ReadStyle(value, ReadStyle(defaults, new("normal", 0, 9, true, true))), value?["rules"] as JsonObject);
    }

    private static Appearance Rule(Scene scenario, WindowIdentity window)
    {
        if (Matches(scenario.Rules, window, rules: true) is not JsonObject appearance)
            return scenario.Style;
        var active = ReadStyle(appearance, scenario.Style);
        return window.IsForeground ? active : ReadStyle(appearance["inactive"] as JsonObject, active);
    }

    private static Appearance ReadStyle(JsonObject? value, Appearance baseline) => new(
        value?["accent"]?.GetValue<string>() ?? baseline.Effect,
        value?["color"] is JsonNode color ? ToAbgr(color.GetValue<string>()) : baseline.Abgr,
        value?["blur_radius"]?.GetValue<double>() ?? baseline.Blur,
        value?["show_line"]?.GetValue<bool>() ?? baseline.ShowLine,
        value?["show_peek"]?.GetValue<bool>() ?? baseline.ShowPeek);

    private static JsonNode? Matches(JsonObject? filters, WindowIdentity window, bool rules)
    {
        if (filters is null)
            return null;
        foreach (var (key, subject) in new[] { ("window_class", window.Class), ("process_name", window.Process), ("window_title", window.Title) })
        {
            if (string.IsNullOrEmpty(subject))
                continue;
            bool MatchesKey(string pattern) => key switch
            {
                "process_name" => subject.Equals(pattern, StringComparison.OrdinalIgnoreCase),
                "window_title" => subject.Contains(pattern, StringComparison.Ordinal),
                _ => subject.Equals(pattern, StringComparison.Ordinal)
            };
            if (rules && filters[key] is JsonObject map)
            {
                foreach (var (pattern, appearance) in map)
                    if (MatchesKey(pattern))
                        return appearance;
            }
            else if (!rules && filters[key] is JsonArray list)
            {
                foreach (var pattern in list)
                    if (pattern is not null && MatchesKey(pattern.GetValue<string>()))
                        return pattern;
            }
        }
        return null;
    }

    private static uint ToAbgr(string hex)
    {
        string value = hex[1..];
        if (value.Length is 3 or 4)
            value = string.Concat(value.Select(ch => new string(ch, 2)));
        if (value.Length == 6)
            value += "FF";
        uint rgba = uint.Parse(value, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        return (rgba & 0xFF) << 24 | (rgba & 0xFF00) << 8 | (rgba & 0xFF0000) >> 8 | rgba >> 24;
    }

    private record Scene(bool Enabled, Appearance Style, JsonObject? Rules);
    internal readonly record struct Appearance(string Effect, uint Abgr, double Blur, bool ShowLine, bool ShowPeek);
    internal readonly record struct WindowIdentity(string Class, string Process, string Title, bool IsForeground);
}
