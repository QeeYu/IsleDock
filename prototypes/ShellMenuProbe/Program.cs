using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace QingzhouDock.ShellMenuProbe;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        string fixtureRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".fixture"));
        string? source = args.Length == 1 ? Path.GetFullPath(args[0]) :
            Directory.Exists(fixtureRoot) ? Directory.EnumerateDirectories(fixtureRoot, "menu-*")
                .OrderByDescending(Directory.GetCreationTimeUtc)
                .Select(run => Path.Combine(run, "Source"))
                .FirstOrDefault(Directory.Exists) : null;

        if (source is null || !Directory.Exists(source))
        {
            MessageBox.Show("请先运行 New-ProbeFixture.ps1。", "Qingzhou Shell Menu Probe");
            return;
        }

        string[] matches = Directory.GetFiles(source, "QingzhouProbe-menu-????????.lnk");
        if (matches.Length != 1 || Directory.EnumerateFileSystemEntries(source).Skip(1).Any())
        {
            MessageBox.Show("源目录只应有一个生成的临时快捷方式。", "Qingzhou Shell Menu Probe");
            return;
        }

        Application.Run(new ProbeWindow(source, matches[0]));
    }
}

internal sealed class ProbeWindow : Form
{
    private const uint FirstCommand = 1;
    private readonly string sourceFolder;
    private readonly string sourceItem;
    private readonly Panel shellPanel = new() { Dock = DockStyle.Fill, BorderStyle = BorderStyle.FixedSingle };
    private readonly Button customItem = new() { Width = 168, Height = 92, TextAlign = ContentAlignment.MiddleCenter };
    private readonly TextBox log = new() { Dock = DockStyle.Fill, ReadOnly = true, Multiline = true, ScrollBars = ScrollBars.Vertical };
    private readonly Stopwatch menuClock = new();
    private IExplorerBrowser? browser;
    private IContextMenu? activeMenu;
    private bool popupEntered;
    private bool popupInitialized;

    internal ProbeWindow(string sourceFolder, string sourceItem)
    {
        this.sourceFolder = sourceFolder;
        this.sourceItem = sourceItem;

        Text = "Qingzhou Shell Menu Probe";
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(740, 500);
        MinimumSize = new Size(520, 430);
        StartPosition = FormStartPosition.CenterScreen;

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 4, Padding = new Padding(12) };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 112));
        layout.Controls.Add(new Label { Text = "Shell 视图 · IExplorerBrowser / IShellView", AutoSize = true }, 0, 0);
        layout.Controls.Add(new Label { Text = "自定义格 · 对象菜单", AutoSize = true }, 1, 0);
        layout.Controls.Add(shellPanel, 0, 1);

        var customPanel = new FlowLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(8) };
        customItem.Text = Path.GetFileNameWithoutExtension(sourceItem);
        customItem.MouseUp += (_, e) =>
        {
            if (e.Button == MouseButtons.Right)
                ShowObjectMenu(customItem.PointToScreen(e.Location));
        };
        customItem.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Apps || (e.Shift && e.KeyCode == Keys.F10))
            {
                e.SuppressKeyPress = true;
                ShowObjectMenu(customItem.PointToScreen(new Point(customItem.Width / 2, customItem.Height / 2)));
            }
        };
        customPanel.Controls.Add(customItem);
        layout.Controls.Add(customPanel, 1, 1);

        var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true };
        var verifyView = new Button { Text = "检查 IShellView", AutoSize = true };
        verifyView.Click += (_, _) => VerifyView();
        var openExplorer = new Button { Text = "在 Explorer 打开临时源目录", AutoSize = true };
        openExplorer.Click += (_, _) => Process.Start(new ProcessStartInfo(sourceFolder) { UseShellExecute = true });
        buttons.Controls.Add(verifyView);
        buttons.Controls.Add(openExplorer);
        layout.Controls.Add(buttons, 0, 2);
        layout.SetColumnSpan(buttons, 2);
        layout.Controls.Add(log, 0, 3);
        layout.SetColumnSpan(log, 2);
        Controls.Add(layout);

        Shown += (_, _) => InitializeBrowser();
        shellPanel.Resize += (_, _) => browser?.SetRect(0, ShellArea);
        DpiChanged += (_, _) => WriteLog($"窗口 DPI {DeviceDpi} ({DeviceDpi * 100 / 96}%)");
    }

    private NativeRect ShellArea => new(0, 0, shellPanel.ClientSize.Width, shellPanel.ClientSize.Height);

    private void InitializeBrowser()
    {
        const uint iconView = 1;
        const uint noBrowserBorder = 0x40;
        const uint noPersistViewState = 0x80;

        WriteLog($"Windows {Environment.OSVersion.Version}，窗口 DPI {DeviceDpi} ({DeviceDpi * 100 / 96}%)");
        try
        {
            var type = Type.GetTypeFromCLSID(ShellInterop.ExplorerBrowserClass, throwOnError: true)!;
            browser = (IExplorerBrowser)Activator.CreateInstance(type)!;
            browser.Initialize(shellPanel.Handle, ShellArea, new FolderSettings(iconView, 0));
            browser.SetOptions(noBrowserBorder | noPersistViewState);
            nint folder = ShellInterop.ParseDisplayName(sourceFolder);
            try
            {
                browser.BrowseToIDList(folder, 0);
                WriteLog("IExplorerBrowser 已接受临时目录导航请求");
            }
            finally
            {
                Marshal.FreeCoTaskMem(folder);
            }
        }
        catch (Exception error) when (error is COMException or InvalidCastException)
        {
            WriteLog($"IExplorerBrowser 调用失败 0x{error.HResult:X8}");
        }
    }

    private void VerifyView()
    {
        if (browser is null)
            return;

        try
        {
            browser.GetCurrentView(ShellInterop.ShellViewInterface, out nint view);
            Marshal.Release(view);
            WriteLog("GetCurrentView(IID_IShellView) 成功");
        }
        catch (COMException error)
        {
            WriteLog($"GetCurrentView 失败 0x{error.HResult:X8}");
        }
    }

    private void ShowObjectMenu(Point screenPoint)
    {
        if (activeMenu is not null)
            return;

        if (!File.Exists(sourceItem))
        {
            WriteLog("源快捷方式暂不在此目录");
            return;
        }

        customItem.Focus();
        menuClock.Restart();
        popupEntered = false;
        popupInitialized = false;
        nint pidl = 0;
        nint popup = 0;
        IShellFolder? parentFolder = null;
        try
        {
            pidl = ShellInterop.ParseDisplayName(sourceItem);
            Guid folderInterface = typeof(IShellFolder).GUID;
            Marshal.ThrowExceptionForHR(ShellInterop.SHBindToParent(pidl, folderInterface,
                out nint parent, out nint child));
            parentFolder = ShellInterop.FromOwnedPointer<IShellFolder>(parent);

            Guid menuInterface = typeof(IContextMenu).GUID;
            parentFolder.GetUIObjectOf(Handle, 1, child, menuInterface, 0, out nint context);
            activeMenu = ShellInterop.FromOwnedPointer<IContextMenu>(context);
            popup = ShellInterop.CreatePopupMenu();
            if (popup == 0)
                throw new Win32Exception();

            const uint normal = 0;
            Marshal.ThrowExceptionForHR(activeMenu.QueryContextMenu(popup, 0, FirstCommand, 0x7fff, normal));
            const uint returnCommandAndAllowRightButton = 0x0102;
            uint command = ShellInterop.TrackPopupMenuEx(popup, returnCommandAndAllowRightButton,
                screenPoint.X, screenPoint.Y, Handle, 0);
            if (command == 0)
            {
                WriteLog($"菜单关闭／未选命令。格子焦点 {(customItem.Focused ? "保留" : "已转移")}");
                return;
            }

            var invocation = new InvokeCommandInfo
            {
                Size = (uint)Marshal.SizeOf<InvokeCommandInfo>(),
                Window = Handle,
                Verb = (nint)(command - FirstCommand),
                Show = 1,
            };
            activeMenu.InvokeCommand(invocation);
            WriteLog($"Shell 已接受命令 #{command - FirstCommand}，源快捷方式仍存在 {File.Exists(sourceItem)}");
        }
        catch (Exception error) when (error is COMException or Win32Exception or InvalidCastException)
        {
            WriteLog($"对象菜单失败 0x{error.HResult:X8}");
        }
        finally
        {
            if (popup != 0)
                ShellInterop.DestroyMenu(popup);
            if (activeMenu is not null)
                Marshal.ReleaseComObject(activeMenu);
            activeMenu = null;
            if (parentFolder is not null)
                Marshal.ReleaseComObject(parentFolder);
            if (pidl != 0)
                Marshal.FreeCoTaskMem(pidl);
            menuClock.Stop();
        }
    }

    protected override void WndProc(ref Message message)
    {
        const int drawItem = 0x002b;
        const int measureItem = 0x002c;
        const int initMenuPopup = 0x0117;
        const int menuChar = 0x0120;
        const int enterMenuLoop = 0x0211;
        const int exitMenuLoop = 0x0212;

        if (activeMenu is not null)
        {
            if (message.Msg == enterMenuLoop && !popupEntered)
            {
                popupEntered = true;
                WriteLog($"请求 → 菜单循环 {menuClock.Elapsed.TotalMilliseconds:F1} ms");
            }
            if (message.Msg == initMenuPopup && !popupInitialized)
            {
                popupInitialized = true;
                WriteLog($"请求 → 初始化弹出菜单 {menuClock.Elapsed.TotalMilliseconds:F1} ms");
            }
            if (message.Msg == exitMenuLoop)
                WriteLog("退出菜单循环");

            if (message.Msg is initMenuPopup or drawItem or measureItem or menuChar)
            {
                if (activeMenu is IContextMenu3 menu3 &&
                    menu3.HandleMenuMsg2((uint)message.Msg, message.WParam, message.LParam, out nint result) == 0)
                {
                    message.Result = result;
                    return;
                }
                if (message.Msg != menuChar && activeMenu is IContextMenu2 menu2 &&
                    menu2.HandleMenuMsg((uint)message.Msg, message.WParam, message.LParam) == 0)
                {
                    message.Result = 0;
                    return;
                }
            }
        }

        base.WndProc(ref message);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        if (browser is not null)
        {
            IExplorerBrowser ownedBrowser = browser;
            browser = null;
            try
            {
                ownedBrowser.Destroy();
            }
            catch (COMException error)
            {
                WriteLog($"IExplorerBrowser 销毁失败 0x{error.HResult:X8}");
            }
            finally
            {
                Marshal.ReleaseComObject(ownedBrowser);
            }
        }
        base.OnFormClosed(e);
    }

    private void WriteLog(string message) => log.AppendText($"{message}{Environment.NewLine}");
}
