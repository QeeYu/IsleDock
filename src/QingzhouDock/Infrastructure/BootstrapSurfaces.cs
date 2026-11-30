using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using QingzhouDock.Configuration;
using QingzhouDock.Services;

namespace QingzhouDock.Infrastructure;

internal sealed class BootstrapDockSurface : IDockSurface
{
    private readonly Window window;

    public BootstrapDockSurface(Action showSettings)
    {
        var content = new StackPanel { Margin = new Thickness(20) };
        var settingsButton = new Button
        {
            Content = App.String("TraySettings"),
            HorizontalAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(14, 4, 14, 4),
            Margin = new Thickness(0, 12, 0, 0)
        };
        settingsButton.Click += (_, _) => showSettings();
        content.Children.Add(new TextBlock { Text = App.String("DockEmpty") });
        content.Children.Add(settingsButton);
        window = new Window
        {
            Title = App.String("AppName"),
            Width = 260,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            ResizeMode = ResizeMode.NoResize,
            Content = content
        };
        window.Closing += HideOnClose;
    }

    public void Show()
    {
        window.Show();
        if (window.WindowState == WindowState.Minimized)
            window.WindowState = WindowState.Normal;
        window.Activate();
    }

    public bool TryGetAnchor(Guid itemId, out DockAnchor? anchor)
    {
        anchor = null;
        return false;
    }

    public void Dispose()
    {
        window.Closing -= HideOnClose;
        window.Close();
    }

    private void HideOnClose(object? sender, CancelEventArgs e)
    {
        e.Cancel = true;
        window.Hide();
    }
}

internal sealed class BootstrapSettingsSurface : ISettingsSurface
{
    private readonly ConfigurationSession configuration;
    private Window? window;

    public BootstrapSettingsSurface(ConfigurationSession configuration) => this.configuration = configuration;

    public void Show()
    {
        window ??= CreateWindow();
        window.Show();
        window.Activate();
    }

    private Window CreateWindow()
    {
        var content = new StackPanel { Margin = new Thickness(20) };
        var description = new TextBlock { Text = App.String("SettingsBaseline"), TextWrapping = TextWrapping.Wrap };
        var status = new TextBlock
        {
            Text = App.GetLoadNotice(configuration.InitialLoad.Status) ?? string.Empty,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 8, 0, 0)
        };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 0) };
        var save = new Button
        {
            Content = App.String("SettingsSave"),
            IsEnabled = configuration.InitialLoad.CanWrite,
            Padding = new Thickness(14, 4, 14, 4),
            Margin = new Thickness(0, 0, 8, 0)
        };
        save.Click += async (_, _) =>
        {
            save.IsEnabled = false;
            var edit = configuration.BeginEdit();
            var result = await configuration.CommitAsync(edit, edit.Configuration);
            status.Text = App.String(result == SettingsChangeStatus.Applied ? "SettingsSaved" : "SettingsSaveFailed");
            save.IsEnabled = true;
        };
        var close = new Button { Content = App.String("SettingsClose"), Padding = new Thickness(14, 4, 14, 4) };
        close.Click += (_, _) => window?.Close();
        buttons.Children.Add(save);
        buttons.Children.Add(close);
        content.Children.Add(description);
        content.Children.Add(status);
        content.Children.Add(buttons);
        var settingsWindow = new Window
        {
            Title = App.String("SettingsTitle"),
            Width = 360,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            ResizeMode = ResizeMode.NoResize,
            Content = content
        };
        settingsWindow.Closed += (_, _) => window = null;
        return settingsWindow;
    }

    public void Dispose() => window?.Close();
}
