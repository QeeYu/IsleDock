using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Text.Json;
using System.Windows.Interop;
using Application = System.Windows.Application;
using Window = System.Windows.Window;
using QingzhouDock;
using QingzhouDock.Configuration;
using QingzhouDock.Dock;
using QingzhouDock.Services;
using QingzhouDock.Shell;

if (args is ["--record-launch", var output, var payload, var lag, .. var additional])
{
    await Task.Delay(int.Parse(lag));
    await File.WriteAllTextAsync(output, JsonSerializer.Serialize(new ProbeRecord(Environment.CurrentDirectory, payload, additional)));
    return;
}
if (args is [var windowMode, var windowOutput, var title] && windowMode is "--dock-window" or "--dock-notify-window")
{
    var ui = new Thread(() =>
    {
        var app = new Application();
        var window = new Window { Title = title, Width = 380, Height = 160 };
        using var trayIcon = windowMode == "--dock-notify-window" ? new System.Windows.Forms.NotifyIcon
        {
            Icon = System.Drawing.SystemIcons.Application,
            Text = "QingzhouDock tray activation fixture",
            Visible = true
        } : null;
        if (trayIcon is not null)
            trayIcon.MouseClick += (_, _) =>
            {
                File.WriteAllText(windowOutput + ".activated", Environment.ProcessId.ToString());
                window.Show();
                _ = window.Activate();
            };
        window.Loaded += (_, _) =>
        {
            File.WriteAllText($"{windowOutput}.{Environment.ProcessId}.hwnd", new WindowInteropHelper(window).Handle.ToString());
            if (trayIcon is not null)
                _ = window.Dispatcher.BeginInvoke(window.Hide);
        };
        _ = app.Run(window);
    });
    ui.SetApartmentState(ApartmentState.STA);
    ui.Start();
    ui.Join();
    return;
}
if (args is ["--dock-launcher", var child, var childOutput, var childTitle])
{
    var start = new ProcessStartInfo(child) { UseShellExecute = false };
    foreach (var argument in new[] { "--dock-window", childOutput, childTitle })
        start.ArgumentList.Add(argument);
    using var process = Process.Start(start);
    return;
}

var temp = Path.GetFullPath(Path.GetTempPath());
var root = Path.GetFullPath(Path.Combine(temp, "QingzhouDock-Shell-" + Guid.NewGuid().ToString("N")));
var keepFixtures = args.Contains("--keep");
Directory.CreateDirectory(root);
try
{
    using var services = new AppModules();
    if (args.Contains("--directory-cache"))
    {
        await CheckDirectoryCacheAsync((WindowsDirectoryService)services.Directories, services.Icons, root);
        return;
    }
    if (args.Contains("--application-windows"))
    {
        await CheckApplicationWindowsAsync(services.Launcher, root);
        return;
    }
    var fixture = MakeFixture(root);
    if (args.Contains("--launch-actions"))
    {
        await CheckLaunchAsync(services.Launcher, fixture);
        return;
    }
    await CheckDirectoriesAsync(services.Directories, fixture, args.Contains("--require-junction"));
    await CheckIconsAsync(services.Icons, fixture);
    await CheckFileActionsAsync(fixture, services.Launcher, args.Contains("--recycle"), args.Contains("--cut"));
    if (args.Contains("--native-drop"))
        await CheckNativeDropAsync(fixture);
    var noMenu = await services.Menus.OpenAsync(new(0, ShellIdentity.FromPath(fixture.Shortcut), new(10, 10), 10));
    Check(noMenu is { Generation: 10, Status: ShellMenuStatus.Unavailable }, "Default right-click requires the modern host");
    await services.Menus.CloseAsync(9);
    if (!args.Contains("--data-only"))
        await CheckLaunchAsync(services.Launcher, fixture);

    if (args.Contains("--open-fixtures"))
        await CheckInteractiveLaunchAsync(services.Launcher, fixture);
}
finally
{
    if (!keepFixtures && string.Equals(Path.GetDirectoryName(root), Path.TrimEndingDirectorySeparator(temp),
        StringComparison.OrdinalIgnoreCase))
    {
        Directory.Delete(root, recursive: true);
    }
    if (keepFixtures)
        Console.WriteLine("FIXTURES: " + root);
}

static Fixture MakeFixture(string root)
{
    var list = Directory.CreateDirectory(Path.Combine(root, "工具 列表")).FullName;
    var workingDirectory = Directory.CreateDirectory(Path.Combine(root, "启动 工作目录")).FullName;
    var binaryDirectory = Directory.CreateDirectory(Path.Combine(root, "目标 程序")).FullName;
    var empty = Directory.CreateDirectory(Path.Combine(root, "空目录")).FullName;
    var pressure = Directory.CreateDirectory(Path.Combine(root, "一万项")).FullName;
    var executable = CopyFixtureExecutable(binaryDirectory);

    var shortcutOutput = Path.Combine(root, "shortcut-result.json");
    var shortcut = Path.Combine(list, "临时 快捷方式 " + Guid.NewGuid().ToString("N") + ".lnk");
    CreateLink(shortcut, executable, workingDirectory, $"""--record-launch "{shortcutOutput}" "原始 参数" 900""");
    var broken = Path.Combine(list, "失效 目标.lnk");
    CreateLink(broken, Path.Combine(root, "已移走.exe"), workingDirectory, "");
    var text = Path.Combine(list, "关联 文档.txt");
    File.WriteAllText(text, "Synthetic document");
    var webShortcut = Path.Combine(list, "本地 网页.url");
    WriteInternetShortcut(webShortcut, "http://127.0.0.1/");
    Directory.CreateDirectory(Path.Combine(list, "下一级"));
    for (var index = 0; index < 22; index++)
        File.WriteAllText(Path.Combine(list, $"文件 {index:00}.txt"), "");
    var hidden = Path.Combine(list, "隐藏.txt");
    File.WriteAllText(hidden, "");
    File.SetAttributes(hidden, FileAttributes.Hidden);
    for (var index = 0; index < 10_000; index++)
        using (File.Create(Path.Combine(pressure, $"{index:D5}.txt"))) { }

    return new(root, list, empty, pressure, executable, shortcut, broken, webShortcut, text, workingDirectory, shortcutOutput);
}

static string CopyFixtureExecutable(string directory, string executableName = "ShellChecks.exe")
{
    Directory.CreateDirectory(directory);
    foreach (var name in new[] { "ShellChecks.exe", "ShellChecks.dll", "ShellChecks.deps.json",
        "ShellChecks.runtimeconfig.json", "QingzhouDock.dll" })
        File.Copy(Path.Combine(AppContext.BaseDirectory, name), Path.Combine(directory,
            name == "ShellChecks.exe" ? executableName : name));
    return Path.Combine(directory, executableName);
}

static async Task CheckApplicationWindowsAsync(IShellLaunchService launcher, string root)
{
    var ordinary = CopyFixtureExecutable(Path.Combine(root, "普通应用"));
    var other = CopyFixtureExecutable(Path.Combine(root, "同名应用"));
    var starter = CopyFixtureExecutable(Path.Combine(root, "启动器"));
    var child = CopyFixtureExecutable(Path.Combine(root, "启动器", "app-1.0"));
    var link = Path.Combine(root, "启动器固定项.lnk");
    var childOutput = Path.Combine(root, "child");
    CreateLink(link, starter, root, $"--dock-launcher \"{child}\" \"{childOutput}\" \"Qingzhou child window\"");

    var ordinaryRequest = Request(ordinary, "ordinary", "Qingzhou ordinary window");
    var otherRequest = Request(other, "unrelated", "Qingzhou unrelated window");
    var starterItem = DockFileItems.FromPath(link)!;
    var starterRequest = new LaunchRequest(ShellIdentity.FromDockItem(starterItem), starterItem.Launch,
        Mode: ShellLaunchMode.ToggleApplication);

    try
    {
        await Dispatch(otherRequest);
        var unrelated = await ReadWindow("unrelated");
        await FocusFixture(unrelated, "unrelated fixture receives foreground");

        await Dispatch(ordinaryRequest);
        var main = await ReadWindow("ordinary");
        Check(main != unrelated && !NativeCheck.Minimized(unrelated),
            "First launch does not minimize a foreground process with the same executable name at a different path");

        await FocusFixture(main, "ordinary fixture receives foreground");
        await Dispatch(ordinaryRequest);
        await WaitUntil(() => NativeCheck.Minimized(main), "ordinary executable toggles its foreground window to minimized");
        await Dispatch(ordinaryRequest);
        await WaitUntil(() => !NativeCheck.Minimized(main), "ordinary executable restores the same window");

        await HideToTray(main);
        using (var freshLauncher = new WindowsShellLaunchService())
        {
            await Dispatch(ordinaryRequest, freshLauncher);
            await WaitUntil(() => NativeCheck.Visible(main), "a first click reopens the existing tray-hidden window");
        }

        await HideToTray(main);
        await Dispatch(ordinaryRequest);
        await WaitUntil(() => NativeCheck.Visible(main), "the remembered window reopens again from the tray");
        Check(Directory.GetFiles(root, "ordinary.*.hwnd").Length == 1,
            "Tray restores reuse the process and window without launching another instance");

        await HideToTray(main);
        await Dispatch(ordinaryRequest with { Mode = ShellLaunchMode.NewWindow });
        var second = await ReadWindow("ordinary", main);
        Check(second != main && NativeCheck.Exists(main) && !NativeCheck.Visible(main),
            "New-window mode launches another ordinary executable window while the original remains hidden");

        foreach (var application in new[] { "QQ", "Weixin" })
        {
            var executable = CopyFixtureExecutable(Path.Combine(root, application), application + ".exe");
            var request = Request(executable, application, "Qingzhou tray window");
            await Dispatch(request);
            var window = await ReadWindow(application);
            await FocusFixture(window, "tray fixture receives foreground");
            await Dispatch(request);
            await WaitUntil(() => NativeCheck.Minimized(window), "tray fixture can be minimized normally");
            await Dispatch(request);
            await WaitUntil(() => !NativeCheck.Minimized(window), "tray fixture can be restored from the taskbar");
            await HideToTray(window);

            using var freshLauncher = new WindowsShellLaunchService();
            var remembered = await launcher.LaunchAsync(request).WaitAsync(TimeSpan.FromSeconds(8));
            var firstClick = await freshLauncher.LaunchAsync(request).WaitAsync(TimeSpan.FromSeconds(8));
            Check(remembered.Status == ShellLaunchStatus.RestoreUnavailable &&
                firstClick.Status == ShellLaunchStatus.RestoreUnavailable && !NativeCheck.Visible(window) &&
                Directory.GetFiles(root, application + ".*.hwnd").Length == 1,
                $"{application} tray hide stays under the application's control without opening another process");
        }

        await Dispatch(starterRequest);
        var launchedChild = await ReadWindow("child");
        await FocusFixture(launchedChild, "launcher child receives foreground");
        await Dispatch(starterRequest);
        await WaitUntil(() => NativeCheck.Minimized(launchedChild), "pinned shortcut toggles the window of its verified launcher child");
        await Dispatch(starterRequest);
        await WaitUntil(() => !NativeCheck.Minimized(launchedChild), "launcher shortcut restores its existing child window");

        var trayFixture = CopyFixtureExecutable(Path.Combine(root, "托盘应用"), "QingzhouDock.TrayTest.exe");
        var trayRequest = Request(trayFixture, "notification", "Qingzhou notification area window", "--dock-notify-window");
        await Dispatch(trayRequest);
        var notificationWindow = await ReadWindow("notification");
        await WaitUntil(() => !NativeCheck.Visible(notificationWindow), "notification fixture hides its existing window");
        var marker = Path.Combine(root, "notification.activated");
        await Dispatch(trayRequest);
        await WaitUntil(() => File.Exists(marker) && NativeCheck.Visible(notificationWindow),
            "Dock invokes the actual Windows notification icon and the application shows its existing window");
        Check(File.ReadAllText(marker) == NativeCheck.WindowProcess(notificationWindow).ToString() &&
            Directory.GetFiles(root, "notification.*.hwnd").Length == 1,
            "Windows notification activation reaches the original process without launching another one");
    }
    finally
    {
        var processes = new List<Process>();
        foreach (var marker in Directory.EnumerateFiles(root, "*.hwnd"))
        {
            if (ReadVerifiedWindow(marker) is var handle && handle != 0)
            {
                try { processes.Add(Process.GetProcessById((int)NativeCheck.WindowProcess(handle))); }
                catch (ArgumentException) { }
                NativeCheck.CloseWindow(handle);
            }
        }
        try { await WaitUntil(() => processes.All(process => process.HasExited), "fixture applications exit cleanly"); }
        finally { processes.ForEach(process => process.Dispose()); }
    }

    LaunchRequest Request(string file, string name, string title, string mode = "--dock-window")
    {
        var item = DockFileItems.FromPath(file)!;
        return new(ShellIdentity.FromDockItem(item), item.Launch with
        {
            Arguments = $"{mode} \"{Path.Combine(root, name)}\" \"{title}\""
        }, Mode: ShellLaunchMode.ToggleApplication);
    }

    async Task Dispatch(LaunchRequest request, IShellLaunchService? launchService = null)
    {
        var result = await (launchService ?? launcher).LaunchAsync(request).WaitAsync(TimeSpan.FromSeconds(8));
        if (result.Status != ShellLaunchStatus.Dispatched)
            throw new InvalidOperationException($"Window action failed for {request.Source.StableId}: {result}");
    }

    async Task HideToTray(nint window)
    {
        Check(NativeCheck.HideToTray(window), "fixture starts hiding its window");
        await WaitUntil(() => NativeCheck.Exists(window) && !NativeCheck.Visible(window),
            "fixture hides its window while leaving it alive");
    }

    async Task<nint> ReadWindow(string name, nint previous = 0)
    {
        nint found = 0;
        await WaitUntil(() =>
        {
            found = Directory.EnumerateFiles(root, name + ".*.hwnd").Select(ReadVerifiedWindow)
                .FirstOrDefault(handle => handle != 0 && handle != previous);
            return found != 0;
        }, $"{name} fixture publishes a window");
        return found;
    }

    async Task FocusFixture(nint window, string description)
    {
        if (NativeCheck.Foreground != window)
            Check(NativeCheck.ClickFixture(window), "foreground click targets only the fixture window");
        await WaitUntil(() => NativeCheck.Foreground == window, description);
    }

    static nint ReadVerifiedWindow(string marker)
    {
        var processText = Path.GetExtension(Path.GetFileNameWithoutExtension(marker));
        return processText.Length > 1 && uint.TryParse(processText[1..], out var process) &&
            nint.TryParse(File.ReadAllText(marker), out var handle) && NativeCheck.WindowProcess(handle) == process ? handle : 0;
    }

    static async Task WaitUntil(Func<bool> condition, string description)
    {
        var wait = Stopwatch.StartNew();
        while (!condition() && wait.Elapsed < TimeSpan.FromSeconds(8))
            await Task.Delay(30);
        Check(condition(), description);
    }
}

static void CreateLink(string path, string target, string workingDirectory, string arguments)
{
    var shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", throwOnError: true)!)!;
    object? link = null;
    try
    {
        link = ((dynamic)shell).CreateShortcut(path);
        dynamic shortcut = link;
        shortcut.TargetPath = target;
        shortcut.WorkingDirectory = workingDirectory;
        shortcut.Arguments = arguments;
        shortcut.WindowStyle = 7;
        shortcut.Save();
    }
    finally
    {
        if (link is not null)
            Marshal.ReleaseComObject(link);
        Marshal.ReleaseComObject(shell);
    }
}

static void WriteInternetShortcut(string path, string url) =>
    File.WriteAllText(path, $"[InternetShortcut]\r\nURL={url}\r\n", Encoding.ASCII);

static async Task CheckInteractiveLaunchAsync(IShellLaunchService launcher, Fixture fixture)
{
    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(16));
    var listener = new TcpListener(IPAddress.Loopback, 0);
    listener.Start();
    try
    {
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        WriteInternetShortcut(fixture.WebShortcut, $"http://127.0.0.1:{port}/qingzhou-shell-fixture");
        var page = ServeFixturePageAsync(listener, deadline.Token);
        var scenarios = new List<(string Label, LaunchRequest Request)>();
        foreach (var location in Enum.GetValues<DockKnownLocation>())
            scenarios.Add((location.ToString(), new(new("known:" + location, KnownLocation: location),
                new(DockLaunchKind.KnownLocation, KnownLocation: location))));
        foreach (var file in new[] { fixture.Text, fixture.List, fixture.WebShortcut })
            scenarios.Add((Path.GetFileName(file), new(ShellIdentity.FromPath(file), new(DockLaunchKind.ShellItem))));

        var errors = new List<string>();
        foreach (var scenario in scenarios)
        {
            var result = await launcher.LaunchAsync(scenario.Request).WaitAsync(TimeSpan.FromSeconds(15));
            var report = $"Shell accepts {scenario.Label} ({result})";
            if (result.Status == ShellLaunchStatus.Dispatched)
                Console.WriteLine("PASS: " + report);
            else
                errors.Add(report);
        }
        Check(errors.Count == 0, "All interactive Shell requests were accepted: " + string.Join(", ", errors));
        Check(await page, "Default browser requested the HTTP shortcut's loopback page");
    }
    finally
    {
        listener.Stop();
    }
}

static async Task<bool> ServeFixturePageAsync(TcpListener listener, CancellationToken cancellationToken)
{
    try
    {
        using var client = await listener.AcceptTcpClientAsync(cancellationToken);
        await using var stream = client.GetStream();
        var request = new byte[4096];
        var count = await stream.ReadAsync(request, cancellationToken);
        if (!Encoding.ASCII.GetString(request, 0, count).StartsWith("GET /qingzhou-shell-fixture ", StringComparison.Ordinal))
            return false;

        const string html = "<!doctype html><title>Qingzhou Shell fixture</title><p>Qingzhou Shell fixture</p>";
        var response = Encoding.ASCII.GetBytes(
            $"HTTP/1.1 200 OK\r\nContent-Type: text/html\r\nContent-Length: {html.Length}\r\nConnection: close\r\n\r\n{html}");
        await stream.WriteAsync(response, cancellationToken);
        return true;
    }
    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
    {
        return false;
    }
}

static async Task CheckDirectoryCacheAsync(WindowsDirectoryService directories, IShellIconService icons, string root)
{
    var first = Directory.CreateDirectory(Path.Combine(root, "Pinned")).FullName;
    var hidden = Path.Combine(first, "Hide me.txt");
    File.WriteAllText(hidden, "fixture");
    for (int index = 0; index < 80; index++)
        File.WriteAllText(Path.Combine(first, $"Item {index:00}.txt"), "fixture");

    using (var snapshots = new PinnedDirectorySnapshots())
    {
        snapshots.SetPaths([first]);
        var folder = snapshots.Find(first)!;
        var seed = folder.BeginRead() ?? throw new InvalidOperationException("Could not watch the local fixture");
        folder.Remember(seed, first, []);
        Check(folder.BeginRead()?.Cached is not null, "A ready snapshot can be read without enumerating entries");
        File.SetAttributes(hidden, FileAttributes.Hidden);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        while (folder.BeginRead()?.Cached is not null)
            await Task.Delay(10, deadline.Token);
        Check(true, "Changing an entry's visibility invalidates the directory snapshot");
        File.SetAttributes(hidden, FileAttributes.Normal);
    }

    var item = new DockItem(Guid.NewGuid(), "Pinned", DockItemKind.Folder, new(DockSourceKind.FileSystem, first),
        new(DockLaunchKind.ShellItem));
    var recorded = new RecordingIcons(icons);
    await directories.WarmPinnedFolders([item], recorded, 32);
    Check(recorded.Requests.Count == WindowsDirectoryService.IconsPerPinnedFolder &&
        recorded.Requests.All(request => request is { PixelSize: 32, IsPrefetch: true }) &&
        Path.GetFileName(recorded.Requests[0].Source.FileSystemPath) == "Hide me.txt",
        "Only the first ordered icons are requested, at the viewport size and with prefetch priority");
    Check(recorded.Requests.All(request =>
    {
        var result = icons.GetIconAsync(request with { IsPrefetch = false, Generation = 21 });
        return result.IsCompletedSuccessfully && result.Result is { Status: ShellIconStatus.Loaded, Generation: 21 };
    }), "The first-screen icons can all be served directly from memory for a new open");
    async Task<string[]> ReadNames(long generation)
    {
        var listed = new List<string>();
        int completed = 0;
        await foreach (var batch in directories.ReadAsync(new(ShellIdentity.FromPath(first), generation, 7)))
        {
            if (batch.Generation != generation || batch.Entries.Length > 7 ||
                !string.Equals(first, batch.DirectoryIdentity, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Snapshot failed to preserve the batch contract");
            if (batch.Status == DirectoryBatchStatus.Completed)
                completed++;
            listed.AddRange(batch.Entries.Select(entry => entry.DisplayName));
        }
        if (completed != 1)
            throw new InvalidOperationException("Snapshot failed to complete the directory read");
        return listed.ToArray();
    }
    var original = await ReadNames(21);
    Check(original.Length == 81 && original.Contains("Hide me.txt"), "Prefetched directory returns all visible entries in bounded batches");
    File.Move(Path.Combine(first, "Item 01.txt"), Path.Combine(first, "Renamed.txt"));
    File.Delete(Path.Combine(first, "Item 02.txt"));
    File.WriteAllText(Path.Combine(first, "New.txt"), "fixture");
    var refreshed = await ReadNames(22);
    Check(refreshed.Length == 81 && refreshed.Contains("Renamed.txt") && refreshed.Contains("New.txt") &&
        !refreshed.Contains("Item 01.txt") && !refreshed.Contains("Item 02.txt"),
        "Reopening after rename, delete and create reads the current entries");
}

static async Task CheckDirectoriesAsync(IDirectoryService directories, Fixture fixture, bool requireJunction)
{
    var batchCount = 0;
    var listed = new List<DirectoryEntry>();
    string? identity = null;
    await foreach (var batch in directories.ReadAsync(new(ShellIdentity.FromPath(fixture.List), 11, 7)))
    {
        if (batch.Generation != 11 || batch.Entries.Length > 7)
            throw new InvalidOperationException("Incorrect batch bounds or generation");
        if (batch.Status == DirectoryBatchStatus.Items)
        {
            batchCount++;
            listed.AddRange(batch.Entries);
        }
        identity = batch.DirectoryIdentity;
    }
    Check(batchCount == 4 && listed.Count == 27 && identity is not null, "27 visible names in four bounded batches with identity");
    Check(listed.Single(item => item.Source.FileSystemPath == fixture.Shortcut).Kind == DockItemKind.Shortcut &&
        listed.Single(item => item.Source.FileSystemPath == fixture.WebShortcut).Kind == DockItemKind.InternetShortcut &&
        listed.Count(item => item.Kind == DockItemKind.Folder) == 1, "Shortcut, URL and folder classification preserve source paths");

    var request = new DirectoryRequest(ShellIdentity.FromPath(fixture.Pressure), 12, 64);
    var stopwatch = Stopwatch.StartNew();
    var count = 0;
    await foreach (var batch in directories.ReadAsync(request))
    {
        if (batch.Status == DirectoryBatchStatus.Items && count == 0)
            Console.WriteLine($"INFO: pressure directory first names in {stopwatch.Elapsed.TotalMilliseconds:0.0} ms");
        count += batch.Entries.Length;
    }
    Check(count == 10_000, $"10,000 entries streamed in {stopwatch.Elapsed.TotalMilliseconds:0.0} ms");

    using var stop = new CancellationTokenSource();
    var delayed = new DelayedDirectoryService(directories, TimeSpan.FromMilliseconds(180));
    await using var stream = delayed.ReadAsync(new(ShellIdentity.FromPath(fixture.List), 14, 2), stop.Token)
        .GetAsyncEnumerator();
    Check(await stream.MoveNextAsync() && stream.Current.Generation == 14, "Old directory returns its own generation");
    var nextOldBatch = stream.MoveNextAsync().AsTask();
    stop.Cancel();
    try
    {
        _ = await nextOldBatch;
        throw new InvalidOperationException("Canceled generation yielded again");
    }
    catch (OperationCanceledException) when (stop.IsCancellationRequested)
    {
        Console.WriteLine("PASS: Canceled generation stops before a second batch");
    }

    int batches = 0;
    await foreach (var batch in directories.ReadAsync(new(ShellIdentity.FromPath(fixture.Empty), 15)))
    {
        batches++;
        Check(batch is { Generation: 15, Status: DirectoryBatchStatus.Completed, DirectoryIdentity: not null } &&
            batch.Entries.IsEmpty, "New empty directory completes independently after fast switch");
    }
    Check(batches == 1, "Empty directory emits one terminal batch");
    await foreach (var batch in directories.ReadAsync(new(ShellIdentity.FromPath(Path.Combine(fixture.Root, "消失")), 16)))
        Check(batch is { Generation: 16, Status: DirectoryBatchStatus.Missing }, "Missing directory returns a terminal status");

    var alias = Path.Combine(fixture.Root, "别名");
    var start = new ProcessStartInfo("cmd.exe")
    {
        UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
    };
    start.ArgumentList.Add("/d");
    start.ArgumentList.Add("/c");
    start.ArgumentList.Add("mklink");
    start.ArgumentList.Add("/J");
    start.ArgumentList.Add(alias);
    start.ArgumentList.Add(fixture.List);
    using var process = Process.Start(start)!;
    var error = process.StandardError.ReadToEndAsync();
    _ = await process.StandardOutput.ReadToEndAsync();
    await process.WaitForExitAsync();
    _ = await error;
    if (process.ExitCode != 0 && !requireJunction)
    {
        Console.WriteLine("SKIP: Host policy blocks creation of the synthetic junction.");
        return;
    }
    Check(process.ExitCode == 0, "Synthetic directory junction created");
    try
    {
        await foreach (var batch in directories.ReadAsync(new(ShellIdentity.FromPath(alias), 17)))
        {
            if (!string.Equals(batch.DirectoryIdentity, identity, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Junction identity changed.");
        }
    }
    finally
    {
        Directory.Delete(alias, recursive: false);
    }
    Console.WriteLine("PASS: Junction and original directory have the same navigation identity");
}

static async Task CheckLaunchAsync(IShellLaunchService launcher, Fixture fixture)
{
    var now = Stopwatch.StartNew();
    var directOutput = Path.Combine(fixture.Root, "direct-result.json");
    var launch = launcher.LaunchAsync(new(ShellIdentity.FromPath(fixture.Executable),
        new(DockLaunchKind.Program, fixture.Executable,
            $"""--record-launch "{directOutput}" "直接 参数" 1300""", fixture.WorkingDirectory), 20));
    var link = launcher.LaunchAsync(new(ShellIdentity.FromPath(fixture.Shortcut),
        new(DockLaunchKind.Program, fixture.Executable, "ignored", fixture.Root), 21));
    var results = await Task.WhenAll(launch, link).WaitAsync(TimeSpan.FromSeconds(10));
    Check(results[0] is { Generation: 20, Status: ShellLaunchStatus.Dispatched },
        $"Direct Unicode executable accepts Shell dispatch ({results[0]})");
    Check(results[1] is { Generation: 21, Status: ShellLaunchStatus.Dispatched },
        $"Shortcut accepts independent Shell dispatch ({results[1]})");
    Check(!File.Exists(directOutput), $"Launch result returned ahead of external process output in {now.Elapsed.TotalMilliseconds:0.0} ms");
    var direct = await WaitForRecordAsync(directOutput);
    var shortcut = await WaitForRecordAsync(fixture.ShortcutOutput);
    Check(direct.Payload == "直接 参数" && direct.WorkingDirectory == fixture.WorkingDirectory, "Program arguments and working directory preserved");
    Check(shortcut.Payload == "原始 参数" && shortcut.WorkingDirectory == fixture.WorkingDirectory,
        "Actual .lnk supplies its embedded arguments and working directory");

    File.Delete(fixture.ShortcutOutput);
    var newWindow = await launcher.LaunchAsync(new(ShellIdentity.FromPath(fixture.Shortcut),
        new(DockLaunchKind.Program, NewWindowArguments: "\"新窗口 参数\""), 24, Mode: ShellLaunchMode.NewWindow));
    var newWindowRecord = await WaitForRecordAsync(fixture.ShortcutOutput);
    Check(newWindow.Status == ShellLaunchStatus.Dispatched && newWindowRecord.Payload == "原始 参数" &&
        newWindowRecord.WorkingDirectory == fixture.WorkingDirectory && newWindowRecord.Additional is ["新窗口 参数"],
        "New-window arguments append to the original .lnk arguments and preserve its working directory");

    const string browserArguments = "--source-shortcut-location=start-menu";
    const string customArguments = "\"file:///C:/local test --new-window.html\"";
    Check(WindowsApplicationWindows.BrowserNewWindowArguments(browserArguments, customArguments) == "--new-window " + customArguments &&
        WindowsApplicationWindows.BrowserNewWindowArguments(browserArguments, "--new-window about:blank") == "--new-window about:blank" &&
        WindowsApplicationWindows.BrowserNewWindowArguments("--app-id=local-test", null) is null &&
        WindowsApplicationWindows.HasBrowserTarget("\"--user-data-dir=C:\\local profile\"") &&
        !WindowsApplicationWindows.HasBrowserTarget("\"file:///C:/local test --user-data-dir.html\""),
        "Browser actions preserve custom arguments and distinguish switches from text inside quoted arguments");

    var missing = await launcher.LaunchAsync(new(ShellIdentity.FromPath(fixture.Broken), new(DockLaunchKind.ShellItem), 22));
    Check(missing is { Generation: 22, Status: ShellLaunchStatus.Missing }, "Broken .lnk reports its missing target");
    var canceled = await launcher.LaunchAsync(new(ShellIdentity.FromPath(fixture.Executable), new(DockLaunchKind.ShellItem), 23),
        new CancellationToken(canceled: true));
    Check(canceled is { Generation: 23, Status: ShellLaunchStatus.Canceled }, "Canceled request never dispatches another process");
}

static async Task<ProbeRecord> WaitForRecordAsync(string path)
{
    var deadline = Stopwatch.StartNew();
    while (deadline.Elapsed < TimeSpan.FromSeconds(8))
    {
        try
        {
            if (File.Exists(path) && JsonSerializer.Deserialize<ProbeRecord>(await File.ReadAllTextAsync(path)) is { } result)
                return result;
        }
        catch (Exception exception) when (exception is JsonException or IOException) { }
        await Task.Delay(30);
    }
    throw new TimeoutException("Fixture process did not write " + Path.GetFileName(path));
}

static async Task CheckIconsAsync(IShellIconService icons, Fixture fixture)
{
    var source = ShellIdentity.FromPath(fixture.Shortcut);
    var requests = new ShellIconRequest(source, 64, 31);
    var first = await icons.GetIconAsync(requests).WaitAsync(TimeSpan.FromSeconds(10));
    var next = await icons.GetIconAsync(requests with { Generation = 32 }).WaitAsync(TimeSpan.FromSeconds(10));
    Check(first is { Image.IsFrozen: true, Status: ShellIconStatus.Loaded, Generation: 31 } &&
        next.Generation == 32 && ReferenceEquals(first.Image, next.Image), "Shortcut icon is frozen and cached across request generations");
    var custom = await icons.GetIconAsync(requests with
    {
        Override = new(Path.Combine(Environment.SystemDirectory, "shell32.dll"), 0), Generation = 33
    });
    Check(custom is { Image.IsFrozen: true, Generation: 33 } && !ReferenceEquals(first.Image, custom.Image),
        "ICO resource override loads through its own cache key");
    var stale = new DelayedIcons(icons, TimeSpan.FromMilliseconds(90));
    var older = stale.GetIconAsync(requests with { Generation = 34 });
    var newest = await icons.GetIconAsync(requests with { Source = ShellIdentity.FromPath(fixture.Text), Generation = 35 });
    var old = await older;
    Check(newest.Generation == 35 && old.Generation == 34 && old.StableId == source.StableId,
        "A late icon retains its old generation and source identity");
    using var canceled = new CancellationTokenSource();
    canceled.Cancel();
    var aborted = await icons.GetIconAsync(requests with { Generation = 36 }, canceled.Token);
    Check(aborted is { Generation: 36, Status: ShellIconStatus.Canceled }, "Canceled icon returns before cached delivery");
}

static async Task CheckFileActionsAsync(Fixture fixture, IShellLaunchService launcher, bool recycle, bool cut)
{
    using var actions = new WindowsShellFileActions();
    var source = ShellIdentity.FromPath(fixture.Shortcut);
    using (var sta = new ShellApartment("Shell checks clipboard"))
        await sta.RunAsync(() => NativeCheck.AssertCutPayload(fixture.Shortcut), CancellationToken.None)
            .WaitAsync(TimeSpan.FromSeconds(10));
    Check(File.Exists(fixture.Shortcut) && File.Exists(fixture.Executable), "Move data object leaves both source and target untouched");

    var canceled = await actions.RecycleAsync(source, 0, 40, new CancellationToken(canceled: true));
    Check(canceled is { Generation: 40, Status: ShellFileActionStatus.Canceled } && File.Exists(fixture.Shortcut),
        "Canceled recycle preserves the temporary source");
    var missing = await actions.RecycleAsync(ShellIdentity.FromPath(Path.Combine(fixture.Root, "missing.lnk")), 0, 41);
    Check(missing is { Generation: 41, Status: ShellFileActionStatus.Missing }, "Missing recycle source fails before shell action");
    if (recycle)
    {
        var result = await actions.RecycleAsync(source, 0, 42).WaitAsync(TimeSpan.FromSeconds(10));
        Check(result is { Generation: 42, Status: ShellFileActionStatus.Recycled } &&
            !File.Exists(fixture.Shortcut) && File.Exists(fixture.Executable), "Source .lnk reaches the Recycle Bin while its target survives " + result);
        using var sta = new ShellApartment("Shell checks restore");
        Check(await sta.RunAsync(() => NativeCheck.RestoreShortcut(fixture.Shortcut), CancellationToken.None),
            "Temporary .lnk is found in the Recycle Bin and gets native restore");
        var timer = Stopwatch.StartNew();
        while (!File.Exists(fixture.Shortcut) && timer.Elapsed < TimeSpan.FromSeconds(5))
            await Task.Delay(50);
        Check(File.Exists(fixture.Shortcut) && File.Exists(fixture.Executable), "Restored .lnk and original target are both present");
    }
    if (cut)
    {
        if (!NativeCheck.IsClipboardEmpty())
        {
            Console.WriteLine("SKIP: The system clipboard is occupied; no contents were changed.");
            return;
        }

        var destination = Directory.CreateDirectory(Path.Combine(fixture.Root, "QingzhouDock04-Paste")).FullName;
        var opened = await launcher.LaunchAsync(new(ShellIdentity.FromPath(destination), new(DockLaunchKind.ShellItem)))
            .WaitAsync(TimeSpan.FromSeconds(15));
        Check(opened.Status == ShellLaunchStatus.Dispatched, "Explorer accepts the test-only paste destination");
        if (!NativeCheck.IsClipboardEmpty())
            throw new InvalidOperationException("Clipboard contents changed before the test cut.");

        var result = await actions.CutAsync(source, 43);
        Check(result is { Generation: 43, Status: ShellFileActionStatus.CutPrepared } && File.Exists(fixture.Shortcut),
            "System clipboard cut leaves the source in place before external paste " + result);
        Console.WriteLine("SOURCE: " + fixture.Shortcut);
        Console.WriteLine("DESTINATION: " + destination);
        var expected = Path.Combine(destination, Path.GetFileName(fixture.Shortcut));
        var timer = Stopwatch.StartNew();
        while (!File.Exists(expected) && timer.Elapsed < TimeSpan.FromSeconds(90))
            await Task.Delay(120);
        var moved = File.Exists(expected) && !File.Exists(fixture.Shortcut);
        Console.WriteLine(moved ? "PASS: Explorer pasted the shortcut and removed its source" : "SOURCE PRESENT OR PASTE NOT VERIFIED");
        NativeCheck.ClearTestClipboard(fixture.Shortcut);
        Check(File.Exists(fixture.Executable), "The shortcut target survives external file operations");
    }
}

static async Task CheckNativeDropAsync(Fixture fixture)
{
    var destination = Directory.CreateDirectory(Path.Combine(fixture.Root, "原生 放置目标")).FullName;
    using var sta = new ShellApartment("Shell checks drop target");
    var source = Path.Combine(fixture.List, "临时 放置样本.lnk");
    var target = Path.Combine(destination, Path.GetFileName(source));
    File.Copy(fixture.Shortcut, source);
    await sta.RunAsync(() => NativeCheck.DeliverToFolder(source, destination, move: false), CancellationToken.None)
        .WaitAsync(TimeSpan.FromSeconds(10));
    Check(File.Exists(source) && !File.Exists(target), "Native drag cancellation keeps the temporary source");
    await sta.RunAsync(() => NativeCheck.DeliverToFolder(source, destination, move: true), CancellationToken.None)
        .WaitAsync(TimeSpan.FromSeconds(10));
    var timer = Stopwatch.StartNew();
    while ((!File.Exists(target) || File.Exists(source)) && timer.Elapsed < TimeSpan.FromSeconds(8))
        await Task.Delay(50);
    Check(!File.Exists(source) && File.Exists(target) && File.Exists(fixture.Executable),
        "Native Shell drop target consumes the MOVE data object and preserves the executable");
}

static void Check(bool condition, string description)
{
    if (!condition)
        throw new InvalidOperationException("FAIL: " + description);
    Console.WriteLine("PASS: " + description);
}

sealed record Fixture(string Root, string List, string Empty, string Pressure, string Executable, string Shortcut,
    string Broken, string WebShortcut, string Text, string WorkingDirectory, string ShortcutOutput);

sealed record ProbeRecord(string WorkingDirectory, string Payload, string[] Additional);

sealed class DelayedIcons(IShellIconService inner, TimeSpan delay) : IShellIconService
{
    public async Task<ShellIconResult> GetIconAsync(ShellIconRequest request, CancellationToken cancellationToken = default)
    {
        await Task.Delay(delay, cancellationToken);
        return await inner.GetIconAsync(request, cancellationToken);
    }
}

sealed class RecordingIcons(IShellIconService inner) : IShellIconService
{
    public List<ShellIconRequest> Requests { get; } = [];

    public Task<ShellIconResult> GetIconAsync(ShellIconRequest request, CancellationToken cancellationToken = default)
    {
        Requests.Add(request);
        return inner.GetIconAsync(request, cancellationToken);
    }
}

static class NativeCheck
{
    private const int Hide = 0;
    internal static nint Foreground => GetForegroundWindow();
    internal static bool Minimized(nint window) => IsIconic(window);
    internal static bool Visible(nint window) => IsWindowVisible(window);
    internal static bool Exists(nint window) => IsWindow(window);
    internal static bool HideToTray(nint window) => ShowWindowAsync(window, Hide);
    internal static void CloseWindow(nint window) => _ = PostMessageW(window, 0x0010, 0, 0);
    internal static uint WindowProcess(nint window)
    {
        _ = GetWindowThreadProcessId(window, out var process);
        return process;
    }

    internal static bool ClickFixture(nint window)
    {
        const uint preserveGeometry = 0x0013;
        if (!GetCursorPos(out var cursor) || !GetWindowRect(window, out var bounds) ||
            !SetWindowPos(window, -1, 0, 0, 0, 0, preserveGeometry))
            return false;

        try
        {
            var point = new DesktopPoint((bounds.Left + bounds.Right) / 2, (bounds.Top + bounds.Bottom) / 2);
            if (GetAncestor(WindowFromPoint(point), 2) != window || !SetCursorPos(point.X, point.Y))
                return false;
            mouse_event(0x0002, 0, 0, 0, 0);
            mouse_event(0x0004, 0, 0, 0, 0);
            return true;
        }
        finally
        {
            _ = SetWindowPos(window, -2, 0, 0, 0, 0, preserveGeometry);
            _ = SetCursorPos(cursor.X, cursor.Y);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct DesktopPoint(int X, int Y);

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct DesktopRect(int Left, int Top, int Right, int Bottom);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out DesktopPoint point);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(nint window, out DesktopRect rect);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);

    [DllImport("user32.dll")]
    private static extern nint WindowFromPoint(DesktopPoint point);

    [DllImport("user32.dll")]
    private static extern nint GetAncestor(nint window, uint flags);

    [DllImport("user32.dll")]
    private static extern bool SetCursorPos(int x, int y);

    [DllImport("user32.dll")]
    private static extern void mouse_event(uint flags, uint dx, uint dy, uint data, nuint extra);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(nint window);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(nint window);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindowAsync(nint window, int command);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(nint window);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern uint GetWindowThreadProcessId(nint window, out uint process);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessageW(nint window, uint message, nint wParam, nint lParam);

    internal static bool DeliverToFolder(string shortcut, string destination, bool move)
    {
        var data = WindowsShellFileActions.CreateCutData(shortcut);
        object? folder = null;
        object? dropObject = null;
        try
        {
            var uiHandler = new Guid("3981E225-F559-11D3-8E3A-00C04F6837D5");
            var dropInterface = typeof(IDropTarget).GUID;
            Marshal.ThrowExceptionForHR(ShellNative.SHCreateItemFromParsingName(destination, 0, ShellNative.ShellItemInterface,
                out folder));
            Marshal.ThrowExceptionForHR(((ShellNative.IShellItem)folder).BindToHandler(0, uiHandler, dropInterface, out dropObject));
            var target = (IDropTarget)dropObject;
            uint effect = 2; // DROPEFFECT_MOVE
            Marshal.ThrowExceptionForHR(target.DragEnter(data, 0, default, ref effect));
            if (!move)
            {
                Marshal.ThrowExceptionForHR(target.DragLeave());
                return false;
            }

            if (effect != 2)
                throw new InvalidOperationException("The Shell folder did not accept the MOVE effect.");
            Marshal.ThrowExceptionForHR(target.Drop(data, 0, default, ref effect));
            return true;
        }
        finally
        {
            if (dropObject is not null)
                Marshal.ReleaseComObject(dropObject);
            if (folder is not null)
                Marshal.ReleaseComObject(folder);
            Marshal.ReleaseComObject(data);
        }
    }

    internal static bool IsClipboardEmpty()
    {
        if (!OpenClipboard(0))
            return false;
        try
        {
            return CountClipboardFormats() == 0;
        }
        finally
        {
            _ = CloseClipboard();
        }
    }

    internal static void ClearTestClipboard(string shortcut)
    {
        if (!OpenClipboard(0))
            return;
        try
        {
            const uint fileDrop = 15;
            var drop = GetClipboardData(fileDrop);
            if (drop == 0 || DragQueryFileW(drop, uint.MaxValue, null, 0) != 1)
                return;
            var path = new StringBuilder(32768);
            _ = DragQueryFileW(drop, 0, path, (uint)path.Capacity);
            if (string.Equals(path.ToString(), shortcut, StringComparison.OrdinalIgnoreCase))
                _ = EmptyClipboard();
        }
        finally
        {
            _ = CloseClipboard();
        }
    }

    internal static bool AssertCutPayload(string shortcut)
    {
        var data = WindowsShellFileActions.CreateCutData(shortcut);
        try
        {
            var format = CreateFormat(15); // CF_HDROP
            data.GetData(ref format, out var value);
            try
            {
                var path = new StringBuilder(32768);
                _ = DragQueryFileW(value.unionmember, 0, path, (uint)path.Capacity);
                if (!string.Equals(path.ToString(), shortcut, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Cut payload was not the source .lnk.");
                Console.WriteLine("PASS: Native clipboard data object's CF_HDROP points at the source .lnk");
            }
            finally
            {
                ReleaseStgMedium(ref value);
            }

            format = CreateFormat(unchecked((short)RegisterClipboardFormatW("Preferred DropEffect")));
            data.GetData(ref format, out value);
            try
            {
                var pointer = GlobalLock(value.unionmember);
                try
                {
                    if (pointer == 0 || Marshal.ReadInt32(pointer) != 2)
                        throw new InvalidOperationException("Dock cut did not advertise MOVE.");
                    Console.WriteLine("PASS: Preferred DropEffect contains the native MOVE value");
                }
                finally
                {
                    if (pointer != 0)
                        _ = GlobalUnlock(value.unionmember);
                }
            }
            finally
            {
                ReleaseStgMedium(ref value);
            }
            return true;
        }
        finally
        {
            Marshal.ReleaseComObject(data);
        }
    }

    private static FORMATETC CreateFormat(short format) => new()
    {
        cfFormat = format, dwAspect = DVASPECT.DVASPECT_CONTENT, lindex = -1, tymed = TYMED.TYMED_HGLOBAL
    };

    internal static bool RestoreShortcut(string shortcut)
    {
        var shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application", throwOnError: true)!)!;
        var expectedName = Path.GetFileNameWithoutExtension(shortcut);
        try
        {
            dynamic bin = ((dynamic)shell).NameSpace(10);
            foreach (dynamic item in bin.Items())
            {
                string name = item.Name;
                if (!string.Equals(name, expectedName, StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(name, expectedName + ".lnk", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string? parent = item.ExtendedProperty("System.Recycle.DeletedFrom");
                if (string.Equals(parent, Path.GetDirectoryName(shortcut), StringComparison.OrdinalIgnoreCase))
                {
                    item.InvokeVerb("undelete");
                    return true;
                }
            }
            return false;
        }
        finally
        {
            Marshal.ReleaseComObject(shell);
        }
    }

    [DllImport("shell32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern uint DragQueryFileW(nint drop, uint index, StringBuilder? file, uint characters);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenClipboard(nint owner);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseClipboard();

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EmptyClipboard();

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern int CountClipboardFormats();

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint GetClipboardData(uint format);

    [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern uint RegisterClipboardFormatW(string format);

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern void ReleaseStgMedium(ref STGMEDIUM storage);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern nint GlobalLock(nint block);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalUnlock(nint block);

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct Hotspot(int X, int Y);

    [ComImport, Guid("00000122-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDropTarget
    {
        [PreserveSig] int DragEnter(IDataObject data, uint keyState, Hotspot point, ref uint effect);
        [PreserveSig] int DragOver(uint keyState, Hotspot point, ref uint effect);
        [PreserveSig] int DragLeave();
        [PreserveSig] int Drop(IDataObject data, uint keyState, Hotspot point, ref uint effect);
    }
}
