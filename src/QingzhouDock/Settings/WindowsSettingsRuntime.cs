using System.Runtime.InteropServices;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using System.Windows.Interop;
using Microsoft.Win32;
using QingzhouDock.Configuration;

[assembly: InternalsVisibleTo("SettingsChecks")]

namespace QingzhouDock.Settings;

public sealed class WindowsSettingsRuntime : IDisposable
{
    private readonly ConfigurationSession configuration;
    private readonly StartupRegistration startup;
    private readonly Action<Guid?> activate;
    private readonly Action<string> notify;
    private readonly IHotkeyRegistration hotkeys;
    private readonly HwndSource? host;
    private readonly Dictionary<DockHotkey, int> registrations = [];
    private readonly Dictionary<int, HotkeyBinding> active = [];
    private DockConfiguration? applied;
    private Change? pending;
    private bool disposed;

    internal WindowsSettingsRuntime(ConfigurationSession configuration, bool isolated,
        Action<Guid?> activate, Action<string> notify, StartupRegistration? startup = null, IHotkeyRegistration? hotkeys = null)
    {
        this.configuration = configuration;
        this.activate = activate;
        this.notify = notify;
        this.startup = startup ?? new StartupRegistration(isolated);
        this.hotkeys = hotkeys ?? new NativeHotkeyRegistration();
        try
        {
            host = new HwndSource(new HwndSourceParameters("QingzhouDock Hotkeys") { ParentWindow = -3, WindowStyle = 0 });
            host.AddHook(WindowMessage);
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException)
        { System.Diagnostics.Debug.WriteLine(error); }
        configuration.EffectiveChanged += ConfigurationChanged;
        ApplyCommitted();
    }

    internal IReadOnlyList<string> HotkeyIssues { get; private set; } = [];
    internal int ActiveHotkeyCount => active.Count;
    internal StartupStatus ReadStartup() => startup.Read();

    internal Change? Prepare(DockConfiguration candidate, bool startupChanged, out string? issue)
    {
        issue = null;
        if (pending is not null)
        {
            issue = "另一项设置操作尚未完成。";
            return null;
        }
        var previous = Bindings(configuration.Committed).ToLookup(binding => binding.ItemId);
        var requested = Bindings(candidate).ToArray();
        var counts = requested.ToLookup(binding => binding.Keys);
        foreach (HotkeyBinding binding in requested)
        {
            bool unchanged = previous[binding.ItemId].Any(old => old.Keys == binding.Keys);
            bool duplicate = counts[binding.Keys].Count() > 1;
            if (duplicate && !counts[binding.Keys].All(item => previous[item.ItemId].Any(old => old.Keys == item.Keys)))
            {
                issue = $"{Describe(binding)}与「{counts[binding.Keys].First(item => item.ItemId != binding.ItemId).Label}」重复，请换键或清除。";
                break;
            }

            bool registered = TryRegister(binding.Keys, out _, out int error);
            if (!registered && !unchanged)
            {
                issue = Explain(binding, error);
                break;
            }
        }

        StartupValue? priorStartup = null;
        if (issue is null && startupChanged && !startup.TrySet(candidate.Behavior.StartWithWindows, out priorStartup, out issue))
            issue ??= "无法更新 Windows 登录启动项。";
        if (issue is not null)
        {
            ReleaseInactive();
            return null;
        }
        return pending = new Change(this, priorStartup);
    }

    private void ConfigurationChanged(object? sender, EventArgs e)
    {
        if (!ReferenceEquals(configuration.Committed, applied))
            ApplyCommitted();
    }

    private void ApplyCommitted()
    {
        var bindings = Bindings(configuration.Committed).ToArray();
        var issues = new List<string>();
        active.Clear();
        foreach (HotkeyBinding binding in bindings)
        {
            if (TryRegister(binding.Keys, out int id, out int error))
            {
                if (!active.TryAdd(id, binding))
                    issues.Add($"{Describe(binding)}与「{active[id].Label}」重复，请换键或清除。");
            }
            else
                issues.Add(Explain(binding, error));
        }
        ReleaseInactive();
        applied = configuration.Committed;
        bool changed = !HotkeyIssues.SequenceEqual(issues);
        HotkeyIssues = issues;
        if (changed && issues.Count > 0)
            notify(issues[0]);
    }

    private bool TryRegister(DockHotkey keys, out int id, out int error)
    {
        error = 0;
        if (registrations.TryGetValue(keys, out id))
            return true;
        if (host is null)
        {
            error = 50;
            return false;
        }
        if (keys.VirtualKey == 0x7B)
        {
            error = 87;
            return false;
        }
        var occupied = registrations.Values.ToHashSet();
        for (id = 1; occupied.Contains(id) && id < 0xBFFF; id++) { }
        error = occupied.Contains(id) ? 8 : hotkeys.Register(host.Handle, id, keys);
        if (error != 0) return false;
        registrations.Add(keys, id);
        return true;
    }

    private void ReleaseInactive()
    {
        foreach (var entry in registrations.Where(pair => !active.ContainsKey(pair.Value)).ToArray())
        {
            if (host is not null) hotkeys.Unregister(host.Handle, entry.Value);
            registrations.Remove(entry.Key);
        }
    }

    private nint WindowMessage(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        const int hotkey = 0x0312;
        if (message == hotkey && active.TryGetValue((int)wParam, out HotkeyBinding? binding))
        {
            // An ID can be reused after saving. Ignore messages queued for the previous key.
            long data = lParam.ToInt64();
            if ((data >> 16 & 0xFFFF) == binding.Keys.VirtualKey && (data & 0xF) == (int)binding.Keys.Modifiers)
            {
                handled = true;
                activate(binding.ItemId);
            }
        }
        return 0;
    }

    private static IEnumerable<HotkeyBinding> Bindings(DockConfiguration value)
    {
        if (value.Behavior.ShowDockHotkey is { } show)
            yield return new HotkeyBinding(null, "唤出 Dock", show);
        foreach (DockItem item in value.Items)
            if (item.Hotkey is { } keys)
                yield return new HotkeyBinding(item.Id, item.DisplayName, keys);
    }

    private static string Describe(HotkeyBinding binding) => $"「{binding.Label}」的 {HotkeyText.Format(binding.Keys)} ";

    private static string Explain(HotkeyBinding binding, int error) => Describe(binding) + (error switch
    {
        1409 => "已被其他程序或 Windows 使用，请换键或清除。",
        87 => "是 Windows 保留快捷键，请换键或清除。",
        _ => $"无法注册（Windows 错误 {error}），请换键或清除。"
    });

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        configuration.EffectiveChanged -= ConfigurationChanged;
        pending?.Dispose();
        active.Clear();
        ReleaseInactive();
        host?.Dispose();
    }

    internal sealed class Change(WindowsSettingsRuntime owner, StartupValue? priorStartup) : IDisposable
    {
        private bool accepted;
        private bool finished;
        internal void Accept() => accepted = true;

        public void Dispose()
        {
            if (finished) return;
            finished = true;
            if (!accepted && priorStartup is not null && !owner.startup.Restore(priorStartup))
                owner.notify("设置保存失败，Windows 登录启动项也未能还原。请在行为页检查实际注册状态。");
            owner.pending = null;
            owner.ReleaseInactive();
        }
    }

    private sealed record HotkeyBinding(Guid? ItemId, string Label, DockHotkey Keys);

}

internal interface IHotkeyRegistration
{
    int Register(nint hwnd, int id, DockHotkey keys);
    void Unregister(nint hwnd, int id);
}

internal sealed class NativeHotkeyRegistration : IHotkeyRegistration
{
    public int Register(nint hwnd, int id, DockHotkey keys)
    {
        const uint noRepeat = 0x4000;
        return RegisterHotKey(hwnd, id, (uint)keys.Modifiers | noRepeat, (uint)keys.VirtualKey) ? 0 :
            Math.Max(1, Marshal.GetLastWin32Error());
    }

    public void Unregister(nint hwnd, int id) => UnregisterHotKey(hwnd, id);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(nint hwnd, int id, uint modifiers, uint key);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(nint hwnd, int id);
}

internal static class HotkeyText
{
    internal static string Format(DockHotkey? keys)
    {
        if (keys is null)
            return "";
        var segments = new List<string>();
        if (keys.Modifiers.HasFlag(DockKeyModifiers.Control)) segments.Add("Ctrl");
        if (keys.Modifiers.HasFlag(DockKeyModifiers.Alt)) segments.Add("Alt");
        if (keys.Modifiers.HasFlag(DockKeyModifiers.Shift)) segments.Add("Shift");
        if (keys.Modifiers.HasFlag(DockKeyModifiers.Windows)) segments.Add("Win");
        Key key = KeyInterop.KeyFromVirtualKey(keys.VirtualKey);
        segments.Add(keys.VirtualKey is >= 0x30 and <= 0x39 ? ((char)keys.VirtualKey).ToString() : key.ToString());
        return string.Join('+', segments);
    }

    internal static bool TryParse(string text, out DockHotkey? keys)
    {
        keys = null;
        if (string.IsNullOrWhiteSpace(text))
            return true;
        string[] parts = text.Split('+', StringSplitOptions.TrimEntries);
        DockKeyModifiers modifiers = DockKeyModifiers.None;
        foreach (string part in parts.SkipLast(1))
        {
            var flag = part.ToUpperInvariant() switch
            {
                "CTRL" or "CONTROL" => DockKeyModifiers.Control,
                "ALT" => DockKeyModifiers.Alt,
                "SHIFT" => DockKeyModifiers.Shift,
                "WIN" or "WINDOWS" => DockKeyModifiers.Windows,
                _ => DockKeyModifiers.None
            };
            if (flag == DockKeyModifiers.None || modifiers.HasFlag(flag))
                return false;
            modifiers |= flag;
        }
        string last = parts[^1];
        int vk = last.Length == 1 && char.IsAsciiLetterOrDigit(last[0]) ? char.ToUpperInvariant(last[0]) :
            Enum.TryParse(last, ignoreCase: true, out Key key) ? KeyInterop.VirtualKeyFromKey(key) : 0;
        if (vk is <= 0 or > 0xFE or 0x7B || vk is >= 0x10 and <= 0x12 or 0x5B or 0x5C or >= 0xA0 and <= 0xA5)
            return false;
        if (modifiers == DockKeyModifiers.None && vk is not (>= 0x70 and <= 0x87))
            return false;
        keys = new DockHotkey(modifiers, vk);
        return true;
    }
}

internal sealed record StartupStatus(bool? Enabled, string Message, bool NeedsRepair = false);
internal sealed record StartupValue(object? Raw, RegistryValueKind Kind);

internal class StartupRegistration(bool isolated)
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "QingzhouDock";
    private readonly string? command = GetCommand();

    internal virtual StartupStatus Read()
    {
        if (isolated)
            return new(null, "隔离配置不会修改当前用户的登录启动项。");
        try
        {
            StartupValue value = ReadValue();
            return value.Raw switch
            {
                null => new(false, "尚未注册 Windows 登录启动项。"),
                string raw when string.Equals(raw, command, StringComparison.OrdinalIgnoreCase) =>
                    new(true, "当前程序已注册到 Windows 登录启动项。"),
                _ => new(true, "现有启动项指向另一个程序位置，可更新位置或关闭启动项。", NeedsRepair: true)
            };
        }
        catch (Exception error) when (RegistryError(error))
        {
            return new(null, "无法读取 Windows 登录启动项，请检查当前账户权限。");
        }
    }

    internal virtual bool TrySet(bool enabled, out StartupValue? previous, out string? issue)
    {
        previous = null;
        issue = null;
        if (isolated || enabled && (string.IsNullOrEmpty(command) || command.Length > 260))
        {
            issue = isolated ? "隔离配置不修改登录启动项。" : "程序路径无法注册为 Windows 登录启动命令。";
            return false;
        }

        try
        {
            previous = ReadValue();
            if (enabled)
            {
                using var key = Registry.CurrentUser.CreateSubKey(RunKey, writable: true);
                key.SetValue(ValueName, command!, RegistryValueKind.String);
            }
            else
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
                key?.DeleteValue(ValueName, throwOnMissingValue: false);
            }

            object? expected = enabled ? command : null;
            if (Equals(ReadValue().Raw, expected))
                return true;
            issue = "Windows 登录启动项写入后未能核对，请重试。";
        }
        catch (Exception error) when (RegistryError(error))
        {
            issue = "无法更新 Windows 登录启动项，请检查当前账户权限。";
        }

        if (previous is not null && !Restore(previous))
            issue += " 启动项未能还原，请检查实际状态。";
        return false;
    }

    internal virtual bool Restore(StartupValue value)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey, writable: true);
            if (value.Raw is null)
                key.DeleteValue(ValueName, throwOnMissingValue: false);
            else
                key.SetValue(ValueName, value.Raw, value.Kind);
            return true;
        }
        catch (Exception error) when (RegistryError(error)) { return false; }
    }

    private static StartupValue ReadValue()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        object? value = key?.GetValue(ValueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        return new(value, value is null ? RegistryValueKind.None : key!.GetValueKind(ValueName));
    }

    private static bool RegistryError(Exception error) => error is UnauthorizedAccessException or IOException or System.Security.SecurityException;

    private static string? GetCommand()
    {
        if (Environment.ProcessPath is not { } executable)
            return null;
        return Path.GetFileName(executable).Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase) ?
            $"\"{executable}\" \"{Path.GetFullPath(Environment.GetCommandLineArgs()[0])}\"" : $"\"{executable}\"";
    }
}
