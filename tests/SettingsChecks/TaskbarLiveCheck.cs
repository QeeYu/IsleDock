using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using QingzhouDock.Settings;

internal static class TaskbarLiveCheck
{
    internal static void Run(string directory, bool conflict)
    {
        var ui = Dispatcher.CurrentDispatcher;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(ui));
        var primary = TaskbarShell.Primary();
        Require(TaskbarShell.IsCurrentSystemTaskbar(primary), "A supported Windows XAML taskbar is present.");
        Require(TaskbarShell.AnotherEngineRunning() == conflict, "The expected external-engine state was detected.");

        var settings = TranslucentTaskbar.ForProfile(directory);
        var start = settings.Read();
        settings.Save(start, TranslucentTaskbar.ParseEditor("""
            {"desktop_appearance":{"accent":"opaque","color":"#F00D99","show_line":false},
             "task_view_opened_appearance":{"enabled":false}}
            """));
        const uint testColor = 0x990DF0;
        using var controller = new TaskbarController(settings, ui);
        var started = controller.SetEnabledAsync(true);
        try
        {
            Wait(() => started.IsCompleted, "The settings UI can return from requesting the engine.");
            if (conflict)
            {
                Wait(() => controller.Status.Contains("检测到 TranslucentTB", StringComparison.Ordinal), "Dock yields to the running legacy engine.");
                return;
            }

            Wait(() => controller.Status.StartsWith("已接管", StringComparison.Ordinal), "Dock owns the built-in renderer.", () => controller.Status);
            Wait(() => HasColor(primary.Handle, testColor), "The Windows taskbar displays Dock's test color.");
            Require(!TaskbarShell.AnotherEngineRunning() && TaskbarShell.Primary().ProcessId == primary.ProcessId,
                "The external process is absent and Explorer is the original process.");

            var current = settings.Read();
            current.Document["desktop_appearance"]!["color"] = "#14EA79";
            settings.Save(current, current.Document);
            Wait(() => HasColor(primary.Handle, 0x79EA14), "Saving directly updates the running taskbar renderer.");
            var stopped = controller.SetEnabledAsync(false);
            Wait(() => stopped.IsCompleted && !HasColor(primary.Handle, 0x79EA14), "Pausing restores the original system appearance.");
            Require(TaskbarShell.Primary().ProcessId == primary.ProcessId, "Explorer survives the complete render and restore cycle.");
        }
        finally
        {
            if (controller.Enabled)
            {
                var stopped = controller.SetEnabledAsync(false);
                Wait(() => stopped.IsCompleted, "The test renderer has been stopped.");
            }
        }
    }

    private static void Wait(Func<bool> condition, string label, Func<string>? detail = null)
    {
        var frame = new DispatcherFrame();
        var watch = Stopwatch.StartNew();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(80) };
        bool passed = false;
        timer.Tick += (_, _) =>
        {
            passed = condition();
            if (passed || watch.Elapsed >= TimeSpan.FromSeconds(42))
                frame.Continue = false;
        };
        timer.Start();
        Dispatcher.PushFrame(frame);
        timer.Stop();
        Require(passed, label + (passed || detail is null ? "" : " " + detail()));
    }

    private static void Require(bool check, string label)
    {
        if (!check)
            throw new InvalidOperationException(label);
        Console.WriteLine("PASS: " + label);
    }

    private static bool HasColor(nint taskbar, uint color)
    {
        if (!GetWindowRect(taskbar, out var rect) || rect.Bottom - rect.Top < 24)
            return false;
        var desktop = GetDC(0);
        try
        {
            int matches = 0;
            for (int x = rect.Left + 32; x < rect.Right - 32; x += 43)
                if (GetPixel(desktop, x, (rect.Top + rect.Bottom) / 2) == color)
                    matches++;
            return matches >= 4;
        }
        finally { _ = ReleaseDC(0, desktop); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { internal int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint window, out Rect bounds);
    [DllImport("user32.dll")] private static extern nint GetDC(nint window);
    [DllImport("user32.dll")] private static extern int ReleaseDC(nint window, nint dc);
    [DllImport("gdi32.dll")] private static extern uint GetPixel(nint dc, int x, int y);
}
