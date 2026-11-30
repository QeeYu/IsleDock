using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using QingzhouDock;
using QingzhouDock.Configuration;
using QingzhouDock.Services;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            if (args is ["--worker", var folder, var label, var iterations])
                return MeasureWorker(folder, label, int.Parse(iterations, CultureInfo.InvariantCulture));

            int rounds = args is ["--rounds", var count] ? int.Parse(count, CultureInfo.InvariantCulture) : 20;
            return MeasureAllAsync(rounds).GetAwaiter().GetResult();
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine(exception);
            return 1;
        }
    }

    private static async Task<int> MeasureAllAsync(int rounds)
    {
        var parent = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()));
        var fixture = Path.Combine(parent, "QingzhouDock-Measure-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(fixture);
        try
        {
            var tool = Directory.CreateDirectory(Path.Combine(fixture, "Tool")).FullName;
            MakeToolFixture(tool);
            var launcher = Path.Combine(AppContext.BaseDirectory, "ReleaseChecks.exe");
            var results = new List<Measurement>();
            Console.WriteLine("kind,round,first_screen_ms,names_complete_ms");
            for (var index = 0; index < rounds; index++)
            {
                var result = (await RunWorkerAsync(launcher, tool, "cold", 1)).Single() with { Round = index + 1 };
                Print(result);
                results.Add(result);
            }
            foreach (var result in await RunWorkerAsync(launcher, tool, "hot", rounds))
            {
                Print(result);
                results.Add(result);
            }

            foreach (var group in results.GroupBy(result => result.Kind))
            {
                var ui = group.Select(result => result.FirstScreen).Order().ToArray();
                var complete = group.Select(result => result.NamesComplete).Order().ToArray();
                Console.WriteLine(FormattableString.Invariant(
                    $"summary,{group.Key},n={ui.Length},screen_p95={P95(ui):F2},screen_max={ui[^1]:F2},names_p95={P95(complete):F2},names_max={complete[^1]:F2}"));
            }
            return 0;
        }
        finally
        {
            if (string.Equals(Path.GetDirectoryName(Path.GetFullPath(fixture)), parent, StringComparison.OrdinalIgnoreCase))
                Directory.Delete(fixture, recursive: true);
        }
    }

    private static int MeasureWorker(string folder, string label, int rounds)
    {
        var application = new Application
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown,
            Resources = new ResourceDictionary
            {
                Source = new Uri("/QingzhouDock;component/Resources/Strings.zh-CN.xaml", UriKind.Relative)
            }
        };
#pragma warning disable WPF0001 // Match the production Fluent startup theme.
        application.ThemeMode = ThemeMode.System;
#pragma warning restore WPF0001
        application.Startup += async (_, _) =>
        {
            int status = 0;
            try
            {
                await MeasurePanelAsync(application, folder, label, rounds);
            }
            catch (Exception exception)
            {
                Console.Error.WriteLine(exception);
                status = 1;
            }
            finally
            {
                application.Shutdown(status);
            }
        };
        return application.Run();
    }

    private static async Task MeasurePanelAsync(Application application, string folder, string label, int rounds)
    {
        using var modules = new AppModules();
        var item = new DockItem(Guid.NewGuid(), "Tool", DockItemKind.Folder,
            new(DockSourceKind.FileSystem, folder), new(DockLaunchKind.ShellItem, folder), FolderOpenMode: FolderOpenMode.Grid);
        var config = new DockConfiguration { Items = [item], Behavior = new(SuppressInFullscreen: false) };
        var session = new ConfigurationSession(new ConfigurationStore(Path.GetDirectoryName(folder)!),
            new(config, ConfigurationLoadStatus.Loaded));
        var directory = new TimedDirectories(modules.Directories);
        using var panel = modules.CreateFolderPanel!(new(session, directory, modules.Launcher, modules.Icons, modules.Menus, _ => { }));
        using var dock = modules.CreateDock!(new(session, panel, modules.Launcher, modules.Icons, () => { }, _ => { }));
        dock.Show();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        var dockWindow = application.Windows.Cast<Window>().Single(window => window.Title == "轻舟 Dock" && window.IsVisible);
        var button = Visuals(dockWindow).OfType<Button>().Single(tile => AutomationProperties.GetName(tile) == "Tool");

        int warmups = label == "hot" ? 2 : 0;
        for (int index = 1 - warmups; index <= rounds; index++)
        {
            var started = Stopwatch.GetTimestamp();
            directory.Reset();
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, button));
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(7));
            Window? folderWindow = null;
            while (!Ready())
            {
                await Task.Delay(3, timeout.Token);
            }
            var firstScreen = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            var enumeration = await directory.Complete.WaitAsync(timeout.Token);
            if (index >= 1)
                Print(new(label, index, firstScreen, Stopwatch.GetElapsedTime(started, enumeration).TotalMilliseconds));
            panel.Close(panel.State.Generation);
            await Task.Delay(20);

            bool Ready()
            {
                folderWindow ??= application.Windows.Cast<Window>()
                    .FirstOrDefault(window => window.Title == "轻舟 Dock 文件夹");
                return folderWindow is { IsVisible: true, IsArrangeValid: true } &&
                    Visuals(folderWindow).OfType<Button>().Count(tile => tile.IsVisible && tile.IsEnabled &&
                        tile.ActualWidth > 0 && tile.ActualHeight > 0 &&
                        AutomationProperties.GetName(tile).StartsWith("样本 ", StringComparison.Ordinal)) >= 27;
            }
        }
    }

    private static async Task<List<Measurement>> RunWorkerAsync(string launcher, string fixture, string label, int rounds)
    {
        var start = new ProcessStartInfo(launcher)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        start.ArgumentList.Add("--worker");
        start.ArgumentList.Add(fixture);
        start.ArgumentList.Add(label);
        start.ArgumentList.Add(rounds.ToString(CultureInfo.InvariantCulture));
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        try
        {
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(25));
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill();
                await process.WaitForExitAsync();
            }
        }
        if (process.ExitCode != 0)
            throw new InvalidOperationException(await errors);

        return (await output).Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Split(','))
            .Select(parts => new Measurement(parts[0], int.Parse(parts[1], CultureInfo.InvariantCulture),
                double.Parse(parts[2], CultureInfo.InvariantCulture), double.Parse(parts[3], CultureInfo.InvariantCulture)))
            .ToList();
    }

    private static IEnumerable<DependencyObject> Visuals(DependencyObject node)
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(node); index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(node, index);
            yield return child;
            foreach (var descendant in Visuals(child))
                yield return descendant;
        }
    }

    private static void MakeToolFixture(string tool)
    {
        var shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", throwOnError: true)!)!;
        object? link = null;
        var first = Path.Combine(tool, "样本 00.lnk");
        try
        {
            link = ((dynamic)shell).CreateShortcut(first);
            ((dynamic)link).TargetPath = Path.Combine(Environment.SystemDirectory, "notepad.exe");
            ((dynamic)link).Save();
        }
        finally
        {
            if (link is not null)
                Marshal.ReleaseComObject(link);
            Marshal.ReleaseComObject(shell);
        }
        for (var index = 1; index < 25; index++)
            File.Copy(first, Path.Combine(tool, $"样本 {index:D2}.lnk"));
        File.Copy(Path.Combine(AppContext.BaseDirectory, "ReleaseChecks.exe"), Path.Combine(tool, "样本 25.exe"));
        File.WriteAllText(Path.Combine(tool, "样本 26.url"), "[InternetShortcut]\r\nURL=http://127.0.0.1/\r\n");
    }

    private static void Print(Measurement run) => Console.WriteLine(FormattableString.Invariant(
        $"{run.Kind},{run.Round},{run.FirstScreen:F2},{run.NamesComplete:F2}"));

    private static double P95(double[] sorted) => sorted[(int)Math.Ceiling(sorted.Length * 0.95) - 1];
    private sealed record Measurement(string Kind, int Round, double FirstScreen, double NamesComplete);

    private sealed class TimedDirectories(IDirectoryService core) : IDirectoryService
    {
        private TaskCompletionSource<long> complete = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<long> Complete => complete.Task;
        public void Reset() => complete = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async IAsyncEnumerable<DirectoryBatch> ReadAsync(DirectoryRequest request,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            var current = complete;
            await foreach (var batch in core.ReadAsync(request, cancellationToken).ConfigureAwait(false))
            {
                if (batch.Status == DirectoryBatchStatus.Completed)
                    current.TrySetResult(Stopwatch.GetTimestamp());
                yield return batch;
            }
        }
    }
}
