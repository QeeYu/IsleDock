using System.Globalization;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using QingzhouDock.Services;
using Forms = System.Windows.Forms;

namespace QingzhouDock.Settings;

internal sealed partial class DockSettingsSurface
{
    private readonly TranslucentTaskbar taskbar;
    private TranslucentTaskbar.Snapshot? taskbarOriginal;
    private JsonObject? taskbarDraft;
    private string taskbarMode = "desktop_appearance";
    private string? taskbarMessage;

    private bool HasUnsavedTaskbarChanges => taskbarOriginal is not null && taskbarDraft is not null &&
        (!taskbarOriginal.IsValid || !JsonNode.DeepEquals(taskbarOriginal.Document, taskbarDraft));

    void ISettingsSurface.ShowTaskbar(string? scene)
    {
        if (!HasUnsavedTaskbarChanges)
            ResetTaskbarDraft();
        if (scene is not null && TranslucentTaskbar.Modes.Any(mode => mode.Key == scene))
            taskbarMode = scene;
        ((ISettingsSurface)this).Show();
        var item = Navigation.Items.OfType<ListBoxItem>().Single(row => row.Tag is SettingsPage.Taskbar);
        if (ReferenceEquals(Navigation.SelectedItem, item))
            RenderPage(resetScroll: true);
        else
            Navigation.SelectedItem = item;
    }

    private StackPanel BuildTaskbar()
    {
        var page = PageHeader("任务栏外观");
        var status = Text("", 13, muted: true);
        AutomationProperties.SetName(status, "任务栏设置状态");
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        Button? apply = null;
        Button? loadBackup = null;

        void UpdateStatus(string? message = null)
        {
            taskbarMessage = message;
            status.Text = taskbarMessage ?? (HasUnsavedTaskbarChanges ? "有未应用的任务栏设置。" : "");
            if (apply is not null)
                apply.IsEnabled = HasUnsavedTaskbarChanges;
            if (loadBackup is not null)
                loadBackup.IsEnabled = taskbar.HasBackup;
        }

        var engine = Column();
        var source = Text(taskbar.Available ? "当前使用 TranslucentTB 引擎。" :
            "请先在 Microsoft Store 安装并打开一次 TranslucentTB。", 13, muted: true);
        source.Margin = new Thickness(0, 12, 0, 6);
        engine.Children.Add(source);
        var engineActions = Actions();
        var start = ActionButton("启动引擎", () =>
        {
            try
            {
                if (TranslucentTaskbar.RunningEngine == TranslucentTaskbar.EngineState.Installed)
                    UpdateStatus("TranslucentTB 已在运行。");
                else
                {
                    TranslucentTaskbar.StartInstalled();
                    UpdateStatus("已请求启动 TranslucentTB。");
                }
            }
            catch (Exception exception) when (TranslucentTaskbar.IsSettingsError(exception))
            {
                UpdateStatus(exception.Message);
            }
        });
        start.IsEnabled = !context.TaskbarReadOnly;
        engineActions.Children.Add(start);
        engineActions.Children.Add(ActionButton("重新读取设置", () =>
        {
            if (HasUnsavedTaskbarChanges && !Confirm("重新读取会放弃正在编辑的任务栏设置。继续吗？"))
                return;
            ResetTaskbarDraft();
            RenderPage(resetScroll: false);
        }));
        engine.Children.Add(engineActions);
        var autoStart = Check("随泊屿 Dock 启动引擎", draft.Behavior.StartTaskbarEngineWithDock, value =>
            Stage(draft with { Behavior = draft.Behavior with { StartTaskbarEngineWithDock = value } }));
        autoStart.IsEnabled = !context.TaskbarReadOnly;
        AutomationProperties.SetHelpText(autoStart, "使用底部的保存设置按钮保存此选项。已运行的引擎会继续使用。");
        engine.Children.Add(autoStart);
        AddSection(page, "引擎", engine);

        if (taskbar.Available && taskbarOriginal is null)
        {
            try
            {
                taskbarOriginal = taskbar.Read();
                taskbarDraft = (JsonObject)taskbarOriginal.Document.DeepClone();
            }
            catch (Exception exception) when (TranslucentTaskbar.IsSettingsError(exception))
            {
                taskbarMessage = "无法读取任务栏设置。" + exception.Message;
            }
        }

        if (taskbarDraft is null)
        {
            UpdateStatus(taskbarMessage);
            page.Children.Add(status);
            if (!context.TaskbarReadOnly && taskbar.HasBackup)
            {
                page.Children.Add(ActionButton("载入上次备份", () =>
                {
                    try
                    {
                        var backup = taskbar.ReadBackup();
                        taskbarOriginal = taskbar.ReadForRecovery();
                        ReplaceTaskbarDraft(backup, "已载入上次备份。点击应用生效。");
                    }
                    catch (Exception exception) when (TranslucentTaskbar.IsSettingsError(exception)) { UpdateStatus(exception.Message); }
                }));
            }
            return page;
        }

        var modeView = new Border();
        var modePicker = Options("生效场景", TranslucentTaskbar.Modes.Select(mode => new Option<string>(mode.Key, mode.Label)),
            taskbarMode, value =>
            {
                taskbarMode = value;
                modeView.Child = BuildTaskbarMode(UpdateStatus);
            });
        modeView.IsEnabled = !context.TaskbarReadOnly;
        modeView.Child = BuildTaskbarMode(UpdateStatus);
        AddSection(page, "场景外观", ControlRow("生效场景", modePicker), modeView);

        var advanced = new Expander { Header = "高级设置", Margin = new Thickness(0, 0, 0, 16) };
        advanced.Content = BuildTaskbarAdvanced(UpdateStatus);
        advanced.IsEnabled = !context.TaskbarReadOnly;
        page.Children.Add(advanced);

        if (context.TaskbarReadOnly)
        {
            page.Children.Add(Text("当前是隔离配置。任务栏外观仅供查看。", 13, muted: true));
            return page;
        }

        var actions = Actions();
        apply = ActionButton("应用任务栏设置", () =>
        {
            try
            {
                const string ignoreCrash = "disable_explorer_crash_detection";
                if (taskbarDraft[ignoreCrash]?.GetValue<bool>() == true &&
                    taskbarOriginal!.Document[ignoreCrash]?.GetValue<bool>() != true &&
                    !Confirm("关闭崩溃检测后，资源管理器反复重启时，TranslucentTB 不会触发自动退出保护。确定继续吗？"))
                    return;
                taskbarOriginal = taskbar.Save(taskbarOriginal!, taskbarDraft);
                UpdateStatus(TranslucentTaskbar.RunningEngine switch
                {
                    TranslucentTaskbar.EngineState.Installed => "已保存。正在运行的微软商店版会自动读取。",
                    TranslucentTaskbar.EngineState.Other => "已保存至微软商店版。当前运行的是其他版本。",
                    _ => "已保存。下次启动微软商店版 TranslucentTB 时应用。"
                });
            }
            catch (Exception exception) when (TranslucentTaskbar.IsSettingsError(exception))
            {
                UpdateStatus(exception.Message);
            }
        });
        apply.Style = (Style)FindResource("SettingsAccentButton");
        actions.Children.Add(apply);
        actions.Children.Add(ActionButton("恢复 Windows 外观", () =>
            ReplaceTaskbarDraft(TranslucentTaskbar.WindowsAppearance(taskbarDraft), "已准备恢复 Windows 外观。点击应用生效。")));
        actions.Children.Add(ActionButton("恢复 TranslucentTB 默认设置", () =>
            ReplaceTaskbarDraft(TranslucentTaskbar.Defaults(), "已载入默认设置。点击应用生效。")));
        loadBackup = ActionButton("载入上次备份", () =>
        {
            try { ReplaceTaskbarDraft(taskbar.ReadBackup(), "已载入上次备份。点击应用生效。"); }
            catch (Exception exception) when (TranslucentTaskbar.IsSettingsError(exception)) { UpdateStatus(exception.Message); }
        });
        actions.Children.Add(loadBackup);
        page.Children.Add(actions);
        status.Margin = new Thickness(0, 8, 0, 14);
        page.Children.Add(status);
        UpdateStatus(taskbarMessage);
        return page;
    }

    private StackPanel BuildTaskbarMode(Action<string?> status)
    {
        var mode = TranslucentTaskbar.Modes.Single(item => item.Key == taskbarMode);
        var settings = taskbarDraft![mode.Key] as JsonObject;
        var defaults = mode.Defaults();
        T Value<T>(string key) => (settings?[key] ?? defaults[key])!.GetValue<T>();
        void Change(string key, JsonNode value)
        {
            if (settings is null)
            {
                settings = new JsonObject();
                taskbarDraft![mode.Key] = settings;
            }
            settings[key] = value;
            status(null);
        }

        var rows = Column();
        if (!mode.IsDesktop)
            rows.Children.Add(Check("此场景使用独立外观", Value<bool>("enabled"), value => Change("enabled", value)));

        var accent = Options("效果", TranslucentTaskbar.Accents.Select(item => new Option<string>(item.Key, item.Label)),
            Value<string>("accent"), value => Change("accent", value));
        rows.Children.Add(ControlRow("效果", accent));
        var color = Input("色调与透明度", Value<string>("color"));
        color.TextChanged += (_, _) => Change("color", color.Text.Trim());
        var colorRow = new Grid();
        colorRow.ColumnDefinitions.Add(new());
        colorRow.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        colorRow.Children.Add(color);
        var picker = ActionButton("选色", () => PickTaskbarColor(color));
        Grid.SetColumn(picker, 1);
        colorRow.Children.Add(picker);
        rows.Children.Add(ControlRow("色调与透明度", colorRow, hint: "#RRGGBBAA，最后两位为不透明度。"));
        rows.Children.Add(TaskbarOpacity(color));
        rows.Children.Add(Range("模糊半径", 0, 750, Value<double>("blur_radius"), "px", value => Change("blur_radius", value),
            "用于模糊效果。"));
        rows.Children.Add(Check("显示任务栏边线（Windows 11）", Value<bool>("show_line"), value => Change("show_line", value)));
        rows.Children.Add(Check("显示 Aero Peek 按钮（Windows 10）", Value<bool>("show_peek"), value => Change("show_peek", value)));
        if (mode.Rules)
        {
            var ruleButton = ActionButton("编辑此场景的窗口规则…", () =>
            {
                var current = settings?["rules"] as JsonObject ?? MatchTemplate(list: false);
                EditTaskbarJson(mode.Label + "的窗口规则", "可按窗口类、标题或进程名指定外观。用 inactive 设置非活动外观。",
                    current, value =>
                    {
                        var test = new JsonObject { [mode.Key] = new JsonObject { ["rules"] = value.DeepClone() } };
                        TranslucentTaskbar.Validate(test);
                        Change("rules", value);
                    });
            });
            rows.Children.Add(ruleButton);
        }
        return rows;
    }

    private StackPanel BuildTaskbarAdvanced(Action<string?> status)
    {
        var rows = Column();
        var document = taskbarDraft!;
        foreach (var (key, label) in TranslucentTaskbar.OptionalFlags)
        {
            bool? current = document[key]?.GetValue<bool>();
            Option<bool?>[] values = [new(null, "由引擎决定"), new(true, "开启"), new(false, "关闭")];
            rows.Children.Add(ControlRow(label, Options(label, values, current, value =>
            {
                if (value.HasValue) document[key] = value.Value;
                else document.Remove(key);
                status(null);
            })));
        }
        rows.Children.Add(Check("禁止引擎自动保存设置", document["disable_saving"]?.GetValue<bool>() ?? false,
            value => { document["disable_saving"] = value; status(null); }));
        var log = Options("日志级别", TranslucentTaskbar.Verbosities.Select(value => new Option<string>(value, value)),
            document["verbosity"]?.GetValue<string>() ?? "warn", value => { document["verbosity"] = value; status(null); });
        rows.Children.Add(ControlRow("日志级别", log));
        var language = Input("引擎语言", document["language"]?.GetValue<string>());
        language.TextChanged += (_, _) =>
        {
            string value = language.Text.Trim();
            if (value.Length == 0) document.Remove("language");
            else document["language"] = value;
            status(null);
        };
        rows.Children.Add(ControlRow("引擎语言", language, hint: "例如 zh-CN。留空跟随系统，重启引擎后生效。"));
        var options = Actions();
        options.Children.Add(ActionButton("编辑忽略窗口…", () =>
            EditTaskbarJson("忽略窗口", "按窗口类、标题或进程名填写忽略列表。",
                document["ignored_windows"] as JsonObject ?? MatchTemplate(list: true), value =>
                {
                    TranslucentTaskbar.Validate(new JsonObject { ["ignored_windows"] = value.DeepClone() });
                    document["ignored_windows"] = value;
                    status(null);
                })));
        options.Children.Add(ActionButton("编辑完整 JSON…", () =>
            EditTaskbarJson("完整任务栏配置", "使用 TranslucentTB 的配置格式。", document, value =>
            {
                TranslucentTaskbar.Validate(value);
                ReplaceTaskbarDraft(value, "已载入 JSON。点击应用生效。");
            })));
        rows.Children.Add(options);
        return rows;
    }

    private static JsonObject MatchTemplate(bool list)
    {
        var template = new JsonObject();
        foreach (string key in TranslucentTaskbar.MatchKeys)
            template[key] = list ? new JsonArray() : new JsonObject();
        return template;
    }

    private void EditTaskbarJson(string title, string instruction, JsonObject value, Action<JsonObject> accept)
    {
        var editor = new Window { Owner = this, Title = title, Width = 720, Height = 530, MinWidth = 460, MinHeight = 340,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false };
        var frame = new DockPanel { Margin = new Thickness(18) };
        var description = Text(instruction, 13, muted: true);
        description.Margin = new Thickness(0, 0, 0, 8);
        DockPanel.SetDock(description, System.Windows.Controls.Dock.Top);
        frame.Children.Add(description);
        var bottom = Column();
        var error = Text("", 12, muted: true);
        bottom.Children.Add(error);
        var actions = Actions();
        var input = Input(title, TranslucentTaskbar.Format(value));
        input.AcceptsReturn = true;
        input.AcceptsTab = true;
        input.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        input.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
        input.FontFamily = new("Cascadia Mono, Consolas");
        actions.Children.Add(ActionButton("确定", () =>
        {
            try
            {
                accept(TranslucentTaskbar.ParseEditor(input.Text));
                editor.DialogResult = true;
            }
            catch (Exception exception) when (TranslucentTaskbar.IsSettingsError(exception)) { error.Text = exception.Message; }
        }));
        var cancel = ActionButton("取消", () => editor.Close());
        cancel.IsCancel = true;
        actions.Children.Add(cancel);
        bottom.Children.Add(actions);
        DockPanel.SetDock(bottom, System.Windows.Controls.Dock.Bottom);
        frame.Children.Add(bottom);
        frame.Children.Add(input);
        editor.Content = frame;
        editor.ShowDialog();
    }

    private static void PickTaskbarColor(TextBox color)
    {
        var (rgb, alpha) = HexColor(color.Text);
        using var picker = new Forms.ColorDialog { FullOpen = true, Color = System.Drawing.Color.FromArgb(rgb | unchecked((int)0xff000000)) };
        if (picker.ShowDialog() == Forms.DialogResult.OK)
            color.Text = $"#{picker.Color.R:X2}{picker.Color.G:X2}{picker.Color.B:X2}{alpha:X2}";
    }

    private static Grid TaskbarOpacity(TextBox color)
    {
        const string label = "色调不透明度";
        var slider = new Slider { Minimum = 0, Maximum = 100, SmallChange = 1, LargeChange = 10, TickFrequency = 1,
            IsSnapToTickEnabled = true, IsMoveToPointEnabled = true, Value = Percent() };
        AutomationProperties.SetName(slider, label);
        var readout = Text($"{slider.Value:0}%", 13, muted: true);
        bool updatingFromText = false;
        color.TextChanged += (_, _) =>
        {
            if (!TranslucentTaskbar.IsColor(color.Text.Trim()))
                return;
            updatingFromText = true;
            slider.Value = Percent();
            updatingFromText = false;
        };
        slider.ValueChanged += (_, args) =>
        {
            readout.Text = $"{args.NewValue:0}%";
            if (updatingFromText)
                return;
            var (rgb, _) = HexColor(color.Text);
            int alpha = (int)Math.Round(args.NewValue * 255 / 100);
            color.Text = $"#{rgb:X6}{alpha:X2}";
        };
        return ControlRow(label, slider, readout);

        double Percent() => Math.Round(HexColor(color.Text).Alpha * 100d / 255);
    }

    private static (int Rgb, int Alpha) HexColor(string text)
    {
        text = text.Trim();
        string digits = TranslucentTaskbar.IsColor(text) ? text[1..] : "00000000";
        if (digits.Length is 3 or 4)
            digits = string.Concat(digits.Select(character => new string(character, 2)));
        int rgb = int.Parse(digits.AsSpan(0, 6), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        int alpha = digits.Length == 8 ? int.Parse(digits.AsSpan(6, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture) : 255;
        return (rgb, alpha);
    }

    private void ReplaceTaskbarDraft(JsonObject settings, string message)
    {
        taskbarDraft = settings;
        taskbarMessage = message;
        RenderPage(resetScroll: false);
    }

    private void ResetTaskbarDraft()
    {
        taskbarOriginal = null;
        taskbarDraft = null;
        taskbarMessage = null;
    }
}
