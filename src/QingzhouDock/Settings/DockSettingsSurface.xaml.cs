using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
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
    private bool confirmationOpen;
    private bool disposed;
    private Guid? selectedItem;
    private int pageRevision;
    private readonly Func<string, bool> confirm;
    private readonly Dictionary<TextBox, Func<bool, bool>> pendingTextEdits = [];
    private CancellationTokenSource? pageIcons;
    private FrameworkElement? itemDetails;
    private Action? refreshPreview;

    private enum SettingsPage { Appearance, Display, Folders, Commands, Items, Taskbar, System }

    internal DockSettingsSurface(SettingsSurfaceContext context, Func<string, bool>? confirm = null, TranslucentTaskbar? taskbar = null)
    {
        this.context = context;
        this.taskbar = taskbar ?? TranslucentTaskbar.Installed;
        this.confirm = confirm ?? (message => MessageBox.Show(this, message, "泊屿 Dock 设置", MessageBoxButton.OKCancel,
            MessageBoxImage.Question, MessageBoxResult.Cancel) == MessageBoxResult.OK);
        edit = context.Configuration.BeginEdit();
        draft = edit.Configuration;
        needsInitialSave = context.Configuration.InitialLoad.Status is ConfigurationLoadStatus.Empty or ConfigurationLoadStatus.Migrated or
            ConfigurationLoadStatus.RecoveredBackup or ConfigurationLoadStatus.RecoveredDefaults;
        InitializeComponent();
        AddNavigationGroup("Dock",
            (SettingsPage.Appearance, "外观", "\uE771"),
            (SettingsPage.Display, "位置与显示", "\uE7F4"),
            (SettingsPage.Items, "固定项目", "\uE718"));
        AddNavigationGroup("操作",
            (SettingsPage.Folders, "文件夹面板", "\uE8B7"),
            (SettingsPage.Commands, "操作与快捷键", "\uE765"));
        AddNavigationGroup("系统", (SettingsPage.Taskbar, "任务栏外观", "\uE7F4"),
            (SettingsPage.System, "启动与备份", "\uE895"));
        Navigation.SelectedItem = Navigation.Items.OfType<ListBoxItem>().First(item => item.Tag is SettingsPage.Appearance);
        Navigation.SelectionChanged += (_, _) =>
        {
            RenderPage(resetScroll: true);
            if (IsVisible && !draft.Behavior.ReduceMotion && SystemParameters.ClientAreaAnimation &&
                Page.Content is FrameworkElement content)
            {
                var duration = TimeSpan.FromMilliseconds(draft.Behavior.ScaleAnimationDuration(120));
                content.BeginAnimation(OpacityProperty, new DoubleAnimation(0.85, 1, duration)
                {
                    FillBehavior = FillBehavior.Stop,
                    EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
                });
            }
        };
        Undo.Click += (_, _) => Reset("已撤销未保存的更改。");
        Save.Click += async (_, _) =>
        {
            if (!ApplyPendingTextEdits())
                return;
            Save.Focus();
            await PersistAsync(draft);
        };
        SystemParameters.StaticPropertyChanged += WindowsThemeChanged;
        SystemEvents.UserPreferenceChanged += WindowsPreferenceChanged;
        context.Configuration.EffectiveChanged += OnExternalConfigurationChanged;
        Reset(App.GetLoadNotice(context.Configuration.InitialLoad.Status));
    }

    private void AddNavigationGroup(string title, params (SettingsPage Page, string Label, string Icon)[] pages)
    {
        var heading = Text(title, 12, muted: true, heading: true);
        AutomationProperties.SetHeadingLevel(heading, AutomationHeadingLevel.Level2);
        Navigation.Items.Add(new ListBoxItem { Content = heading, Style = (Style)FindResource("SettingsNavigationGroup") });

        foreach (var (page, label, icon) in pages)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(Glyph(icon, 17, new Thickness(0, 1, 12, 0)));
            row.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
            var item = new ListBoxItem { Content = row, Tag = page };
            AutomationProperties.SetName(item, label);
            Navigation.Items.Add(item);
        }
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
        if (Navigation.SelectedItem is ListBoxItem { Tag: SettingsPage.Items })
            RenderPage(resetScroll: false);
        else
            Navigation.SelectedItem = Navigation.Items.OfType<ListBoxItem>().Single(item => item.Tag is SettingsPage.Items);
        ((ISettingsSurface)this).Show();
        var details = itemDetails;
        if (details is not null)
        {
            Dispatcher.InvokeAsync(() =>
            {
                if (details == itemDetails)
                    details.BringIntoView(new Rect(0, 0, details.ActualWidth, Math.Min(180, details.ActualHeight)));
            }, DispatcherPriority.Loaded);
        }
    }

    private void Reset(string? message)
    {
        pendingTextEdits.Clear();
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
            if (!disposed && IsVisible && !busy && !HasUnsavedChanges && context.Configuration.Committed != edit.Configuration)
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
        bool themeChanged = draft.Layout.Theme != change.Layout.Theme;
        draft = change;
        if (themeChanged)
            ApplyPalette();
        ShowStatus(null);
        return true;
    }

    private bool Dirty => startupEdited || draft.Layout != edit.Configuration.Layout ||
        draft.Behavior != edit.Configuration.Behavior || !draft.Items.SequenceEqual(edit.Configuration.Items);

    private bool HasUnsavedChanges => Dirty || pendingTextEdits.Count > 0;

    private void ShowStatus(string? message)
    {
        Status.Text = message ?? (HasUnsavedChanges ? "有未保存的更改" : "");
        Save.IsEnabled = !busy && (HasUnsavedChanges || needsInitialSave) && context.Configuration.InitialLoad.CanWrite;
        Undo.IsEnabled = !busy && HasUnsavedChanges;
    }

    private bool ApplyPendingTextEdits(bool discardInvalid = false)
    {
        string? issue = null;
        foreach (var apply in pendingTextEdits.Values.ToArray())
        {
            if (!apply(discardInvalid))
                issue ??= Status.Text;
        }
        if (issue is null)
            return true;
        ShowStatus(issue);
        return false;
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
        if (Navigation.SelectedItem is not ListBoxItem { Tag: SettingsPage page })
            return;
        ApplyPendingTextEdits(discardInvalid: true);
        CancelPageIcons();
        refreshPreview = null;
        itemDetails = null;
        pageRevision++;
        double offset = resetScroll ? 0 : PageScroller.VerticalOffset;
        Page.Content = page switch
        {
            SettingsPage.Appearance => BuildAppearance(),
            SettingsPage.Display => BuildDisplay(),
            SettingsPage.Folders => BuildFolderSettings(),
            SettingsPage.Commands => BuildCommands(),
            SettingsPage.Taskbar => BuildTaskbar(),
            SettingsPage.System => BuildSystem(),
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
        if (busy || confirmationOpen)
            return;

        ApplyPendingTextEdits();
        if ((HasUnsavedChanges || HasUnsavedTaskbarChanges) && !Confirm("关闭设置会放弃未保存的更改。仍要关闭吗？"))
            return;
        Reset(null);
        Hide();
        ResetTaskbarDraft();
    }

    public bool TryCloseForExit()
    {
        if (IsVisible && !busy && !confirmationOpen)
            Close();
        return !IsVisible;
    }

    private bool Confirm(string message)
    {
        confirmationOpen = true;
        try { return confirm(message); }
        finally { confirmationOpen = false; }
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
        Resources["SettingsCanvas"] = contrast ? SystemColors.WindowBrush : ColorBrush(dark ? 0x1C2023 : 0xF4F7F9);
        Resources["SettingsSidebar"] = contrast ? SystemColors.WindowBrush : ColorBrush(dark ? 0x22282D : 0xEAF0F4);
        Resources["SettingsSurface"] = contrast ? SystemColors.WindowBrush : ColorBrush(dark ? 0x272D32 : 0xFFFFFF);
        Resources["SettingsText"] = contrast ? SystemColors.WindowTextBrush : ColorBrush(dark ? 0xF4F7F9 : 0x17232D);
        Resources["SettingsMuted"] = contrast ? SystemColors.WindowTextBrush : ColorBrush(dark ? 0xBDC9D2 : 0x4F6373);
        Resources["SettingsBorder"] = contrast ? SystemColors.WindowTextBrush : ColorBrush(dark ? 0x3C4850 : 0xD9E3EA);
        Resources["SettingsSelected"] = contrast ? SystemColors.HighlightBrush : ColorBrush(dark ? 0x343F49 : 0xDCE8EF);
        Resources["SettingsItemSelected"] = contrast ? SystemColors.WindowBrush : Resources["SettingsSelected"];
        Resources["SettingsSelectedText"] = contrast ? SystemColors.HighlightTextBrush : Resources["SettingsText"];
        Resources["SettingsHover"] = contrast ? SystemColors.WindowBrush : ColorBrush(dark ? 0x303A42 : 0xE4ECF2);
        Resources["SettingsPreviewLeft"] = contrast ? SystemColors.WindowBrush : ColorBrush(dark ? 0x303C4D : 0xE6EDF6);
        Resources["SettingsPreviewRight"] = contrast ? SystemColors.WindowBrush : ColorBrush(dark ? 0x3A485E : 0xD4E5F3);
        var accent = dark ? SystemColors.AccentColorLight2Brush : SystemColors.AccentColorDark1Brush;
        Resources["SettingsFocus"] = contrast ? SystemColors.HighlightBrush : accent;
        Resources["SettingsAccentText"] = contrast ? SystemColors.HighlightTextBrush :
            UseDarkForeground(accent.Color) ? Brushes.Black : Brushes.White;
        refreshPreview?.Invoke();
    }

    private static bool UseDarkForeground(Color accent)
    {
        static double Linearize(byte channel)
        {
            double component = channel / 255d;
            return component <= 0.04045 ? component / 12.92 : Math.Pow((component + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Linearize(accent.R) + 0.7152 * Linearize(accent.G) + 0.0722 * Linearize(accent.B) > 0.179;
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

    private static StackPanel PageHeader(string name)
    {
        var stack = Column();
        var title = Text(name, 31, heading: true);
        AutomationProperties.SetHeadingLevel(title, AutomationHeadingLevel.Level1);
        title.Margin = new Thickness(0, 0, 0, 20);
        stack.Children.Add(title);
        return stack;
    }

    private static void AddSection(StackPanel page, string title, params UIElement[] rows)
    {
        var heading = Text(title, 15, heading: true);
        AutomationProperties.SetHeadingLevel(heading, AutomationHeadingLevel.Level2);
        heading.Margin = new Thickness(0, 0, 0, 8);
        page.Children.Add(heading);
        var stack = Column();
        for (int index = 0; index < rows.Length; index++)
        {
            if (index > 0)
                stack.Children.Add(Divider(new Thickness(0)));
            stack.Children.Add(rows[index]);
        }
        page.Children.Add(Card(stack, padding: new Thickness(16, 1, 16, 1)));
    }

    private static Border Card(UIElement child, Thickness? margin = null, Thickness? padding = null)
    {
        var border = new Border { Child = child, CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1),
            Margin = margin ?? new Thickness(0, 0, 0, 20), Padding = padding ?? new Thickness(16, 14, 16, 16) };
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

    private void TrackTextEdit(TextBox box, Func<bool> apply)
    {
        string stagedText = box.Text;
        bool applying = false;
        int revision = pageRevision;
        bool Apply(bool discardInvalid)
        {
            if (!pendingTextEdits.Remove(box))
                return true;

            applying = true;
            try
            {
                ShowStatus(null);
                if (!apply())
                {
                    if (discardInvalid)
                        box.Text = stagedText;
                    else
                    {
                        pendingTextEdits[box] = Apply;
                        ShowStatus(Status.Text);
                    }
                    return false;
                }

                stagedText = box.Text;
                return true;
            }
            finally
            {
                applying = false;
            }
        }

        box.TextChanged += (_, _) =>
        {
            if (applying || revision != pageRevision)
                return;
            if (box.Text == stagedText)
                pendingTextEdits.Remove(box);
            else
                pendingTextEdits[box] = Apply;
            ShowStatus(null);
        };
        box.LostKeyboardFocus += (_, args) =>
        {
            if (args.NewFocus != Save && !confirmationOpen)
                Apply(discardInvalid: false);
        };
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
        var check = new CheckBox { Content = title, IsChecked = value, MinHeight = 48 };
        check.Checked += (_, _) => changed(true);
        check.Unchecked += (_, _) => changed(false);
        return check;
    }

    private sealed record Option<T>(T Value, string Text);
}
