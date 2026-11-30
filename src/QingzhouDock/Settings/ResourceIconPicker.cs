using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using QingzhouDock.Configuration;
using QingzhouDock.Services;

namespace QingzhouDock.Settings;

internal static class ResourceIconPicker
{
    public static DockIcon? Pick(Window owner, string path, IShellIconService icons)
    {
        if (Path.GetExtension(path).ToLowerInvariant() is not (".exe" or ".dll" or ".icl" or ".cpl"))
            return new(path);

        const int pageSize = 40;
        var choices = new WrapPanel { Margin = new Thickness(12) };
        var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(12) };
        var back = new Button { Content = "上一页", MinWidth = 76, Margin = new Thickness(0, 0, 8, 0) };
        var next = new Button { Content = "下一页", MinWidth = 76 };
        var indicator = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
        footer.Children.Add(indicator);
        footer.Children.Add(back);
        footer.Children.Add(next);
        var layout = new DockPanel();
        DockPanel.SetDock(footer, System.Windows.Controls.Dock.Bottom);
        layout.Children.Add(footer);
        layout.Children.Add(new ScrollViewer { Content = choices, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        var picker = new Window { Title = "选择图标", Owner = owner, Width = 440, Height = 410, MinWidth = 360, MinHeight = 320,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false, Content = layout,
            FontFamily = owner.FontFamily };
        DockIcon? selection = null;
        using var lifetime = new CancellationTokenSource();
        CancellationTokenSource? pageLoad = null;
        int count = 0;
        int offset = 0;

        async Task RenderAsync()
        {
            pageLoad?.Cancel();
            pageLoad?.Dispose();
            pageLoad = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            CancellationToken token = pageLoad.Token;
            choices.Children.Clear();
            back.IsEnabled = offset > 0;
            next.IsEnabled = offset + pageSize < count;
            int end = Math.Min(count, offset + pageSize);
            indicator.Text = count == 0 ? "没有可用图标" : $"{offset + 1}–{end} / {count}";
            for (int index = offset; index < end; index++)
            {
                var icon = new DockIcon(path, index);
                var image = new Image { Width = 32, Height = 32, Stretch = Stretch.Uniform };
                var button = new Button { Width = 49, Height = 49, Margin = new Thickness(3), Content = image, IsEnabled = false };
                AutomationProperties.SetName(button, $"图标 {index + 1}");
                button.Click += (_, _) => { selection = icon; picker.DialogResult = true; };
                choices.Children.Add(button);
                var source = new ShellSourceIdentity(path, path);
                var result = await icons.GetIconAsync(new ShellIconRequest(source, 32, index, icon), token);
                if (token.IsCancellationRequested) return;
                if (result.Status == ShellIconStatus.Loaded && result.Image is { } bitmap)
                {
                    image.Source = bitmap;
                    button.IsEnabled = true;
                }
            }
        }

        picker.Loaded += async (_, _) =>
        {
            back.IsEnabled = next.IsEnabled = false;
            indicator.Text = "正在读取图标…";
            uint available = await Task.Run(() => ExtractIconExW(path, -1, 0, 0, 0));
            if (lifetime.IsCancellationRequested) return;
            count = available > int.MaxValue ? 0 : (int)available;
            await RenderAsync();
        };
        back.Click += async (_, _) => { offset -= pageSize; await RenderAsync(); };
        next.Click += async (_, _) => { offset += pageSize; await RenderAsync(); };
        picker.Closed += (_, _) => lifetime.Cancel();
        picker.ShowDialog();
        pageLoad?.Dispose();
        return selection;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint ExtractIconExW(string file, int index, nint large, nint small, uint count);
}
