using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Microsoft.Win32;
using QingzhouDock.Configuration;
using QingzhouDock.Services;

namespace QingzhouDock.Settings;

internal sealed partial class DockSettingsSurface : Window, ISettingsSurface
{
    private readonly SettingsSurfaceContext context;
    private SettingsEdit edit;
    private DockConfiguration draft;
    private StartupStatus startup = new(null, "登录启动状态不可用。");
    private bool startupEdited;
    private bool needsInitialSave;
    private bool busy;
    private bool disposed;
    private Guid? selectedItem;
    private int pageRevision;
    private CancellationTokenSource? pageIcons;

    internal DockSettingsSurface(SettingsSurfaceContext context)
    {
        this.context = context;
        edit = context.Configuration.BeginEdit();
        draft = edit.Configuration;
        needsInitialSave = context.Configuration.InitialLoad.Status is ConfigurationLoadStatus.Empty or ConfigurationLoadStatus.Migrated or
            ConfigurationLoadStatus.RecoveredBackup or ConfigurationLoadStatus.RecoveredDefaults;
        InitializeComponent();
        foreach (var (label, icon) in new[] { ("项目与图标", "\uE8F1"), ("外观与位置", "\uE771"), ("点击与动画", "\uE713"), ("文件夹面板", "\uE8B7"), ("常规与备份", "\uE8B5") })
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(Glyph(icon, 15, new Thickness(0, 1, 11, 0)));
            row.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
            var item = new ListBoxItem { Content = row };
            AutomationProperties.SetName(item, label);
            Navigation.Items.Add(item);
        }
        Navigation.SelectionChanged += (_, _) =>
        {
            RenderPage(resetScroll: true);
            if (IsVisible && !draft.Behavior.ReduceMotion && SystemParameters.ClientAreaAnimation &&
                Page.Content is FrameworkElement content)
            {
                content.BeginAnimation(OpacityProperty, new DoubleAnimation(0.78, 1, TimeSpan.FromMilliseconds(125))
                {
                    FillBehavior = FillBehavior.Stop,
                    EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
                });
            }
        };
        Undo.Click += (_, _) => Reset("已撤销未保存的更改。");
        Save.Click += async (_, _) => { Save.Focus(); await PersistAsync(draft); };
        SystemParameters.StaticPropertyChanged += WindowsThemeChanged;
        SystemEvents.UserPreferenceChanged += WindowsPreferenceChanged;
        context.Configuration.EffectiveChanged += OnExternalConfigurationChanged;
        Reset(App.GetLoadNotice(context.Configuration.InitialLoad.Status));
        Navigation.SelectedIndex = 0;
    }

    void ISettingsSurface.Show()
    {
        if (disposed)
            return;
        if (!IsVisible)
            Reset(needsInitialSave ? App.GetLoadNotice(context.Configuration.InitialLoad.Status) : null);
        Show();
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;
        Activate();
    }

    void ISettingsSurface.ShowItem(Guid itemId)
    {
        selectedItem = itemId;
        Navigation.SelectedIndex = 0;
        ((ISettingsSurface)this).Show();
        RenderPage(resetScroll: false);
    }

    private void Reset(string? message)
    {
        context.Configuration.CancelPreview(edit);
        edit = context.Configuration.BeginEdit();
        draft = edit.Configuration;
        startup = context.Runtime?.ReadStartup() ?? startup;
        startupEdited = false;
        ApplyPalette();
        ShowStatus(message);
        RenderPage(resetScroll: false);
    }

    private void OnExternalConfigurationChanged(object? sender, EventArgs e)
    {
        if (context.Configuration.Committed == edit.Configuration || !IsVisible)
            return;

        Dispatcher.BeginInvoke(() =>
        {
            if (!disposed && IsVisible && !busy && !Dirty && context.Configuration.Committed != edit.Configuration)
                Reset(null);
        });
    }

    private bool Stage(DockConfiguration change)
    {
        if (context.Configuration.Preview(edit, change) != SettingsChangeStatus.Applied)
        {
            ShowStatus("无法预览这项更改。请检查输入，或撤销后重试。");
            return false;
        }
        draft = change;
        ApplyPalette();
        ShowStatus(null);
        return true;
    }

    private bool Dirty => startupEdited || draft.Layout != edit.Configuration.Layout ||
        draft.Behavior != edit.Configuration.Behavior || !draft.Items.SequenceEqual(edit.Configuration.Items);

    private void ShowStatus(string? message)
    {
        Status.Text = message ?? (Dirty ? "有未保存的更改" : "");
        Save.IsEnabled = !busy && (Dirty || needsInitialSave) && context.Configuration.InitialLoad.CanWrite;
        Undo.IsEnabled = !busy && Dirty;
    }

    private async Task PersistAsync(DockConfiguration candidate)
    {
        if (busy || !Dirty && !needsInitialSave)
            return;

        if (!startupEdited)
            candidate = candidate with { Behavior = candidate.Behavior with { StartWithWindows = edit.Configuration.Behavior.StartWithWindows } };
        WindowsSettingsRuntime.Change? change = null;
        if (context.Runtime is { } runtime && (change = runtime.Prepare(candidate, startupEdited, out string? issue)) is null)
        {
            ShowStatus(issue);
            return;
        }

        SetBusy(true, "正在保存…");
        SettingsChangeStatus result;
        using (change)
        {
            result = await context.Configuration.CommitAsync(edit, candidate);
            if (result == SettingsChangeStatus.Applied)
                change?.Accept();
        }

        SetBusy(false, null);
        if (result == SettingsChangeStatus.Applied)
        {
            needsInitialSave = false;
            Reset("设置已保存。");
        }
        else
            ShowStatus(ResultText(result));
    }

    private void SetBusy(bool value, string? text)
    {
        busy = value;
        Navigation.IsEnabled = Page.IsEnabled = !value;
        ShowStatus(text);
    }

    private static string ResultText(SettingsChangeStatus result) => result switch
    {
        SettingsChangeStatus.BackupUnavailable => "没有可恢复的有效备份。",
        SettingsChangeStatus.ReadOnly => "当前配置不可写。请检查版本或目录权限。",
        SettingsChangeStatus.Invalid => "配置中有无效字段，请检查输入。",
        SettingsChangeStatus.Stale => "已有较新的配置，请撤销后重新编辑。",
        SettingsChangeStatus.Busy => "另一项配置操作尚未完成。",
        _ => "保存失败。当前编辑仍保留，请检查配置目录后重试。"
    };

    private void RenderPage(bool resetScroll)
    {
        if (Navigation.SelectedIndex < 0)
            return;
        CancelPageIcons();
        pageRevision++;
        double offset = resetScroll ? 0 : PageScroller.VerticalOffset;
        Page.Content = Navigation.SelectedIndex switch
        {
            1 => BuildAppearance(),
            2 => BuildBehavior(),
            3 => BuildFolderSettings(),
            4 => BuildGeneral(),
            _ => BuildItems()
        };
        PageScroller.ScrollToVerticalOffset(offset);
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (disposed)
            return;
        e.Cancel = true;
        if (busy)
            return;
        Reset(null);
        Hide();
    }

    public void Dispose()
    {
        disposed = true;
        context.Configuration.CancelPreview(edit);
        context.Configuration.EffectiveChanged -= OnExternalConfigurationChanged;
        CancelPageIcons();
        SystemParameters.StaticPropertyChanged -= WindowsThemeChanged;
        SystemEvents.UserPreferenceChanged -= WindowsPreferenceChanged;
        Close();
    }

    private void CancelPageIcons()
    {
        pageIcons?.Cancel();
        pageIcons?.Dispose();
        pageIcons = null;
    }

    private void WindowsThemeChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SystemParameters.HighContrast) or nameof(SystemParameters.WindowGlassColor))
            SchedulePalette();
    }
    private void WindowsPreferenceChanged(object? sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category is UserPreferenceCategory.General or UserPreferenceCategory.Color or UserPreferenceCategory.VisualStyle or UserPreferenceCategory.Accessibility)
            SchedulePalette();
    }
    private void SchedulePalette() => Dispatcher.BeginInvoke(() => { if (!disposed) ApplyPalette(); });

    private void ApplyPalette()
    {
        var windowTheme = draft.Layout.Theme switch { DockTheme.Dark => ThemeMode.Dark, DockTheme.Light => ThemeMode.Light, _ => ThemeMode.System };
#pragma warning disable WPF0001 // .NET 10 WPF Fluent per-window theme.
        if (ThemeMode != windowTheme) ThemeMode = windowTheme;
#pragma warning restore WPF0001
        bool dark = draft.Layout.Theme == DockTheme.Dark || draft.Layout.Theme == DockTheme.System && SystemDark();
        bool contrast = SystemParameters.HighContrast;
        Resources["SettingsCanvas"] = contrast ? SystemColors.WindowBrush : ColorBrush(dark ? 0x202020 : 0xF3F3F3);
        Resources["SettingsSurface"] = contrast ? SystemColors.WindowBrush : ColorBrush(dark ? 0x2B2B2B : 0xFDFDFD);
        Resources["SettingsText"] = contrast ? SystemColors.WindowTextBrush : ColorBrush(dark ? 0xF5F5F5 : 0x202020);
        Resources["SettingsMuted"] = contrast ? SystemColors.WindowTextBrush : ColorBrush(dark ? 0xCBCBCB : 0x5B5B5B);
        Resources["SettingsBorder"] = contrast ? SystemColors.WindowTextBrush : ColorBrush(dark ? 0x414141 : 0xDFDFDF);
        Resources["SettingsSelected"] = contrast ? SystemColors.WindowBrush : ColorBrush(dark ? 0x36383B : 0xEEF2F6);
        Resources["SettingsHover"] = contrast ? SystemColors.WindowBrush : ColorBrush(dark ? 0x343434 : 0xF1F1F1);
        Resources["SettingsPreviewLeft"] = contrast ? SystemColors.WindowBrush : ColorBrush(dark ? 0x3A4656 : 0xD4E0E9);
        Resources["SettingsPreviewRight"] = contrast ? SystemColors.WindowBrush : ColorBrush(dark ? 0x28303C : 0xEEF1F4);
        Resources["SettingsFocus"] = contrast ? SystemColors.HighlightBrush : SystemColors.AccentColorBrush;
        Resources["SettingsAccentText"] = contrast ? SystemColors.HighlightTextBrush :
            SystemColors.AccentColor is { R: var r, G: var g, B: var b } && r * 0.299 + g * 0.587 + b * 0.114 > 154 ? Brushes.Black : Brushes.White;
    }

    private static bool SystemDark()
    {
        try { return Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is 0; }
        catch (Exception error) when (error is System.Security.SecurityException or UnauthorizedAccessException or IOException) { return false; }
    }

    private static SolidColorBrush ColorBrush(int rgb)
    {
        var brush = new SolidColorBrush(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
        brush.Freeze();
        return brush;
    }

    private static StackPanel Column() => new();
    private static WrapPanel Actions() => new() { Margin = new Thickness(0, 8, 0, 0) };

    private static TextBlock Text(string text, double fontSize = 14, bool muted = false, bool heading = false)
    {
        var label = new TextBlock { Text = text, FontSize = fontSize, TextWrapping = TextWrapping.Wrap };
        if (muted) label.SetResourceReference(TextBlock.ForegroundProperty, "SettingsMuted");
        if (heading) label.FontWeight = FontWeights.SemiBold;
        return label;
    }

    private static TextBlock Glyph(string glyph, double size, Thickness margin) => new()
    {
        Text = glyph, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = size,
        Margin = margin, VerticalAlignment = VerticalAlignment.Center
    };

    private static StackPanel PageHeader(string name, string summary)
    {
        var stack = Column();
        stack.Children.Add(Text(name, 30, heading: true));
        var detail = Text(summary, 14, muted: true);
        detail.Margin = new Thickness(0, 4, 0, 20);
        stack.Children.Add(detail);
        return stack;
    }

    private static Border Card(UIElement child, Thickness? margin = null)
    {
        var border = new Border { Child = child, CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1),
            Margin = margin ?? new Thickness(0, 0, 0, 12), Padding = new Thickness(16, 12, 16, 16) };
        border.SetResourceReference(Border.BackgroundProperty, "SettingsSurface");
        border.SetResourceReference(Border.BorderBrushProperty, "SettingsBorder");
        return border;
    }

    private static Button ActionButton(string label, Action clicked)
    {
        var button = new Button { Content = label };
        button.Click += (_, _) => { button.Focus(); clicked(); };
        return button;
    }

    private static TextBox Input(string label, string? value)
    {
        var box = new TextBox { Text = value ?? "", MinHeight = 32, Margin = new Thickness(0, 4, 0, 7), VerticalContentAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(box, label);
        return box;
    }

    private static ComboBox Options<T>(string label, IEnumerable<Option<T>> values, T value, Action<T> changed)
    {
        var items = values.ToList();
        var box = new ComboBox { ItemsSource = items, DisplayMemberPath = nameof(Option<T>.Text), MinHeight = 32,
            SelectedItem = items.FirstOrDefault(item => EqualityComparer<T>.Default.Equals(item.Value, value)), Margin = new Thickness(0, 4, 0, 7) };
        AutomationProperties.SetName(box, label);
        box.SelectionChanged += (_, _) => { if (box.SelectedItem is Option<T> choice) changed(choice.Value); };
        return box;
    }

    private static CheckBox Check(string title, bool value, Action<bool> changed)
    {
        var check = new CheckBox { Content = title, IsChecked = value, Margin = new Thickness(0, 7, 0, 5), MinHeight = 24 };
        check.Checked += (_, _) => changed(true);
        check.Unchecked += (_, _) => changed(false);
        return check;
    }

    private sealed record Option<T>(T Value, string Text);
}
