using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Text.Json;
using QingzhouDock;
using QingzhouDock.Configuration;
using QingzhouDock.Services;
using QingzhouDock.Shell;

if (args is ["--record-launch", var output, var payload, var lag, .. var additional])
{
    await Task.Delay(int.Parse(lag));
    await File.WriteAllTextAsync(output, JsonSerializer.Serialize(new ProbeRecord(Environment.CurrentDirectory, payload, additional)));
    return;
}

if (args is ["--window-fixture", var ready])
{
    using var ui = new ShellApartment("Window fixture");
    var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    await ui.RunAsync(() =>
    {
        var window = new System.Windows.Window { Title = "Qingzhou Dock fixture", Width = 300, Height = 150 };
        window.Closed += (_, _) => closed.TrySetResult();
        window.Show();
        File.WriteAllText(ready, new System.Windows.Interop.WindowInteropHelper(window).Handle.ToString());
        return true;
    }, CancellationToken.None);
    await closed.Task.WaitAsync(TimeSpan.FromSeconds(30));
    return;
}

var temp = Path.GetFullPath(Path.GetTempPath());
var root = Path.GetFullPath(Path.Combine(temp, "QingzhouDock-Shell-" + Guid.NewGuid().ToString("N")));
var keepFixtures = args.Contains("--keep");
Directory.CreateDirectory(root);
try
{
    using var services = new AppModules();
    var fixture = MakeFixture(root);
    if (args.Contains("--shortcut-icon"))
    {
        await CheckShortcutBaseIconAsync(services.Icons, fixture);
        return;
    }
    if (args.Contains("--launch-actions"))
    {
        await CheckLaunchAsync(services.Launcher, fixture);
        return;
    }
    if (args.Contains("--window-actions"))
    {
        await CheckWindowActionsAsync(services.Launcher, fixture);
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
    var executable = Path.Combine(binaryDirectory, "ShellChecks.exe");
    foreach (var name in new[] { "ShellChecks.exe", "ShellChecks.dll", "ShellChecks.deps.json",
        "ShellChecks.runtimeconfig.json", "QingzhouDock.dll" })
    {
        File.Copy(Path.Combine(AppContext.BaseDirectory, name), Path.Combine(binaryDirectory, name));
    }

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

static void CreateLink(string path, string target, string workingDirectory, string arguments, int windowStyle = 7,
    string? iconLocation = null)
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
        shortcut.WindowStyle = windowStyle;
        if (iconLocation is not null)
            shortcut.IconLocation = iconLocation;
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

    var missing = await launcher.LaunchAsync(new(ShellIdentity.FromPath(fixture.Broken), new(DockLaunchKind.ShellItem), 22));
    Check(missing is { Generation: 22, Status: ShellLaunchStatus.Missing }, "Broken .lnk reports its missing target");
    var canceled = await launcher.LaunchAsync(new(ShellIdentity.FromPath(fixture.Executable), new(DockLaunchKind.ShellItem), 23),
        new CancellationToken(canceled: true));
    Check(canceled is { Generation: 23, Status: ShellLaunchStatus.Canceled }, "Canceled request never dispatches another process");
}

static async Task CheckWindowActionsAsync(IShellLaunchService launcher, Fixture fixture)
{
    var firstReady = Path.Combine(fixture.Root, "first-window.txt");
    var secondReady = Path.Combine(fixture.Root, "second-window.txt");
    var link = Path.Combine(fixture.List, "窗口切换.lnk");
    CreateLink(link, fixture.Executable, fixture.WorkingDirectory, $"--window-fixture \"{firstReady}\"", windowStyle: 1);
    var request = new LaunchRequest(ShellIdentity.FromPath(link), new(DockLaunchKind.ShellItem),
        Mode: ShellLaunchMode.ToggleApplication);
    nint first = 0, second = 0;
    try
    {
        await Dispatch(request);
        first = await ReadWindow(firstReady);
        await WaitFor(() => NativeCheck.GetForegroundWindow() == first, "initial window foreground");
        await Dispatch(request);
        await WaitFor(() => NativeCheck.IsIconic(first), "foreground window minimized via .lnk");
        await Dispatch(request);
        await WaitFor(() => !NativeCheck.IsIconic(first) && NativeCheck.GetForegroundWindow() == first,
            "minimized window restored to foreground via .lnk");

        await Dispatch(new(ShellIdentity.FromPath(fixture.Executable), new(DockLaunchKind.Program, fixture.Executable,
            NewWindowArguments: $"--window-fixture \"{secondReady}\""), Mode: ShellLaunchMode.NewWindow));
        second = await ReadWindow(secondReady);
        Check(second != first && !NativeCheck.IsIconic(first), "Explicit new-window launches a second HWND without minimizing the first");
        await WaitFor(() => NativeCheck.GetForegroundWindow() == second, "second window foreground");
        await Dispatch(request);
        await WaitFor(() => NativeCheck.IsIconic(second), "foreground window takes priority over the previously matched window");
    }
    finally
    {
        NativeCheck.CloseWindow(second);
        NativeCheck.CloseWindow(first);
    }

    async Task Dispatch(LaunchRequest launch) => Check((await launcher.LaunchAsync(launch).WaitAsync(TimeSpan.FromSeconds(8))).Status == ShellLaunchStatus.Dispatched,
        "Window action dispatched through the Windows Shell service");

    static async Task<nint> ReadWindow(string path)
    {
        nint handle = 0;
        await WaitFor(() => File.Exists(path) && nint.TryParse(File.ReadAllText(path), out handle) && handle != 0,
            "fixture window created");
        return handle;
    }

    static async Task WaitFor(Func<bool> condition, string description)
    {
        var deadline = Stopwatch.StartNew();
        while (!condition())
        {
            if (deadline.Elapsed > TimeSpan.FromSeconds(5))
                throw new TimeoutException(description);
            await Task.Delay(30);
        }
        Console.WriteLine("PASS: " + description);
    }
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

static async Task CheckShortcutBaseIconAsync(IShellIconService icons, Fixture fixture)
{
    var custom = Path.Combine(fixture.Root, "custom-icon.lnk");
    var command = Path.Combine(Environment.SystemDirectory, "cmd.exe");
    CreateLink(custom, fixture.Executable, fixture.WorkingDirectory, "", iconLocation: command + ",0");
    var shortcut = await icons.GetIconAsync(new(ShellIdentity.FromPath(custom), 32, 71));
    var plain = await icons.GetIconAsync(new(ShellIdentity.FromPath(fixture.Shortcut), 32, 72));
    var overlaid = Pixels(NativeCheck.ReadSystemIconWithShortcutOverlay(custom));
    var clean = Pixels((System.Windows.Media.Imaging.BitmapSource)shortcut.Image!);
    var defaults = Pixels((System.Windows.Media.Imaging.BitmapSource)plain.Image!);
    Check(!clean.SequenceEqual(overlaid) && !clean.SequenceEqual(defaults) &&
        clean.AsSpan(0, 16 * 32 * 4).SequenceEqual(overlaid.AsSpan(0, 16 * 32 * 4)),
        "Custom shortcut keeps its Shell icon while omitting the arrow overlay in the lower half");

    static byte[] Pixels(System.Windows.Media.Imaging.BitmapSource source)
    {
        var converted = new System.Windows.Media.Imaging.FormatConvertedBitmap(source, System.Windows.Media.PixelFormats.Bgra32, null, 0);
        int stride = converted.PixelWidth * 4;
        var buffer = new byte[stride * converted.PixelHeight];
        converted.CopyPixels(buffer, stride, 0);
        return buffer;
    }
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

static class NativeCheck
{
    internal static System.Windows.Media.Imaging.BitmapSource ReadSystemIconWithShortcutOverlay(string path)
    {
        if (SHGetFileInfoW(path, 0, out var info, (uint)Marshal.SizeOf<ShellFileInfo>(), 0x900) == 0)
            throw new InvalidOperationException("Could not load control icon.");

        try
        {
            return System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(info.Icon, System.Windows.Int32Rect.Empty,
                System.Windows.Media.Imaging.BitmapSizeOptions.FromWidthAndHeight(32, 32));
        }
        finally
        {
            _ = DestroyIcon(info.Icon);
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShellFileInfo
    {
        public nint Icon;
        public int Index;
        public uint Attributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string Type;
    }

    [DllImport("shell32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern nint SHGetFileInfoW(string path, uint attributes, out ShellFileInfo info, uint size, uint flags);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(nint icon);

    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern nint GetForegroundWindow();

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool IsIconic(nint window);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessageW(nint window, uint message, nint wParam, nint lParam);

    internal static void CloseWindow(nint window)
    {
        if (window != 0)
            _ = PostMessageW(window, 0x0010, 0, 0);
    }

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
