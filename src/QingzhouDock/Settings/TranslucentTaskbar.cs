using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

namespace QingzhouDock.Settings;

internal sealed class TranslucentTaskbar(string configurationPath)
{
    private const string PackageFamily = "28017CharlesMilette.TranslucentTB_v826wp6bftszj";
    private const int MaximumBytes = 2 * 1024 * 1024;
    private static readonly JsonDocumentOptions readOptions = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
    private static readonly JsonSerializerOptions writeOptions = new() { WriteIndented = true };
    private static readonly object saveGate = new();

    internal static readonly Mode[] Modes =
    [
        new("desktop_appearance", "桌面", "clear", false, false, false),
        new("visible_window_appearance", "有可见窗口", "clear", false, false, true, Rules: true),
        new("maximized_window_appearance", "有最大化窗口", "acrylic", false, true, true, Rules: true),
        new("start_opened_appearance", "开始菜单打开", "normal", false, true, true),
        new("search_opened_appearance", "搜索打开", "normal", false, true, true),
        new("task_view_opened_appearance", "任务视图打开", "normal", true, true, false),
        new("battery_saver_appearance", "节能模式", "opaque", false, false, true)
    ];

    internal static readonly (string Key, string Label)[] Accents =
        [("normal", "Windows 默认"), ("opaque", "不透明"), ("clear", "透明"), ("blur", "模糊"), ("acrylic", "亚克力")];
    internal static readonly string[] Verbosities = ["trace", "debug", "info", "warn", "err", "critical", "off"];
    internal static readonly string[] MatchKeys = ["window_class", "window_title", "process_name"];
    internal static readonly (string Key, string Label)[] OptionalFlags =
    [
        ("hide_tray", "隐藏 TranslucentTB 托盘图标"),
        ("use_xaml_context_menu", "使用 XAML 托盘菜单"),
        ("copy_dlls", "复制引擎所需 DLL"),
        ("disable_explorer_crash_detection", "关闭资源管理器崩溃检测")
    ];

    internal static TranslucentTaskbar Installed { get; } = new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Packages", PackageFamily, "RoamingState", "settings.json"));

    internal bool Available => Directory.Exists(Path.GetDirectoryName(configurationPath));
    private string BackupPath => Path.ChangeExtension(configurationPath, ".isledock.bak");
    internal bool HasBackup => File.Exists(BackupPath);

    internal static EngineState RunningEngine
    {
        get
        {
            using var current = Process.GetCurrentProcess();
            var candidates = Process.GetProcessesByName("TranslucentTB");
            try
            {
                var result = EngineState.Stopped;
                foreach (var process in candidates)
                {
                    try
                    {
                        if (process.SessionId != current.SessionId)
                            continue;
                        using var handle = OpenProcess(0x1000, false, (uint)process.Id);
                        var name = new StringBuilder(256);
                        uint length = (uint)name.Capacity;
                        if (!handle.IsInvalid && GetPackageFamilyName(handle, ref length, name) == 0 &&
                            string.Equals(name.ToString(), PackageFamily, StringComparison.OrdinalIgnoreCase))
                            return EngineState.Installed;
                        result = EngineState.Other;
                    }
                    catch (Exception exception) when (exception is Win32Exception or InvalidOperationException) { }
                }
                return result;
            }
            finally { foreach (var process in candidates) process.Dispose(); }
        }
    }

    internal static void StartInstalled()
    {
        var running = RunningEngine;
        if (running == EngineState.Installed)
            return;
        if (running == EngineState.Other)
            throw new InvalidOperationException("当前有其他版本的 TranslucentTB 正在运行。");
        using var process = Process.Start(new ProcessStartInfo($@"shell:AppsFolder\{PackageFamily}!TranslucentTB")
        {
            UseShellExecute = true
        });
    }

    internal Snapshot Read()
    {
        byte[]? content = ReadFile(configurationPath);
        return new(content, content is null ? Defaults() : Parse(content));
    }

    internal JsonObject ReadBackup() => ReadFile(BackupPath) is { } content
        ? Parse(content) : throw new InvalidOperationException("找不到任务栏设置备份。");

    internal Snapshot ReadForRecovery()
    {
        byte[]? content = ReadFile(configurationPath);
        if (content is null)
            return new(null, Defaults());
        try { return new(content, Parse(content)); }
        catch (Exception exception) when (exception is JsonException or ArgumentException)
        {
            return new(content, new JsonObject(), IsValid: false);
        }
    }

    internal Snapshot Save(Snapshot original, JsonObject changes)
    {
        lock (saveGate)
            return SaveCore(original, changes);
    }

    private Snapshot SaveCore(Snapshot original, JsonObject changes)
    {
        Validate(changes);
        if (!Available)
            throw new DirectoryNotFoundException("找不到 TranslucentTB 的配置目录。");

        CheckUnchanged(original);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(changes, writeOptions);
        if (bytes.Length > MaximumBytes)
            throw new InvalidOperationException("任务栏配置文件过大。");

        string staged = configurationPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(staged, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }
            CheckUnchanged(original);
            if (original.Bytes is null)
                File.Move(staged, configurationPath);
            else
            {
                // This is the exact file displaced by the swap, even when the native engine writes after our last read.
                string previous = Path.ChangeExtension(staged, ".bak");
                File.Replace(staged, configurationPath, previous);
                if (ReadFile(previous) is not { } replaced || !replaced.AsSpan().SequenceEqual(original.Bytes))
                    throw new InvalidOperationException($"检测到同时保存。被替换的配置已保存在 {previous}。");
                if (original.IsValid)
                    File.Move(previous, BackupPath, overwrite: true);
                else
                    File.Delete(previous);
            }
        }
        finally
        {
            try { File.Delete(staged); }
            catch (Exception exception) when (IsSettingsError(exception)) { }
        }
        return new(bytes, (JsonObject)changes.DeepClone());
    }

    private void CheckUnchanged(Snapshot original)
    {
        var current = ReadFile(configurationPath);
        if (current is null ? original.Bytes is not null : original.Bytes is null || !current.AsSpan().SequenceEqual(original.Bytes))
            throw new InvalidOperationException("TranslucentTB 的设置已在别处更改，请重新读取后再保存。");
    }

    private static byte[]? ReadFile(string path)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (file.Length > MaximumBytes)
                throw new InvalidOperationException("任务栏配置文件过大。");
            using var content = new MemoryStream();
            file.CopyTo(content);
            return content.ToArray();
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException) { return null; }
    }

    private static JsonObject Parse(byte[] bytes)
    {
        using var content = new MemoryStream(bytes);
        using var text = new StreamReader(content, new UTF8Encoding(false, true), detectEncodingFromByteOrderMarks: true);
        var root = JsonNode.Parse(text.ReadToEnd(), documentOptions: readOptions) as JsonObject
            ?? throw new JsonException("任务栏配置须为 JSON 对象。");
        Validate(root);
        return root;
    }

    internal static JsonObject ParseEditor(string text)
    {
        var root = JsonNode.Parse(text, documentOptions: readOptions) as JsonObject
            ?? throw new JsonException("请填写 JSON 对象。");
        return root;
    }

    internal static string Format(JsonObject document) => document.ToJsonString(writeOptions);

    internal static JsonObject Defaults()
    {
        var settings = new JsonObject { ["$schema"] = "https://TranslucentTB.github.io/settings.schema.json" };
        foreach (var mode in Modes)
            settings[mode.Key] = mode.Defaults();
        settings["ignored_windows"] = new JsonObject();
        settings["disable_saving"] = false;
        settings["verbosity"] = "warn";
        return settings;
    }

    internal static JsonObject WindowsAppearance(JsonObject source)
    {
        var document = (JsonObject)source.DeepClone();
        foreach (var mode in Modes)
        {
            var appearance = document[mode.Key] as JsonObject ?? mode.Defaults();
            if (!document.ContainsKey(mode.Key))
                document[mode.Key] = appearance;
            appearance["accent"] = "normal";
            appearance["show_line"] = true;
            appearance["show_peek"] = true;
            if (!mode.IsDesktop)
                appearance["enabled"] = false;
        }
        return document;
    }

    internal static bool IsColor(string text) => Regex.IsMatch(text, @"\A#(?:[0-9A-Fa-f]{3,4}|[0-9A-Fa-f]{6}|[0-9A-Fa-f]{8})\z");

    internal static bool IsSettingsError(Exception exception) => exception is IOException or UnauthorizedAccessException or
        JsonException or InvalidOperationException or ArgumentException or SecurityException or System.ComponentModel.Win32Exception;

    internal static void Validate(JsonObject root)
    {
        foreach (var mode in Modes)
        {
            if (!root.TryGetPropertyValue(mode.Key, out var node))
                continue;
            var appearance = Object(node, mode.Label);
            ValidateAppearance(appearance, mode.Label);
            ValidateBoolean(appearance, "enabled", mode.Label);
            if (mode.Rules && appearance.TryGetPropertyValue("rules", out var rules))
                ValidateRules(Object(rules, $"{mode.Label}规则"));
        }
        if (root.TryGetPropertyValue("ignored_windows", out var ignored))
        {
            var filter = Object(ignored, "忽略窗口");
            foreach (string key in MatchKeys)
                if (filter.TryGetPropertyValue(key, out var node) &&
                    (node is not JsonArray values || values.Any(value => !TryString(value, out _))))
                    throw new JsonException($"忽略窗口的 {key} 须为字符串列表。");
        }
        foreach (var (key, label) in OptionalFlags)
            ValidateBoolean(root, key, label);
        ValidateBoolean(root, "disable_saving", "禁止引擎保存");
        if (root.TryGetPropertyValue("verbosity", out var verbosity) &&
            (!TryString(verbosity, out string level) || !Verbosities.Contains(level)))
            throw new JsonException("日志级别无效。");
        if (root.TryGetPropertyValue("language", out var language) && (!TryString(language, out string locale) ||
            locale.Length != 0 && !Regex.IsMatch(locale, @"\A[a-z]{2}(?:-[A-Z]{2})?\z")))
            throw new JsonException("引擎语言请使用例如 zh-CN、en-US 或留空。");
    }

    private static void ValidateRules(JsonObject rules)
    {
        foreach (string key in MatchKeys)
        {
            if (!rules.TryGetPropertyValue(key, out var node))
                continue;
            foreach (var (_, style) in Object(node, key))
            {
                var rule = Object(style, key);
                ValidateAppearance(rule, key);
                if (rule.TryGetPropertyValue("inactive", out var inactive))
                    ValidateAppearance(Object(inactive, $"{key} 非活动外观"), key);
            }
        }
    }

    private static void ValidateAppearance(JsonObject appearance, string label)
    {
        if (appearance.TryGetPropertyValue("accent", out var accent) &&
            (!TryString(accent, out string effect) || !Accents.Any(item => item.Key == effect)))
            throw new JsonException($"{label}的效果无效。");
        if (appearance.TryGetPropertyValue("color", out var color) && (!TryString(color, out string text) || !IsColor(text)))
            throw new JsonException($"{label}的颜色请使用 #RRGGBB 或 #RRGGBBAA。");
        if (appearance.TryGetPropertyValue("blur_radius", out var radius) &&
            (radius is not JsonValue number || !number.TryGetValue<double>(out double amount) || !double.IsFinite(amount) || amount is < 0 or > 750))
            throw new JsonException($"{label}的模糊半径须在 0–750 之间。");
        ValidateBoolean(appearance, "show_line", label);
        ValidateBoolean(appearance, "show_peek", label);
    }

    private static JsonObject Object(JsonNode? node, string label) => node as JsonObject
        ?? throw new JsonException($"{label}须为 JSON 对象。");

    private static void ValidateBoolean(JsonObject node, string key, string label)
    {
        if (node.TryGetPropertyValue(key, out var value) && (value is not JsonValue flag || !flag.TryGetValue<bool>(out _)))
            throw new JsonException($"{label}的 {key} 须为布尔值。");
    }

    private static bool TryString(JsonNode? node, out string text)
    {
        if (node is JsonValue value && value.TryGetValue<string>(out var result) && result is not null)
        {
            text = result;
            return true;
        }
        text = "";
        return false;
    }

    internal sealed record Snapshot(byte[]? Bytes, JsonObject Document, bool IsValid = true);

    internal enum EngineState { Stopped, Installed, Other }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern SafeProcessHandle OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint processId);

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int GetPackageFamilyName(SafeProcessHandle process, ref uint length, StringBuilder name);

    internal sealed record Mode(string Key, string Label, string Accent, bool Enabled, bool Line, bool Peek, bool Rules = false)
    {
        internal bool IsDesktop => Key == "desktop_appearance";

        internal JsonObject Defaults()
        {
            var result = new JsonObject { ["accent"] = Accent, ["color"] = "#00000000", ["show_line"] = Line,
                ["show_peek"] = Peek, ["blur_radius"] = 9d };
            if (!IsDesktop)
                result["enabled"] = Enabled;
            if (Rules)
                result["rules"] = new JsonObject();
            return result;
        }
    }
}
